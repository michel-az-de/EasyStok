using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>
/// #3615: o saldo financeiro de uma página de pedidos (recebido, devolvido, cupom, reservado), a mesma conta de
/// <see cref="SaldoFinanceiroPedido.ConsultarAsync(Pedido, CancellationToken)"/> sem uma leitura por pedido.
/// Usado pelo KDS (#1859) e pela linha da lista de Pedidos (#3615).
/// </summary>
internal static class SaldosFinanceirosEmLote
{
    // #1859: cinco consultas (#3802: seis, com o recebido pela baixa da conta) para toda a página, sempre com EmpresaId e os IDs já selecionados.
    // O legado só conta se nenhum estorno online representa aquele pagamento, como na leitura individual.
    public static async Task<Dictionary<Guid, SaldoFinanceiroComanda>> ConsultarAsync(
        EasyStockDbContext db, Guid empresaId, IReadOnlyCollection<(Guid Id, decimal TotalPago)> pedidos, CancellationToken ct)
    {
        var ids = pedidos.Select(p => p.Id).ToList();
        var online = await db.Set<PedidoEstornoOnline>().AsNoTracking()
            .Where(e => e.EmpresaId == empresaId && ids.Contains(e.PedidoId))
            .GroupBy(e => e.PedidoId)
            .Select(g => new
            {
                PedidoId = g.Key,
                Devolvido = g.Sum(e => e.Situacao == PedidoEstornoOnline.Confirmado ? e.Valor : 0m),
                Reservado = g.Sum(e => e.Situacao == PedidoEstornoOnline.Pendente ? e.Valor : 0m)
            })
            .ToDictionaryAsync(e => e.PedidoId, ct);
        var legado = await (from p in db.Pedidos.AsNoTracking()
                            from r in p.Pagamentos
                            join c in db.CobrancasPedido.AsNoTracking() on new { PedidoId = p.Id, Referencia = r.Referencia } equals
                                new { c.PedidoId, Referencia = c.PagamentoExternoId }
                            where p.EmpresaId == empresaId && ids.Contains(p.Id) && c.EmpresaId == empresaId
                                && c.Provedor == CobrancaPedido.ProvedorMercadoPago && c.Status == StatusCobrancaPedido.Estornada
                                && !db.Set<PedidoEstornoOnline>().Any(e => e.EmpresaId == empresaId && e.PedidoId == p.Id && e.PagamentoId == r.Id)
                            group r by p.Id into g
                            select new { PedidoId = g.Key, Valor = g.Sum(r => r.Valor) })
            .ToDictionaryAsync(e => e.PedidoId, e => e.Valor, ct);
        var manual = await db.Set<PedidoEstornoManual>().AsNoTracking()
            .Where(e => e.EmpresaId == empresaId && ids.Contains(e.PedidoId))
            .GroupBy(e => e.PedidoId)
            .Select(g => new { PedidoId = g.Key, Valor = g.Sum(e => e.Valor) })
            .ToDictionaryAsync(e => e.PedidoId, e => e.Valor, ct);
        var emitido = await db.Set<CreditoClienteComanda>().AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && ids.Contains(c.PedidoOrigemId))
            .GroupBy(c => c.PedidoOrigemId)
            .Select(g => new { PedidoId = g.Key, Valor = g.Sum(c => c.Valor) })
            .ToDictionaryAsync(e => e.PedidoId, e => e.Valor, ct);
        var utilizado = await db.Set<UsoCreditoClienteComanda>().AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && ids.Contains(c.PedidoId))
            .GroupBy(c => c.PedidoId)
            .Select(g => new { PedidoId = g.Key, Valor = g.Sum(c => c.Valor) })
            .ToDictionaryAsync(e => e.PedidoId, e => e.Valor, ct);
        var daConta = await new ContaReceberRepository(db).RecebidoDasContasDosPedidosAsync(empresaId, ids, ct);

        return pedidos.ToDictionary(p => p.Id, p => new SaldoFinanceiroComanda(p.TotalPago,
            legado.GetValueOrDefault(p.Id) + (online.GetValueOrDefault(p.Id)?.Devolvido ?? 0m) + manual.GetValueOrDefault(p.Id),
            emitido.GetValueOrDefault(p.Id), utilizado.GetValueOrDefault(p.Id), online.GetValueOrDefault(p.Id)?.Reservado ?? 0m, RecebidoPelaConta: daConta.GetValueOrDefault(p.Id)));
    }
}
