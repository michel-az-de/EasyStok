namespace EasyStock.Web.Infrastructure;

/// <summary>Monta a URL de saúde da API a partir de <c>ApiSettings:BaseUrl</c>.</summary>
public static class ApiHealthUrl
{
    /// <summary>
    /// A API mapeia <c>/health/live</c> na raiz, e a BaseUrl da Web costuma terminar em <c>/api</c>
    /// (com ou sem barra final). Devolve <c>null</c> sem BaseUrl.
    /// </summary>
    public static string? Live(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;

        var raiz = baseUrl.Trim().TrimEnd('/');
        if (raiz.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
            raiz = raiz[..^"/api".Length];

        return $"{raiz}/health/live";
    }
}
