namespace EasyStock.Domain.Enums.Operacao;

/// <summary>
/// Situação gravada de uma <see cref="Entities.Operacao.DeckMensagem"/> (#3612). Persistido como int.
/// "Expirada" não é estado gravado: sai de <c>ExpiraEm &lt; agora</c> na leitura.
/// </summary>
public enum EstadoDeckMensagem
{
    /// <summary>Criada, o deck ainda não mostrou.</summary>
    Pendente = 1,

    /// <summary>O deck mostrou e espera a escolha.</summary>
    Entregue = 2,

    /// <summary>O Felipe escolheu (ou marcou "visto" quando não há opções).</summary>
    Respondida = 3,
}
