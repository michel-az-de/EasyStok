namespace EasyStock.Domain.Integration;

/// <summary>
/// Código do provedor da conexão (<c>ConexaoIntegracao.Provedor</c>). Um valor só para o iFood: o canal do pedido
/// (<c>CanalDoPedido.Ifood</c>) é o mesmo código, declarado aqui em vez de coincidir por acaso (C1-9). O método de
/// pagamento (<c>MetodosPagamentoCaixa.Ifood</c>) é outro conceito e mantém a própria constante.
/// </summary>
public static class ProvedoresIntegracao
{
    public const string Ifood = "ifood";
}
