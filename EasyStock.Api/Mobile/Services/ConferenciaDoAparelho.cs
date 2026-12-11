using System.Text.Json;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services;

/// <summary>Resultado de um tipo: as duas contagens e se o resumo bateu.</summary>
public sealed record TipoConferido(string Tipo, int ContagemAparelho, int ContagemServidor, bool Igual);

/// <summary>Resultado gravado em <c>mobile_devices.conferencia</c> e devolvido ao aparelho.</summary>
public sealed record ResultadoDaConferencia(IReadOnlyList<TipoConferido> Tipos, IReadOnlyList<string> Ignorados);

/// <summary>
/// #3726 (ADR-0073, fase 1): compara o resumo que o aparelho enviou com o do servidor e grava so as colunas
/// <c>conferencia</c> e <c>conferencia_em</c> da linha do aparelho autenticado. Nao muda push nem pull.
/// </summary>
public class ConferenciaDoAparelho(EasyStockDbContext db, ResumoDoSincronismo resumo, TimeProvider relogio)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ResultadoDaConferencia> ConferirAsync(
        MobileDevice device, IEnumerable<ResumoDoTipo> doAparelho, CancellationToken ct)
    {
        var doServidor = (await resumo.CalcularAsync(device.EmpresaId, device.LojaId, ct))
            .ToDictionary(r => r.Tipo, StringComparer.Ordinal);

        var conferidos = new Dictionary<string, TipoConferido>(StringComparer.Ordinal);
        var ignorados = new List<string>();
        foreach (var a in doAparelho)
        {
            if (a.Tipo is null || !doServidor.TryGetValue(a.Tipo, out var s)) { ignorados.Add(a.Tipo ?? ""); continue; }
            conferidos[a.Tipo] = new TipoConferido(a.Tipo, a.Contagem, s.Contagem,
                a.Contagem == s.Contagem && string.Equals(a.Resumo, s.Resumo, StringComparison.OrdinalIgnoreCase));
        }

        var resultado = new ResultadoDaConferencia([.. conferidos.Values], ignorados);
        var json = JsonSerializer.Serialize(resultado, Json);
        var quando = relogio.GetUtcNow().UtcDateTime;
        var id = device.Id;
        await db.Set<MobileDevice>().Where(d => d.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.Conferencia, json)
            .SetProperty(d => d.ConferenciaEm, quando), ct);
        return resultado;
    }

    /// <summary>True/false quando a ultima conferencia gravada tem tipos; nulo se nunca conferiu ou o json nao le.</summary>
    public static bool? TodosIguais(string? conferenciaJson)
    {
        if (string.IsNullOrWhiteSpace(conferenciaJson)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<ResultadoDaConferencia>(conferenciaJson, Json);
            return r is { Tipos.Count: > 0 } ? r.Tipos.All(t => t.Igual) : null;
        }
        catch (JsonException) { return null; }
    }
}
