using System.Linq.Expressions;

namespace EasyStock.Domain.Specifications;

/// <summary>
/// mobile-sync-10 (#3760): regra unica de "lote que a baixa de venda do aparelho consegue consumir".
/// Bloqueado e descartado ficam de fora; vencido entra, porque a venda do aparelho baixa com permitirVencido.
/// A baixa (MobileStockReconciler) e o saldo que desce no pull (SyncReversePullService) usam esta mesma regra.
/// </summary>
public static class EstoqueVendavel
{
    public static Expression<Func<ItemEstoque, bool>> Consumivel =>
        i => i.Status != StatusItemEstoque.Bloqueado && i.Status != StatusItemEstoque.Descartado;
}
