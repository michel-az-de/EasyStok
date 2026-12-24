namespace EasyStock.Infra.Integrations.Ia;

/// <summary>#4074: destino próprio da sugestão de resposta e de nota. Sem chave, vale o provedor que a API já tem; <see cref="Enabled"/> falso desliga.</summary>
public sealed class AnthropicSugestaoOptions
{
    public const string Secao = "AnthropicSugestao";

    public bool Enabled { get; set; } = true;
    public string? ApiKey { get; set; }
    public string Modelo { get; set; } = "claude-haiku-5-5";

    /// <summary>Inclui o pensamento do modelo, não só o texto.</summary>
    public int MaxTokens { get; set; } = 2048;

    public int TimeoutSegundos { get; set; } = 20;
    public string BaseUrl { get; set; } = "https://api.anthropic.com/";

    public bool Configurada => Enabled && !string.IsNullOrWhiteSpace(ApiKey);
}
