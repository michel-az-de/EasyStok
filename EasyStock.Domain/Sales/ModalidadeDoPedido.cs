namespace EasyStock.Domain.Sales;

/// <summary>
/// #3466 (S88, E2-01 da #2944): como o pedido chega à cliente. Valores numéricos explícitos e estáveis
/// (persistidos como int, default 0 no banco).
/// </summary>
public enum ModalidadeDoPedido
{
    /// <summary>Entregue no endereço da cliente. Também é o valor dos pedidos anteriores à coluna.</summary>
    Entrega = 0,

    /// <summary>Retirada pela cliente na loja.</summary>
    Retirada = 1,

    /// <summary>F1.4 (#3860): a cliente consome na loja (pedido de salão que vem do canal).</summary>
    ConsumoNoLocal = 2,
}
