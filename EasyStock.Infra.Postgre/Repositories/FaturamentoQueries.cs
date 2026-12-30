using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>O que uma loja faturou na janela. <c>LojaId</c> nulo: pedido ou venda sem loja.</summary>
public sealed record FaturamentoLoja(Guid? LojaId, int PedidosEntregues, int VendasAvulsas, decimal Valor);

/// <summary>Um pedido entregue ou uma venda avulsa.</summary>
public sealed class LancamentoFaturado
{
    /// <summary>Preenchido quando o lançamento é um pedido entregue.</summary>
    public Guid? PedidoId { get; init; }
    /// <summary>Preenchido quando o lançamento é uma venda avulsa.</summary>
    public Guid? VendaId { get; init; }
    public string? CanalDoPedido { get; init; }
    public CanalVenda? CanalDaVenda { get; init; }

    /// <summary>
    /// O canal no vocabulário da venda. O do pedido é texto livre: o que não é WhatsApp nem Instagram, inclusive iFood e
    /// "não informado", vira <see cref="CanalVenda.Outro"/>.
    /// </summary>
    public CanalVenda Canal => CanalDaVenda ?? CanalDoPedido switch
    {
        "whatsapp" => CanalVenda.WhatsApp,
        "instagram" => CanalVenda.Instagram,
        _ => CanalVenda.Outro
    };

    public Guid? LojaId { get; init; }
    public DateTime Em { get; init; }
    public decimal Valor { get; init; }
    public decimal Itens { get; init; }
}

/// <summary>
/// #3792: a regra única do faturamento dos relatórios. Conta o pedido entregue, no instante da entrega, mais a venda
/// comercial sem pedido, no instante da venda. A venda que nasceu de um pedido não entra: quem conta é o pedido.
/// A janela é [ini, fim) em UTC; o dia é o de Brasília (monte com <c>HorarioBrasil</c>).
/// </summary>
public static class FaturamentoQueries
{
    private static IQueryable<LancamentoFaturado> PedidosEntregues(EasyStockDbContext db, Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId) =>
        db.Pedidos.AsNoTracking().DaLoja(db, empresaId, lojaId)
            .Where(p => p.EmpresaId == empresaId
                && p.Status == "entregue" // #3758: entregue e cancelado depois mantem EntreguEm
                && p.EntreguEm >= iniUtc && p.EntreguEm < fimUtc)
            .Select(p => new LancamentoFaturado
            {
                PedidoId = p.Id,
                CanalDoPedido = p.Canal,
                LojaId = p.LojaId,
                Em = p.EntreguEm!.Value,
                Valor = (decimal)p.Total,
                Itens = p.Itens.Where(i => !(i.CardapioItemId == null && i.ProdutoId == null && i.LinhaSnapshot == null
                    && i.Nome.StartsWith(PedidoItem.PrefixoDoFrete))).Sum(i => i.Quantidade)
            });

    private static IQueryable<LancamentoFaturado> VendasAvulsas(EasyStockDbContext db, Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId)
    {
        // O estorno do Web marca so a saida; a venda segue sem CanceladaEm. Vale o que nao voltou, como no caixa.
        var estornadas = db.MovimentacoesEstoque.Where(m => m.EmpresaId == empresaId && m.Tipo == TipoMovimentacaoEstoque.Saida
            && m.Natureza == NaturezaMovimentacaoEstoque.Venda && m.EstornadaEm != null);
        return (from v in db.Vendas.AsNoTracking().DaLoja(db, empresaId, lojaId)
                where v.EmpresaId == empresaId
                    && v.Natureza == NaturezaMovimentacaoEstoque.Venda && v.CanceladaEm == null // #2844, #3754
                    && v.DataVenda >= iniUtc && v.DataVenda < fimUtc
                    && !db.Pedidos.Any(p => p.EmpresaId == empresaId && p.VendaId == v.Id)
                    && !db.Set<Order>().Any(o => o.EmpresaId == empresaId && o.ErpVendaId == v.Id && o.ErpPedidoId != null)
                select new LancamentoFaturado
                {
                    VendaId = v.Id,
                    CanalDaVenda = v.Canal,
                    LojaId = v.LojaId,
                    Em = v.DataVenda,
                    Valor = (decimal)v.ValorTotal - estornadas.Where(m => m.VendaId == v.Id).Sum(m => (decimal?)m.ValorTotal ?? 0m),
                    Itens = v.ItensVenda.Sum(i => (decimal)i.Quantidade) - estornadas.Where(m => m.VendaId == v.Id).Sum(m => (decimal)m.Quantidade)
                })
            .Where(l => l.Valor > 0);
    }

    /// <summary>
    /// Filtro de loja do faturamento e do que aparece ao lado dele (pedidos, pix e custo). Pedido do site e do aparelho nasce sem
    /// loja: numa empresa de uma loja só, ele conta nela.
    /// </summary>
    public static IQueryable<T> DaLoja<T>(this IQueryable<T> registros, EasyStockDbContext db, Guid empresaId, Guid? lojaId) where T : class =>
        lojaId is null
            ? registros
            : registros.Where(r => EF.Property<Guid?>(r, "LojaId") == lojaId
                || (EF.Property<Guid?>(r, "LojaId") == null && !db.Lojas.Any(o => o.EmpresaId == empresaId && o.Ativa && o.Id != lojaId)));

    /// <summary>O faturamento da janela, somado no banco por loja.</summary>
    public static async Task<IReadOnlyList<FaturamentoLoja>> FaturamentoAsync(
        this EasyStockDbContext db, Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null, CancellationToken ct = default)
    {
        var entregues = await PedidosEntregues(db, empresaId, iniUtc, fimUtc, lojaId).GroupBy(l => l.LojaId)
            .Select(g => new FaturamentoLoja(g.Key, g.Count(), 0, g.Sum(l => l.Valor))).ToListAsync(ct);
        var avulsas = await VendasAvulsas(db, empresaId, iniUtc, fimUtc, lojaId).GroupBy(l => l.LojaId)
            .Select(g => new FaturamentoLoja(g.Key, 0, g.Count(), g.Sum(l => l.Valor))).ToListAsync(ct);
        return [.. entregues, .. avulsas];
    }

    /// <summary>Cada pedido entregue e cada venda avulsa da janela, para agrupar por dia ou mês no fuso de quem pede.</summary>
    public static async Task<IReadOnlyList<LancamentoFaturado>> LancamentosDeFaturamentoAsync(
        this EasyStockDbContext db, Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId, CancellationToken ct = default) =>
    [
        .. await PedidosEntregues(db, empresaId, iniUtc, fimUtc, lojaId).ToListAsync(ct),
        .. await VendasAvulsas(db, empresaId, iniUtc, fimUtc, lojaId).ToListAsync(ct)
    ];

    public static decimal Total(this IEnumerable<FaturamentoLoja> faturamento) => faturamento.Sum(f => f.Valor);

    /// <summary>Faturamento por pedido entregue ou venda avulsa.</summary>
    public static decimal TicketMedio(this IReadOnlyList<FaturamentoLoja> faturamento)
    {
        var quantos = faturamento.Sum(f => f.PedidosEntregues + f.VendasAvulsas);
        return quantos == 0 ? 0m : Dinheiro.Arredondar(faturamento.Total() / quantos);
    }
}
