using EasyStock.Api.Authentication;
using EasyStock.Api.Mobile.Security;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services;

/// <summary>
/// #3713: grava fila e versao de cache do heartbeat. A rota segue anonima e responde igual para qualquer chave;
/// so grava quando o header traz a chave de um aparelho ativo, e a linha e a da chave, nunca a do <c>DeviceId</c>
/// do corpo. Campo ausente no corpo nao sobrescreve o valor anterior, com uma excecao (#3734): o cliente novo (traz <c>appVersion</c> ou <c>bundleVersion</c>) sem <c>cacheVersion</c> (o APK nao tem service worker) grava cache_version = NULL (desconhecido), para o painel nao mostrar o eco antigo do servidor; o cliente antigo, sem as duas versoes, segue sem sobrescrever. Falha so loga, nunca derruba o heartbeat.
/// </summary>
public class TelemetriaDoHeartbeat(
    EasyStockDbContext db,
    ValidadorSessaoUsuario sessoes,
    ILogger<TelemetriaDoHeartbeat> log)
{
    public async Task GravarAsync(HttpRequest request, int? queueSize, string? cacheVersion,
        string? appVersion, string? bundleVersion, CancellationToken ct)
    {
        if (!request.Headers.TryGetValue(MobileAuth.HeaderName, out var header)
            || string.IsNullOrWhiteSpace(header.ToString()))
            return;
        try
        {
            var apiKey = header.ToString().Trim();
            var device = await MobileDeviceResolver.BuscarPorChaveAsync(db, apiKey, ct);
            if (!await MobileDeviceResolver.EstaAtivoAsync(device, apiKey, sessoes)) return;

            var id = device!.Id;
            var cache = Cortar(cacheVersion, aparar: false);
            var app = Cortar(appVersion, aparar: true);
            var bundle = Cortar(bundleVersion, aparar: true);
            // Cliente novo (manda versao do app ou do bundle) sem cacheVersion: o aparelho nao tem cache, a coluna vira NULL.
            var zerarCache = cache is null && (app is not null || bundle is not null);
            int? fila = queueSize is { } q ? Math.Max(0, q) : null;
            db.SetMobileTenantContext(device.EmpresaId);
            await db.Set<MobileDevice>().Where(d => d.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(d => d.QueueSize, d => fila ?? d.QueueSize)
                .SetProperty(d => d.CacheVersion, d => zerarCache ? null : (cache ?? d.CacheVersion))
                .SetProperty(d => d.AppVersion, d => app ?? d.AppVersion)
                .SetProperty(d => d.BundleVersion, d => bundle ?? d.BundleVersion), ct);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Falha ao gravar a telemetria do heartbeat");
        }
    }

    private const int MaxVersao = 64;

    /// <summary>Corta a 64 caracteres; com <c>aparar</c>, texto em branco (versoes do app e do bundle) vale ausente.</summary>
    private static string? Cortar(string? valor, bool aparar)
    {
        if (aparar) valor = valor?.Trim();
        if (string.IsNullOrEmpty(valor)) return null;
        return valor.Length <= MaxVersao ? valor : valor[..MaxVersao];
    }
}
