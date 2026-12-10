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

    // "não, obrigada" e "não precisa de <exceção> [nem <exceção>]" são a cortesia que responde ao bot; o resto precisa ser só agradecimento.
    private static readonly Regex CortesiaDeRecusa = new($@"^\s*n[ãa]o\s*,?\s*(obrigad[ao]|valeu|precisa(\s+(de|da|do|das|dos)\s+({Excecoes})(\s+nem\s+({Excecoes}))*)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SoAgradecimento = new(@"^[\s,.!?;:]*((obrigad[ao]s?|brigad[ao]s?|valeu|t[aá] bom|ok)[\s,.!?;:]*)*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Resto depois da cortesia: só pontuação ou emoji, "nada não" ou agradecimento. Ok, liberação e forma de pagamento também contam.
    private static readonly Regex SemPalavras = new(@"^[^\p{L}]*$", RegexOptions.CultureInvariant);
    private static readonly Regex NadaNao = new(@"^[\s,.!?]*n[ãa]o[\s,.!?]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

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
        var cortesia = CortesiaDeRecusa.Match(resposta);
        return cortesia.Success ? !RestoNeutro(resposta[cortesia.Length..]) : PedeMudanca(resposta);
    }

    // Qualquer resto que não seja neutro pede mudança: "não precisa de mais nada além de uma coca" não passa.
    private static bool RestoNeutro(string resto) =>
        SemPalavras.IsMatch(resto) || NadaNao.IsMatch(resto) || SoAgradecimento.IsMatch(resto)
        || (!PedeMudanca(resto) && (EhOk(resto) || DetectorDesistenciaPedido.Normalizar(resto).Split(' ').Any(FormasDePagamento.Contains)));

    public static bool EhOk(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto) || texto.Contains('?') || PedeMudanca(texto)) return false;
        var normalizado = DetectorDesistenciaPedido.Normalizar(texto);
        if (normalizado.Length == 0) return EmojisDeAprovacao.Any(texto.Contains);
        if (TemRessalva(normalizado)) return false;
        var tokens = normalizado.Split(' ');
        return tokens.SequenceEqual(ExpressaoExataDeOk) || ExpressoesDeOk.Any(expressao => ComecaCom(tokens, expressao));
    }

    public static bool PedeMudanca(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto) || texto.Contains('?')) return false;
        var normalizado = DetectorDesistenciaPedido.Normalizar(texto);
        var tokens = normalizado.Split(' ');
        return RecusaNoInicio.IsMatch(texto)
            || RecusaDeItem.IsMatch(texto)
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

    // "e uma coca" acrescenta item; "e uma ótima noite", "e um bom dia" são saudação.
    private static bool AcrescentaItemComE(string[] tokens) =>
        Enumerable.Range(0, tokens.Length - 1).Any(i => tokens[i] == "e" && (tokens[i + 1] is "um" or "uma" or "mais") && !Saudacao(tokens, i + 2));

    private static bool Saudacao(string[] tokens, int i) =>
        i < tokens.Length && (tokens[i] is "otima" or "otimo" or "bom" or "boa") && tokens.Any(palavra => palavra is "noite" or "dia" or "tarde");

    private static bool TemRessalva(string normalizado)
    {
        var padronizado = $" {normalizado} ";
        return RessalvasDeOk.Any(palavra => padronizado.Contains($" {palavra} "))
            || SequenciasDeRessalvaDeOk.Any(sequencia => padronizado.Contains($" {sequencia} "));
    }

    private static bool ComecaCom(string[] tokens, string[] expressao) =>
        tokens.Length >= expressao.Length && tokens.Take(expressao.Length).SequenceEqual(expressao);
}
