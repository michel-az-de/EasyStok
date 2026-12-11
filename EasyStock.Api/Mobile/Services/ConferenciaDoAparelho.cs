using System.Text.Json;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services;

/// <summary>Resultado de um tipo: as duas contagens (a do aparelho e nula se ele omitiu o tipo) e se o resumo bateu.</summary>
public sealed record TipoConferido(string Tipo, int? ContagemAparelho, int ContagemServidor, bool Igual);

/// <summary>O que vai para <c>mobile_devices.conferencia</c>: so tipos que o servidor conhece, contagens e <c>igual</c>, mais o <c>inicioDaJanela</c> (UTC) usado.</summary>
public sealed record ConferenciaGravada(IReadOnlyList<TipoConferido> Tipos, DateTime? InicioDaJanela = null);

/// <summary>Resposta ao aparelho: o gravado mais os nomes de tipo que o servidor nao conhece (so na resposta).</summary>
public sealed record ResultadoDaConferencia(IReadOnlyList<TipoConferido> Tipos, IReadOnlyList<string> Ignorados);

/// <summary>
/// #3726 (ADR-0073, fase 1): compara o resumo que o aparelho enviou com o do servidor e grava so as colunas
/// <c>conferencia</c> e <c>conferencia_em</c> da linha do aparelho autenticado. Nao muda push nem pull. O resumo mede o
/// conjunto de ids por tipo, nao o conteudo (ver <see cref="ResumoDoSincronismo"/>). Tipo que o servidor conhece e o
/// aparelho omitiu volta como diferente, com contagem do aparelho nula.
/// </summary>
public class ConferenciaDoAparelho(EasyStockDbContext db, ResumoDoSincronismo resumo, TimeProvider relogio)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public const int MaxCaracteresDeIgnorado = 32;

    /// <param name="inicioDaJanela">Corte dos pedidos que o aparelho usou; nulo = janela padrao do servidor.</param>
    public async Task<ResultadoDaConferencia> ConferirAsync(
        MobileDevice device, IEnumerable<ResumoDoTipo> doAparelho, DateTime? inicioDaJanela, CancellationToken ct)
    {
        var inicio = DateTime.SpecifyKind(inicioDaJanela ?? resumo.InicioPadraoDaJanela(), DateTimeKind.Utc);
        var doServidor = await resumo.CalcularAsync(device.EmpresaId, device.LojaId, inicio, ct);
        var recebidos = doAparelho.Where(a => a.Tipo is not null).ToDictionary(a => a.Tipo, StringComparer.Ordinal);

        var conferidos = doServidor.Select(s => recebidos.TryGetValue(s.Tipo, out var a)
            ? new TipoConferido(s.Tipo, a.Contagem, s.Contagem,
                a.Contagem == s.Contagem && string.Equals(a.Resumo, s.Resumo, StringComparison.OrdinalIgnoreCase))
            : new TipoConferido(s.Tipo, null, s.Contagem, false)).ToList();
        var ignorados = recebidos.Keys.Where(t => !ResumoDoSincronismo.Tipos.Contains(t))
            .Select(t => t.Length > MaxCaracteresDeIgnorado ? t[..MaxCaracteresDeIgnorado] : t)
            .Distinct(StringComparer.Ordinal).ToList();

        var resultado = new ResultadoDaConferencia(conferidos, ignorados);
        var json = JsonSerializer.Serialize(new ConferenciaGravada(conferidos, inicio), Json);
        var quando = relogio.GetUtcNow().UtcDateTime;
        var id = device.Id;
        await db.Set<MobileDevice>().Where(d => d.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.Conferencia, json)
            .SetProperty(d => d.ConferenciaEm, quando), ct);
        return resultado;
    }

    /// <summary>
    /// True so quando todos os tipos que o servidor conhece estao no json com <c>igual</c>; false se algum falta ou
    /// diverge; nulo se nunca conferiu, o json nao le ou nao tem tipos.
    /// </summary>
    public static bool? TodosIguais(string? conferenciaJson)
    {
        if (string.IsNullOrWhiteSpace(conferenciaJson)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<ConferenciaGravada>(conferenciaJson, Json);
            if (r is not { Tipos.Count: > 0 }) return null;
            return ResumoDoSincronismo.Tipos.All(k => r.Tipos.Any(t => t.Tipo == k && t.Igual));
        }
        catch (JsonException) { return null; }
    }
}
