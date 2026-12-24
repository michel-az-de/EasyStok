using System.Linq.Expressions;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>Filtros compartilhados pelas consultas de analytics sobre a saida de estoque.</summary>
internal static class MovimentacaoAnalyticsFiltros
{
    // #3754/#3758: saida estornada (o cancelamento no aparelho a carimba, sem VendaId) ou de venda cancelada nao conta em
    // receita, custo, ranking nem velocidade. A venda cancelada so pela marca legada em Observacoes (sem CanceladaEm) continua (sem backfill).
    public static Expression<Func<MovimentacaoEstoque, bool>> NaoEstornadaNemDeVendaCancelada(EasyStockDbContext dbContext) =>
        m => m.EstornadaEm == null && !dbContext.Vendas.Any(v => v.Id == m.VendaId && v.CanceladaEm != null);

    // #3830: a movimentacao nao tem loja propria: vale a do lote, com a regra da loja unica do faturamento.
    public static IQueryable<MovimentacaoEstoque> DaLojaDoLote(
        this IQueryable<MovimentacaoEstoque> movimentacoes, EasyStockDbContext dbContext, Guid empresaId, Guid? lojaId)
    {
        if (lojaId is null) return movimentacoes;
        var lotesDaLoja = dbContext.ItensEstoque.Where(i => i.EmpresaId == empresaId).DaLoja(dbContext, empresaId, lojaId);
        return movimentacoes.Where(m => lotesDaLoja.Any(i => i.Id == m.ItemEstoqueId));
    }
}
