namespace EasyStock.Application.Services.Storefront;

/// <summary>
/// #3545: o desconto de primeiro pedido pedido no checkout não vale (loja sem promoção ou vencida, número que já usou ou sem
/// confirmação, valor diferente do que o cliente viu). Nenhum pedido foi criado e nenhuma vaga ocupada.
/// </summary>
public sealed class DescontoPrimeiroPedidoIndisponivelException(decimal? descontoAtual = null) : Exception(
    "O desconto de primeiro pedido não está disponível para este pedido. Confira o total e envie de novo.")
{
    public const string Codigo = "desconto_primeiro_pedido_indisponivel";

    /// <summary>O desconto que o checkout daria agora, em reais, quando a recusa é de valor diferente do visto.</summary>
    public decimal? DescontoAtual { get; } = descontoAtual;
}
