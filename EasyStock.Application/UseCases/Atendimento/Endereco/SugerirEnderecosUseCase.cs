using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Atendimento.Endereco;

public sealed record SugerirEnderecosInput(Guid EmpresaId, string? Texto);

/// <summary><see cref="Origem"/>: <c>cep</c> ou <c>busca</c>.</summary>
public sealed record SugestaoEnderecoResult(
    string? Logradouro,
    string? Numero,
    string? Bairro,
    string? Cidade,
    string? Estado,
    string? Cep,
    double? Lat,
    double? Lng,
    string Origem);

/// <summary>
/// #4043: o operador digita um CEP ou o nome da rua e recebe até 6 sugestões, puxadas para perto da
/// cozinha da loja quando ela tem coordenada. Não valida área nem cobra frete: isso é do
/// <see cref="ValidarEnderecoUseCase"/>.
/// </summary>
public sealed class SugerirEnderecosUseCase(
    IStorefrontRepository storefrontRepository,
    ISugestaoEnderecoClient sugestoes)
{
    private const int MinimoDeCaracteres = 3;
    private const int MaximoDeCaracteres = 120;
    private const int MaximoDeSugestoes = 6;

    public async Task<IReadOnlyList<SugestaoEnderecoResult>> ExecuteAsync(
        SugerirEnderecosInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        UseCaseGuards.EnsureEmpresaId(input.EmpresaId);

        var texto = input.Texto?.Trim() ?? string.Empty;
        if (EhCep(texto))
            return await PorCepAsync(input.EmpresaId, EnderecoBr.NormalizarCep(texto), ct);

        if (texto.Length < MinimoDeCaracteres)
            return [];

        if (texto.Length > MaximoDeCaracteres)
            texto = texto[..MaximoDeCaracteres];

        var achados = await sugestoes.PorTextoAsync(texto, await CozinhaAsync(input.EmpresaId, ct), ct);
        return [.. achados.Take(MaximoDeSugestoes).Select(s => Resultado(s, "busca"))];
    }

    private static bool EhCep(string texto) =>
        texto.All(c => char.IsAsciiDigit(c) || c is '-' or '.' || char.IsWhiteSpace(c))
        && EnderecoBr.CepValido(texto);

    /// <summary>O CEP não traz coordenada: ela vem, se der, da busca pela rua na mesma cidade.</summary>
    private async Task<IReadOnlyList<SugestaoEnderecoResult>> PorCepAsync(Guid empresaId, string cep, CancellationToken ct)
    {
        if (await sugestoes.PorCepAsync(cep, ct) is not { } achado)
            return [];

        if (achado.Logradouro is not null && achado.Cidade is not null)
        {
            var naRua = await sugestoes.PorTextoAsync(
                $"{achado.Logradouro}, {achado.Cidade}", await CozinhaAsync(empresaId, ct), ct);
            if (naRua.Count > 0 && MesmaCidade(naRua[0].Cidade, achado.Cidade))
                achado = achado with { Lat = naRua[0].Lat, Lng = naRua[0].Lng };
        }

        return [Resultado(achado, "cep")];
    }

    private static bool MesmaCidade(string? a, string b) =>
        EnderecoBr.NormalizarBairro(a) == EnderecoBr.NormalizarBairro(b);

    private async Task<(double Lat, double Lng)?> CozinhaAsync(Guid empresaId, CancellationToken ct) =>
        await storefrontRepository.GetByEmpresaAsync(empresaId, ct) is { CozinhaLat: { } lat, CozinhaLng: { } lng }
            ? (lat, lng)
            : null;

    private static SugestaoEnderecoResult Resultado(SugestaoEndereco s, string origem) =>
        new(s.Logradouro, s.Numero, s.Bairro, s.Cidade, s.Uf, s.Cep, s.Lat, s.Lng, origem);
}
