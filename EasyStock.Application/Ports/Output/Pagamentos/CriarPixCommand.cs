namespace EasyStock.Application.Ports.Output.Pagamentos;

/// <summary>Pedido de Pix dinâmico ao Mercado Pago.</summary>
/// <param name="EmailPagador">E-mail do pagador; nulo faz o client montar um e-mail sintético do pedido (o MP exige).</param>
/// <param name="ExpiraEm">Validade do Pix em UTC, de 30 minutos a 30 dias à frente (regra do MP).</param>
public sealed record CriarPixCommand(
    Guid PedidoId,
    decimal Valor,
    string Descricao,
    string? EmailPagador,
    DateTime ExpiraEm,
    string IdempotencyKey);
