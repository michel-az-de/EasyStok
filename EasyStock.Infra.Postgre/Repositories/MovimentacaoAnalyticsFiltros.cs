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
}
