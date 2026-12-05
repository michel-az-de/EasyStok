namespace EasyStock.Domain.Exceptions.Storefront;

/// <summary>
/// A janela escolhida não vale para o pedido (saiu do ar, não atende a data, está bloqueada, já passou ou ficou
/// abaixo do prazo). Sai da validação, antes de qualquer gravação (#3476).
///
/// <para>
/// Herda de <see cref="RegraDeDominioVioladaException"/>: quem trata a regra de domínio continua tratando igual; a
/// comanda do console responde com código próprio.
/// </para>
/// </summary>
public class JanelaIndisponivelException(string message) : RegraDeDominioVioladaException(message);
