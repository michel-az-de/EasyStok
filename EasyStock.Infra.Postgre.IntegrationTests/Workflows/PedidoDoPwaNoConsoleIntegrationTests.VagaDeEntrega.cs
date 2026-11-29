using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #3474: a vaga de entrega do pedido que nasceu no aparelho acompanha o cancelamento, e o desfazer, feitos
/// nele. O status desse pedido é espelhado por fora da esteira, então é o vínculo quem acerta a vaga.
/// </summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    private const string CanceladaNoAparelho = "Pedido cancelado no aparelho";
    private static readonly DateOnly DiaDaEntrega = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2));

    [SkippableFact]
    public async Task AparelhoCancela_AVagaDeEntregaELiberadaUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        await OcuparVagaAsync(s, await SemearJanelaAsync(s), DiaDaEntrega);

        await AparelhoManda(provider, s, "cancelado");

        var liberada = (await VagasDoPedido(s)).Should().ContainSingle().Subject;
        liberada.LiberadoEm.Should().NotBeNull();
        liberada.MotivoLiberacao.Should().Be(CanceladaNoAparelho);

        await AparelhoManda(provider, s, "cancelado");
        (await VagasDoPedido(s)).Single().LiberadoEm.Should().Be(liberada.LiberadoEm, "o reenvio não libera de novo");
    }

    [SkippableFact]
    public async Task FalhaAoAcertarAVaga_NaoDerrubaOVinculo_EOEnvioSeguinteAcerta()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        await OcuparVagaAsync(s, await SemearJanelaAsync(s), DiaDaEntrega);

        var pedidoId = await PedidoDoErp(s);
        try
        {
            await RecusarGravacaoDeVagaAsync(pedidoId, recusar: true);
            await EnviarEVincularComContextoLimpo(provider, s, "cancelado");
            (await StatusNoErp(s)).Should().Be("cancelado");
            (await VagasDoPedido(s)).Single().LiberadoEm.Should().BeNull();

            await RecusarGravacaoDeVagaAsync(pedidoId, recusar: false);
            await AparelhoManda(provider, s, "cancelado");
            (await VagasDoPedido(s)).Single().LiberadoEm.Should().NotBeNull("o status já estava cancelado, e o envio seguinte retoma");

            await RecusarGravacaoDeVagaAsync(pedidoId, recusar: true);
            await EnviarEVincularComContextoLimpo(provider, s, "entregue");
            (await VagasDoPedido(s)).Single().LiberadoEm.Should().NotBeNull();
            (await Saldo(s)).Should().Be(8m, "a falha na vaga não impede a baixa que vem depois");

            await RecusarGravacaoDeVagaAsync(pedidoId, recusar: false);
            await AparelhoManda(provider, s, "entregue");
            (await VagasDoPedido(s)).Single().LiberadoEm.Should().BeNull();
        }
        finally
        {
            await RecusarGravacaoDeVagaAsync(pedidoId, recusar: false);
        }
    }

    [SkippableFact]
    public async Task AparelhoDesfazOCancelamento_VoltaSoAVagaMaisRecente()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        var janela = await SemearJanelaAsync(s);
        var antiga = await OcuparVagaAsync(s, janela, DiaDaEntrega);
        await AparelhoManda(provider, s, "cancelado");
        (await VagasDoPedido(s)).Single().LiberadoEm.Should().NotBeNull();
        var recente = await OcuparVagaAsync(s, janela, DiaDaEntrega.AddDays(7));
        await AparelhoManda(provider, s, "cancelado");

        await AparelhoManda(provider, s, "aguardando");
        await AparelhoManda(provider, s, "aguardando");

        var vagas = await VagasDoPedido(s);
        vagas.Should().HaveCount(2);
        var voltou = vagas.Single(v => v.Id == recente);
        voltou.LiberadoEm.Should().BeNull();
        voltou.MotivoLiberacao.Should().BeNull();
        vagas.Single(v => v.Id == antiga).LiberadoEm.Should().NotBeNull();
    }

    [SkippableFact]
    public async Task VagaLiberadaPorOutroMotivo_NaoVoltaComOEnvioDoAparelho()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        await OcuparVagaAsync(s, await SemearJanelaAsync(s), DiaDaEntrega);
        await ConsoleCancela(provider, s);

        await AparelhoManda(provider, s, "entregue");

        (await StatusNoErp(s)).Should().Be("entregue");
        var vaga = (await VagasDoPedido(s)).Should().ContainSingle().Subject;
        vaga.LiberadoEm.Should().NotBeNull();
        vaga.MotivoLiberacao.Should().NotBe(CanceladaNoAparelho);
    }

    [SkippableFact]
    public async Task EnvioDeOutraEmpresa_NaoLiberaAVaga()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        await OcuparVagaAsync(s, await SemearJanelaAsync(s), DiaDaEntrega);
        var outra = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(outra);
            seed.Set<Empresa>().Add(new Empresa { Id = outra, Nome = "Outra", Documento = outra.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
            seed.Set<Order>().Add(new Order
            {
                Id = "o-outra", EmpresaId = outra, ErpPedidoId = await PedidoDoErp(s), ClientSnapshotName = "Ana", Status = "cancelado",
                CreatedAt = agora, UpdatedAt = agora
            });
            await seed.SaveChangesAsync();
        }

        await Escopo(provider, outra, sp => sp.GetRequiredService<OrderLinker>().ExecuteAsync(["o-outra"], outra));

        (await VagasDoPedido(s)).Single().LiberadoEm.Should().BeNull();
    }

    /// <summary>O envio e o vínculo no mesmo escopo, para conferir que nada fica pendente no contexto.</summary>
    private async Task EnviarEVincularComContextoLimpo(ServiceProvider provider, Semente s, string status)
    {
        await AparelhoManda(provider, s, status, comVinculo: false);
        await Escopo(provider, s.EmpresaId, async sp =>
        {
            await sp.GetRequiredService<OrderLinker>().ExecuteAsync([PedidoNoAparelho], s.EmpresaId);
            sp.GetRequiredService<EasyStockDbContext>().ChangeTracker.HasChanges().Should().BeFalse();
        });
    }

    private async Task<Guid> SemearJanelaAsync(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var loja = Domain.Entities.Storefront.Storefront.Criar(
            empresaId: s.EmpresaId, slug: $"sf-{Guid.NewGuid():N}", tituloPublico: "Loja", pedidoMinimoEntrega: 0m);
        var janela = JanelaEntrega.Criar(
            storefrontId: loja.Id, diaDaSemana: (int)DiaDaEntrega.DayOfWeek,
            horaInicio: new TimeOnly(12, 0), horaFim: new TimeOnly(14, 0), capacidadeMaxima: 4, label: "Almoço");
        db.Storefronts.Add(loja);
        db.JanelasEntrega.Add(janela);
        await db.SaveChangesAsync();
        return janela.Id;
    }

    private async Task<Guid> OcuparVagaAsync(Semente s, Guid janelaId, DateOnly dia)
    {
        var pedidoId = await PedidoDoErp(s);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return (await new VagaOcupadaRepository(db).OcuparAsync(janelaId, dia, pedidoId)).Id;
    }

    private async Task<List<VagaOcupada>> VagasDoPedido(Semente s)
    {
        var pedidoId = await PedidoDoErp(s);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.VagasOcupadas.IgnoreQueryFilters().AsNoTracking().Where(v => v.PedidoId == pedidoId).ToListAsync();
    }

    /// <summary>
    /// O banco do fixture é dividido com outras classes que rodam em paralelo: o gatilho vale só para as vagas
    /// deste pedido.
    /// </summary>
    private async Task RecusarGravacaoDeVagaAsync(Guid pedidoId, bool recusar)
    {
        var gatilho = $"recusa_vaga_{pedidoId:N}";
        var sql = recusar
            ? $"""
              CREATE OR REPLACE FUNCTION recusa_vaga() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'falha provocada'; END $$;
              CREATE TRIGGER {gatilho} BEFORE UPDATE ON vaga_ocupada FOR EACH ROW
                  WHEN (to_jsonb(OLD)::text LIKE '%{pedidoId}%') EXECUTE FUNCTION recusa_vaga();
              """
            : $"DROP TRIGGER IF EXISTS {gatilho} ON vaga_ocupada;";
        await using var db = fixture.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync(sql);
    }
}
