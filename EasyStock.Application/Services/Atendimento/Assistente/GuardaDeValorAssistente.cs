using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EasyStock.Application.Services.Atendimento.Assistente;

/// <summary>
/// #3900: a assistente só pode dizer valor em reais que veio do cardápio ou do retorno de uma ferramenta; ela não soma nem calcula.
/// Funções puras, sem estado. O avaliador do eval tem leitura própria e independente desta (de propósito).
/// </summary>
public static partial class GuardaDeValorAssistente
{
    private static readonly string[] NomesDeValor = ["preco", "subtotal", "frete", "total", "valor", "sinal", "restante"];

    [GeneratedRegex(@"R\$\s*(\d{1,3}(?:\.\d{3})+|\d+)(?:,(\d{1,2}))?|(\d{1,3}(?:\.\d{3})+|\d+)(?:,(\d{1,2}))?\s*rea(?:is|l)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReaisEscritos();

    /// <summary>Todo valor escrito com "R$" ou seguido de "reais" no texto, na ordem em que aparece. Número solto não é lido como valor.</summary>
    public static IReadOnlyList<decimal> ValoresDitos(string texto)
    {
        if (string.IsNullOrEmpty(texto)) return [];

        return [.. ReaisEscritos().Matches(texto).Select(m =>
        {
            var (inteiro, centavos) = m.Groups[1].Success ? (m.Groups[1], m.Groups[2]) : (m.Groups[3], m.Groups[4]);
            return decimal.Parse(inteiro.Value.Replace(".", "") + (centavos.Success ? "." + centavos.Value : ""),
                NumberStyles.Number, CultureInfo.InvariantCulture);
        })];
    }

    /// <summary>Os números das propriedades de preço, subtotal, frete, total, valor, sinal e restante do retorno de uma ferramenta, em qualquer profundidade.</summary>
    public static IReadOnlyList<decimal> ValoresDeResultado(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            var valores = new List<decimal>();
            Percorrer(doc.RootElement, nomeDaPropriedade: null, valores);
            return valores;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Os valores ditos na resposta que não estão em <paramref name="conhecidos"/> (15 é igual a 15,00).</summary>
    public static IReadOnlyList<decimal> ValoresSemOrigem(string resposta, IReadOnlyCollection<decimal> conhecidos) =>
        [.. ValoresDitos(resposta).Where(v => !conhecidos.Contains(v))];

    private static void Percorrer(JsonElement elemento, string? nomeDaPropriedade, List<decimal> valores)
    {
        switch (elemento.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var propriedade in elemento.EnumerateObject())
                    Percorrer(propriedade.Value, propriedade.Name, valores);
                break;
            case JsonValueKind.Array:
                foreach (var item in elemento.EnumerateArray())
                    Percorrer(item, nomeDaPropriedade, valores);
                break;
            case JsonValueKind.Number when EhNomeDeValor(nomeDaPropriedade) && elemento.TryGetDecimal(out var numero):
                valores.Add(numero);
                break;
            case JsonValueKind.String when EhNomeDeValor(nomeDaPropriedade) && LerTextoNumerico(elemento.GetString()) is { } texto:
                valores.Add(texto);
                break;
        }
    }

    private static bool EhNomeDeValor(string? nome) =>
        nome is not null && NomesDeValor.Any(n => nome.Contains(n, StringComparison.OrdinalIgnoreCase));

    private static decimal? LerTextoNumerico(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;

        var normalizado = texto.Contains(',') ? texto.Replace(".", "").Replace(',', '.') : texto;
        return decimal.TryParse(normalizado, NumberStyles.Number, CultureInfo.InvariantCulture, out var valor) ? valor : null;
    }
}
