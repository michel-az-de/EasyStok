namespace EasyStock.Application.UseCases.Integracoes;

/// <summary>Códigos estáveis de erro da conexão da loja (maiúsculas com sublinhado, como VITRINE_DESLIGADA, #2598).</summary>
public static class ConexaoIntegracaoErros
{
    public const string Indisponivel = "CONEXAO_INDISPONIVEL";
    public const string NaoEncontrada = "CONEXAO_NAO_ENCONTRADA";
    public const string PedidoAberto = "CONEXAO_PEDIDO_ABERTO";
    public const string ConexaoAlterada = "CONEXAO_ALTERADA";
    public const string MerchantNaoAutorizado = "CONEXAO_MERCHANT_NAO_AUTORIZADO";
    public const string ConferenciaIndisponivel = "CONEXAO_CONFERENCIA_INDISPONIVEL";

    /// <summary>A conexão mudou durante o salvamento (corrida na mesma linha). 409 na API.</summary>
    internal static UseCaseValidationException Alterada() =>
        new(ConexaoAlterada, "A conexão desta loja mudou enquanto você salvava. Recarregue e tente de novo.");
}
