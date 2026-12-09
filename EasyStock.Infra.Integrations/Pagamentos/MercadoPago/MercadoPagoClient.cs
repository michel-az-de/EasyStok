using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Seguranca;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Integrations.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Registry;

namespace EasyStock.Infra.Integrations.Pagamentos.MercadoPago;

/// <summary>
/// Adapter HTTP direto para a API do MercadoPago (ADR-0005): Preferences do Checkout Pro
/// (<c>checkout/preferences</c>) e Payments (<c>v1/payments</c>, S32).
/// NÃO usa o SDK estático MercadoPago.NET — usa <see cref="HttpClient"/> tipado
/// com timeout configurado externamente (5 s via caller em <c>IniciarCheckoutUseCase</c>), dentro do pipeline Polly (#2177).
///
/// <para>
/// Ids que entram no caminho da URL passam por formato fechado (pagamento: só dígitos; preferência:
/// letras, dígitos e hífen): um id vindo de webhook nunca muda o recurso chamado.
/// Nada de token, corpo ou dado do comprador vai para o log.
/// </para>
/// </summary>
public sealed partial class MercadoPagoClient(
    HttpClient httpClient,
    IOptions<MercadoPagoOptions> options,
    ResiliencePipelineProvider<string> pipelines,
    ILogger<MercadoPagoClient> logger) : IMercadoPagoClient
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        // Campo opcional ausente não vai no corpo (ex.: expiration_date_to sem expiração).
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        // #1400: o encoder padrão escreve o + do fuso como + e o Mercado Pago responde 400
        // error_parsing_date. O relaxado mantém + e acentos literais (o corpo não vai para HTML).
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex("^[0-9]{1,30}$")]
    private static partial Regex FormatoPagamentoId();

    [GeneratedRegex("^[A-Za-z0-9-]{1,120}$")]
    private static partial Regex FormatoPreferenceId();

    public async Task<PreferenceCriadaResult> CriarPreferenceAsync(
        CriarPreferenceCommand command,
        CancellationToken ct = default)
    {
        var payload = new
        {
            items = command.Items.Select(i => new
            {
                title = i.Titulo,
                quantity = i.Quantidade,
                unit_price = i.PrecoUnitario,
                currency_id = "BRL",
            }),
            external_reference = command.PedidoId.ToString(),
            notification_url = options.Value.NotificationUrl,
            // #2228: a cobrança da conversa volta ao WhatsApp da loja em qualquer resultado; sem ela, ao site.
            back_urls = new
            {
                success = command.RetornoUrl ?? options.Value.BackUrlSuccess,
                failure = command.RetornoUrl ?? options.Value.BackUrlFailure,
                pending = command.RetornoUrl ?? options.Value.BackUrlPending,
            },
            auto_return = "approved",
            // S11: o link vale 30 min (a expiração vem do use case de cobrança).
            expires = command.ExpiraEm.HasValue,
            expiration_date_to = command.ExpiraEm.HasValue ? FormatarDataMp(command.ExpiraEm.Value) : null,
            // Prazo do Pix/boleto gerado dentro do link: sem ele, o QR continua pagável depois do cancelamento.
            date_of_expiration = command.ExpiraEm.HasValue ? FormatarDataMp(command.ExpiraEm.Value) : null,
        };

        // S32: endpoint documentado do Checkout Pro (o antigo v1/payments/preferences nunca foi validado).
        using var response = await EnviarAsync(HttpMethod.Post, "checkout/preferences", ct, request =>
        {
            request.Content = JsonContent.Create(payload, options: JsonOpts);
            if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
                request.Headers.Add("X-Idempotency-Key", command.IdempotencyKey);
        });
        await GarantirSucessoAsync(response, ct);

        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

        var id = doc.RootElement.GetProperty("id").GetString()
            ?? throw new InvalidOperationException("MercadoPago não retornou id da preference.");

        var initPoint = doc.RootElement.GetProperty("init_point").GetString()
            ?? throw new InvalidOperationException("MercadoPago não retornou init_point.");

        logger.LogInformation(
            "MP preference criada pedidoId={PedidoId} preferenceId={PreferenceId}",
            command.PedidoId, id);

        // I3.2: collector_id é a conta que vai receber; a cobrança guarda para conferir o pagamento depois.
        return new PreferenceCriadaResult(id, initPoint, Texto(doc.RootElement, "collector_id"));
    }

    public async Task<PixCriadoResult> CriarPagamentoPixAsync(CriarPixCommand command, CancellationToken ct = default)
    {
        var email = command.EmailPagador
            ?? $"pedido-{CodigoCurto.De(command.PedidoId).ToLowerInvariant()}@{options.Value.DominioEmailPagadorPix}";
        var expiraEm = new DateTime(command.ExpiraEm.Ticks - command.ExpiraEm.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var payload = new
        {
            transaction_amount = command.Valor,
            description = command.Descricao,
            payment_method_id = "pix",
            external_reference = command.PedidoId.ToString(),
            notification_url = options.Value.NotificationUrl,
            date_of_expiration = FormatarDataMp(expiraEm),
            payer = new { email },
        };

        using var response = await EnviarAsync(HttpMethod.Post, "v1/payments", ct, request =>
        {
            request.Content = JsonContent.Create(payload, options: JsonOpts);
            request.Headers.Add("X-Idempotency-Key", command.IdempotencyKey);
        });
        await GarantirSucessoAsync(response, ct);

        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

        var id = Texto(doc.RootElement, "id")
            ?? throw new InvalidOperationException("MercadoPago não retornou id do pagamento Pix.");
        string? copiaECola = null, qrBase64 = null;
        if (doc.RootElement.TryGetProperty("point_of_interaction", out var poi)
            && poi.ValueKind == JsonValueKind.Object
            && poi.TryGetProperty("transaction_data", out var td)
            && td.ValueKind == JsonValueKind.Object)
        {
            copiaECola = Texto(td, "qr_code");
            qrBase64 = Texto(td, "qr_code_base64");
        }
        if (string.IsNullOrWhiteSpace(copiaECola) || string.IsNullOrWhiteSpace(qrBase64))
            throw new InvalidOperationException("MercadoPago não retornou o QR do Pix.");

        // Sem e-mail, QR ou copia-e-cola no log: são dado do comprador e meio de pagamento.
        logger.LogInformation("MP pix criado pedidoId={PedidoId} pagamentoId={PagamentoId}", command.PedidoId, id);
        return new PixCriadoResult(id, copiaECola, qrBase64, expiraEm);
    }

    public async Task<string> ObterContaRecebedoraAsync(CancellationToken ct = default)
    {
        // Sem cache de propósito: é assim que credencial revogada (401) aparece antes de o job concluir
        // que não houve pagamento.
        using var response = await EnviarAsync(HttpMethod.Get, "users/me", ct);
        await GarantirSucessoAsync(response, ct);

        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return Texto(doc.RootElement, "id")
            ?? throw new InvalidOperationException("Mercado Pago não retornou o id da conta.");
    }

    public async Task<PagamentoMercadoPago?> ConsultarPagamentoAsync(string pagamentoId, CancellationToken ct = default)
    {
        var id = ValidarPagamentoId(pagamentoId);

        using var response = await EnviarAsync(HttpMethod.Get, $"v1/payments/{id}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await GarantirSucessoAsync(response, ct);

        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return LerPagamento(doc.RootElement);
    }

    public async Task<IReadOnlyList<PagamentoMercadoPago>> BuscarPagamentosPorReferenciaAsync(
        string referenciaExterna, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(referenciaExterna))
            throw new ArgumentException("Referência externa é obrigatória.", nameof(referenciaExterna));

        var url = $"v1/payments/search?external_reference={Uri.EscapeDataString(referenciaExterna.Trim())}" +
                  "&sort=date_created&criteria=desc";
        using var response = await EnviarAsync(HttpMethod.Get, url, ct);
        await GarantirSucessoAsync(response, ct);

        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return [];

        return results.EnumerateArray().Select(LerPagamento).ToList();
    }

    [GeneratedRegex("^ORD[A-Z0-9]{1,60}$")]
    private static partial Regex FormatoOrdemId();

    public async Task<IReadOnlyList<PagamentoMercadoPago>> BuscarPagamentosPixDaOrdemAsync(string ordemId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ordemId) || !FormatoOrdemId().IsMatch(ordemId))
            throw new ArgumentException("Id de ordem Mercado Pago invalido.", nameof(ordemId));
        using var response = await EnviarAsync(HttpMethod.Get, $"v1/orders/{Uri.EscapeDataString(ordemId)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        await GarantirSucessoAsync(response, ct);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var ordem = doc.RootElement;
        if (Texto(ordem, "id") != ordemId)
            throw new InvalidOperationException("Mercado Pago devolveu outra ordem.");
        if (!Guid.TryParse(Texto(ordem, "external_reference"), out var pedidoId)
            || !ordem.TryGetProperty("transactions", out var transacoes) || transacoes.ValueKind != JsonValueKind.Object
            || !transacoes.TryGetProperty("payments", out var pagamentos) || pagamentos.ValueKind != JsonValueKind.Array)
            return [];
        var e2es = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pagamento in pagamentos.EnumerateArray())
        {
            if (pagamento.ValueKind != JsonValueKind.Object
                || !pagamento.TryGetProperty("payment_method", out var metodo) || metodo.ValueKind != JsonValueKind.Object
                || Texto(metodo, "id") != "pix") continue;
            var e2e = Texto(metodo, "e2e_id");
            if (string.IsNullOrWhiteSpace(e2e)) return [];
            e2es.Add(e2e);
        }
        if (e2es.Count == 0) return [];
        var encontrados = await BuscarPagamentosPorReferenciaAsync(pedidoId.ToString(), ct);
        var candidatos = encontrados.Where(p => Guid.TryParse(p.ExternalReference, out var referencia) && referencia == pedidoId
            && p.PaymentMethodId == "pix" && !string.IsNullOrWhiteSpace(p.TransactionId) && e2es.Contains(p.TransactionId))
            .DistinctBy(p => p.Id).ToArray();
        // Uma busca ainda incompleta ou ambigua deve ser reenviada, nunca substituida por pagamento antigo.
        return e2es.SetEquals(candidatos.Select(p => p.TransactionId!))
            && candidatos.GroupBy(p => p.TransactionId).All(g => g.Count() == 1) ? candidatos : [];
    }

    public async Task<EstornoMercadoPagoResult> EstornarAsync(
        string pagamentoId, decimal? valor, string idempotencyKey, CancellationToken ct = default)
    {
        var id = ValidarPagamentoId(pagamentoId);
        if (valor is <= 0m)
            throw new ArgumentOutOfRangeException(nameof(valor), "Valor do estorno deve ser maior que zero.");

        // I3.1: a chave vem de quem chama. Derivá-la do valor fazia dois parciais iguais virarem um só.
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new ArgumentException("Chave de idempotência do estorno é obrigatória.", nameof(idempotencyKey));
        var chave = idempotencyKey.Trim();

        using var response = await EnviarAsync(HttpMethod.Post, $"v1/payments/{id}/refunds", ct, request =>
        {
            request.Headers.Add("X-Idempotency-Key", chave);
            // Estorno total vai sem corpo; parcial leva amount (documentação de Reembolsos).
            if (valor.HasValue)
                request.Content = JsonContent.Create(new { amount = valor.Value }, options: JsonOpts);
        });
        await GarantirSucessoAsync(response, ct);

        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        var estornoId = Texto(root, "id")
            ?? throw new InvalidOperationException("MercadoPago não retornou id do estorno.");

        logger.LogInformation("MP estorno criado paymentId={PaymentId}", id);
        return LerEstorno(root);
    }

    public async Task<EstornoMercadoPagoResult?> ConsultarEstornoAsync(string pagamentoId, string estornoId, CancellationToken ct = default)
    {
        using var response = await EnviarAsync(HttpMethod.Get, $"v1/payments/{ValidarPagamentoId(pagamentoId)}/refunds/{ValidarPagamentoId(estornoId)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await GarantirSucessoAsync(response, ct);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return LerEstorno(doc.RootElement);
    }

    public async Task<IReadOnlyList<EstornoMercadoPagoResult>> ListarEstornosAsync(string pagamentoId, CancellationToken ct = default)
    {
        using var response = await EnviarAsync(HttpMethod.Get, $"v1/payments/{ValidarPagamentoId(pagamentoId)}/refunds", ct);
        await GarantirSucessoAsync(response, ct);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return doc.RootElement.EnumerateArray().Select(LerEstorno).ToList();
    }

    private static EstornoMercadoPagoResult LerEstorno(JsonElement root) => new(
        Texto(root, "id") ?? throw new InvalidOperationException("Mercado Pago não retornou o identificador do estorno."),
        Numero(root, "amount"), Texto(root, "status"), Texto(root, "payment_id"), Data(root, "date_created"));

    public async Task ExpirarPreferenciaAsync(string preferenceId, DateTime expiraEm, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(preferenceId) || !FormatoPreferenceId().IsMatch(preferenceId))
            throw new ArgumentException("Id de preferência fora do formato.", nameof(preferenceId));

        using var response = await EnviarAsync(HttpMethod.Put, $"checkout/preferences/{preferenceId}", ct, request =>
            request.Content = JsonContent.Create(
                new { expires = true, expiration_date_to = FormatarDataMp(expiraEm) }, options: JsonOpts));
        await GarantirSucessoAsync(response, ct);
        logger.LogInformation("MP preference expirada preferenceId={PreferenceId}", preferenceId);
    }

    /// <summary>
    /// Falha HTTP com o motivo do Mercado Pago (#1400): o corpo de erro (sem token nem dado do comprador) vai para a
    /// mensagem da exceção e para o log. Continua <see cref="HttpRequestException"/>, que é o que os chamadores tratam.
    /// </summary>
    private async Task GarantirSucessoAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var caminho = response.RequestMessage?.RequestUri?.AbsolutePath;
        // I4.5 (#1698): este texto vai para o log, para a exceção e para WebhookRecebido.Erro.
        var corpo = CorpoDeProvedor.ParaRegistro(caminho, await response.Content.ReadAsStringAsync(ct));
        logger.LogWarning("MP recusou {Metodo} {Caminho}: {Status} {Corpo}",
            response.RequestMessage?.Method, caminho, (int)response.StatusCode, corpo);
        throw new HttpRequestException(
            $"Mercado Pago respondeu {(int)response.StatusCode} ({response.StatusCode}) em {caminho}: {corpo}",
            null, response.StatusCode);
    }

    /// <summary>
    /// Toda chamada passa pelo Polly (#2177): GET na categoria <see cref="IntegrationCategories.Payments"/>, que repete
    /// 5xx; escrita na <see cref="IntegrationCategories.PagamentosEscrita"/>, sem retry (invariante 12). A requisição é
    /// montada a cada tentativa, porque um <see cref="HttpRequestMessage"/> não sai duas vezes.
    /// </summary>
    private async Task<HttpResponseMessage> EnviarAsync(
        HttpMethod metodo, string caminho, CancellationToken ct, Action<HttpRequestMessage>? montar = null)
    {
        var pipeline = pipelines.GetPipeline(metodo == HttpMethod.Get
            ? IntegrationCategories.Payments
            : IntegrationCategories.PagamentosEscrita);
        try
        {
            return await pipeline.ExecuteAsync(async pollyCt =>
            {
                using var request = new HttpRequestMessage(metodo, caminho);
                request.Headers.Add("Authorization", $"Bearer {options.Value.AccessToken}");
                montar?.Invoke(request);
                return await httpClient.SendAsync(request, pollyCt);
            }, ct);
        }
        catch (BrokenCircuitException ex)
        {
            // Como na Meta (#2025): com o disjuntor aberto nada sai. Continua HttpRequestException, que os chamadores tratam.
            throw new HttpRequestException(HttpRequestError.ConnectionError,
                "Mercado Pago temporariamente indisponível; a chamada não saiu.", ex);
        }
    }

    private static string ValidarPagamentoId(string pagamentoId)
    {
        if (string.IsNullOrWhiteSpace(pagamentoId) || !FormatoPagamentoId().IsMatch(pagamentoId))
            throw new ArgumentException("Id de pagamento fora do formato (só dígitos).", nameof(pagamentoId));
        return pagamentoId;
    }

    private static PagamentoMercadoPago LerPagamento(JsonElement p) => new(
        Id: Texto(p, "id") ?? throw new InvalidOperationException("MercadoPago não retornou id do pagamento."),
        Status: Texto(p, "status") ?? string.Empty,
        StatusDetail: Texto(p, "status_detail"),
        ExternalReference: Texto(p, "external_reference"),
        TransactionAmount: Numero(p, "transaction_amount") ?? 0m,
        DateApproved: Data(p, "date_approved"),
        PaymentMethodId: Texto(p, "payment_method_id"),
        PaymentTypeId: Texto(p, "payment_type_id"),
        TransactionAmountRefunded: Numero(p, "transaction_amount_refunded") ?? 0,
        // collector_id no nível do pagamento; em respostas que só trazem o objeto, collector.id.
        CollectorId: Texto(p, "collector_id")
                     ?? (p.TryGetProperty("collector", out var collector) && collector.ValueKind == JsonValueKind.Object ? Texto(collector, "id") : null))
    {
        TransactionId = p.TryGetProperty("transaction_details", out var detalhes) && detalhes.ValueKind == JsonValueKind.Object
            ? Texto(detalhes, "transaction_id") : null,
    };

    /// <summary>String ou número (o Mercado Pago devolve ids numéricos) como texto; null/ausente = null.</summary>
    private static string? Texto(JsonElement e, string campo)
    {
        if (!e.TryGetProperty(campo, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    private static decimal? Numero(JsonElement e, string campo) =>
        e.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;

    private static DateTime? Data(JsonElement e, string campo) =>
        Texto(e, campo) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.UtcDateTime
            : null;

    /// <summary>ISO 8601 com milissegundos e offset, formato que o Mercado Pago aceita (<c>2026-09-29T12:30:00.000+00:00</c>).</summary>
    private static string FormatarDataMp(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
}
