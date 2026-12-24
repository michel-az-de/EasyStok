using System.Security.Claims;

namespace EasyStock.Api.Configuration;

/// <summary>Rate limit da busca de endereço (#4043): o provedor é público e a tela consulta enquanto se digita.</summary>
public static class SugestaoEnderecoRateLimit
{
    public const string Politica = "enderecos-sugestoes";
    public const int PorMinuto = 60;

    /// <summary>Partição por usuário (claim <c>sub</c>). Sem claim, pelo IP.</summary>
    public static string Chave(HttpContext context)
    {
        var usuario = context.User.FindFirst("sub")?.Value
            ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return string.IsNullOrWhiteSpace(usuario)
            ? "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "anon")
            : "usuario:" + usuario;
    }
}
