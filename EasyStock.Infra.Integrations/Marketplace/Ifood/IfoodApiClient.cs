using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Application.Ports.Output;
using EasyStock.Infra.Integrations.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Registry;

namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>
/// Cliente tipado do iFood (F1.2, #3858). O token (client_credentials, 6 h) fica em <see cref="ICacheService"/>,
/// compartilhado por API e Worker; 401 descarta o token, pede outro e repete uma vez. Leitura passa pelo pipeline
/// <see cref="IntegrationCategories.IfoodLeitura"/> (retry), escrita pelo <see cref="IntegrationCategories.IfoodEscrita"/>
/// (sem retry). 4xx não repete, salvo 429. Segredo e token nunca entram em log nem em exceção.
/// </summary>
public sealed class IfoodApiClient(
    HttpClient http,
    ICacheService cache,
    IOptions<IfoodOptions> options,
    ResiliencePipelineProvider<string> pipelines,
    ILogger<IfoodApiClient> logger) : IIfoodApi
{
    // Spike N02/N03/N17: a F0.1 confirma caminho do polling, verbo de readyToPickup/dispatch e tamanho do token na loja de
    // teste. Só o token (02 §2.2, U/authentication/centralized) está fixado aqui; os demais caminhos e verbos são do chamador.
    internal const string CaminhoToken = "authentication/v1.0/oauth/token";
    internal const string ChaveToken = "ifood:token";

    // Margem para o token não vencer no meio de uma chamada; 6 h de validade (02 §2.2).
    private static readonly TimeSpan MargemDoToken = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TtlMinimo = TimeSpan.FromMinutes(1);
    private static readonly SemaphoreSlim Trava = new(1, 1);

    public bool Habilitado => options.Value.Configurado;

    public async Task<T?> LerAsync<T>(string caminho, CancellationToken ct = default)
    {
        using var resposta = await EnviarAsync(HttpMethod.Get, caminho, null, ct);
        if (resposta.StatusCode == HttpStatusCode.NoContent) return default;
        await GarantirSucessoAsync(resposta, HttpMethod.Get, caminho, ct);
        return await resposta.Content.ReadFromJsonAsync<T>(IfoodJson.Opcoes, ct);
    }

    public async Task EscreverAsync(HttpMethod metodo, string caminho, object? corpo = null, CancellationToken ct = default)
    {
        using var resposta = await EnviarAsync(metodo, caminho, corpo, ct);
        await GarantirSucessoAsync(resposta, metodo, caminho, ct);
    }

    private async Task<HttpResponseMessage> EnviarAsync(HttpMethod metodo, string caminho, object? corpo, CancellationToken ct)
    {
        var pipeline = pipelines.GetPipeline(metodo == HttpMethod.Get
            ? IntegrationCategories.IfoodLeitura
            : IntegrationCategories.IfoodEscrita);

        var token = await ObterTokenAsync(invalido: null, ct);
        var resposta = await ExecutarAsync(pipeline, metodo, caminho, corpo, token, ct);
        if (resposta.StatusCode != HttpStatusCode.Unauthorized) return resposta;

        // Token recusado (expirou antes da hora ou foi revogado): um novo e uma única repetição.
        resposta.Dispose();
        token = await ObterTokenAsync(invalido: token, ct);
        return await ExecutarAsync(pipeline, metodo, caminho, corpo, token, ct);
    }

    /// <summary>A requisição é montada a cada tentativa: um <see cref="HttpRequestMessage"/> não sai duas vezes.</summary>
    private async Task<HttpResponseMessage> ExecutarAsync(
        ResiliencePipeline pipeline, HttpMethod metodo, string caminho, object? corpo, string token, CancellationToken ct)
    {
        try
        {
            return await pipeline.ExecuteAsync(async pollyCt =>
            {
                using var requisicao = new HttpRequestMessage(metodo, caminho);
                requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (corpo is not null) requisicao.Content = JsonContent.Create(corpo, options: IfoodJson.Opcoes);
                return await http.SendAsync(requisicao, pollyCt);
            }, ct);
        }
        catch (BrokenCircuitException ex)
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError,
                "iFood temporariamente indisponível; a chamada não saiu.", ex);
        }
    }

    private async Task<string> ObterTokenAsync(string? invalido, CancellationToken ct)
    {
        if (await cache.GetAsync<string>(ChaveToken) is { Length: > 0 } atual && atual != invalido) return atual;

        await Trava.WaitAsync(ct);
        try
        {
            // Quem esperou a trava pode ter encontrado o token já renovado por outra chamada.
            if (await cache.GetAsync<string>(ChaveToken) is { Length: > 0 } renovado && renovado != invalido) return renovado;

            var o = options.Value;
            using var requisicao = new HttpRequestMessage(HttpMethod.Post, CaminhoToken)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grantType"] = "client_credentials",
                    ["clientId"] = o.ClientId!,
                    ["clientSecret"] = o.ClientSecret!,
                }),
            };
            using var resposta = await http.SendAsync(requisicao, ct);
            if (!resposta.IsSuccessStatusCode)
            {
                logger.LogWarning("iFood recusou o pedido de token: {Status}.", (int)resposta.StatusCode);
                throw await IfoodApiExceptionDe(resposta, "POST " + CaminhoToken, ct);
            }

            var corpo = await resposta.Content.ReadFromJsonAsync<RespostaToken>(IfoodJson.Opcoes, ct);
            if (string.IsNullOrEmpty(corpo?.AccessToken))
                throw new IfoodApiException(resposta.StatusCode, "POST " + CaminhoToken, "SEM_TOKEN");

            var ttl = TimeSpan.FromSeconds(corpo.ExpiresIn) - MargemDoToken;
            await cache.SetAsync(ChaveToken, corpo.AccessToken, ttl > TtlMinimo ? ttl : TtlMinimo);
            return corpo.AccessToken;
        }
        finally
        {
            Trava.Release();
        }
    }

    private static async Task GarantirSucessoAsync(HttpResponseMessage resposta, HttpMethod metodo, string caminho, CancellationToken ct)
    {
        if (!resposta.IsSuccessStatusCode)
            throw await IfoodApiExceptionDe(resposta, $"{metodo} {caminho}", ct);
    }

    private static async Task<IfoodApiException> IfoodApiExceptionDe(HttpResponseMessage resposta, string operacao, CancellationToken ct)
    {
        string? codigo = null;
        try
        {
            var erro = await resposta.Content.ReadFromJsonAsync<JsonElement>(IfoodJson.Opcoes, ct);
            if (erro.ValueKind == JsonValueKind.Object && erro.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String)
                codigo = c.GetString();
        }
        catch (JsonException)
        {
            // Corpo que não é JSON: fica só o status.
        }
        return new IfoodApiException(resposta.StatusCode, operacao, codigo);
    }

    private sealed record RespostaToken(string? AccessToken, int ExpiresIn);
}
