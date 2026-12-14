using EasyStock.Application.Ports.Output.Pdf;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #2544: legenda do resumo do pedido mandado ao cliente para confirmar (S73). O link de pagamento (S74) só sai depois
/// de o cliente responder a esta mensagem; o código curto do pedido liga uma à outra.
/// </summary>
public static class ResumoPedidoAtendimento
{
    public static string Codigo(Guid pedidoId) => pedidoId.ToString("N")[..6].ToUpperInvariant();

    /// <summary>
    /// #2937: o que a imagem mostra, montado num lugar só. O resumo para conferência não leva "Pago" nem fecho; o
    /// canhoto do pagamento (<see cref="CanhotoPedidoCliente"/>) leva.
    /// </summary>
    public static ResumoPedidoDto Montar(Pedido pedido, string? nomeLoja, bool pago = false, string? fecho = null) => new(
        nomeLoja ?? string.Empty,
        Codigo(pedido.Id),
        pedido.Itens.Where(i => !i.EhLinhaDeFrete)
            .Select(i => new ResumoPedidoItemDto(i.Nome, i.Quantidade, i.Subtotal, i.Observacao)).ToList(),
        pedido.Frete,
        pedido.Total.Valor,
        pedido.AgendadoParaEm is { } quando
            ? HorarioBrasil.ConverterParaBrasilia(quando).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)
            : "a combinar",
        pedido.EnderecoEntrega,
        pago,
        fecho,
        Desconto: pedido.Desconto);

    public static string Reais(decimal valor) => valor.ToString("C", new System.Globalization.CultureInfo("pt-BR"));
}
