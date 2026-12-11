using EasyStock.Api.Authentication;
using EasyStock.Api.Mobile.Security;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services;

/// <summary>
/// #3713: grava fila e versao de cache do heartbeat. A rota segue anonima e responde igual para qualquer chave;
/// so grava quando o header traz a chave de um aparelho ativo, e a linha e a da chave, nunca a do <c>DeviceId</c>
/// do corpo. Campo ausente no corpo nao sobrescreve o valor anterior. Falha so loga, nunca derruba o heartbeat.
/// </summary>
public class TelemetriaDoHeartbeat(
    EasyStockDbContext db,
    ValidadorSessaoUsuario sessoes,
    ILogger<TelemetriaDoHeartbeat> log)
{
    public async Task GravarAsync(HttpRequest request, int? queueSize, string? cacheVersion, CancellationToken ct)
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
            var cache = cacheVersion is { Length: > 0 } c ? (c.Length <= 64 ? c : c[..64]) : null;
            int? fila = queueSize is { } q ? Math.Max(0, q) : null;
            db.SetMobileTenantContext(device.EmpresaId);
            await db.Set<MobileDevice>().Where(d => d.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(d => d.QueueSize, d => fila ?? d.QueueSize)
                .SetProperty(d => d.CacheVersion, d => cache ?? d.CacheVersion), ct);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Falha ao gravar a telemetria do heartbeat");
        }
    }
}
