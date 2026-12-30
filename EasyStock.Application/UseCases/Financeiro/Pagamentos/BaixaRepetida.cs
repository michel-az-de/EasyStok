using System.Globalization;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

internal static class BaixaRepetida
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>
    /// A baixa já confirmada com a mesma referência de pagamento, ou nulo. Sem referência não há como saber que é
    /// repetição: duas baixas parciais de mesmo valor são legítimas. Procure de novo depois de reler a conta atrás da
    /// trava: a repetição que esperou a primeira só a enxerga ali. Com outro valor, outra forma ou outro dia não é
    /// repetição: recusa, porque devolver a baixa antiga esconderia a diferença (#917). <paramref name="data"/> nula
    /// quando o pedido não diz o dia.
    /// </summary>
    public static PagamentoParcela? ComReferencia(this IEnumerable<PagamentoParcela> pagamentos, string? provedor,
        string? referencia, decimal valor, string metodo, DateTime? data)
    {
        if (string.IsNullOrWhiteSpace(referencia)) return null;

        var registrada = pagamentos.FirstOrDefault(p => p.Status == StatusPagamentoParcela.Confirmado
            && p.GatewayProvedor == provedor?.Trim() && p.GatewayTransactionId == referencia.Trim());
        if (registrada is not null && (registrada.Valor != valor || registrada.Metodo != metodo || OutroDia(registrada, data)))
            throw new UseCaseValidationException(
                $"O envio anterior já registrou {registrada.Valor.ToString("C", PtBr)} nesta parcela. Feche e confira a conta.");
        return registrada;
    }

    private static bool OutroDia(PagamentoParcela registrada, DateTime? data) =>
        data.HasValue && HorarioBrasil.DataOperacional(registrada.DataPagamento) != HorarioBrasil.DataOperacional(data.Value);
}
