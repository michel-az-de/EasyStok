namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3449: o cliente só confirma o resumo com um ok claro. Vale a frase inteira feita de palavras de confirmação
/// ("ok, pode mandar", "tá ótimo", "sim") ou o joinha; qualquer outra palavra (negação, troca, dúvida, cumprimento)
/// mantém a conversa no resumo.
/// </summary>
public static class DetectorOkDoResumo
{
    private const string Joinha = "\U0001F44D";

    private static readonly HashSet<string> PalavrasDeOk =
    [
        "ok", "sim", "pode", "mandar", "manda", "mande", "fechado", "isso", "certo", "confirmo", "ta", "otimo", "bom", "perfeito", "beleza", "bora",
    ];

    public static bool EhOk(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return false;
        var normalizado = DetectorDesistenciaPedido.Normalizar(texto);
        if (normalizado.Length == 0) return texto.Contains(Joinha);
        return normalizado.Split(' ').All(PalavrasDeOk.Contains);
    }
}
