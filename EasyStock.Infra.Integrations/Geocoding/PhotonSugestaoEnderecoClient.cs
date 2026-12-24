using System.Net.Http.Json;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Integrations.Cep;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Integrations.Geocoding;

/// <summary>
/// Sugestão de endereço (#4043): texto no <see href="https://photon.komoot.io/">Photon</see> (dados do
/// OpenStreetMap, sem chave) e CEP no ViaCEP. Só o que foi achado fica em cache; o texto digitado
/// não vai para o log.
/// </summary>
public sealed class PhotonSugestaoEnderecoClient(
    HttpClient http,
    ViaCepLookupClient viaCep,
    IMemoryCache cache,
    ILogger<PhotonSugestaoEnderecoClient> logger) : ISugestaoEnderecoClient
{
    private const string Brasil = "-73.99,-33.75,-34.79,5.27";
    private static readonly TimeSpan Validade = TimeSpan.FromMinutes(10);

    public async Task<SugestoesDeEndereco> PorCepAsync(string cep, CancellationToken ct = default)
    {
        var chave = ("sugestao-cep", cep);
        if (cache.TryGetValue(chave, out SugestoesDeEndereco? guardado))
            return guardado!;

        var (achado, indisponivel) = await viaCep.ConsultarAsync(cep, ct);
        if (achado is null)
            return indisponivel ? SugestoesDeEndereco.ForaDoAr : SugestoesDeEndereco.Nada;

        var sugestao = new SugestaoEndereco(
            Limpo(achado.Logradouro), null, Limpo(achado.Bairro), Limpo(achado.Cidade), Limpo(achado.Uf), cep, null, null);
        return cache.Set(chave, new SugestoesDeEndereco([sugestao]), Validade);
    }

    public async Task<SugestoesDeEndereco> PorTextoAsync(
        string texto, (double Lat, double Lng)? perto, CancellationToken ct = default)
    {
        var normalizado = string.Join(' ', texto.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var chave = ("sugestao-texto", normalizado,
            perto is { } p ? (Math.Round(p.Lat, 2), Math.Round(p.Lng, 2)) : ((double, double)?)null);
        if (cache.TryGetValue(chave, out SugestoesDeEndereco? guardado))
            return guardado!;

        var achados = await ConsultarAsync(Url(texto, perto), ct);
        if (achados.Itens.Count > 0)
            cache.Set(chave, achados, Validade);
        return achados;
    }

    private static string Url(string texto, (double Lat, double Lng)? perto)
    {
        var url = $"api/?q={Uri.EscapeDataString(texto)}&limit=6&layer=street&layer=house&bbox={Brasil}";
        return perto is { } p
            ? url + FormattableString.Invariant($"&lat={p.Lat}&lon={p.Lng}&zoom=12&location_bias_scale=0.4")
            : url;
    }

    private async Task<SugestoesDeEndereco> ConsultarAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogDebug("Photon retornou {Status}", (int)resp.StatusCode);
                return SugestoesDeEndereco.ForaDoAr;
            }

            var corpo = await resp.Content.ReadFromJsonAsync<Resposta>(ct);
            return new([.. (corpo?.Features ?? [])
                .Select(Mapear)
                .OfType<SugestaoEndereco>()
                .DistinctBy(s => (s.Logradouro, s.Numero, s.Bairro, s.Cidade, s.Cep))]);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Só o tipo: a mensagem da exceção pode trazer a URL com o texto digitado.
            logger.LogDebug("Photon falhou: {Excecao}", ex.GetType().Name);
            return SugestoesDeEndereco.ForaDoAr;
        }
    }

    private static SugestaoEndereco? Mapear(Feature feature)
    {
        if (feature.Properties is not { CountryCode: "BR" } p)
            return null;

        var logradouro = Limpo(p.Street) ?? (p.Type == "street" ? Limpo(p.Name) : null);
        if (logradouro is null)
            return null;

        var ponto = feature.Geometry?.Coordinates is { Length: >= 2 } c ? c : null;
        var cep = EnderecoBr.NormalizarCep(p.Postcode);
        return new SugestaoEndereco(
            logradouro,
            Limpo(p.HouseNumber),
            Limpo(p.District) ?? Limpo(p.Locality),
            Limpo(p.City),
            UfPorEstado.Sigla(p.State),
            cep.Length == 8 ? cep : null,
            ponto?[1],
            ponto?[0]);
    }

    private static string? Limpo(string? valor) => string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();

    private sealed record Resposta(Feature[]? Features);

    private sealed record Feature(Geometria? Geometry, Propriedades? Properties);

    private sealed record Geometria(double[]? Coordinates);

    private sealed record Propriedades(
        string? CountryCode, string? Type, string? Name, string? Street, string? HouseNumber,
        string? District, string? Locality, string? City, string? State, string? Postcode);
}
