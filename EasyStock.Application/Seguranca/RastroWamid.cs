using System.Security.Cryptography;
using System.Text;

namespace EasyStock.Application.Seguranca;

/// <summary>
/// #3607: o wamid vai ao log só como rastro. O id da ponte WPPConnect traz o contato do cliente e o da Meta o codifica;
/// o rastro são os 12 primeiros hex do sha256, o mesmo hash gravado em <c>webhook_recebido</c> (busca por prefixo).
/// </summary>
public static class RastroWamid
{
    public static string De(string? wamid) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(wamid ?? "")))[..12];
}
