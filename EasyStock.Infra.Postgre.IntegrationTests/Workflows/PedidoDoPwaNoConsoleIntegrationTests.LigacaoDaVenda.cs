using EasyStock.Api.Mobile.Controllers;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Application.Common;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>#3824: a Venda do backfill liga o Pedido do ERP a ela (senão o caixa conta a Venda e os recebimentos).</summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    [SkippableFact]
    public async Task LigacaoDaVenda_PreencheOPedidoSemVenda_ENaoMudaOJaLigado()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "entregue", Lasanhas(2), metodo: "dinheiro");
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var order = await db.Set<Order>().AsNoTracking().SingleAsync(o => o.Id == PedidoNoAparelho);
        var vendaId = order.ErpVendaId!.Value;
        var pedidoId = order.ErpPedidoId!.Value;
        Task<Guid?> VendaDoPedido() => db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == pedidoId).Select(p => p.VendaId).SingleAsync();
        await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.Id == pedidoId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.VendaId, (Guid?)null));

        await OrderLinker.LigarPedidoDoErpAVendaAsync(db, order);
        (await VendaDoPedido()).Should().Be(vendaId);

        order.ErpVendaId = Guid.NewGuid();
        await OrderLinker.LigarPedidoDoErpAVendaAsync(db, order);
        (await VendaDoPedido()).Should().Be(vendaId, "pedido já ligado não muda");

        order.ErpVendaId = vendaId;
        order.EmpresaId = Guid.NewGuid();
        await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.Id == pedidoId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.VendaId, (Guid?)null));
        await OrderLinker.LigarPedidoDoErpAVendaAsync(db, order);
        (await VendaDoPedido()).Should().BeNull("outra empresa não liga o pedido");
    }

    /// <summary>
    /// #3824, caminho real: pedido entregue e recebido com um item sem vínculo (sem Venda); com o vínculo feito, o
    /// <c>backfill-vendas</c> cria a Venda e liga o pedido do ERP. O caixa conta o valor uma vez, também depois do
    /// envio "entregue" seguinte do aparelho.
    /// </summary>
    [SkippableFact]
    public async Task BackfillDeVendas_LigaOPedidoDoErp_ECaixaContaUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var itens = await SemearEntregaAguardandoVinculoAsync(provider, s, PedidoNoAparelho);

        var relatorio = ((await RodarBackfillAsync(provider, s)) as OkObjectResult)?.Value as BackfillVendasResponse;
        relatorio.Should().NotBeNull();
        relatorio!.Criados.Should().Be(1);
        relatorio.Falhas.Should().Be(0);

        var pedidoId = await PedidoDoErp(s);
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var pedido = await leitura.Set<Pedido>().Include(p => p.Pagamentos).SingleAsync(p => p.Id == pedidoId);
        var vendaCriada = await leitura.Set<Venda>().IgnoreQueryFilters().SingleAsync();
        pedido.VendaId.Should().Be(vendaCriada.Id, "o backfill liga o pedido do ERP à Venda que criou");
        var dia = HorarioBrasil.DataOperacional(pedido.Pagamentos.Single().PagoEm);

        async Task ConfereCaixaUmaVez() => await Escopo(provider, s.EmpresaId, async sp =>
        {
            var caixa = await sp.GetRequiredService<ObterCaixaDiaUseCase>().ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, dia));
            caixa.TotalVendas.Should().Be(50m);
            caixa.TotalPagamentosPedidos.Should().Be(0m, "a Venda substitui o recebimento do pedido");
            caixa.SaldoEsperado.Should().Be(50m);
        });
        await ConfereCaixaUmaVez();

        await AparelhoManda(provider, s, "entregue", itens, metodo: "dinheiro");
        await ConfereCaixaUmaVez();
        (await leitura.Set<Venda>().IgnoreQueryFilters().CountAsync()).Should().Be(1);
    }

    /// <summary>
    /// #4018: a Venda já está commitada quando a ligação falha. O backfill responde 200 com a falha somada e o Id do
    /// pedido na Mensagem, e não 500 (que é o que dá se a ligação voltar para dentro do try do SaveChanges).
    /// </summary>
    [SkippableFact]
    public async Task BackfillDeVendas_FalhaNaLigacao_Responde200ComAFalhaEOIdDoPedido()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await SemearEntregaAguardandoVinculoAsync(provider, s, PedidoNoAparelho);
        await using var gatilho = await RecusarLigacaoDaVendaAsync(s);

        var resposta = await RodarBackfillAsync(provider, s);

        var ok = resposta.Should().BeOfType<OkObjectResult>("a Venda já foi gravada; a falha da ligação não é 500").Subject;
        var relatorio = ok.Value.Should().BeOfType<BackfillVendasResponse>().Subject;
        relatorio.Criados.Should().Be(1);
        relatorio.Falhas.Should().Be(1);
        relatorio.Mensagem.Should().Contain($"{PedidoNoAparelho}:").And.Contain("sincronize de novo o pedido entregue no aparelho");
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        (await leitura.Set<Venda>().IgnoreQueryFilters().CountAsync()).Should().Be(1, "a Venda ficou gravada");
        (await leitura.Set<Pedido>().SingleAsync(p => p.MobileOrderId == PedidoNoAparelho)).VendaId.Should().BeNull();
    }

    /// <summary>#4018: com erro de ligação e mais pendentes, a Mensagem mantém a dica de chamar de novo.</summary>
    [SkippableFact]
    public async Task BackfillDeVendas_FalhaNaLigacaoComMaisPendentes_MantemADicaDeChamarDeNovo()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await SemearEntregaAguardandoVinculoAsync(provider, s, PedidoNoAparelho, "o-2");
        await using var gatilho = await RecusarLigacaoDaVendaAsync(s);

        var resposta = await RodarBackfillAsync(provider, s, limit: 1);

        var ok = resposta.Should().BeOfType<OkObjectResult>().Subject;
        var relatorio = ok.Value.Should().BeOfType<BackfillVendasResponse>().Subject;
        relatorio.HasMore.Should().BeTrue();
        relatorio.Falhas.Should().Be(1);
        relatorio.Mensagem.Should().Contain("Há mais pendentes — chamar de novo.");
    }

    /// <summary>#4146: uma chamada no meio da outra lia os mesmos pedidos ainda sem Venda, e cada uma criava a sua.</summary>
    [SkippableFact]
    public async Task BackfillDeVendas_OutraChamadaNoMeio_Recebe409EFicaUmaVenda()
    {
        var corrida = new NaGravacaoDaVenda();
        var (s, provider) = await ComecarAsync(corrida);
        await using var _ = provider;
        await SemearEntregaAguardandoVinculoAsync(provider, s, PedidoNoAparelho);
        IActionResult? outra = null;
        corrida.Acao = async () => outra = await RodarBackfillAsync(provider, s);

        var primeira = await RodarBackfillAsync(provider, s);

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        (await leitura.Set<Venda>().IgnoreQueryFilters().CountAsync()).Should().Be(1);
        primeira.Should().BeOfType<OkObjectResult>();
        outra.Should().BeOfType<ConflictObjectResult>();
        (await RodarBackfillAsync(provider, s)).Should().BeOfType<OkObjectResult>("a trava termina com a chamada");
    }

    /// <summary>#4146: a ligação de pedidos (#3375) também cria a Venda. As duas usam a mesma trava, uma por empresa.</summary>
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BackfillDeVendas_ComLigacaoDePedidosEmAndamento_SoRecusaAPropriaEmpresa(bool mesmaEmpresa)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await SemearEntregaAguardandoVinculoAsync(provider, s, PedidoNoAparelho);
        await using var ligacao = fixture.CreateDbContext();
        await ligacao.Database.OpenConnectionAsync();
        var chave = SyncAutoLinker.ChaveDaTravaDePedidos(mesmaEmpresa ? s.EmpresaId : Guid.NewGuid());
        await ligacao.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock(hashtextextended({chave}, 0))");

        var resposta = await RodarBackfillAsync(provider, s);

        // Solta de propósito: fechar a conexão só a devolve ao pool, e a trava de sessão seguiria com ela.
        await ligacao.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(hashtextextended({chave}, 0))");
        resposta.Should().BeOfType(mesmaEmpresa ? typeof(ConflictObjectResult) : typeof(OkObjectResult));
    }

    /// <summary>#4146: a trava não junta os pedidos numa transação só. O erro do banco num deles não impede a Venda do outro.</summary>
    [SkippableFact]
    public async Task BackfillDeVendas_ErroDoBancoNumPedido_CriaAVendaDoOutro()
    {
        var erro = new ErroNaLeituraDoEstoque();
        var (s, provider) = await ComecarAsync(erro);
        await using var _ = provider;
        await SemearEntregaAguardandoVinculoAsync(provider, s, PedidoNoAparelho, "o-2");
        erro.Armado = true;

        async Task<int?> CriadosAsync() => ((await RodarBackfillAsync(provider, s) as OkObjectResult)?.Value as BackfillVendasResponse)?.Criados;

        (await CriadosAsync()).Should().Be(1);
        erro.Armado.Should().BeFalse("o erro aconteceu");
        (await CriadosAsync()).Should().Be(1, "o pedido que falhou segue pendente");
    }

    /// <summary>Roda a ação uma vez, quando a primeira chamada vai gravar a Venda.</summary>
    private sealed class NaGravacaoDaVenda : SaveChangesInterceptor
    {
        public Func<Task>? Acao { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Acao is { } acao && eventData.Context!.ChangeTracker.Entries<Venda>().Any())
            {
                Acao = null;
                await acao();
            }
            return result;
        }
    }

    /// <summary>Troca a primeira leitura do estoque por um comando que o próprio PostgreSQL recusa.</summary>
    private sealed class ErroNaLeituraDoEstoque : DbCommandInterceptor
    {
        public bool Armado { get; set; }

        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command,
            CommandEventData eventData, InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armado && command.CommandText.Contains("FROM itens_estoque", StringComparison.Ordinal))
            {
                Armado = false;
                command.CommandText = "SELECT 1 / 0";
            }
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Entrega "entregue" do aparelho com a torta ainda sem vínculo (sem Venda), e depois a torta vinculada.</summary>
    private async Task<List<OrderItemDto>> SemearEntregaAguardandoVinculoAsync(ServiceProvider provider, Semente s, params string[] pedidos)
    {
        var torta = Guid.NewGuid();
        await using (var seed = fixture.CreateDbContext())
        {
            var agora = DateTime.UtcNow;
            seed.Set<Produto>().Add(new Produto
            {
                Id = torta, EmpresaId = s.EmpresaId, CategoriaId = s.CategoriaId, Nome = "Torta", Status = StatusProduto.Ativo,
                CriadoEm = agora, AlteradoEm = agora
            });
            seed.Set<Product>().Add(new Product { Id = "p-torta", Name = "Torta", Category = "doce", EmpresaId = s.EmpresaId });
            await seed.SaveChangesAsync();
        }
        List<OrderItemDto> itens =
        [
            new(NoAparelho(Lasanha), Lasanha, null, "un", 1, 30m),
            new("p-torta", "Torta", null, "un", 1, 20m),
        ];
        foreach (var id in pedidos) await AparelhoManda(provider, s, "entregue", itens, metodo: "dinheiro", id: id);
        await using (var vinculo = fixture.CreateDbContext())
        {
            vinculo.SetMobileTenantContext(s.EmpresaId);
            (await vinculo.Set<Venda>().IgnoreQueryFilters().AnyAsync()).Should().BeFalse("a torta ainda não tem vínculo");
            (await vinculo.Set<Product>().IgnoreQueryFilters().SingleAsync(p => p.Id == "p-torta")).ErpProductId = torta;
            await vinculo.SaveChangesAsync();
        }
        return itens;
    }

    /// <summary>O backfill como o Gerente da empresa do JWT (<c>ICurrentUserAccessor.EmpresaId</c>) o chama.</summary>
    private async Task<IActionResult> RodarBackfillAsync(ServiceProvider provider, Semente s, int? limit = null)
    {
        IActionResult? resposta = null;
        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var usuario = Substitute.For<ICurrentUserAccessor>();
            usuario.EmpresaId.Returns(s.EmpresaId);
            usuario.Nivel.Returns(NivelAcesso.Gerente);
            var controller = new MobileOrdersController(
                sp.GetRequiredService<EasyStockDbContext>(), Substitute.For<IPedidoRepository>(), null!,
                sp.GetRequiredService<MobileSaleSyncService>(), usuario, sp.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<MobileOrdersController>.Instance);
            resposta = await controller.BackfillVendas(null, limit, CancellationToken.None);
        });
        return resposta!;
    }

    /// <summary>Faz o banco recusar a ligação (<c>pedidos.VendaId</c> preenchido) só nos pedidos da empresa da semente, ou só no pedido dado.</summary>
    private async Task<IAsyncDisposable> RecusarLigacaoDaVendaAsync(Semente s, string? soDoPedido = null)
    {
#pragma warning disable EF1002, EF1003 // DDL de teste: o nome vem do Guid da semente, não de entrada externa.
        var nome = $"zz_recusa_ligacao_4018_{s.EmpresaId:N}";
        await using (var db = fixture.CreateDbContext())
            await db.Database.ExecuteSqlRawAsync(
                $"CREATE FUNCTION {nome}() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'ligacao recusada'; END $$ LANGUAGE plpgsql; " +
                $"CREATE TRIGGER {nome} BEFORE UPDATE OF \"VendaId\" ON pedidos FOR EACH ROW WHEN (NEW.\"EmpresaId\" = '{s.EmpresaId}' " +
                (soDoPedido is null ? "" : $"AND NEW.\"MobileOrderId\" = '{soDoPedido}'") + $") EXECUTE FUNCTION {nome}();");
#pragma warning restore EF1002, EF1003
        return new GatilhoRecusa(fixture, nome);
    }

    private sealed class GatilhoRecusa(PostgreSqlDatabaseFixture fixture, string nome) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var db = fixture.CreateDbContext();
#pragma warning disable EF1002, EF1003
            await db.Database.ExecuteSqlRawAsync($"DROP TRIGGER IF EXISTS {nome} ON pedidos; DROP FUNCTION IF EXISTS {nome}();");
#pragma warning restore EF1002, EF1003
        }
    }
}
