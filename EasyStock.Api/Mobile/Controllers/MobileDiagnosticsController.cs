using EasyStock.Api.Mobile.Services;

namespace EasyStock.Api.Mobile.Controllers;

/// <summary>
/// Endpoints de diagnóstico e telemetria do PWA Mobile.
/// Recebe payloads que o app coleta localmente (error log, snapshots) e
/// registra via Serilog na infra de logs já existente — sem migration nem
/// tabela nova nesta onda. Quando volume justificar, evolui pra
/// <c>mobile_diagnostic_logs</c> na Onda 1.
/// </summary>
[ApiController]
[Route("api/mobile/diagnostics")]
[AllowAnonymous]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("mobile-anonymous")]
public class MobileDiagnosticsController(
    ILogger<MobileDiagnosticsController> log,
    TelemetriaDoHeartbeat telemetria) : ControllerBase
{
    private readonly ILogger<MobileDiagnosticsController> _log = log;

    /// <summary>
    /// Recebe lote de erros capturados pelo PWA (window.onerror,
    /// unhandledrejection, scanner, etc). Não persiste em DB ainda — apenas
    /// loga via Serilog com correlationId, deviceId e contexto, pro time
    /// de plantão investigar via dashboard de logs existente.
    /// </summary>
    /// <remarks>
    /// O PWA deve mandar SO opt-in (operador clica "Enviar erros" no
    /// Diagnóstico). Não envia automático pra evitar leak de dados sensíveis
    /// e custos com servidor.
    /// </remarks>
    [HttpPost("errors")]
    public IActionResult ReportErrors([FromBody] MobileErrorReport req)
    {
        if (req == null || req.Errors == null || req.Errors.Length == 0)
            return BadRequest(new { error = "payload vazio" });

        // Cap defensivo: PWA tem ring buffer de 500, mas se algo
        // estranho mandar 50k entradas, corta por seguranca.
        var capped = req.Errors.Length > 500 ? req.Errors[^500..] : req.Errors;

        var deviceId = req.DeviceId ?? "unknown";
        var operatorName = req.OperatorName ?? "anonymous";
        var bundleVersion = req.BundleVersion ?? "unknown";

        _log.LogInformation(
            "[mobile-error-report] device={DeviceId} operator={Operator} bundle={Bundle} count={Count}",
            deviceId, operatorName, bundleVersion, capped.Length);

        foreach (var e in capped)
        {
            // Cada entrada vira um log separado pra search/agrupamento por ctx
            _log.LogWarning(
                "[mobile-error] device={DeviceId} operator={Operator} ctx={Context} screen={Screen} msg={Message} ts={Timestamp}",
                deviceId,
                operatorName,
                e.Context ?? "-",
                e.Screen ?? "-",
                Truncate(e.Message ?? string.Empty, 500),
                e.Timestamp);

            // Stack vai num log debug separado (volumoso) — só aparece se
            // log level estiver baixo no ambiente.
            if (!string.IsNullOrWhiteSpace(e.Stack))
            {
                _log.LogDebug(
                    "[mobile-error-stack] device={DeviceId} ctx={Context}\n{Stack}",
                    deviceId, e.Context ?? "-", Truncate(e.Stack, 4000));
            }
        }

        return Ok(new { received = capped.Length });
    }

    /// <summary>
    /// Heartbeat do PWA. Chamado a cada boot do app — permite saber qual
    /// fração da frota está em cada CACHE_VERSION, qual o tamanho da fila
    /// pendente e a versão de schema instalada. Não persiste em DB ainda;
    /// apenas Serilog estruturado para consulta no dashboard de logs.
    /// </summary>
    /// <remarks>
    /// Quando o volume justificar, materializar em tabela
    /// <c>mobile_device_heartbeat</c> para queries agregadas por loja/empresa.
    /// </remarks>
    [HttpPost("heartbeat")]
    public async Task<IActionResult> Heartbeat([FromBody] MobileHeartbeat req)
    {
        if (req == null) return BadRequest(new { error = "payload vazio" });

        _log.LogInformation(
            "[mobile-heartbeat] device={DeviceId} cache={CacheVersion} schema={SchemaVersion} queue={QueueSize} lastSync={LastSyncAt} online={Online}",
            req.DeviceId ?? "unknown",
            req.CacheVersion ?? "unknown",
            req.SchemaVersion,
            req.QueueSize ?? 0,
            req.LastSyncAt,
            req.Online);

        await telemetria.GravarAsync(Request, req.QueueSize, req.CacheVersion, req.AppVersion, req.BundleVersion, HttpContext.RequestAborted);

        return Ok(new { received = true, serverTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
    }

    /// <summary>
    /// F10-D — Telemetria de storage exhausted.
    /// Chamado pelo PWA quando quota IDB ou localStorage estoura.
    /// Loga via Serilog para dashboard de alertas.
    /// </summary>
    [HttpPost("storage")]
    public IActionResult ReportStorage([FromBody] MobileStorageReport req)
    {
        if (req == null) return BadRequest(new { error = "payload vazio" });

        _log.LogWarning(
            "[mobile-storage-alert] device={DeviceId} type={StorageType} exhausted={Exhausted} queueSize={QueueSize} deadletterSize={DeadletterSize} photosPending={PhotosPending}",
            req.DeviceId ?? "unknown",
            req.StorageType ?? "unknown",
            req.Exhausted,
            req.QueueSize,
            req.DeadletterSize,
            req.PhotosPending);

        return Ok(new { received = true });
    }

    /// <summary>
    /// F10-D — Device reporta foto-upload stats.
    /// Permite saber se fotos estão sincronizando ou acumulando.
    /// </summary>
    [HttpPost("photo-stats")]
    public IActionResult ReportPhotoStats([FromBody] MobilePhotoStatsReport req)
    {
        if (req == null) return BadRequest(new { error = "payload vazio" });

        _log.LogInformation(
            "[mobile-photo-stats] device={DeviceId} total={Total} pending={Pending} uploaded={Uploaded} sizeEstimate={SizeEstimate}",
            req.DeviceId ?? "unknown",
            req.Total,
            req.Pending,
            req.Uploaded,
            req.SizeEstimate);

        return Ok(new { received = true });
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max] + "…";
}

/// <summary>Heartbeat do PWA: snapshot do que o app local enxerga.</summary>
public record MobileHeartbeat(
    string? DeviceId,
    string? CacheVersion,
    int SchemaVersion,
    int? QueueSize,
    long LastSyncAt,
    bool Online,
    string? AppVersion = null,
    string? BundleVersion = null
);

/// <summary>Payload do report de erros enviado pelo PWA.</summary>
public record MobileErrorReport(
    string? DeviceId,
    string? OperatorName,
    string? BundleVersion,
    MobileErrorEntry[] Errors
);

/// <summary>Uma entrada do <c>cdb-error-log</c> do PWA.</summary>
public record MobileErrorEntry(
    long Timestamp,
    string? Context,
    string? Message,
    string? Stack,
    string? Screen,
    string? Operator
);

/// <summary>F10-D — Telemetria de storage exhausted do PWA.</summary>
public record MobileStorageReport(
    string? DeviceId,
    string? StorageType,
    bool Exhausted,
    int QueueSize,
    int DeadletterSize,
    int PhotosPending
);

/// <summary>F10-D — Stats de fotos do photo-store do PWA.</summary>
public record MobilePhotoStatsReport(
    string? DeviceId,
    int Total,
    int Pending,
    int Uploaded,
    long SizeEstimate
);
