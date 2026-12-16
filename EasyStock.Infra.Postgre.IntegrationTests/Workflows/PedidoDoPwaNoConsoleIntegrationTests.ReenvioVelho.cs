using EasyStock.Domain.Entities;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #3798: o aparelho reenvia o pedido inteiro com o último status que viu. Depois que esse status chegou ao ERP, o
/// reenvio não desfaz o que o console fez: só um toque novo no aparelho muda o status do pedido.
/// </summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    [SkippableFact]
    public async Task ReenvioDoPronto_NaoTiraDeEntregueOPedidoQueOConsoleEntregou()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto");
        await ConsoleAvanca(provider, s, "entregue");

        await AparelhoManda(provider, s, "pronto");

        ((await StatusNoErp(s)), (await Saldo(s))).Should().Be(("entregue", 8m));
    }

    [SkippableFact]
    public async Task ReenvioDoPronto_NaoBaixaDeNovoNemReabreOPedidoQueOConsoleCancelou()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto");
        await ConsoleCancela(provider, s);

        await AparelhoManda(provider, s, "pronto");

        ((await StatusNoErp(s)), (await Saldo(s))).Should().Be(("cancelado", 10m));
    }

    [SkippableFact]
    public async Task ReenvioDoEntregue_NaoRecebeDeNovoOPedidoQueOConsoleCancelou()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "entregue", metodo: "pix");
        await ConsoleCancela(provider, s);
        var depoisDoCancelamento = await RecebimentosDoPedido(s);

        await AparelhoManda(provider, s, "entregue", metodo: "pix");

        using var __ = new AssertionScope();
        (await StatusNoErp(s)).Should().Be("cancelado");
        (await Saldo(s)).Should().Be(10m);
        (await RecebimentosDoPedido(s)).Should().Be(depoisDoCancelamento, "o reenvio não lança recebimento no pedido cancelado");
    }

    [SkippableFact]
    public async Task ReenvioComOPedidoNoMesmoStatus_SegueRetomandoOQueFaltou()
    {
        // O reenvio sem mudança no ERP continua refazendo o que é idempotente: a baixa que não saiu sai agora.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto");
        await EstornarABaixaDoAparelhoComoOProdutoSemVinculo(s);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "pronto");

        ((await StatusNoErp(s)), (await Saldo(s))).Should().Be(("pronto", 8m));
    }


    /// <summary>#3836: o console cancela o pedido (cancelamento real, com estorno) entre a leitura e a troca de status do envio.</summary>
    private sealed class CancelaOPedidoNaTrocaDeStatus
        : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public bool Armado { get; set; }
        public Func<Task>? CancelaNoConsole { get; set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armado && command.CommandText.Contains("UPDATE pedidos", StringComparison.Ordinal) && command.CommandText.Contains("entregu", StringComparison.OrdinalIgnoreCase))
            {
                Armado = false;
                await CancelaNoConsole!();
            }
            return result;
        }
    }

    [SkippableFact]
    public async Task EntregueQuePerdeuACorridaParaOCancelamento_NaoRecebeMasFicaMarcadoComoLevado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var corrida = new CancelaOPedidoNaTrocaDeStatus();
        var (s, provider) = await ComecarAsync(corrida);
        await using var _ = provider;
        corrida.CancelaNoConsole = () => ConsoleCancela(provider, s);
        await AparelhoManda(provider, s, "pronto");
        var recebimentosAntes = await RecebimentosDoPedido(s);
        corrida.Armado = true;

        await AparelhoManda(provider, s, "entregue", metodo: "pix");

        using var __ = new AssertionScope();
        (await StatusNoErp(s)).Should().Be("cancelado");
        (await Saldo(s)).Should().Be(10m, "o cancelamento do console devolveu a baixa e o envio perdedor não baixa de novo");
        (await RecebimentosDoPedido(s)).Should().Be(recebimentosAntes, "o pedido cancelado no ERP não recebe");
        await using var db = fixture.CreateDbContext();
        (await db.Set<EasyStock.Domain.Entities.Mobile.Order>().IgnoreQueryFilters().Select(o => o.StatusLevadoAoErp).SingleAsync())
            .Should().Be("entregue", "a marca fica: o reenvio não pode gravar entregue por cima do cancelamento (#3798)");

        await AparelhoManda(provider, s, "entregue", metodo: "pix");
        (await StatusNoErp(s)).Should().Be("cancelado");
        (await Saldo(s)).Should().Be(10m);
        (await RecebimentosDoPedido(s)).Should().Be(recebimentosAntes);
    }

    private async Task<int> RecebimentosDoPedido(Semente s)
    {
        var pedidoId = await PedidoDoErp(s);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<PedidoPagamento>().CountAsync(p => p.PedidoId == pedidoId);
    }

    /// <summary>Apaga a baixa do aparelho e devolve o saldo, como se o produto ainda não tivesse vínculo no envio.</summary>
    private async Task EstornarABaixaDoAparelhoComoOProdutoSemVinculo(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        foreach (var saida in await db.Set<MovimentacaoEstoque>()
                     .Where(m => m.DocumentoReferencia == PedidoNoAparelho && m.Natureza == Domain.Enums.NaturezaMovimentacaoEstoque.Venda).ToListAsync())
        {
            (await db.Set<ItemEstoque>().SingleAsync(i => i.Id == saida.ItemEstoqueId)).RestaurarSaidaEstornada(saida.Quantidade, DateTime.UtcNow);
            db.Remove(saida);
        }
        await db.SaveChangesAsync();
    }
}
