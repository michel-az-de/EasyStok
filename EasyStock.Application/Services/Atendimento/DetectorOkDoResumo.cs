namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3449: o cliente só confirma o resumo com um ok claro. Vale a frase inteira feita de palavras de confirmação
/// ("ok, pode mandar", "tá ótimo", "sim") ou o joinha; qualquer outra palavra (negação, troca, dúvida, cumprimento)
/// mantém a conversa no resumo. Cortesia pura ("obrigada", "🙏") não conta como resposta: é pulada.
/// </summary>
public static class DetectorOkDoResumo
{
    private const string Joinha = "\U0001F44D";

    private static readonly HashSet<string> PalavrasDeOk =
    [
        "ok", "sim", "pode", "mandar", "manda", "mande", "fechado", "isso", "certo", "confirmo", "ta", "otimo", "bom", "perfeito", "beleza", "bora",
    ];

    private static readonly HashSet<string> PalavrasDeCortesia =
        ["obrigado", "obrigada", "brigado", "brigada", "valeu", "grato", "grata"];

    private static readonly string[] EmojisDeCortesia = ["\U0001F64F", "❤", "\U0001F60A", "\U0001F44F"];

    /// <summary>
    /// Respostas do cliente depois do resumo, em ordem cronológica. Vale a última que não é cortesia pura, e só se for ok.
    /// </summary>
    public static bool EhConfirmacao(IEnumerable<string?> respostasEmOrdem)
    {
        foreach (var texto in respostasEmOrdem.Reverse())
            if (!EhCortesiaPura(texto)) return EhOk(texto);
        return false;
    }

    public static bool EhOk(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return false;
        var normalizado = DetectorDesistenciaPedido.Normalizar(texto);
        if (normalizado.Length == 0) return texto.Contains(Joinha);
        return normalizado.Split(' ').All(PalavrasDeOk.Contains);
    }

    private static bool EhCortesiaPura(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return false;
        var normalizado = DetectorDesistenciaPedido.Normalizar(texto);
        if (normalizado.Length == 0) return EmojisDeCortesia.Any(emoji => texto.Contains(emoji)) && !EhOk(texto);
        return normalizado.Split(' ').All(PalavrasDeCortesia.Contains);
    }
}
