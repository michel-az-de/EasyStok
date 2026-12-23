namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>
/// Credencial do app centralizado do iFood (ADR-0075): do EasyStok, não da loja. Vem de variável de ambiente
/// (<c>Ifood__ClientId</c>, <c>Ifood__ClientSecret</c>), nunca de código. Sem as duas, a integração fica desligada.
/// </summary>
public sealed class IfoodOptions
{
    public const string Section = "Ifood";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public const string BaseUrlPadrao = "https://merchant-api.ifood.com.br/";

    private string? _baseUrl;

    /// <summary>Vazio (variável declarada sem valor) vale o padrão.</summary>
    public string BaseUrl
    {
        get => string.IsNullOrWhiteSpace(_baseUrl) ? BaseUrlPadrao : _baseUrl.Trim();
        set => _baseUrl = value;
    }

    /// <summary>
    /// Fallback do risco N29 (ADR-0075 D3): <c>Ifood__ModoSoWorker=true</c> num host faz dele um host que não fala com o
    /// iFood (entra o <see cref="IfoodDesligado"/>), e só o Worker pede token. Vale por host; o padrão é falso.
    /// </summary>
    public bool ModoSoWorker { get; set; }

    public bool Configurado => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
