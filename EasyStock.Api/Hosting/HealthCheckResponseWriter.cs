using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EasyStock.Api.Hosting;

/// <summary>
/// Writer JSON para respostas de <c>MapHealthChecks</c> (UseHealthChecks).
///
/// Formato: <c>{ status, totalDuration, checks: [{ name, status, description, duration, error }] }</c>.
/// Os 4 endpoints da Api (<c>/health</c>, <c>/health/ready</c>, <c>/health/api</c>,
/// <c>/health/dispatcher</c>) usam este writer; <c>/health/live</c> usa o default
/// (Predicate => false).
/// </summary>
public static class HealthCheckResponseWriter
{
    public static Task WriteJsonAsync(HttpContext context, HealthReport report) =>
        EscreverAsync(context, report, EhDevelopment(context), EhDevelopment(context));

    /// <summary>
    /// #3906: só para <c>/health/notificacoes</c>. A descrição desse check traz apenas contagens e nomes de canal
    /// (sem host, e-mail, telefone ou token), então sai em qualquer ambiente quando o check respondeu. Se o check lançou
    /// exceção, o ASP.NET Core põe <c>ex.Message</c> na descrição (pode ter host do banco): aí só sai em Development.
    /// O campo <c>error</c> continua só em Development.
    /// </summary>
    public static Task WriteJsonComDescricaoAsync(HttpContext context, HealthReport report) =>
        EscreverAsync(context, report, true, EhDevelopment(context), apenasSemExcecao: true);

    // #2401: endpoint público; descrição e exceção podem vazar host e string de conexão. Só em Development.
    private static bool EhDevelopment(HttpContext context) =>
        context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true;

    // Com apenasSemExcecao, a descrição de um check que lançou (ex.Message do ASP.NET Core) só sai junto do erro.
    private static bool ExporDescricao(HealthReportEntry entry, bool detalharDescricao, bool detalharErro, bool apenasSemExcecao) =>
        detalharDescricao && (!apenasSemExcecao || detalharErro || entry.Exception is null);

    private static Task EscreverAsync(HttpContext context, HealthReport report, bool detalharDescricao, bool detalharErro, bool apenasSemExcecao = false)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var result = new
        {
            status = report.Status.ToString(),
            totalDuration = report.TotalDuration.TotalMilliseconds.ToString("0") + "ms",
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                description = ExporDescricao(e.Value, detalharDescricao, detalharErro, apenasSemExcecao) ? e.Value.Description : null,
                duration = e.Value.Duration.TotalMilliseconds.ToString("0") + "ms",
                error = detalharErro ? e.Value.Exception?.Message : null
            })
        };
        return context.Response.WriteAsJsonAsync(result, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        });
    }
}
