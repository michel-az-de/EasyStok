using System.Globalization;
using System.Text;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>Tipo de mensagem curta que o Assistente responde sem modelo (#2885).</summary>
public enum TipoMensagemCurta
{
    Nenhuma = 0,
    Saudacao = 1,

    // S76: ainda não é devolvido pelo classificador.
    Agradecimento = 2,

    /// <summary>#3449 (S77): "cardápio", "manda o cardápio", "o que tem hoje?". O código manda o cardápio com o link.</summary>
    PedidoDeCardapio = 3,
}

/// <summary>
/// #2885 (S75): classifica a mensagem inteira, sem "contém". Só entra texto de até 4 palavras e 30 letras, e toda a
/// mensagem precisa ser feita de termos da lista. "sim", "ok", "não", números e qualquer palavra fora da lista ficam em
/// <see cref="TipoMensagemCurta.Nenhuma"/>: são respostas a uma pergunta e pertencem ao modelo.
/// </summary>
public static class ClassificadorDeMensagemCurta
{
    private const int PalavrasMaximo = 4;
    private const int LetrasMaximo = 30;
    private const int PalavrasDoPedidoMaximo = 8;

    private static readonly HashSet<string> Gatilhos = new(StringComparer.Ordinal) { "cardapio", "menu" };

    /// <summary>"o que tem hoje" pede o cardápio do dia; "tem hoje?" sozinho é dúvida sobre um prato e fica com o modelo.</summary>
    private const string PerguntaDoCardapioDoDia = "que tem hoje";

    /// <summary>Palavras que podem acompanhar o pedido de cardápio; qualquer outra (um prato, uma pergunta) tira a mensagem do pedido.</summary>
    private static readonly HashSet<string> VocabularioDoPedido = new(StringComparer.Ordinal)
    {
        "o", "a", "os", "as", "de", "do", "da", "dos", "das", "no", "na", "que", "qual", "quais", "hoje", "tem",
        "manda", "mande", "mandar", "me", "envia", "envie", "enviar", "mostra", "mostre", "mostrar", "pode",
        "poderia", "por", "favor", "pra", "para", "voce", "vc", "tudo", "bem", "td", "bom", "boa", "dia", "tarde",
        "noite", "opa", "oi", "oie", "oii", "ola", "eai", "ai", "cardapio", "menu", "quero", "ver", "passa", "passe", "pf",
    };

    private static readonly HashSet<string> Saudacoes = new(StringComparer.Ordinal)
    {
        "oi", "oie", "oii", "oiii", "ola", "eai", "e ai", "bom dia", "boa tarde", "boa noite",
    };

    /// <summary>
    /// Só contam junto de uma saudação ("oi, tudo bem?"). Sozinhos são concordância ("fica para as 15h, tudo bem?" →
    /// "tudo bem"), o mesmo papel de "ok" e "sim", e pertencem ao modelo.
    /// </summary>
    private static readonly HashSet<string> Complementos = new(StringComparer.Ordinal)
    {
        "opa", "tudo bem", "tudo bom", "td bem",
    };

    public static TipoMensagemCurta Classificar(string? texto)
    {
        var palavras = Normalizar(texto);
        if (EhPedidoDeCardapio(palavras)) return TipoMensagemCurta.PedidoDeCardapio;
        if (palavras.Count == 0 || palavras.Count > PalavrasMaximo) return TipoMensagemCurta.Nenhuma;
        if (palavras.Sum(p => p.Length) > LetrasMaximo) return TipoMensagemCurta.Nenhuma;
        return TodasSaudacao(palavras) ? TipoMensagemCurta.Saudacao : TipoMensagemCurta.Nenhuma;
    }

    /// <summary>
    /// Mensagem mista ("oi, manda o cardápio e quanto é a entrega?"): algum trecho, separado por pontuação ou "e", é só o
    /// pedido. Um prato citado ("a lasanha do cardápio tem lactose?") não conta.
    /// </summary>
    public static bool ContemPedidoDeCardapio(string? texto) =>
        (texto ?? string.Empty).Split([',', ';', '.', '!', '?', '\n'])
            .SelectMany(trecho => Trechos(Normalizar(trecho)))
            .Any(EhPedidoDeCardapio);

    private static IEnumerable<List<string>> Trechos(IReadOnlyList<string> palavras)
    {
        var atual = new List<string>();
        foreach (var palavra in palavras)
        {
            if (palavra == "e") { yield return atual; atual = []; }
            else atual.Add(palavra);
        }
        yield return atual;
    }

    private static bool EhPedidoDeCardapio(IReadOnlyList<string> palavras) =>
        palavras.Count is > 0 and <= PalavrasDoPedidoMaximo
        && palavras.All(VocabularioDoPedido.Contains)
        && (palavras.Any(Gatilhos.Contains) || string.Join(' ', palavras).Contains(PerguntaDoCardapioDoDia, StringComparison.Ordinal));

    private static bool TodasSaudacao(IReadOnlyList<string> palavras)
    {
        var temSaudacao = false;
        var i = 0;
        while (i < palavras.Count)
        {
            var par = i + 1 < palavras.Count ? $"{palavras[i]} {palavras[i + 1]}" : null;
            if (par is not null && Saudacoes.Contains(par)) { temSaudacao = true; i += 2; }
            else if (par is not null && Complementos.Contains(par)) i += 2;
            else if (Saudacoes.Contains(palavras[i])) { temSaudacao = true; i++; }
            else if (Complementos.Contains(palavras[i])) i++;
            else return false;
        }
        return temSaudacao;
    }

    /// <summary>Minúsculas, sem acento, sem pontuação, sem emoji e com espaços colapsados.</summary>
    private static List<string> Normalizar(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return [];

        var semAcento = texto.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        var limpo = new string(semAcento
            .Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ')
            .ToArray());
        return limpo.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}
