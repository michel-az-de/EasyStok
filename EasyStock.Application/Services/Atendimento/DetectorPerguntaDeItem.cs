using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3449: o cliente pergunta de um prato pelo nome ("como é o ravioli?", "tem foto da lasanha?"). Devolve o id do item só
/// quando a mensagem é pergunta ou curiosidade e exatamente um item casa. Pedido sem pergunta ("quero 2 lasanhas")
/// não dispara: quem pede não precisa de foto. Nome ambíguo (dois itens casam por uma palavra) não dispara.
/// Casa por palavra, sem caixa, acento e com plural simples (s final).
/// </summary>
public static partial class DetectorPerguntaDeItem
{
    private static readonly HashSet<string> Comuns =
        ["como", "tem", "foto", "fotos", "qual", "quero", "mostra", "pelo", "pela", "mais", "meio", "tipo", "prato", "para", "bom", "boa"];

    public static Guid? Encontrar(string? texto, IEnumerable<(Guid Id, string Nome)> itens)
    {
        if (string.IsNullOrWhiteSpace(texto) || !EhPergunta(texto)) return null;

        var palavras = Palavras(texto);
        var mensagem = $" {string.Join(' ', palavras)} ";
        var candidatos = itens.Select(i => (i.Id, Palavras: Palavras(i.Nome))).Where(c => c.Palavras.Length > 0).ToList();

        // Nome completo tem prioridade sobre palavra solta; entre completos, o mais longo.
        var completos = candidatos.Where(c => mensagem.Contains($" {string.Join(' ', c.Palavras)} ", StringComparison.Ordinal)).ToList();
        if (completos.Count > 0) return Unico(completos);

        var parciais = candidatos.Where(c => c.Palavras.Any(p => p.Length >= 4 && !Comuns.Contains(p) && palavras.Contains(p))).ToList();
        return parciais.Count == 1 ? parciais[0].Id : null;
    }

    private static Guid? Unico(List<(Guid Id, string[] Palavras)> casados)
    {
        var maior = casados.Max(c => c.Palavras.Length);
        var topo = casados.Where(c => c.Palavras.Length == maior).ToList();
        return topo.Count == 1 ? topo[0].Id : null;
    }

    private static bool EhPergunta(string texto) =>
        PadraoDePergunta().IsMatch(SemAcento(texto));

    // Pergunta ou curiosidade: "?", "como é", "tem foto", "foto do/da/de", "o que vem/tem", "é bom", "como fica", "qual é", "mostra".
    [GeneratedRegex(@"\?|\bcomo e\b|\btem foto|\bfotos? d|\bo que (vem|tem)\b|\be bom\b|\bcomo fica\b|\bqual e\b|\bmostra")]
    private static partial Regex PadraoDePergunta();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex Separador();

    private static string[] Palavras(string texto) =>
        Separador().Split(SemAcento(texto))
            .Where(p => p.Length > 0)
            .Select(p => p.Length > 3 && p.EndsWith('s') ? p[..^1] : p)
            .ToArray();

    private static string SemAcento(string texto) =>
        new string(texto.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .ToArray()).ToLowerInvariant();
}
