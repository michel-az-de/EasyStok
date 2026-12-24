using EasyStock.Application.Ports.Output.Ai;

namespace EasyStock.Infra.Integrations.Ia;

/// <summary>
/// Seção <c>Anthropic</c> (a mesma do gerador de descrições). <see cref="Enabled"/> e
/// <see cref="ApiKey"/> são compartilhados; <see cref="AgenteAtendimentoEnabled"/> desliga só este cliente do modelo sem afetar o resto. Chave nunca em código, teste ou log.
/// </summary>
public sealed class AnthropicAgenteOptions
{
    public const string Secao = "Anthropic";

    public bool Enabled { get; set; }
    public bool AgenteAtendimentoEnabled { get; set; } = true;
    public string? ApiKey { get; set; }

    /// <summary>
    /// Chave própria deste cliente, para apontar <see cref="BaseUrl"/> a outro provedor no formato Anthropic Messages
    /// (ex.: Fireworks) sem tirar o gerador de descrições da Anthropic. Vazia = usa <see cref="ApiKey"/>.
    /// </summary>
    public string? ApiKeyAgente { get; set; }

    /// <summary>Envia <c>Authorization: Bearer</c> no lugar de <c>x-api-key</c> (Fireworks).</summary>
    public bool AutenticacaoBearer { get; set; }

    public string ModeloAgente { get; set; } = RequisicaoLlm.ModeloPadrao;
    public int MaxTokensAgente { get; set; } = 4096;

    /// <summary>#4074: <c>output_config.effort</c>; nulo não manda o campo.</summary>
    public string? Esforco { get; set; }
    public string BaseUrl { get; set; } = "https://api.anthropic.com/";
    public int TimeoutSegundos { get; set; } = 60;

    public string? ChaveDoAgente => string.IsNullOrWhiteSpace(ApiKeyAgente) ? ApiKey : ApiKeyAgente;
}
