using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Storefront;

/// <summary>
/// #3799 (banco-modelo-7): as consultas a vaga_ocupada amarram a empresa pelo pedido. Os contextos daqui não têm
/// tenant corrente, como o aparelho e as rotinas de fundo: a empresa vem do chamador, e vazia falha alto.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class VagaEmpresaIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateOnly Segunda = new(2026, 10, 26);

    private sealed record Loja(Guid EmpresaId, Guid JanelaId, Guid PedidoId);

    [SkippableFact]
    public async Task Liberar_PelaEmpresaDoPedido_SemTenantCorrente_LiberaAVaga()
    {
        var (a, _) = await DuasEmpresasComVagaAsync();

        await using var db = fixture.CreateDbContext();
        var liberou = await new VagaOcupadaRepository(db).LiberarPorPedidoAsync(a.EmpresaId, a.PedidoId, "cancelado no aparelho");
        await db.SaveChangesAsync();

        liberou.Should().BeTrue();
        (await db.VagasOcupadas.IgnoreQueryFilters().SingleAsync(v => v.PedidoId == a.PedidoId)).LiberadoEm.Should().NotBeNull();
    }

    [SkippableFact]
    public async Task Liberar_PelaEmpresaErrada_NaoMexeNaVagaDeOutraEmpresa()
    {
        var (a, b) = await DuasEmpresasComVagaAsync();

        await using var db = fixture.CreateDbContext();
        var liberou = await new VagaOcupadaRepository(db).LiberarPorPedidoAsync(b.EmpresaId, a.PedidoId, "x");
        await db.SaveChangesAsync();

        liberou.Should().BeFalse();
        (await db.VagasOcupadas.IgnoreQueryFilters().SingleAsync(v => v.PedidoId == a.PedidoId)).LiberadoEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Reativar_PelaEmpresaErrada_NaoReativaEPelaCertaReativa()
    {
        var (a, b) = await DuasEmpresasComVagaAsync();
        await using (var libera = fixture.CreateDbContext())
        {
            await new VagaOcupadaRepository(libera).LiberarPorPedidoAsync(a.EmpresaId, a.PedidoId, "motivo");
            await libera.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        var repo = new VagaOcupadaRepository(db);
        (await repo.ReativarPorPedidoAsync(b.EmpresaId, a.PedidoId, "motivo")).Should().BeFalse();
        (await repo.ReativarPorPedidoAsync(a.EmpresaId, a.PedidoId, "motivo")).Should().BeTrue();
    }

    [SkippableFact]
    public async Task GetByPedidoIds_SoDevolveOsPedidosDaEmpresaInformada()
    {
        var (a, b) = await DuasEmpresasComVagaAsync();

        await using var db = fixture.CreateDbContext();
        var repo = new VagaOcupadaRepository(db);

        (await repo.GetByPedidoIdsAsync(a.EmpresaId, [a.PedidoId, b.PedidoId])).Keys.Should().BeEquivalentTo([a.PedidoId]);
        (await repo.GetByPedidoIdsAsync(b.EmpresaId, [a.PedidoId])).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task EmpresaVazia_FalhaAltoEmVezDeAcharNenhumaVaga()
    {
        var (a, _) = await DuasEmpresasComVagaAsync();

        await using var db = fixture.CreateDbContext();
        var repo = new VagaOcupadaRepository(db);

        await FluentActions.Awaiting(() => repo.LiberarPorPedidoAsync(Guid.Empty, a.PedidoId, "x")).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => repo.ReativarPorPedidoAsync(Guid.Empty, a.PedidoId, "x")).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => repo.GetByPedidoIdsAsync(Guid.Empty, [a.PedidoId])).Should().ThrowAsync<ArgumentException>();
    }

    [SkippableFact]
    public async Task ContagemDaJanela_SemTenantCorrente_NaoContaVagaDePedidoDeOutraEmpresa()
    {
        var (a, b) = await DuasEmpresasComVagaAsync();
        // Vaga de pedido da empresa B pendurada na janela da A: dado errado que o RLS esconde, mas a consulta não deve somar.
        var alheio = await NovoPedidoAsync(b.EmpresaId);
        await using (var seed = fixture.CreateDbContext())
            await new VagaOcupadaRepository(seed).OcuparAsync(a.JanelaId, Segunda, alheio);

        await using var db = fixture.CreateDbContext();
        var contagem = await new VagaOcupadaRepository(db).ContarPorJanelaPeriodoAsync([a.JanelaId], Segunda, Segunda);

        contagem.Should().Equal(new Dictionary<(Guid, DateOnly), int> { [(a.JanelaId, Segunda)] = 1 });
    }

    [SkippableFact]
    public async Task Ocupar_NaoSomaNaCapacidadeAVagaDePedidoDeOutraEmpresa()
    {
        var (a, b) = await DuasEmpresasComVagaAsync(capacidade: 2);
        var alheio = await NovoPedidoAsync(b.EmpresaId);
        await using (var seed = fixture.CreateDbContext())
            await new VagaOcupadaRepository(seed).OcuparAsync(a.JanelaId, Segunda, alheio);
        var novo = await NovoPedidoAsync(a.EmpresaId);

        await using var db = fixture.CreateDbContext();
        var vaga = await new VagaOcupadaRepository(db).OcuparAsync(a.JanelaId, Segunda, novo);

        vaga.PedidoId.Should().Be(novo, "a janela tem 2 lugares e só 1 é da empresa A");
    }

    private async Task<(Loja A, Loja B)> DuasEmpresasComVagaAsync(int capacidade = 3)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var a = await SeedLojaAsync(capacidade);
        var b = await SeedLojaAsync(capacidade);
        return (a, b);
    }

    private async Task<Loja> SeedLojaAsync(int capacidade)
    {
        var empresaId = Guid.NewGuid();
        await using var seed = fixture.CreateDbContext();
        seed.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Empresa Vagas", Documento = empresaId.ToString("N")[..14],
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow,
        });
        var storefront = Domain.Entities.Storefront.Storefront.Criar(
            empresaId: empresaId, slug: $"sf-{Guid.NewGuid():N}", tituloPublico: "SF Vagas", pedidoMinimoEntrega: 0m);
        storefront.Ativar();
        seed.Storefronts.Add(storefront);
        var janela = JanelaEntrega.Criar(
            storefrontId: storefront.Id, diaDaSemana: (int)Segunda.DayOfWeek,
            horaInicio: new TimeOnly(12, 0), horaFim: new TimeOnly(14, 0), capacidadeMaxima: capacidade, label: "Almoço");
        seed.JanelasEntrega.Add(janela);
        var pedido = Domain.Entities.Pedido.Criar(empresaId, origem: "storefront");
        seed.Pedidos.Add(pedido);
        await seed.SaveChangesAsync();

        await using var vaga = fixture.CreateDbContext();
        await new VagaOcupadaRepository(vaga).OcuparAsync(janela.Id, Segunda, pedido.Id);
        return new Loja(empresaId, janela.Id, pedido.Id);
    }

    private async Task<Guid> NovoPedidoAsync(Guid empresaId)
    {
        await using var seed = fixture.CreateDbContext();
        var pedido = Domain.Entities.Pedido.Criar(empresaId, origem: "storefront");
        seed.Pedidos.Add(pedido);
        await seed.SaveChangesAsync();
        return pedido.Id;
    }
}
