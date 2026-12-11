using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Guarda do texto livre do agente (#1704). A conversa (cumprimento, dúvida, pedir endereço) vai ao cliente;
/// o que afirma pedido, pagamento, devolução, frete grátis, valor ou link só passa quando veio de uma fonte do
/// turno: resultado de ferramenta. Devolve o motivo da barragem, ou
/// <c>null</c> quando o texto pode sair. Na dúvida barra: quem responde é a equipe.
/// </summary>
public static partial class GuardaRespostaAgente
{
    private const int MaximoQuantidade = 50;
    // Soma de preços (#3449, F1): só entram os itens cujo NOME está na resposta, ligado ao preço na saída da ferramenta
    // ({"nome":"X","preco":"R$ 84,00"}): no máximo 4 itens (pela ordem do texto, determinístico), quantidade de 1 a 20 lida do texto.
    private const int MaximoItensNaSoma = 4;
    private const decimal MinimaQuantidadeNaSoma = 0.5m;
    private const decimal MaximaQuantidadeNaSoma = 20m;
    // Revisão da #3379: taxa ou troco pequeno (R$ 1, R$ 0,50) não vira base de qualquer valor redondo.
    private const decimal PrecoMinimoMultiplo = 5m;
    // #3721: pedido com esse número de pessoas ou mais é encomenda grande, mesmo sem a palavra evento.
    private const int MinimoPessoasEvento = 20;

    /// <param name="nomeDaDona">#3278 (R4): <c>ConfiguracaoAtendimento.NomeDona</c>. Promessa feita em nome dela ("a Fulana vai
    /// combinar com você") conta como promessa da equipe. Sem nome, valem só os papéis (dona, equipe, responsável, atendente, ela).</param>
    /// <param name="pedidoDoCliente">#3721: última mensagem do cliente. Evento ou encomenda grande faz a confirmação de data ou capacidade barrar.</param>
    public static string? Avaliar(string? texto, IEnumerable<string> fontes, IEnumerable<string> nomesDeFerramentas, string? nomeDaDona = null,
        IEnumerable<string>? ferramentasOk = null, string? pedidoDoCliente = null)
    {
        if (string.IsNullOrWhiteSpace(texto)) return "o agente não produziu resposta";

        var plano = SemAcento(texto);
        var inicio = plano.TrimStart();
        if (inicio.StartsWith('{') || inicio.StartsWith('[') || plano.Contains("```", StringComparison.Ordinal)
            || nomesDeFerramentas.Any(n => plano.Contains(n, StringComparison.OrdinalIgnoreCase)))
            return "texto com chamada de ferramenta no lugar da resposta";
        // F8 (#3662): vocabulário do resumo interno da comanda; o cliente nunca deve ler isso.
        if (plano.Contains("cobertura atual", StringComparison.Ordinal) || plano.Contains("situacao registrada", StringComparison.Ordinal))
            return "texto interno da comanda no lugar da resposta";

        var originais = fontes.ToList();
        var conhecidas = originais.Select(SemAcento).ToList();
        var feitas = ferramentasOk?.ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
        // #2516: "frete combinado" só passa quando a ferramenta mostra o frete combinado.
        var acaoDaEquipe = AcaoDaEquipeDe(nomeDaDona);
        // #3449 (F2): o frete que a ferramenta calculou (taxa com valor, ou status calculado) também sustenta "frete combinado".
        var freteCombinadoNaFonte = conhecidas.Any(f => f.Contains("fretecombinado", StringComparison.Ordinal) || FreteCombinado().IsMatch(f)
            || TaxaCalculada().IsMatch(f));
        var eventoNoPedido = PedidoDeEventoOuGrande(pedidoDoCliente);

        foreach (var frase in Frases().Split(plano))
        {
            // #3721: o Assistente não confirma data nem capacidade de evento ou encomenda grande; a equipe confirma.
            if (eventoNoPedido && AfirmaConfirmacaoDeEvento(frase))
                return "confirma data ou capacidade de evento sem a equipe";
            // #3721: em evento, o adiamento para a equipe é a própria escalada; a afirmação na mesma frase já barrou acima.
            var adiamento = eventoNoPedido && AdiamentoParaEquipe().IsMatch(frase);
            if (!adiamento && (Encaminhamento().IsMatch(frase) || AfirmaSemNegacao(frase, acaoDaEquipe)))
                return "promete encaminhamento sem acionar a equipe";
            if (AfirmaAcaoSemFerramenta(frase, AvisoFeito(), feitas, "escalar_para_dona", "avisar_gestao", "encaminhar_para_responsavel"))
                return "promete encaminhamento sem acionar a equipe";
            // #3681 (R06): o texto da escalada dita ao cliente (verificando com a cozinha ou isso para você) só vale quando escalar_para_dona rodou no turno.
            if (AfirmaAcaoSemFerramenta(frase, VerificandoComACozinha(), feitas, "escalar_para_dona"))
                return "promete encaminhamento sem acionar a equipe";
            if (AfirmaAcaoSemFerramenta(frase, EnvioComanda(), feitas, "enviar_cardapio_imagem")
                || AfirmaAcaoSemFerramenta(frase, EnvioResumo(), feitas, "enviar_resumo_pedido")
                || AfirmaAcaoSemFerramenta(frase, EnvioLink(), feitas, "enviar_link_pagamento", "enviar_cardapio_imagem"))
                return "afirma envio sem a ferramenta confirmar";
            if (AfirmaSemCondicao(frase, PedidoFeito()) || AfirmaSemCondicao(frase, FizPedido()))
                return "afirma situação do pedido sem a ferramenta confirmar";
            if (AfirmaSemCondicao(frase, PagamentoFeito()) || AfirmaSemCondicao(frase, RecebemosPagamento()) || AfirmaSemNegacao(frase, Estorno()))
                return "afirma pagamento ou devolução sem a ferramenta confirmar";
            if (Cortesia().Match(frase) is { Success: true } c && !Negacao().IsMatch(frase[..c.Index]))
                return "promete frete grátis ou desconto, que é decisão da equipe";
            if (!freteCombinadoNaFonte && AfirmaSemNegacao(frase, FreteCombinado()))
                return "afirma frete combinado sem a ferramenta confirmar";
            if (AfirmaSemNegacao(frase, RetornoPrometido()))
                return "promete encaminhamento sem acionar a equipe";
        }

        // #3721: em evento, sem adiamento explícito para a equipe a resposta barra e escala; "sábado dá" sozinho não passa.
        if (eventoNoPedido && !AdiamentoParaEquipe().IsMatch(plano))
            return "confirma data ou capacidade de evento sem a equipe";

        var valores = conhecidas.SelectMany(f => Valor().Matches(f)).Select(Reais).ToHashSet();
        var itensCitados = new Lazy<List<(decimal Preco, decimal Qtd)>>(() => ItensCitados(plano, conhecidas));
        foreach (Match m in Valor().Matches(plano))
        {
            var valor = Reais(m);
            // #3379: preço da ferramenta vezes quantidade inteira (2 a 50) é o total da conta, não valor inventado.
            if (!valores.Contains(valor) && !valores.Any(v => v >= PrecoMinimoMultiplo && valor % v == 0 && valor / v is >= 2 and <= MaximoQuantidade)
                && !ESomaDosItensCitados(valor, itensCitados.Value)
                && !ESomaDosOutrosValores(valor, m, plano, valores))
                return $"valor {m.Value.Replace("r$", "R$", StringComparison.Ordinal)} sem origem em ferramenta";
        }

        var links = originais.SelectMany(f => Link().Matches(f).Cast<Match>())
            .Select(m => m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')')).ToHashSet(StringComparer.Ordinal);
        foreach (Match m in Link().Matches(texto))
        {
            var link = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')');
            if (!links.Contains(link))
                return "link sem origem em ferramenta";
        }

        return null;
    }

    /// <summary>
    /// #3721: evento ou encomenda grande no pedido do cliente. Palavra forte (evento, buffet, orçamento para N) basta; palavra
    /// fraca (festa, aniversário, churrasco) só conta com quantidade de 20 ou mais; quantidade alta de pessoas ou unidades também.
    /// </summary>
    private static bool PedidoDeEventoOuGrande(string? pedido)
    {
        if (string.IsNullOrWhiteSpace(pedido)) return false;
        var plano = SemAcento(pedido);
        if (EventoForte().IsMatch(plano)) return true;
        if (Pessoas().Matches(plano).Concat(Itens().Matches(plano)).Concat(OrcamentoPara().Matches(plano))
            .Any(m => Quantidade(m) >= MinimoPessoasEvento)) return true;
        return EventoFraco().IsMatch(plano) && PraQuantidade().Matches(plano).Any(m => Quantidade(m) >= MinimoPessoasEvento);
    }

    /// <summary>#3721: a quantidade do grupo "n", em algarismos (1.000 ou 50) ou por extenso (cinquenta).</summary>
    private static int Quantidade(Match m)
    {
        var valor = m.Groups["n"].Value;
        if (QuantidadesPorExtenso.TryGetValue(valor, out var extenso)) return extenso;
        return int.TryParse(valor.Replace(".", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;
    }

    /// <summary>#3721: confirmação dentro do contexto de evento. "não consigo" e "não dá" negam o próprio verbo; o resto afirma.</summary>
    private static bool AfirmaConfirmacaoDeEvento(string frase) =>
        ConfirmacaoDeEvento().Matches(frase).Any(m => !NegacaoDoVerbo().IsMatch(frase[..m.Index]));

    /// <summary>"quando o pedido for confirmado" é condição, não afirmação.</summary>
    private static bool AfirmaSemCondicao(string frase, Regex afirmacao) =>
        afirmacao.Match(frase) is { Success: true } m && !(Condicao().IsMatch(frase[..m.Index]) && Futuro().IsMatch(m.Value));

    /// <summary>#2516: "o frete ainda não foi combinado" e "a equipe não vai ligar" negam, não afirmam.</summary>
    private static bool AfirmaSemNegacao(string frase, Regex afirmacao) =>
        AfirmaSemCondicao(frase, afirmacao) && afirmacao.Match(frase) is var m && !Nao().IsMatch(frase[..(m.Index + m.Length)]);

    /// <summary>#3340 (R2I-01, R2I-05): ação que só vale se alguma das ferramentas dela rodou com ok no turno.</summary>
    private static bool AfirmaAcaoSemFerramenta(string frase, Regex afirmacao, ISet<string> feitas, params string[] ferramentas) =>
        AfirmaSemNegacao(frase, afirmacao) && !ferramentas.Any(f => feitas.Contains(f));

    /// <summary>
    /// #3449 (F1): itens da ferramenta cujo nome aparece na resposta (palavra inteira, plural opcional, o nome mais longo primeiro
    /// consome o trecho), com a quantidade escrita junto ao nome ("2 lasanhas", "1 kg de ravioli", "em dobro"; sem número, 1).
    /// No máximo 4, pela ordem do texto. Quantidade fora de 0,5 a 20 ou não reconhecida invalida a soma (lista vazia).
    /// </summary>
    private static List<(decimal Preco, decimal Qtd)> ItensCitados(string plano, List<string> conhecidas)
    {
        var consumido = plano.ToCharArray();
        var achados = new List<(int Posicao, decimal Preco, decimal Qtd)>();
        var itens = conhecidas.SelectMany(f => ItemComPreco().Matches(f).Cast<Match>())
            .Select(m => (Nome: m.Groups["nome"].Value.Trim(), Preco: Reais(m)))
            .Where(i => i.Nome.Length >= 3 && i.Preco >= PrecoMinimoMultiplo)
            .DistinctBy(i => i.Nome).OrderByDescending(i => i.Nome.Length).ThenBy(i => i.Nome, StringComparer.Ordinal);
        foreach (var (nome, preco) in itens)
        {
            var m = Regex.Match(new string(consumido), $@"(?<![a-z0-9]){string.Join(@"\s+", nome.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => Regex.Escape(p) + "s?"))}(?![a-z0-9])", RegexOptions.CultureInvariant);
            if (!m.Success) continue;
            for (var i = m.Index; i < m.Index + m.Length; i++) consumido[i] = ' ';
            var qtd = QuantidadeAoLado(plano, m);
            if (qtd is < MinimaQuantidadeNaSoma or > MaximaQuantidadeNaSoma) return [];
            achados.Add((m.Index, preco, qtd));
        }
        return achados.OrderBy(a => a.Posicao).Take(MaximoItensNaSoma).Select(a => (a.Preco, a.Qtd)).ToList();
    }

    private static readonly Dictionary<string, decimal> NumerosPorExtenso = new(StringComparer.Ordinal)
    {
        ["um"] = 1, ["uma"] = 1, ["dois"] = 2, ["duas"] = 2, ["tres"] = 3, ["quatro"] = 4, ["cinco"] = 5, ["seis"] = 6, ["sete"] = 7, ["oito"] = 8,
        ["nove"] = 9, ["dez"] = 10, ["meio"] = 0.5m, ["meia"] = 0.5m,
    };

    /// <summary>Quantidade escrita antes do nome ("2", "1,5 kg de", "meio quilo de", "uma"), ou "em dobro" depois; sem nada, 1.
    /// Qualquer quantidade que não se reconhece (número malformado, "um quilo e meio") devolve 0, que invalida a soma.</summary>
    private static decimal QuantidadeAoLado(string plano, Match nome)
    {
        if (QuantidadeAntes().Match(plano[..nome.Index]) is not { Success: true } antes)
            return EmDobro().IsMatch(plano[(nome.Index + nome.Length)..]) ? 2 : 1;
        var q = antes.Groups["q"].Value;
        if (antes.Groups["e"].Success && q is "meio" or "meia") return 0; // "um quilo e meio": composta, não reconhecida
        if (NumerosPorExtenso.TryGetValue(q, out var extenso)) return extenso;
        return decimal.TryParse(q.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    /// <summary>
    /// #3449 (F1): o valor é a conta exata dos itens citados com as quantidades escritas no texto (soma de quantidade x preço).
    /// Sem procurar combinações: valor inventado só passa se coincidir com essa única soma.
    /// </summary>
    private static bool ESomaDosItensCitados(decimal valor, List<(decimal Preco, decimal Qtd)> itens) =>
        itens.Count >= 2 && itens.Sum(i => i.Preco * i.Qtd) == valor;

    /// <summary>
    /// #3449 (F1): o total é a soma dos outros valores da mesma resposta (linhas de subtotal), todos eles com origem em ferramenta
    /// (preço ou múltiplo inteiro de preço). Exige ao menos dois outros valores.
    /// </summary>
    private static bool ESomaDosOutrosValores(decimal valor, Match atual, string plano, HashSet<decimal> valores)
    {
        var outros = Valor().Matches(plano).Where(o => o.Index != atual.Index).Select(Reais).ToList();
        return outros.Count >= 2 && outros.Sum() == valor
            && outros.All(o => valores.Contains(o) || valores.Any(v => v >= PrecoMinimoMultiplo && o % v == 0 && o / v is >= 2 and <= MaximoQuantidade));
    }

    private static decimal Reais(Match m)
    {
        var numero = m.Groups["valor"].Value;
        // "1.234,56" e "1234,5" são reais; "38.00" (ponto decimal) também aparece em resultado de ferramenta.
        numero = numero.Contains(',') ? numero.Replace(".", string.Empty).Replace(',', '.')
            : PontoDeMilhar().IsMatch(numero) ? numero.Replace(".", string.Empty) : numero;
        return decimal.TryParse(numero, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : -1;
    }

    private static string SemAcento(string texto)
    {
        var sb = new StringBuilder(texto.Length);
        foreach (var c in texto.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"[.!?\n]+(?=\s|$)|,\s+|\s+mas\s+")]
    private static partial Regex Frases();

    [GeneratedRegex(@"\b(pedido|encomenda|compra)\b.{0,40}\b(registrad[oa]|criad[oa]|confirmad[oa]|fechad[oa]|anotad[oa]|realizad[oa]|gerad[oa]|efetuad[oa]|finalizad[oa]|concluid[oa]|cancelad[oa]|alterad[oa]|atualizad[oa]|pag[oa]|pront[oa]|entregue|saiu|a caminho)\b")]
    private static partial Regex PedidoFeito();

    [GeneratedRegex(@"\b(registrei|criei|confirmei|fechei|anotei|gerei|finalizei|registramos|criamos|fechamos|anotamos)\b.{0,30}\b(pedido|encomenda|compra)\b")]
    private static partial Regex FizPedido();

    [GeneratedRegex(@"\b(pagamento|pix|estorno|reembolso|devolucao|credito)\b.{0,40}\b(confirmad[oa]|aprovad[oa]|recebid[oa]|identificad[oa]|caiu|feit[oa]|realizad[oa]|processad[oa]|efetuad[oa]|concluid[oa]|liberad[oa])\b")]
    private static partial Regex PagamentoFeito();

    [GeneratedRegex(@"\b(recebemos|recebi|confirmamos|identificamos|estornamos|devolvemos)\b.{0,30}\b(pagamento|pix|valor|dinheiro)\b")]
    private static partial Regex RecebemosPagamento();

    [GeneratedRegex(@"\b(vou|irei|ja)\s+(pedir|chamar|avisar|encaminhar|passar|transferir|verificar|conferir)\b.{0,60}\b(dona|equipe|atendente|humano)\b")]
    private static partial Regex Encaminhamento();

    // #2516: "a dona vai combinar com você a entrega e o frete" sem escalar_para_dona. #3278: o nome da dona vem da configuração
    // da loja (AcaoDaEquipeDe); aqui os papéis. "baba" fica porque é a marca da Casa da Baba e o modelo a usa como sujeito
    // ("a Baba vai combinar...", frase real da #2516) mesmo com NomeDona vazio ou diferente.
    private const string Acoes = "combinar|chamar|ligar|retornar|responder|confirmar|verificar|resolver|acertar|avaliar|analisar|entrar em contato|falar";
    private const string PapeisDaEquipe = "dona|equipe|responsavel|atendente|ela|baba";
    private const string VerboDaAcao = @"\b(vai|vao|ira|irao)\s+(te\s+|lhe\s+)?(" + Acoes + @")\b";

    [GeneratedRegex(@"\b(" + PapeisDaEquipe + @")\b.{0,20}" + VerboDaAcao)]
    private static partial Regex AcaoDaEquipe();

    private const int LimiteDoCacheDeNomes = 256;
    private static readonly ConcurrentDictionary<string, Regex> AcoesPorNome = new(StringComparer.Ordinal);

    /// <summary>
    /// #3278: a regra dos papéis com o nome da dona na alternância. O nome vem sem acento e sem caixa, escapado, e só casa como
    /// palavra inteira ("Ana" não casa em "banana"). O primeiro nome também conta ("Maria Silva" -> "a Maria vai te chamar").
    /// </summary>
    private static Regex AcaoDaEquipeDe(string? nomeDaDona)
    {
        var nomes = NomesDaDona(nomeDaDona);
        if (nomes.Count == 0) return AcaoDaEquipe();
        var chave = string.Join('|', nomes);
        if (AcoesPorNome.TryGetValue(chave, out var pronta)) return pronta;
        var alternancia = string.Join('|', nomes.Select(Regex.Escape));
        var regex = new Regex(@"(?:\b(?:" + PapeisDaEquipe + @")\b|(?<!\w)(?:" + alternancia + @")(?!\w)).{0,20}" + VerboDaAcao,
            RegexOptions.CultureInvariant);
        if (AcoesPorNome.Count < LimiteDoCacheDeNomes) AcoesPorNome.TryAdd(chave, regex);
        return regex;
    }

    private static List<string> NomesDaDona(string? nomeDaDona)
    {
        if (string.IsNullOrWhiteSpace(nomeDaDona)) return [];
        var nome = string.Join(' ', SemAcento(nomeDaDona).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var nomes = new List<string> { nome };
        var primeiro = nome.Split(' ')[0];
        if (primeiro.Length >= 2 && primeiro != nome) nomes.Add(primeiro);
        return nomes;
    }

    // Só frete ou taxa acordados: "a entrega está definida para amanhã" e "a taxa é definida pelo CEP" são conversa.
    [GeneratedRegex(@"\b(avisei|avisamos|chamei|encaminhei|passei)\b.{0,30}\b(equipe|dona|responsavel|atendente|humano|gestao)\b")]
    private static partial Regex AvisoFeito();

    [GeneratedRegex(@"\b(verificando\s+(com\s+a\s+cozinha|isso\s+para\s+voce)|(vou|vamos)\s+(verificar|ver)\s+com\s+a\s+cozinha)\b")]
    private static partial Regex VerificandoComACozinha();

    [GeneratedRegex(@"\b(mandei|enviei|reenviei|mandamos|enviamos|reenviamos)\b.{0,30}\b(comanda|cardapio)\b")]
    private static partial Regex EnvioComanda();

    [GeneratedRegex(@"\b(mandei|enviei|reenviei|mandamos|enviamos|reenviamos)\b.{0,30}\bresumo\b")]
    private static partial Regex EnvioResumo();

    [GeneratedRegex(@"\b(mandei|enviei|reenviei|mandamos|enviamos|reenviamos)\b.{0,30}\blink\b")]
    private static partial Regex EnvioLink();

    // #3340 (R2I-05): nenhuma ferramenta devolve dinheiro, então a promessa de estorno ou devolução barra sempre.
    [GeneratedRegex(@"\b(estornei|estornamos|reembolsei|reembolsamos|ressarci)\b|\b(vou|vamos|irei|ja)\s+(providenciar|estornar|devolver|reembolsar|ressarcir)\b.{0,25}\b(estorno|dinheiro|valor|reembolso|devolucao)\b|\b(dinheiro|valor|estorno|reembolso)\b.{0,25}\b(sera|vai ser|ficara)\s+devolvid[oa]\b")]
    private static partial Regex Estorno();

    [GeneratedRegex(@"\b(frete|taxa)\b.{0,25}\b(combinad[oa]|acertad[oa])\b")]
    private static partial Regex FreteCombinado();

    // #3721: quantidade em algarismos (50, 50pessoas, 1.000) ou por extenso comum (cinquenta, cem); o grupo "n" leva o valor.
    private const string QuantidadePattern = @"(?<n>\d{1,3}(?:\.\d{3})+|\d{2,}|\b(?:vinte|trinta|quarenta|cinquenta|sessenta|setenta|oitenta|noventa|cem|cento|duzentos|duzentas)\b)";

    [GeneratedRegex(@"\b(evento|eventos|buffet|casamento|confraternizacao|formatura|encomenda grande)\b")]
    private static partial Regex EventoForte();

    [GeneratedRegex(@"\borcamento\s+(pra|para)\s+" + QuantidadePattern)]
    private static partial Regex OrcamentoPara();

    [GeneratedRegex(@"\b(festa|aniversario|churrasco)\b")]
    private static partial Regex EventoFraco();

    [GeneratedRegex(@"(?<![\d.,])" + QuantidadePattern + @"\s*(pessoas?|convidados?|pessoinhas?|pess|pax)\b")]
    private static partial Regex Pessoas();

    [GeneratedRegex(@"(?<![\d.,])" + QuantidadePattern + @"\s*(marmitas?|salgados?|porcoes?|porcao|kg|quilos?|bandejas?)\b")]
    private static partial Regex Itens();

    // Hora e data não são quantidade: "pra 20h30", "pra 20 horas", "pra 20:00", "pra 20/12", "pra 20 de dezembro".
    [GeneratedRegex(@"\b(pra|para)\s+" + QuantidadePattern + @"(?!\s*(?:h(?:\d|\b|rs?\b)|horas?\b|de\s|reais|r\$|%)|[:/.,]\d)")]
    private static partial Regex PraQuantidade();

    [GeneratedRegex(@"\b(sim|consegu(e|imos|o)|consigo|da pra|da certo|da sim|damos conta|atendemos|fechad[oa]|garantid[oa]|garanto|pode contar|tranquil[oa]|ok|certeza|reserv(ado|ada|amos|o)|sai|saira|fazemos|faremos|topamos|beleza|combinad[oa]|(temos|tem) (vaga|disponibilidade|espaco))\b")]
    private static partial Regex ConfirmacaoDeEvento();

    // #3721: adiamento explícito para a equipe ou a dona ("a equipe confirma", "vou passar para a equipe", "a dona te responde").
    [GeneratedRegex(@"\b(vou|vamos|passo|passar|passando|encaminho|encaminhar)\b.{0,30}\b(equipe|dona|responsavel|atendente)\b|\b(equipe|dona|responsavel|atendente)\s+((vai|ira)\s+)?((te|lhe)\s+)?(confirm|respond)\w*")]
    private static partial Regex AdiamentoParaEquipe();

    [GeneratedRegex(@"\b(nao|nunca)\s+(\w+\s+)?$")]
    private static partial Regex NegacaoDoVerbo();

    private static readonly Dictionary<string, int> QuantidadesPorExtenso = new(StringComparer.Ordinal)
    {
        ["vinte"] = 20, ["trinta"] = 30, ["quarenta"] = 40, ["cinquenta"] = 50, ["sessenta"] = 60, ["setenta"] = 70,
        ["oitenta"] = 80, ["noventa"] = 90, ["cem"] = 100, ["cento"] = 100, ["duzentos"] = 200, ["duzentas"] = 200,
    };

    // #3449 (F2): saída das ferramentas de frete: {"taxa":"R$ 10,00",...,"status":"calculado"} ou taxaEntrega com valor. Taxa nula não casa.
    [GeneratedRegex(@"""taxa\w*""\s*:\s*""r\$\s*\d|""status""\s*:\s*""calculado""")]
    private static partial Regex TaxaCalculada();

    // #3449 (F4): o robô não volta a falar sozinho; "já te confirmo" e "a equipe responde" prometem um retorno que ninguém cumpre.
    // "já te aviso que o frete é..." e "a dona confirma" (condição do pedido) são conversa; "que" depois do verbo exclui o anúncio.
    [GeneratedRegex(@"\bja(\s+ja)?\s+(te|lhe)\s+(confirmo|respondo|retorno)\b(?!\s+que\b)|\b(te|lhe)\s+(retorno|respondo)\s+(em|daqui|logo)\b|\b(equipe|atendente)\s+(responde|retorna)\b(?!\s+(de\s+(segunda|terca|quarta|quinta|sexta|sabado|domingo)|das\s+\d|ate\s+as\s+\d))")]
    private static partial Regex RetornoPrometido();

    [GeneratedRegex(@"""nome""\s*:\s*""(?<nome>[^""]+)""[^{}]*?""preco""\s*:\s*""r\$\s*(?<valor>\d{1,3}(?:\.\d{3})+(?:,\d{1,2})?|\d+(?:[.,]\d{1,2})?)""")]
    private static partial Regex ItemComPreco();

    [GeneratedRegex(@"(?<![a-z0-9])(?<e>e\s+)?(?<q>\d[\d.,]*|meio|meia|um|uma|dois|duas|tres|quatro|cinco|seis|sete|oito|nove|dez)\s+(?:(?:kg|quilos?|unidades?|porcoes|porcao)\s+)?(?:de\s+)?$")]
    private static partial Regex QuantidadeAntes();

    [GeneratedRegex(@"^\s+em\s+dobro\b")]
    private static partial Regex EmDobro();

    [GeneratedRegex(@"\b(nao|nunca)\b")]
    private static partial Regex Nao();

    [GeneratedRegex(@"\b(frete|entrega|taxa)\b.{0,25}\b(gratis|gratuit[oa]|cortesia|por nossa conta)\b|\bdesconto\b")]
    private static partial Regex Cortesia();

    [GeneratedRegex(@"^\s*(quando|assim que|depois que|apos|se|caso)\b")]
    private static partial Regex Condicao();

    [GeneratedRegex(@"\b(for|estiver|tiver|seja)\b")]
    private static partial Regex Futuro();

    [GeneratedRegex(@"^\s*(nao|nunca)\s+(temos|oferecemos|fazemos|damos|ha)\b")]
    private static partial Regex Negacao();

    [GeneratedRegex(@"(?:r\$\s*(?<valor>\d{1,3}(?:\.\d{3})+(?:,\d{1,2})?|\d+(?:[.,]\d{1,2})?)|(?<valor>\d+(?:[.,]\d{1,2})?)\s*reais\b)")]
    private static partial Regex Valor();

    [GeneratedRegex(@"^\d{1,3}(\.\d{3})+$")]
    private static partial Regex PontoDeMilhar();

    [GeneratedRegex(@"https?://[^\s<>\]""']+")]
    private static partial Regex Link();
}
