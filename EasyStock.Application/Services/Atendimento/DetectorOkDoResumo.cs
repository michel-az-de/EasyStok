namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3449: o cliente confirma o resumo do pedido quando há um ok claro e nenhum pedido de mudança depois dele.
/// Ok é a mensagem que começa por uma expressão de confirmação (ou é só emoji de aprovação), sem pergunta nem
/// ressalva ("mas", "porém", "só que", "não"). Mensagens neutras depois do ok ("Pix", "obrigada", emoji) não atrapalham.
/// </summary>
public static class DetectorOkDoResumo
{
    private static readonly string[][] ExpressoesDeOk =
    [
        ["ok"], ["okay"], ["okk"], ["sim"], ["s"], ["pode", "ser"], ["pode", "sim"], ["pode", "mandar"], ["manda"], ["mande"],
        ["fechado"], ["fechou"], ["isso"], ["certo"], ["certinho"], ["ta", "certo"], ["ta", "bom"], ["ta", "otimo"], ["tudo", "certo"],
        ["perfeito"], ["beleza"], ["blz"], ["show"], ["bora"], ["confirmo"], ["confirmado"], ["correto"], ["exato"],
    ];

    // Só a mensagem inteira "pode" conta; "pode cancelar" não.
    private static readonly string[] ExpressaoExataDeOk = ["pode"];

    private static readonly string[] RessalvasDeOk = ["nao", "mas", "porem"];
    private static readonly string[] SequenciasDeRessalvaDeOk = ["so que"];

    private static readonly string[] PalavrasDeMudanca =
        ["nao", "troca", "trocar", "muda", "mudar", "tira", "tirar", "acrescenta", "acrescente", "acrescentar", "outro", "outra", "cancela", "cancele", "cancelar"];

    private static readonly string[] EmojisDeAprovacao = ["\U0001F44D", "\U0001F44C", "✅", "\U0001F64F", "❤", "\U0001F60D"];

    /// <summary>
    /// Respostas do cliente depois do resumo, em ordem cronológica. Vale se existe um ok e nenhuma resposta depois
    /// do último ok pede mudança ou recusa.
    /// </summary>
    public static bool HaConfirmacao(IReadOnlyList<string?> respostasEmOrdem)
    {
        var ultimoOk = -1;
        for (var i = 0; i < respostasEmOrdem.Count; i++)
            if (EhOk(respostasEmOrdem[i])) ultimoOk = i;
        return ultimoOk >= 0 && !respostasEmOrdem.Skip(ultimoOk + 1).Any(PedeMudanca);
    }

    public static bool EhOk(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto) || texto.Contains('?')) return false;
        var normalizado = DetectorDesistenciaPedido.Normalizar(texto);
        if (normalizado.Length == 0) return EmojisDeAprovacao.Any(texto.Contains);
        if (TemRessalva(normalizado)) return false;
        var tokens = normalizado.Split(' ');
        return tokens.SequenceEqual(ExpressaoExataDeOk) || ExpressoesDeOk.Any(expressao => ComecaCom(tokens, expressao));
    }

    public static bool PedeMudanca(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return false;
        var normalizado = DetectorDesistenciaPedido.Normalizar(texto);
        return normalizado.Split(' ').Any(PalavrasDeMudanca.Contains) || DetectorDesistenciaPedido.EhDesistencia(texto);
    }

    private static bool TemRessalva(string normalizado)
    {
        var padronizado = $" {normalizado} ";
        return RessalvasDeOk.Any(palavra => padronizado.Contains($" {palavra} "))
            || SequenciasDeRessalvaDeOk.Any(sequencia => padronizado.Contains($" {sequencia} "));
    }

    private static bool ComecaCom(string[] tokens, string[] expressao) =>
        tokens.Length >= expressao.Length && tokens.Take(expressao.Length).SequenceEqual(expressao);
}
