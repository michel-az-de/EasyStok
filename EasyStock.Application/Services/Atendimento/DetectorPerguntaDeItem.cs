using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3449: o cliente pergunta de um prato pelo nome ("como é o ravioli?", "tem foto da lasanha?"). Devolve o id do item só
/// quando a última mensagem é curiosidade sobre o prato e exatamente um item do cardápio casa. Queixa ou pedido
/// ("a lasanha veio fria?", "quero 2 lasanhas") não dispara: quem reclama ou pede não precisa de foto. Nome ambíguo não dispara.
/// Casa por palavra, sem caixa, acento e com plural simples (s final). Nome parcial casa só pela primeira palavra
/// significativa ("lasanha" em "Lasanha quatro queijos"); palavra comum ("casa", "queijo") nunca identifica o prato.
/// </summary>
public static partial class DetectorPerguntaDeItem
{
    private static readonly HashSet<string> Comuns =
    [
        "como", "tem", "foto", "fotos", "qual", "quero", "mostra", "pelo", "pela", "mais", "meio", "tipo", "prato", "para", "bom", "boa",
        "casa", "queijo", "molho", "frango", "carne", "tradicional", "especial", "da", "de", "do", "com", "sem",
    ];

    public static Guid? Encontrar(string? texto, IEnumerable<(Guid Id, string Nome)> itens)
    {
        if (string.IsNullOrWhiteSpace(texto) || !EhPergunta(texto)) return null;

        var palavras = Palavras(texto);
        var mensagem = $" {string.Join(' ', palavras)} ";
        var candidatos = itens.Select(i => (i.Id, Palavras: Palavras(i.Nome))).Where(c => c.Palavras.Length > 0).ToList();

        // Nome completo tem prioridade sobre palavra solta; entre completos, o mais longo.
        var completos = candidatos.Where(c => mensagem.Contains($" {string.Join(' ', c.Palavras)} ", StringComparison.Ordinal)).ToList();
        if (completos.Count > 0) return Unico(completos);

        var parciais = candidatos.Where(c => PrimeiraSignificativa(c.Palavras) is { } chave && palavras.Contains(chave)).ToList();
        return parciais.Count == 1 ? parciais[0].Id : null;
    }

    private static Guid? Unico(List<(Guid Id, string[] Palavras)> casados)
    {
        var maior = casados.Max(c => c.Palavras.Length);
        var topo = casados.Where(c => c.Palavras.Length == maior).ToList();
        return topo.Count == 1 ? topo[0].Id : null;
    }

    private static string? PrimeiraSignificativa(string[] palavras) =>
        palavras.FirstOrDefault(p => p.Length >= 4 && !Comuns.Contains(p));

    /// <summary>Só a última mensagem conta: pergunta de curiosidade e sem queixa ou pedido. Texto puro, sem cardápio.</summary>
    public static bool EhPergunta(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return false;
        var semAcento = SemAcento(texto);
        return PadraoDePergunta().IsMatch(semAcento) && !PadraoDeQueixaOuPedido().IsMatch(semAcento);
    }

    // Curiosidade sobre o prato: "como é/são", "tem foto", "foto do/da/de", "o que vem/tem/leva", "vem com", "é de" (pergunta, com "?"),
    // "é bom", "como fica", "qual é", "mostra", "tamanho", "serve". "e de" sem "?" é conjunção: "o ravioli e de sobremesa o pudim".
    // O "?" sozinho não conta: "a lasanha veio fria?" é queixa.
    [GeneratedRegex(@"\bcomo (e|sao)\b|\btem foto|\bfotos? d|\bo que (vem|tem|leva)\b|\bvem com\b|\be de\b[^?]*\?|\be bom\b|\bcomo fica\b|\bqual e\b|\bmostra|\btamanho\b|\bserve\b|\bquanto (pesa|tem|mede)\b")]
    private static partial Regex PadraoDePergunta();

    // Queixa ou pedido: veio, chegou, faltou, frio, errado, "quero N", "me vê", pedido, "pode ser". Logística (frete, entrega,
    // preço, valor, taxa, horário, custa, quanto, com plural e flexão) não é curiosidade sobre o prato: "qual é o frete pro ravioli?" não dispara.
    [GeneratedRegex(@"\bveio\b|\bchegou\b|\bfaltou\b|\bfri(o|a)\b|\berrad(o|a)\b|\bquero (\d+|um|uma|dois|duas|tres|quatro)\b|\bme ve\b|\bpedido\b|\bpode ser\b|\bfretes?\b|\bentreg\w*|\bprecos?\b|\bvalor(es)?\b|\btaxas?\b|\bhorarios?\b|\bcusta\b|\bde quanto\b|\bdesconto\b")]
    private static partial Regex PadraoDeQueixaOuPedido();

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
