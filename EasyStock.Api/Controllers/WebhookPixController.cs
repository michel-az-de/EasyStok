using System.Net;
using System.Security.Cryptography;
using System.Text;
using EasyStock.Infra.Async.Pagamentos.Webhooks;
using Microsoft.AspNetCore.RateLimiting;

namespace EasyStock.Api.Controllers;

/// <summary>
/// Webhook do Pix da Efí, a única entrada dela (ADR-0074, #3784). A Efí não assina o corpo: a credencial é o <c>hmac</c>
/// da URL cadastrada, conferido em tempo constante com <c>Efi:WebhookHmac</c>, junto do IP de origem em
/// <c>Efi:WebhookIps</c>; o mTLS fica no proxy. Faltou um dos dois, 401 em qualquer ambiente. O corpo só diz quais txids
/// olhar: o valor vem da consulta à Efí.
/// </summary>
[ApiController]
[Route("api/webhooks")]
public class WebhookPixController(
    IConfiguration configuration,
    EfiPixWebhookProcessor processador,
    ILogger<WebhookPixController> logger) : ControllerBase
{
    [HttpPost("pix")]
    [RequestSizeLimit(2_000_000)] // #2401: anônimo; sem teto o Kestrel aceita 30 MB antes da credencial.
    [EnableRateLimiting("webhook-meta")]
    [AllowAnonymous]
    public async Task<IActionResult> Pix(CancellationToken ct)
    {
        if (!CredencialDaEfi())
        {
            logger.LogWarning("Webhook Pix: chamada sem a credencial da Efi (hmac da URL ou IP de origem). Recusando.");
            return Unauthorized();
        }

        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var corpo = await reader.ReadToEndAsync(ct);
        try
        {
            await processador.ProcessarAsync(corpo, new Dictionary<string, string?>(), ct);
            return Ok();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Efi desistiu da conexao: nao e erro do servidor; ela reenvia e a reconciliacao e idempotente.
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro ao processar webhook Pix");
            return StatusCode(500);
        }
    }

    private bool CredencialDaEfi()
    {
        var segredo = configuration["Efi:WebhookHmac"];
        var origem = HttpContext.Connection.RemoteIpAddress;
        if (string.IsNullOrEmpty(segredo) || origem is null) return false;
        if (origem.IsIPv4MappedToIPv6) origem = origem.MapToIPv4();
        var permitidos = (configuration["Efi:WebhookIps"] ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (!permitidos.Any(ip => IPAddress.TryParse(ip, out var permitido) && permitido.Equals(origem))) return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(Request.Query["hmac"].ToString())),
            SHA256.HashData(Encoding.UTF8.GetBytes(segredo)));
    }
}
