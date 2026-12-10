using System.Text.RegularExpressions;

namespace EasyStock.Application.Services.Atendimento;

public enum SituacaoResumo { SemConfirmacao, Confirmado, PediuMudanca }

/// <summary>
/// #3449: o cliente confirma o resumo do pedido quando há um ok claro e nenhum pedido de mudança depois dele.
/// Ok é a mensagem que começa por uma expressão de confirmação (ou é só emoji de aprovação), sem pergunta nem
/// ressalva ("mas", "porém", "só que", "não") nem pedido de mudança. Mensagens neutras depois do ok ("Pix", "obrigada") não atrapalham.
/// </summary>
public static class DetectorOkDoResumo
{
    private static readonly string[][] ExpressoesDeOk =
    [
        ["ok"], ["okay"], ["okk"], ["sim"], ["s"], ["pode", "ser"], ["pode", "sim"], ["pode", "mandar"], ["pode", "enviar"], ["manda"], ["mande"],
        ["fechado"], ["fechou"], ["isso"], ["certo"], ["certinho"], ["ta", "certo"], ["ta", "bom"], ["ta", "otimo"], ["tudo", "certo"],
        ["perfeito"], ["beleza"], ["blz"], ["show"], ["bora"], ["confirmo"], ["confirmado"], ["correto"], ["exato"],
    ];

    // Só a mensagem inteira "pode" conta; "pode cancelar" não.
    private static readonly string[] ExpressaoExataDeOk = ["pode"];

    private static readonly string[] RessalvasDeOk = ["nao", "mas", "porem"];
    private static readonly string[] SequenciasDeRessalvaDeOk = ["so que"];

    // Verbos de mudança só contam com o item ou pedido em seguida ("troca a lasanha", não "troca").
    private static readonly string[] VerbosDeMudanca =
    [
        "troca", "trocar", "muda", "mudar", "tira", "tirar", "acrescenta", "acrescente", "acrescentar", "adiciona", "adicionar",
        "coloca", "colocar", "poe", "bota", "botar", "inclui", "incluir",
    ];

    private static readonly string[] VerbosDeCancelamento = ["cancela", "cancele", "cancelar"];

    // "sem problema" é concordância, não ingrediente retirado.
    private static readonly string[] ComplementosDeSemQueNaoMudam = ["problema", "problemas", "pressa", "stress", "troco"];

    // Verbo de mudança seguido de forma de pagamento ("coloca no pix") é escolha de pagamento, não item.
    private static readonly string[] FormasDePagamento = ["pix", "cartao", "debito", "credito", "dinheiro"];
    private static readonly string[] PreposicoesDePagamento = ["no", "na", "em", "pelo", "pela"];

    private static readonly string[] EmojisDeAprovacao = ["\U0001F44D", "\U0001F44C", "✅", "\U0001F60D"];

    // "não" só recusa quando abre a mensagem seguido de vírgula, "quero" ou fim; "Pix não, cartão" não conta.
    private static readonly Regex RecusaNoInicio = new(@"^\s*n[ãa]o(\s+quero\b|\s*,|\s*$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Exceções são respostas à pergunta do bot (talher, troco, nota...), não ingrediente: "não precisa de talher" não pede mudança.
    private const string Excecoes = @"mais\s+nada|talher(es)?|troco(s)?|notas?|sacolas?|guardanapos?|canudos?|nada|embalagem(ns)?|cpf|garfos?|colher(es)?";

    // Depois do ok, a mensagem só é neutra se TODAS as palavras estiverem neste vocabulário fechado (já normalizado: sem acento,
    // minúsculo). Qualquer outra palavra ("quero", "coca", "2", "e") pede mudança. Os pedidos de mudança rodam antes.
    // "nao" não está aqui: só entra no resto como cortesia reconhecida (ver SemCortesiaDeNao).
    private static readonly HashSet<string> VocabularioDeOk = new(
        ExpressoesDeOk.SelectMany(expressao => expressao).Concat(
        [
            "envia", "link", "o", "a", "combinado", "bem",
            "pix", "cartao", "credito", "debito", "dinheiro", "no", "na", "pelo", "pela", "vou", "pagar", "pago", "troco",
            "obrigado", "obrigada", "obg", "brigado", "brigada", "valeu", "vlw", "precisa", "de", "do", "da", "das", "dos", "nada",
            "nem", "sem", "talher", "talheres", "guardanapo", "guardanapos", "canudo", "canudos", "sacola", "sacolas", "nota", "notas",
            "cpf", "embalagem", "embalagens", "garfo", "garfos", "colher", "colheres",
        ]));

    // "não, obrigada", "não precisa" e "nada não" são cortesia: o "não" delas não recusa nada. Qualquer outro "não" recusa.
    private static readonly string[] CortesiasDeNao = ["obrigada", "obrigado", "brigada", "brigado", "obg", "valeu", "vlw"];

    // Saudação e "mais nada" são neutros como expressão inteira, antes de contar palavras: "e uma ótima noite", "boa tarde", "pra vocês".
    private static readonly Regex SaudacaoNeutra = new(@"\b(e )?(um |uma )?(boa|bom|otima|otimo) (noite|dia|tarde|semana)\b|\b(pra|para) voces\b|\bmais nada\b", RegexOptions.CultureInvariant);

    // "não precisa de cebola" recusa um item; "não precisa de talher" é só resposta à pergunta do bot.
    private static readonly Regex RecusaDeItem = new($@"^\s*n[ãa]o\s+precisa\s+(de|da|do|das|dos)\s+(?!({Excecoes})\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Respostas do cliente depois do último resumo, em ordem cronológica. Vale o último resumo: qualquer pedido de
    /// mudança depois dele exige um resumo novo, e um "sim" posterior não libera o link.
    /// </summary>
    public static SituacaoResumo Situacao(IReadOnlyList<string?> respostasEmOrdem)
    {
        var houveOk = false;
        foreach (var resposta in respostasEmOrdem)
        {
            if (PedeMudancaDepoisDe(resposta, houveOk)) return SituacaoResumo.PediuMudanca;
            houveOk |= EhOk(resposta);
        }
        return houveOk ? SituacaoResumo.Confirmado : SituacaoResumo.SemConfirmacao;
    }

    private static bool PedeMudancaDepoisDe(string? resposta, bool houveOk)
    {
        if (!houveOk || resposta is null) return PedeMudanca(resposta);
        // Depois do ok, o resto é neutro só com vocabulário de ok; qualquer "não" que não seja cortesia recusa.
        return PedeMudancaDePalavras(resposta) || !SoVocabularioDeOk(SemCortesiaDeNao(Palavras(resposta)));
    }

    private static string[] SemCortesiaDeNao(string[] palavras) =>
        palavras.Where((palavra, i) => !(palavra == "nao" && EhCortesiaDeNao(palavras, i))).ToArray();

    private static bool EhCortesiaDeNao(string[] palavras, int i) =>
        (i + 1 < palavras.Length && (CortesiasDeNao.Contains(palavras[i + 1]) || (palavras[i + 1] == "precisa" && PrecisaDeCortesia(palavras, i + 2))))
        || (i > 0 && palavras[i - 1] == "nada" && i == palavras.Length - 1);

    // "não precisa" é cortesia no fim da frase, antes de "de/da/do" (o complemento) ou de agradecimento; "não precisa mandar" recusa.
    private static bool PrecisaDeCortesia(string[] palavras, int j) =>
        j == palavras.Length || (j < palavras.Length && (palavras[j] is "de" or "da" or "do" || CortesiasDeNao.Contains(palavras[j])));

    private static bool SoVocabularioDeOk(string[] palavras) =>
        Enumerable.Range(0, palavras.Length).All(i => PalavraNeutra(palavras, i));

    private static bool PalavraNeutra(string[] palavras, int i) =>
        VocabularioDeOk.Contains(palavras[i])
        || (i > 0 && palavras[i - 1] == "sem" && ComplementosDeSemQueNaoMudam.Contains(palavras[i]))
        || (VerbosDeMudanca.Contains(palavras[i]) && i + 1 < palavras.Length && FormaDePagamentoEm(palavras, i + 1));

    private static string[] Palavras(string texto) =>
        SaudacaoNeutra.Replace(DetectorDesistenciaPedido.Normalizar(texto), " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static bool EhOk(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto) || texto.Contains('?') || PedeMudanca(texto)) return false;
        var normalizado = DetectorDesistenciaPedido.Normalizar(texto);
        if (normalizado.Length == 0) return EmojisDeAprovacao.Any(texto.Contains);
        if (TemRessalva(normalizado)) return false;
        var tokens = normalizado.Split(' ');
        return tokens.SequenceEqual(ExpressaoExataDeOk) || ExpressoesDeOk.Any(expressao => ComecaCom(tokens, expressao));
    }

    public static bool PedeMudanca(string? texto) =>
        !string.IsNullOrWhiteSpace(texto) && !texto.Contains('?')
        && (RecusaNoInicio.IsMatch(texto) || PedeMudancaDePalavras(texto));

    // Regras por palavra ("troca", "tira", "e uma coca"...). Depois do ok, rodam antes do vocabulário fechado.
    private static bool PedeMudancaDePalavras(string texto)
    {
        var tokens = Palavras(texto);
        return RecusaDeItem.IsMatch(texto)
            || DetectorDesistenciaPedido.EhDesistencia(texto)
            || tokens.Any(VerbosDeCancelamento.Contains)
            || VerboDeMudancaComItem(tokens)
            || SeguidoDe(tokens, ["por"], proximo => proximo is "um" or "uma" or "mais")
            || TemMaisUmOuUma(tokens)
            || AcrescentaItemComE(tokens)
            || SeguidoDe(tokens, ["sem"], proximo => !ComplementosDeSemQueNaoMudam.Contains(proximo))
            || SeguidoDe(tokens, ["quero"], proximo => proximo is "outro" or "outra");
    }

    private static bool SeguidoDe(string[] tokens, string[] palavras, Func<string, bool> proximo) =>
        tokens.Zip(tokens.Skip(1)).Any(par => palavras.Contains(par.First) && proximo(par.Second));

    private static bool VerboDeMudancaComItem(string[] tokens) =>
        tokens.Where((palavra, i) => VerbosDeMudanca.Contains(palavra) && i + 1 < tokens.Length && !FormaDePagamentoEm(tokens, i + 1))
            .Any();

    private static bool FormaDePagamentoEm(string[] tokens, int i) =>
        FormasDePagamento.Contains(tokens[i])
        || (i + 1 < tokens.Length && PreposicoesDePagamento.Contains(tokens[i]) && FormasDePagamento.Contains(tokens[i + 1]));

    // "mais uma vez" é repetição, não item extra.
    private static bool TemMaisUmOuUma(string[] tokens) =>
        tokens.Where((palavra, i) => palavra == "mais" && i + 1 < tokens.Length && (tokens[i + 1] is "um" or "uma")
            && (i + 2 >= tokens.Length || tokens[i + 2] != "vez")).Any();

    // "e uma coca" acrescenta item; a saudação já saiu das palavras.
    private static bool AcrescentaItemComE(string[] tokens) =>
        tokens.Zip(tokens.Skip(1)).Any(par => par.First == "e" && par.Second is "um" or "uma" or "mais");

    private static bool TemRessalva(string normalizado)
    {
        var padronizado = $" {normalizado} ";
        return RessalvasDeOk.Any(palavra => padronizado.Contains($" {palavra} "))
            || SequenciasDeRessalvaDeOk.Any(sequencia => padronizado.Contains($" {sequencia} "));
    }

    private static bool ComecaCom(string[] tokens, string[] expressao) =>
        tokens.Length >= expressao.Length && tokens.Take(expressao.Length).SequenceEqual(expressao);
}
