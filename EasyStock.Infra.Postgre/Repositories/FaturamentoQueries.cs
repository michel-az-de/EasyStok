using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>O que uma loja faturou na janela. <c>LojaId</c> nulo: pedido ou venda sem loja.</summary>
internal sealed record FaturamentoLoja(Guid? LojaId, int PedidosEntregues, int VendasAvulsas, decimal Valor);

/// <summary>
/// #3792: a regra única do faturamento dos relatórios. Conta o pedido entregue, no instante da entrega, mais a venda
/// comercial sem pedido, no instante da venda. A venda que nasceu de um pedido não entra: quem conta é o pedido.
/// A janela é [ini, fim) em UTC; o dia é o de Brasília (monte com <c>HorarioBrasil</c>).
/// </summary>
internal static class FaturamentoQueries
{
    private static IQueryable<Pedido> PedidosEntregues(EasyStockDbContext db, Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId) =>
        db.Pedidos.AsNoTracking().Where(p => p.EmpresaId == empresaId && (lojaId == null || p.LojaId == lojaId)
            && p.Status == "entregue" // #3758: entregue e cancelado depois mantem EntreguEm
            && p.EntreguEm >= iniUtc && p.EntreguEm < fimUtc);

    private static IQueryable<Venda> VendasAvulsas(EasyStockDbContext db, Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId) =>
        db.Vendas.AsNoTracking().Where(v => v.EmpresaId == empresaId && (lojaId == null || v.LojaId == lojaId)
            && v.Natureza == NaturezaMovimentacaoEstoque.Venda && v.CanceladaEm == null // #2844, #3754
            && v.DataVenda >= iniUtc && v.DataVenda < fimUtc
            && !db.Pedidos.Any(p => p.EmpresaId == empresaId && p.VendaId == v.Id)
            && !db.Set<Order>().Any(o => o.EmpresaId == empresaId && o.ErpVendaId == v.Id && o.ErpPedidoId != null));

    /// <summary>O faturamento da janela, somado no banco por loja.</summary>
    public static async Task<IReadOnlyList<FaturamentoLoja>> FaturamentoAsync(
        this EasyStockDbContext db, Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null)
    {
        var entregues = await PedidosEntregues(db, empresaId, iniUtc, fimUtc, lojaId).GroupBy(p => p.LojaId)
            .Select(g => new FaturamentoLoja(g.Key, g.Count(), 0, g.Sum(p => (decimal)p.Total))).ToListAsync();
        var avulsas = await VendasAvulsas(db, empresaId, iniUtc, fimUtc, lojaId).GroupBy(v => v.LojaId)
            .Select(g => new FaturamentoLoja(g.Key, 0, g.Count(), g.Sum(v => (decimal)v.ValorTotal))).ToListAsync();
        return [.. entregues, .. avulsas];
    }

    /// <summary>Cada pedido entregue e cada venda avulsa da janela, para agrupar por dia ou mês no fuso de quem pede.</summary>
    public static async Task<IReadOnlyList<(DateTime Em, decimal Valor)>> LancamentosDeFaturamentoAsync(
        this EasyStockDbContext db, Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId)
    {
        var entregues = await PedidosEntregues(db, empresaId, iniUtc, fimUtc, lojaId)
            .Select(p => new { Em = p.EntreguEm!.Value, Valor = (decimal)p.Total }).ToListAsync();
        var avulsas = await VendasAvulsas(db, empresaId, iniUtc, fimUtc, lojaId)
            .Select(v => new { Em = v.DataVenda, Valor = (decimal)v.ValorTotal }).ToListAsync();
        return [.. entregues.Concat(avulsas).Select(x => (x.Em, x.Valor))];
    }

    public static decimal Total(this IEnumerable<FaturamentoLoja> faturamento) => faturamento.Sum(f => f.Valor);

    /// <summary>Faturamento por pedido entregue ou venda avulsa.</summary>
    public static decimal TicketMedio(this IReadOnlyList<FaturamentoLoja> faturamento)
    {
        var quantos = faturamento.Sum(f => f.PedidosEntregues + f.VendasAvulsas);
        return quantos == 0 ? 0m : Math.Round(faturamento.Total() / quantos, 2);
    }
}
