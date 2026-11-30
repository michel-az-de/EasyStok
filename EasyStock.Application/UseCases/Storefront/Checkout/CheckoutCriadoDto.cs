namespace EasyStock.Application.UseCases.Storefront.Checkout;

/// <summary>Resultado do checkout criado com sucesso (ADR-0014 Fase 3).</summary>
public sealed record CheckoutCriadoDto(
    Guid PedidoId,
    string InitPointUrl,
    int ExpiresIn = 1800,
    decimal Desconto = 0m)
{
    /// <summary>#3545: o desconto de primeiro pedido em centavos, como o site lê.</summary>
    public int DescontoCentavos => (int)decimal.Round(Desconto * 100m);
}
