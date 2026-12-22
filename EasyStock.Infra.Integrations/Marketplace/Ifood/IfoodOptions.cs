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
    public string BaseUrl { get; set; } = "https://merchant-api.ifood.com.br/";

    public bool Configurado => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
