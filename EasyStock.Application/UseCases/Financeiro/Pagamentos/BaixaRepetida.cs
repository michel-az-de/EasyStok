using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

internal static class BaixaRepetida
{
    /// <summary>
    /// A baixa já confirmada com a mesma referência de pagamento, ou nulo. Sem referência não há como saber que é
    /// repetição: duas baixas parciais de mesmo valor são legítimas. Procure de novo depois de reler a conta atrás da
    /// trava: a repetição que esperou a primeira só a enxerga ali (#917).
    /// </summary>
    public static PagamentoParcela? ComReferencia(this IEnumerable<PagamentoParcela> pagamentos, string provedor, string? referencia) =>
        string.IsNullOrWhiteSpace(referencia)
            ? null
            : pagamentos.FirstOrDefault(p => p.Status == StatusPagamentoParcela.Confirmado
                && p.GatewayProvedor == provedor && p.GatewayTransactionId == referencia);
}
