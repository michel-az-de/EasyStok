namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>Evento do polling do iFood (U/order/events): só o que a F1.3 grava. Metadata e corpo do pedido ficam de fora.</summary>
public sealed record IfoodEvento(string Id, string Code, string? FullCode, string OrderId, string MerchantId, DateTime CreatedAt);
