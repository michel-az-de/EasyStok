using System.Net.Http.Headers;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Infra.Integrations.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Registry;

namespace EasyStock.Infra.Integrations.Ia;

/// <summary>
/// API Messages da Anthropic com ferramentas (S06): <c>POST /v1/messages</c> com os headers
/// <c>x-api-key</c> e <c>anthropic-version: 2023-06-01</c> e corpo <c>{ model, max_tokens, system,
/// messages, tools }</c>. A resposta traz blocos <c>text</c> e <c>tool_use { id, name, input }</c>; a
/// continuação manda <c>tool_result { tool_use_id, content }</c> numa mensagem <c>user</c>. Blocos que o
/// agente não interpreta (ex.: <c>thinking</c>, que o modelo gera por padrão) voltam intactos na
/// continuação. HTTP no mesmo padrão de <c>GeradorAutoPreenchimentoClaude</c>, sem SDK.
/// </summary>
public sealed class AnthropicMessagesClient(
    HttpClient http,
    IOptions<AnthropicAgenteOptions> options,
    ResiliencePipelineProvider<string> pipelines,
    ILogger<AnthropicMessagesClient> logger,
    string categoria = IntegrationCategories.Anthropic) : IAgenteLlmClient
{
    public const string AnthropicVersion = "2023-06-01";
    private const string Endpoint = "v1/messages";

    private readonly AnthropicAgenteOptions _opcoes = options.Value;

    public bool Disponivel =>
        _opcoes.Enabled && _opcoes.AgenteAtendimentoEnabled && !string.IsNullOrWhiteSpace(_opcoes.ChaveDoAgente);

    public async Task<RespostaLlm> EnviarAsync(RequisicaoLlm requisicao, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requisicao);
        if (!Disponivel)
            throw new ProvedorIaIndisponivelException("IA desligada (Anthropic:Enabled/ApiKey).");

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        if (_opcoes.AutenticacaoBearer)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opcoes.ChaveDoAgente);
        else
            request.Headers.Add("x-api-key", _opcoes.ChaveDoAgente);
        request.Headers.Add("anthropic-version", AnthropicVersion);
        request.Content = new ByteArrayContent(MontarCorpo(requisicao));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        // #2177: só disjuntor. O POST não tem chave de idempotência; com o disjuntor aberto nada sai.
        HttpResponseMessage enviada;
        try
        {
            enviada = await pipelines.GetPipeline(categoria)
                .ExecuteAsync(async pollyCt => await http.SendAsync(request, pollyCt), ct);
        }
        catch (BrokenCircuitException ex)
        {
            // #3064 (A1): não saiu, então o registro de uso não grava Erro.
            throw new ProvedorIaIndisponivelException("Anthropic temporariamente indisponível; a IA não foi chamada.", ex);
        }
        using var response = enviada;
        var corpo = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            // #3273 (R12): o provedor pode ser outro que a Anthropic (Fireworks) e ecoar a chave; sanitiza antes de cortar.
            var limpo = ClienteProvedorIa.Sanitizar(corpo, _opcoes.ChaveDoAgente ?? string.Empty);
            logger.LogWarning("Anthropic retornou {StatusCode} para a IA: {Erro}",
                (int)response.StatusCode, limpo.Length > 500 ? limpo[..500] : limpo);
            throw new HttpRequestException($"Anthropic respondeu {(int)response.StatusCode}.", null, response.StatusCode);
        }

        var resposta = LerResposta(corpo, ModeloDe(requisicao.Modelo));
        // #2862: prova do cache em produção. Só números e o modelo; nunca texto de mensagem.
        logger.LogInformation("Anthropic uso: modelo={Modelo} entrada={Entrada} saida={Saida} cache_escrito={CacheEscrito} cache_lido={CacheLido}",
            resposta.Modelo, resposta.TokensEntrada, resposta.TokensSaida, resposta.TokensCacheEscrito, resposta.TokensCacheLido);
        return resposta;
    }

    internal byte[] MontarCorpo(RequisicaoLlm requisicao) =>
        MontarCorpo(requisicao, ModeloDe(requisicao.Modelo), _opcoes.MaxTokensAgente, _opcoes.Esforco);

    /// <summary>#3064: o mesmo corpo para o cliente do <c>.env</c> e para o provedor da loja.</summary>
    internal static byte[] MontarCorpo(RequisicaoLlm requisicao, string modelo, int maxTokens, string? esforco = null)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("model", modelo);
            w.WriteNumber("max_tokens", maxTokens);
            // #4074: regula o pensamento (Haiku 5.5). Sem valor, o campo não vai: outro provedor pode recusar.
            if (!string.IsNullOrWhiteSpace(esforco))
            {
                w.WriteStartObject("output_config");
                w.WriteString("effort", esforco);
                w.WriteEndObject();
            }
            EscreverSystem(w, requisicao.System);

            w.WriteStartArray("messages");
            foreach (var mensagem in requisicao.Mensagens)
            {
                w.WriteStartObject();
                w.WriteString("role", mensagem.Papel);
                w.WriteStartArray("content");
                foreach (var bloco in mensagem.Conteudo)
                    EscreverBloco(w, bloco);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            if (requisicao.Ferramentas.Count > 0)
            {
                w.WriteStartArray("tools");
                for (var i = 0; i < requisicao.Ferramentas.Count; i++)
                {
                    var ferramenta = requisicao.Ferramentas[i];
                    w.WriteStartObject();
                    w.WriteString("name", ferramenta.Nome);
                    w.WriteString("description", ferramenta.Descricao);
                    w.WritePropertyName("input_schema");
                    using (var schema = JsonDocument.Parse(ferramenta.SchemaJson))
                        schema.RootElement.WriteTo(w);
                    // #3958: breakpoint de cache na última ferramenta cacheia o bloco `tools`, estável entre conversas.
                    if (i == requisicao.Ferramentas.Count - 1) EscreverCacheControl(w);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }

            w.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>#3958: system como bloco único com cache_control; cacheia tools+system nas voltas do mesmo turno. Vazio volta ao formato antigo (string).</summary>
    private static void EscreverSystem(Utf8JsonWriter w, string system)
    {
        if (string.IsNullOrEmpty(system))
        {
            w.WriteString("system", system);
            return;
        }

        w.WritePropertyName("system");
        w.WriteStartArray();
        w.WriteStartObject();
        w.WriteString("type", "text");
        w.WriteString("text", system);
        EscreverCacheControl(w);
        w.WriteEndObject();
        w.WriteEndArray();
    }

    private static void EscreverCacheControl(Utf8JsonWriter w)
    {
        w.WritePropertyName("cache_control");
        w.WriteStartObject();
        w.WriteString("type", "ephemeral");
        w.WriteEndObject();
    }

    private static void EscreverBloco(Utf8JsonWriter w, BlocoLlm bloco)
    {
        switch (bloco)
        {
            case BlocoTextoLlm texto:
                w.WriteStartObject();
                w.WriteString("type", "text");
                w.WriteString("text", texto.Texto);
                w.WriteEndObject();
                break;
            case BlocoUsoFerramentaLlm uso:
                w.WriteStartObject();
                w.WriteString("type", "tool_use");
                w.WriteString("id", uso.Id);
                w.WriteString("name", uso.Nome);
                w.WritePropertyName("input");
                uso.Entrada.WriteTo(w);
                w.WriteEndObject();
                break;
            case BlocoResultadoFerramentaLlm resultado:
                w.WriteStartObject();
                w.WriteString("type", "tool_result");
                w.WriteString("tool_use_id", resultado.UsoFerramentaId);
                w.WriteString("content", resultado.Conteudo);
                if (resultado.EhErro) w.WriteBoolean("is_error", true);
                w.WriteEndObject();
                break;
            case BlocoOpacoLlm opaco:
                opaco.Bruto.WriteTo(w);
                break;
            default:
                throw new NotSupportedException($"Bloco não suportado: {bloco.GetType().Name}.");
        }
    }

    /// <summary>O modelo da requisição ou, sem ele, o configurado.</summary>
    private string ModeloDe(string? pedido) => string.IsNullOrWhiteSpace(pedido) ? _opcoes.ModeloAgente : pedido;

    internal static RespostaLlm LerResposta(string corpo, string modeloPedido)
    {
        using var doc = JsonDocument.Parse(corpo);
        var raiz = doc.RootElement;

        var blocos = new List<BlocoLlm>();
        if (raiz.TryGetProperty("content", out var conteudo) && conteudo.ValueKind == JsonValueKind.Array)
        {
            foreach (var bloco in conteudo.EnumerateArray())
            {
                var tipo = bloco.TryGetProperty("type", out var t) ? t.GetString() : null;
                blocos.Add(tipo switch
                {
                    "text" => new BlocoTextoLlm(bloco.GetProperty("text").GetString() ?? string.Empty),
                    "tool_use" => new BlocoUsoFerramentaLlm(
                        bloco.GetProperty("id").GetString()!,
                        bloco.GetProperty("name").GetString()!,
                        bloco.GetProperty("input").Clone()),
                    _ => new BlocoOpacoLlm(bloco.Clone())
                });
            }
        }

        var stopReason = raiz.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String ? sr.GetString() : null;
        int entrada = 0, saida = 0, cacheLido = 0, cacheEscrito = 0;
        if (raiz.TryGetProperty("usage", out var usage))
        {
            if (usage.TryGetProperty("input_tokens", out var i) && i.ValueKind == JsonValueKind.Number) entrada = i.GetInt32();
            if (usage.TryGetProperty("output_tokens", out var o) && o.ValueKind == JsonValueKind.Number) saida = o.GetInt32();
            if (usage.TryGetProperty("cache_read_input_tokens", out var c) && c.ValueKind == JsonValueKind.Number) cacheLido = c.GetInt32();
            if (usage.TryGetProperty("cache_creation_input_tokens", out var ce) && ce.ValueKind == JsonValueKind.Number) cacheEscrito = ce.GetInt32();
        }

        // S67 (#2534): o modelo que respondeu (versão datada); sem ele, o configurado.
        var modelo = raiz.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString())
            ? m.GetString()
            : modeloPedido;

        return new RespostaLlm(stopReason, blocos, entrada, saida, cacheLido, modelo, cacheEscrito);
    }
}
