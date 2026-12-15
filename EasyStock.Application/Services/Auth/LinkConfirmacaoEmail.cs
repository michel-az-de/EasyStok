using Microsoft.Extensions.Configuration;

namespace EasyStock.Application.Services.Auth;

/// <summary>
/// O link do e-mail que confirma o endereço novo da conta (#3777). Mesma regra do <see cref="LinkConviteAcesso"/>: a base
/// nunca vem do corpo da requisição, vem de <c>Auth:LinkConfirmacaoEmail</c>, um modelo com <c>{0}</c> no lugar do token.
/// Sem o modelo, usa a origem do link do convite com a página do console, que lê o token do fragmento: ele não chega ao
/// servidor nem ao log do proxy. Sem nenhuma origem não há link e a troca de e-mail recusa antes de gravar.
/// </summary>
public static class LinkConfirmacaoEmail
{
    public const string Chave = "Auth:LinkConfirmacaoEmail";

    public const string CaminhoDoConsole = "/#/confirmar-email?t={0}";

    public static string? Montar(IConfiguration configuration, string token)
    {
        var modelo = configuration[Chave]?.Trim();
        if (string.IsNullOrEmpty(modelo))
        {
            if (!Uri.TryCreate(LinkConviteAcesso.Montar(configuration, string.Empty), UriKind.Absolute, out var convite)) return null;
            modelo = convite.GetLeftPart(UriPartial.Authority) + CaminhoDoConsole;
        }

        if (!modelo.Contains("{0}", StringComparison.Ordinal)) return null;
        return modelo.Replace("{0}", Uri.EscapeDataString(token), StringComparison.Ordinal);
    }
}
