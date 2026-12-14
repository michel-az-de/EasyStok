using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EasyStock.Api.Mobile.Security;

/// <summary>
/// Header sempre lido pelo middleware: <c>X-Mobile-Api-Key</c>.
/// </summary>
public static class MobileAuth
{
    public const string HeaderName = "X-Mobile-Api-Key";
    public const string HttpContextItemDevice = "mobile-device";
}

/// <summary>
/// Filtro de auth do módulo Mobile (Onda 1).
///
/// Comportamento depende da flag <c>Mobile:RequireApiKey</c> (default false):
///
/// <list type="bullet">
///   <item><b>false</b> (modo de transição): se header presente, resolve o
///         device e popula HttpContext; se ausente ou inválido, deixa passar
///         sem device (compatível com APKs pré-Onda-1).</item>
///   <item><b>true</b> (modo final): exige header válido, retorna 401 se
///         ausente/inválido/revogado.</item>
/// </list>
///
/// Ao resolver um device válido, atualiza <c>last_seen_at</c> e
/// <c>last_seen_ip</c> de forma assíncrona (fire-and-forget), no máximo uma
/// vez por minuto enquanto o IP não muda, e expõe o
/// device em <c>HttpContext.Items["mobile-device"]</c> pro controller.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class MobileApiKeyAttribute : TypeFilterAttribute
{
    public MobileApiKeyAttribute() : base(typeof(MobileApiKeyFilter)) { }
}

internal sealed class MobileApiKeyFilter(
    EasyStockDbContext db,
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    Microsoft.Extensions.Hosting.IHostEnvironment environment,
    ILogger<MobileApiKeyFilter> logger,
    EasyStock.Api.Authentication.ValidadorSessaoUsuario? sessoes = null) : IAsyncActionFilter
{
    /// <summary>Intervalo minimo entre gravacoes de <c>last_seen_at</c> do mesmo device com o mesmo IP.</summary>
    private static readonly TimeSpan IntervaloMinimoLastSeen = TimeSpan.FromMinutes(1);

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var requireApiKey = MobileApiKeyPolicy.Exige(configuration, environment);
        var http = context.HttpContext;

        if (!http.Request.Headers.TryGetValue(MobileAuth.HeaderName, out var provided)
            || string.IsNullOrWhiteSpace(provided.ToString()))
        {
            // Sem header. Se a flag de obrigatoriedade está ligada, recusa.
            if (requireApiKey)
            {
                logger.LogWarning("Mobile request sem X-Mobile-Api-Key. Path={Path} IP={IP}",
                    http.Request.Path, http.Connection.RemoteIpAddress);
                context.Result = new UnauthorizedResult();
                return;
            }
            // Caso contrário deixa passar sem device — compat legado.
            await next();
            return;
        }

        var apiKey = provided.ToString().Trim();

        // Lookup pelo hash (indexed unique). DB nunca vê plaintext da key.
        var device = await MobileDeviceResolver.BuscarPorChaveAsync(db, apiKey);

        if (device == null || device.Revoked)
        {
            logger.LogWarning("Mobile API key inválida ou revogada. Path={Path} IP={IP} Revoked={Revoked}",
                http.Request.Path,
                http.Connection.RemoteIpAddress,
                device?.Revoked ?? false);
            context.Result = new UnauthorizedResult();
            return;
        }

        if (!await MobileDeviceResolver.EstaAtivoAsync(device, apiKey, sessoes))
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        // Disponibiliza o device pro controller via HttpContext.Items.
        http.Items[MobileAuth.HttpContextItemDevice] = device;

        // Sem JWT, CurrentTenantId cairia em Guid.Empty e a policy RLS zeraria as
        // linhas ERP no sync reverso (web→mobile) e bloquearia writes mobile→ERP.
        // Seta o tenant do device no DbContext request-scoped → interceptor emite
        // SET app.empresa_id correto. Isolamento preservado (vê só este tenant).
        db.SetMobileTenantContext(device.EmpresaId);

        // Atualiza last_seen async (fire-and-forget) num scope DI proprio.
        // Antes usava o mesmo `db` do request — concorrente com operacoes
        // do controller causava "A second operation was started on this
        // context instance" em endpoints com muitas queries (ex: backfill).
        // Agora abre novo scope com novo DbContext, sem interferencia.
        var deviceId = device.Id;
        var empresaId = device.EmpresaId;
        var remoteIp = http.Connection.RemoteIpAddress?.ToString() ?? "";

        // #3713: o pull tem corte proprio (no maximo uma gravacao por minuto), independente do de last_seen_at:
        // o app chama push e pending-commands antes do pull, entao o last_seen quase sempre ja esta fresco.
        // Sem `since` (ou nao numerico) o cursor vale 0, o mesmo que a action le.
        var ehPull = HttpMethods.IsGet(http.Request.Method)
            && http.Request.Path.Value?.EndsWith("/sync/pull", StringComparison.OrdinalIgnoreCase) == true;
        var agora = DateTime.UtcNow;
        var gravaPull = ehPull && (device.LastPullAt is not { } puxouEm || agora - puxouEm >= IntervaloMinimoLastSeen);
        long? pullCursor = gravaPull ? (long.TryParse(http.Request.Query["since"], out var since) ? since : 0L) : null;
        DateTime? pullEm = gravaPull ? agora : null;

        // #1566: o PWA faz polling a cada 30 s. Sem este corte cada request virava um UPDATE;
        // o painel de saude le last_seen_at em faixas de 30 min, 2 h e 24 h.
        var gravaVisto = !(device.LastSeenAt is { } vistoEm
            && agora - vistoEm < IntervaloMinimoLastSeen
            && device.LastSeenIp == remoteIp);
        if (!gravaVisto && !gravaPull)
        {
            await next();
            return;
        }

        DateTime? vistoAgora = gravaVisto ? agora : null;
        string? ipAgora = gravaVisto ? remoteIp : null;

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var bgDb = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
                bgDb.SetMobileTenantContext(empresaId);
                await bgDb.Database.ExecuteSqlInterpolatedAsync($@"
                    UPDATE mobile_devices
                    SET last_seen_at = COALESCE({vistoAgora}, last_seen_at),
                        last_seen_ip = COALESCE({ipAgora}, last_seen_ip),
                        pull_cursor = COALESCE({pullCursor}, pull_cursor),
                        last_pull_at = COALESCE({pullEm}, last_pull_at)
                    WHERE ""Id"" = {deviceId}");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao atualizar last_seen_at do device {DeviceId}", deviceId);
            }
        });

        await next();
    }
}

/// <summary>Helpers pra recuperar o device autenticado num controller.</summary>
public static class MobileDeviceContextExtensions
{
    /// <summary>Retorna o device autenticado (ou null se anonymous/legado).</summary>
    public static MobileDevice? GetMobileDevice(this HttpContext http)
        => http.Items.TryGetValue(MobileAuth.HttpContextItemDevice, out var v)
            ? v as MobileDevice
            : null;
}
