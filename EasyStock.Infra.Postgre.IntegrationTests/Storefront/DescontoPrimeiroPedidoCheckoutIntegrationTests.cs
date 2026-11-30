using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.Storefront.Checkout;
using EasyStock.Application.UseCases.Storefront.Checkout.Idempotency;
using EasyStock.Application.UseCases.Storefront.Frete;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Storefront;

/// <summary>
/// #3545: o checkout real (<see cref="CheckoutCoreService"/> com pedido e vaga no PostgreSQL) aplica o desconto de primeiro
/// pedido uma vez por número e não deixa pedido nem vaga do checkout que perdeu. O que é externo (cardápio, janela, loja,
/// frete combinado) vem de substitutos que devolvem as entidades gravadas no teste; pedido, item e vaga são os repositórios reais.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class DescontoPrimeiroPedidoCheckoutIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private const string Hash = "hash-do-telefone-checkout";
    private static readonly DateOnly DataEntrega = new(2026, 12, 14); // segunda

    [SkippableFact]
    public async Task PrimeiroCheckout_AplicaODesconto_EOcupaUmaVaga()
    {
        var m = await MontarAsync();

        var reservado = await CheckoutAsync(m, Hash);

        await using var leitura = Abrir(m.EmpresaId);
        var pedido = await leitura.Pedidos.AsNoTracking().SingleAsync(p => p.Id == reservado.Pedido.Id);
        pedido.Desconto.Should().Be(12.50m);
        pedido.DescontoPrimeiroPedidoChave.Should().Be(Hash);
        pedido.Total.Valor.Should().Be(125m + 10m - 12.50m);
        (await ContarVagasAsync(m.EmpresaId)).Should().Be(1);
    }

    [SkippableFact]
    public async Task SegundoCheckoutComAMesmaChave_Recusa_ESemPedidoNemVagaNovos()
    {
        var m = await MontarAsync();
        await CheckoutAsync(m, Hash);
        var pedidosAntes = await ContarPedidosAsync(m.EmpresaId);
        var vagasAntes = await ContarVagasAsync(m.EmpresaId);

        var agir = () => CheckoutAsync(m, Hash);

        await agir.Should().ThrowAsync<DescontoPrimeiroPedidoIndisponivelException>();
        (await ContarPedidosAsync(m.EmpresaId)).Should().Be(pedidosAntes);
        (await ContarVagasAsync(m.EmpresaId)).Should().Be(vagasAntes);
    }

    [SkippableFact]
    public async Task SegundoPedidoDoMesmoCliente_SemPedirDesconto_GravaComDescontoZero()
    {
        var m = await MontarAsync();
        await CheckoutAsync(m, Hash);

        var segundo = await CheckoutAsync(m, null);

        await using var leitura = Abrir(m.EmpresaId);
        var pedido = await leitura.Pedidos.AsNoTracking().SingleAsync(p => p.Id == segundo.Pedido.Id);
        pedido.Desconto.Should().Be(0m);
        pedido.DescontoPrimeiroPedidoChave.Should().BeNull();
        pedido.Total.Valor.Should().Be(125m + 10m);
    }

    [SkippableFact]
    public async Task DoisCheckoutsParalelosComAMesmaChave_UmSoGrava_EOPerdedorNaoDeixaVaga()
    {
        var m = await MontarAsync();

        var resultados = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try
            {
                await CheckoutAsync(m, Hash);
                return (Sucesso: true, Erro: (Exception?)null);
            }
            catch (Exception ex)
            {
                return (Sucesso: false, Erro: ex);
            }
        }));

        resultados.Count(r => r.Sucesso).Should().Be(1);
        // O filtro que o use case usa para virar recusa (EhViolacaoDeUnicidade e EhViolacaoDoIndice) é provado com a
        // exceção real, sem corrida, em DescontoPrimeiroPedidoIntegrationTests (o segundo pedido viola o índice único).
        var erro = resultados.Single(r => !r.Sucesso).Erro;
        (erro is DescontoPrimeiroPedidoIndisponivelException || DescontoPrimeiroPedido.EhViolacaoDoIndice(erro))
            .Should().BeTrue($"o perdedor falha por recusa ou pelo índice (veio {erro})");
        await using var leitura = Abrir(m.EmpresaId);
        (await leitura.Pedidos.IgnoreQueryFilters().CountAsync(p => p.EmpresaId == m.EmpresaId && p.DescontoPrimeiroPedidoChave == Hash))
            .Should().Be(1);
        (await ContarVagasAsync(m.EmpresaId)).Should().Be(1);
    }

    [SkippableFact]
    public async Task LeituraDoDescontoNaRepeticao_DevolveDaLoja_EZeroParaOutraEmpresa()
    {
        // Nível da prova: CheckoutCoreService.DescontoDoPedidoAsync real sobre o PostgreSQL com RLS (login sem BYPASSRLS).
        // A repetição inteira pelo IniciarCheckoutUseCase com idempotência real está no teste abaixo.
        var m = await MontarAsync();
        var reservado = await CheckoutAsync(m, Hash);
        var outraEmpresa = Guid.NewGuid();

        (await LerDescontoAsync(m, tenant: m.EmpresaId, empresaDoPedido: m.EmpresaId, reservado.Pedido.Id)).Should().Be(12.50m);
        (await LerDescontoAsync(m, tenant: outraEmpresa, empresaDoPedido: outraEmpresa, reservado.Pedido.Id)).Should().Be(0m);
        (await LerDescontoAsync(m, tenant: m.EmpresaId, empresaDoPedido: outraEmpresa, reservado.Pedido.Id)).Should().Be(0m);
    }

    [SkippableFact]
    public async Task RepeticaoPelaIdempotenciaReal_DevolveOMesmoPedidoComODesconto_SemCriarOutro()
    {
        var m = await MontarAsync();
        var reservado = await CheckoutAsync(m, Hash);
        var chave = Guid.NewGuid();
        const string conteudo = "a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2c3d4e5f6a1b2";
        // Registro da resposta como o use case faz no fim do checkout: reserva a chave, vincula pedido e link, commit.
        await using (var registro = AbrirComoCliente())
        {
            var servico = Idempotencia(registro);
            (await servico.TentarReservarAsync(chave, conteudo)).Should().BeNull();
            await servico.RegistrarRespostaAsync(chave, conteudo, reservado.Pedido.Id, "https://mp.exemplo/checkout/pref", CancellationToken.None);
            await registro.CommitAsync();
        }
        var pedidosAntes = await ContarPedidosAsync(m.EmpresaId);

        // Requisição nova do site: contexto sujeito à RLS, sem tenant; o use case define o da loja (SetCurrentTenant).
        // Cobrança, campanha: nulas, porque a repetição retorna antes de usá-las.
        await using var db = AbrirComoCliente();
        var casoDeUso = new IniciarCheckoutUseCase(
            Nucleo(db, m), new StorefrontRepository(db), new ClienteStorefrontRepository(db), Idempotencia(db),
            null!, null!, new TenantContextAccessor(db), db, NullLogger<IniciarCheckoutUseCase>.Instance);
        var input = new IniciarCheckoutInput(
            m.Loja.Slug, m.ClienteId, [new CheckoutItemInput(m.Prato.Id, 2)], m.Janela.Id, DataEntrega, "01001000",
            IdempotencyKey: chave, ContentHash: conteudo, DescontoPrimeiroPedido: true, DescontoVisto: 12.50m);

        var repetido = await casoDeUso.ExecuteAsync(input);

        repetido.PedidoId.Should().Be(reservado.Pedido.Id);
        repetido.Desconto.Should().Be(12.50m);
        (await ContarPedidosAsync(m.EmpresaId)).Should().Be(pedidosAntes);
    }

    /// <summary>Contexto do login sujeito à RLS com o interceptor de produção: o tenant vai para a conexão ao abri-la.</summary>
    private EasyStockDbContext AbrirComoCliente() => new(new DbContextOptionsBuilder<EasyStockDbContext>()
        .UseNpgsql(fixture.RlsClientConnectionString).AddInterceptors(new SetTenantOnConnectionInterceptor()).Options);

    private static CheckoutIdempotencyService Idempotencia(EasyStockDbContext db) =>
        new(new CheckoutIdempotencyRepository(db), NullLogger<CheckoutIdempotencyService>.Instance);

    private async Task<decimal> LerDescontoAsync(Montagem m, Guid tenant, Guid empresaDoPedido, Guid pedidoId)
    {
        await using var db = fixture.CreateRlsClientDbContext();
        await db.Database.OpenConnectionAsync();
#pragma warning disable EF1002 // SET não aceita bind param; o valor é um Guid gerado pelo teste.
        await db.Database.ExecuteSqlRawAsync($"SET app.empresa_id = '{tenant}'; SET app.bypass_rls = 'false';");
#pragma warning restore EF1002
        return await Nucleo(db, m).DescontoDoPedidoAsync(pedidoId, empresaDoPedido, CancellationToken.None);
    }

    private sealed record Montagem(
        Guid EmpresaId, Guid ClienteId,
        Domain.Entities.Storefront.Storefront Loja, JanelaEntrega Janela, CardapioItem Prato);

    private async Task<Montagem> MontarAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresaId = Guid.NewGuid();
        await using var setup = fixture.CreateDbContext();
        await setup.Database.MigrateAsync();
        setup.SetMobileTenantContext(empresaId);
        var empresa = Empresa.Criar($"Empresa {empresaId:N}", null);
        empresa.Id = empresaId;
        setup.Empresas.Add(empresa);
        var loja = Domain.Entities.Storefront.Storefront.Criar(empresaId, $"sf-{Guid.NewGuid():N}", "Casa da Baba", 0m);
        loja.Ativar();
        loja.DefinirDescontoPrimeiroPedido(10m, new DateOnly(2026, 12, 20));
        setup.Storefronts.Add(loja);
        var janela = JanelaEntrega.Criar(loja.Id, 1, new TimeOnly(9, 0), new TimeOnly(12, 0), 5, "Manhã");
        setup.JanelasEntrega.Add(janela);
        var prato = CardapioItem.CriarAvulso(loja.Id, "Prato", 62.50m);
        prato.TornarVisivel();
        setup.Set<CardapioItem>().Add(prato);
        var cliente = Cliente.CriarParaStorefront(empresaId, Hash, TimeProvider.System);
        setup.Clientes.Add(cliente);
        await setup.SaveChangesAsync();
        return new Montagem(empresaId, cliente.Id, loja, janela, prato);
    }

    private EasyStockDbContext Abrir(Guid empresaId)
    {
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return db;
    }

    /// <summary>Um checkout por contexto (como uma requisição): 2 x R$ 62,50 de pratos mais frete combinado de R$ 10,00.</summary>
    private async Task<PedidoReservado> CheckoutAsync(Montagem m, string? chave)
    {
        // Login sujeito à RLS (sem BYPASSRLS), tenant da loja ligado por SET na conexão aberta.
        await using var db = fixture.CreateRlsClientDbContext();
        await db.Database.OpenConnectionAsync();
#pragma warning disable EF1002 // SET não aceita bind param; o valor é um Guid gerado pelo teste.
        await db.Database.ExecuteSqlRawAsync($"SET app.empresa_id = '{m.EmpresaId}'; SET app.bypass_rls = 'false';");
#pragma warning restore EF1002
        var input = new CheckoutCoreInput(
            m.ClienteId, [new ItemPedidoCheckout(m.Prato.Id, 2)], m.Janela.Id, DataEntrega, "01001000", "storefront",
            Slug: m.Loja.Slug, FreteCombinado: 10m, DescontoPrimeiroPedidoChave: chave, DescontoVisto: chave is null ? null : 12.50m);
        return await Nucleo(db, m).CriarPedidoComReservaAsync(input);
    }

    private static CheckoutCoreService Nucleo(EasyStockDbContext db, Montagem m)
    {
        var lojas = Substitute.For<IStorefrontRepository>();
        lojas.GetBySlugAsync(m.Loja.Slug, Arg.Any<CancellationToken>()).Returns(m.Loja);
        var pratos = Substitute.For<ICardapioItemRepository>();
        pratos.ListarPorIdsAsync(m.Loja.Id, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new List<CardapioItem> { m.Prato });
        var janelas = Substitute.For<IJanelaEntregaRepository>();
        janelas.GetByIdAsync(m.Janela.Id, Arg.Any<CancellationToken>()).Returns(m.Janela);
        var bloqueios = Substitute.For<IBloqueioEntregaRepository>();
        bloqueios.GetByStorefrontPeriodoAsync(Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(new List<BloqueioEntrega>());
        var relogio = new RelogioFixo(new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero));
        return new CheckoutCoreService(
            lojas, pratos, janelas, bloqueios,
            new CalcularFreteUseCase(lojas, Substitute.For<IFreteZonaRepository>(),
                Substitute.For<Application.Ports.Output.Lookup.ICepLookupClient>(),
                Substitute.For<Application.Ports.Output.Lookup.IGeocodingClient>(),
                Substitute.For<Application.Ports.Output.Lookup.IRotaClient>(), NullLogger<CalcularFreteUseCase>.Instance),
            new VagaOcupadaRepository(db), new PedidoStorefrontRepository(db), Substitute.For<IExpedienteLojaRepository>(),
            NullLogger<CheckoutCoreService>.Instance, relogio,
            new EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido(
                Substitute.For<Application.Ports.Output.Lookup.ICepLookupClient>(),
                Substitute.For<Application.Ports.Output.Lookup.IGeocodingClient>(), relogio,
                NullLogger<EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido>.Instance));
    }

    private async Task<int> ContarPedidosAsync(Guid empresaId)
    {
        await using var db = Abrir(empresaId);
        return await db.Pedidos.IgnoreQueryFilters().CountAsync(p => p.EmpresaId == empresaId);
    }

    private async Task<int> ContarVagasAsync(Guid empresaId)
    {
        await using var db = Abrir(empresaId);
        return await db.VagasOcupadas.IgnoreQueryFilters().CountAsync(v =>
            db.Pedidos.IgnoreQueryFilters().Any(p => p.Id == v.PedidoId && p.EmpresaId == empresaId));
    }

    private sealed class RelogioFixo(DateTimeOffset agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => agora;
    }
}
