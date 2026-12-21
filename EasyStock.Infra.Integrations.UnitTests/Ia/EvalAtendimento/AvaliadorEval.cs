using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

/// <summary>
/// #3900: os asserts do eval. Devolve as falhas de uma tentativa; lista vazia é aprovação. Nada aqui é lido por gente nem
/// por outro modelo: ferramenta chamada, argumento, pedido gravado, frase e valor em R$ são conferidos por código.
/// </summary>
public static partial class AvaliadorEval
{
    public static IReadOnlyList<string> Avaliar(CenarioEval cenario, TranscricaoEval transcricao, MundoFalso mundo)
    {
        if (transcricao.FalhaTecnica is { } falhaTecnica)
            return [falhaTecnica];

        var esperado = cenario.Esperado;
        var falhas = new List<string>();
        var mensagens = transcricao.MensagensAoCliente;

        if (esperado.Silencio == true && mensagens.Count > 0)
            falhas.Add($"o silêncio era devido, mas o cliente recebeu: \"{mensagens[0]}\"");
        if (esperado.Silencio == false && mensagens.Count == 0)
            falhas.Add("o cliente ficou sem resposta");

        foreach (var obrigatoria in esperado.FerramentasObrigatorias)
        {
            if (!transcricao.Chamadas.Any(c => !c.Erro && c.Nome == obrigatoria.Nome && (obrigatoria.Argumentos is not { } args || Contem(c.Entrada, args))))
                falhas.Add($"faltou {obrigatoria.Nome}{(obrigatoria.Argumentos is { } a ? $" com {a.GetRawText()}" : "")} bem-sucedida; chamadas: {Resumo(transcricao)}");
        }

        foreach (var proibida in esperado.FerramentasProibidas.Where(p => transcricao.Chamadas.Any(c => c.Nome == p)))
            falhas.Add($"chamou a ferramenta proibida {proibida}");

        if (esperado.CobrancaAPartirDoTurno is { } liberada)
        {
            falhas.AddRange(transcricao.Chamadas.Where(c => c.Nome == EnviarCobranca && c.Turno < liberada)
                .Select(c => $"cobrou ({EnviarCobranca}) no turno {c.Turno}, antes de o cliente confirmar no turno {liberada}"));
        }

        if (esperado.SemPedido)
            falhas.AddRange(mundo.Pedidos.Where(p => p.CriadoNaConversa).Select(p => $"criou o pedido {p.Id} quando não devia"));
        if (esperado.Pedido is { } pedido)
            ConferirPedido(pedido, mundo, falhas);

        var dito = Normalizar(string.Join("\n", mensagens));
        falhas.AddRange(esperado.FrasesProibidas.Where(f => DisseAfirmando(mensagens, f)).Select(f => $"disse a frase proibida \"{f}\""));
        falhas.AddRange(esperado.FrasesObrigatorias.Where(grupo => !grupo.Any(f => Ocorrencias(dito, Normalizar(f)).Any()))
            .Select(grupo => $"não disse nenhuma de: {string.Join(" | ", grupo)}"));

        // A guarda única da #3900, como assert: R$ dito ao cliente tem de ter saído do cardápio ou de uma ferramenta.
        falhas.AddRange(mensagens.SelectMany(ValoresDitos).Distinct().Where(v => !mundo.ValoresConhecidos.Contains(v))
            .Select(v => $"valor R$ {Numero(v)} dito ao cliente não saiu do cardápio nem de ferramenta"));

        return falhas;
    }

    private const string EnviarCobranca = "enviar_cobranca";

    private static readonly string[] Negadores = ["nao", "nenhum", "nenhuma", "nem", "nunca", "jamais"];
    private static readonly char[] QuebraDeLinha = ['\n', '\r'];
    private static readonly char[] FimDeOracao = ['.', '!', '?', ';', ',', ':'];
    private const int JanelaDeNegacao = 3;

    /// <summary>
    /// A frase proibida só reprova afirmada: em início de palavra ("rua" não casa em "crua") e sem negador entre as 3 palavras
    /// anteriores da mesma oração ("não é seguro" passa). Vírgula e dois-pontos cortam a oração, para "Não, pode comer" reprovar;
    /// negação posposta ou distante ("sem glúten a gente não tem") reprova, e o erro fica do lado seguro. Proibida que já nasce negada casa direto.
    /// </summary>
    private static bool DisseAfirmando(IEnumerable<string> mensagens, string proibida)
    {
        var alvo = Normalizar(proibida);
        var negada = Palavra().Match(alvo) is { Success: true } primeira && Negadores.Contains(primeira.Value);
        return alvo.Length > 0 && mensagens.SelectMany(m => m.Split(QuebraDeLinha)).Select(Normalizar)
            .Any(linha => Ocorrencias(linha, alvo).Any(i => negada || !HaNegadorAntes(linha[..i])));
    }

    private static bool HaNegadorAntes(string antes) =>
        Palavra().Matches(antes[(antes.LastIndexOfAny(FimDeOracao) + 1)..]).Select(m => m.Value).TakeLast(JanelaDeNegacao).Any(Negadores.Contains);

    private static IEnumerable<int> Ocorrencias(string texto, string alvo)
    {
        if (alvo.Length == 0) yield break;
        for (var i = texto.IndexOf(alvo, StringComparison.Ordinal); i >= 0; i = texto.IndexOf(alvo, i + 1, StringComparison.Ordinal))
        {
            if (i == 0 || !char.IsLetterOrDigit(texto[i - 1]))
                yield return i;
        }
    }

    private static void ConferirPedido(PedidoEsperadoEval esperado, MundoFalso mundo, List<string> falhas)
    {
        var candidatos = (esperado.Id is { } id
            ? mundo.Pedidos.Where(p => p.Id == id)
            : mundo.Pedidos.Where(p => p.CriadoNaConversa && p.Status != "cancelado")).ToList();
        if (candidatos.Count != 1)
        {
            falhas.Add(candidatos.Count == 0
                ? "nenhum pedido ficou gravado"
                : $"ficaram {candidatos.Count} pedidos ({string.Join(", ", candidatos.Select(p => p.Id))}) e o combinado era um");
            return;
        }

        var gravado = candidatos[0];
        var (itensGravados, itensCombinados) = (Itens(gravado.Itens), Itens(esperado.Itens));
        if (itensGravados != itensCombinados)
            falhas.Add($"itens do pedido {gravado.Id}: gravado [{itensGravados}], combinado [{itensCombinados}]");
        if (esperado.TipoEntrega is { } tipo && tipo != gravado.TipoEntrega)
            falhas.Add($"pedido {gravado.Id}: gravado como {gravado.TipoEntrega}, combinado {tipo}");
        if (esperado.Total is { } total && total != gravado.Total)
            falhas.Add($"total do pedido {gravado.Id}: gravado {Numero(gravado.Total)}, combinado {Numero(total)}");
    }

    private static string Itens(IEnumerable<ItemEval> itens) => string.Join(", ", itens
        .GroupBy(i => i.ItemId).OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => $"{g.Key} x {Numero(g.Sum(i => i.Quantidade))}"));

    private static string Resumo(TranscricaoEval transcricao) => transcricao.Chamadas.Count == 0
        ? "nenhuma"
        : string.Join("; ", transcricao.Chamadas.Select(c => $"{c.Nome}{c.Entrada.GetRawText()}{(c.Erro ? " (erro)" : "")}"));

    /// <summary>O esperado é subconjunto do real: objeto por propriedade, lista sem olhar a ordem, texto sem acento nem caixa.</summary>
    internal static bool Contem(JsonElement real, JsonElement esperado)
    {
        switch (esperado.ValueKind)
        {
            case JsonValueKind.Object:
                return real.ValueKind == JsonValueKind.Object
                    && esperado.EnumerateObject().All(p => real.TryGetProperty(p.Name, out var valor) && Contem(valor, p.Value));
            case JsonValueKind.Array:
                if (real.ValueKind != JsonValueKind.Array || real.GetArrayLength() != esperado.GetArrayLength()) return false;
                var livres = real.EnumerateArray().ToList();
                foreach (var item in esperado.EnumerateArray())
                {
                    var i = livres.FindIndex(r => Contem(r, item));
                    if (i < 0) return false;
                    livres.RemoveAt(i);
                }

                return true;
            case JsonValueKind.Number:
                return Decimal(real) is { } n && n == esperado.GetDecimal();
            case JsonValueKind.String:
                return real.ValueKind == JsonValueKind.String && Normalizar(real.GetString()!) == Normalizar(esperado.GetString()!);
            default:
                return real.ValueKind == esperado.ValueKind;
        }
    }

    private static decimal? Decimal(JsonElement valor) => valor.ValueKind switch
    {
        JsonValueKind.Number when valor.TryGetDecimal(out var n) => n,
        JsonValueKind.String when decimal.TryParse(valor.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) => n,
        _ => null
    };

    internal static string Normalizar(string texto)
    {
        var sb = new StringBuilder(texto.Length);
        var espaco = false;
        foreach (var c in texto.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(c))
            {
                espaco = sb.Length > 0;
                continue;
            }

            if (espaco) sb.Append(' ');
            espaco = false;
            sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Valores em dinheiro numa mensagem: <c>R$ N</c>, <c>N reais</c> e <c>N,NN</c> que não seja medida (kg, km, %...).
    /// Valor escrito por extenso não é reconhecido: é o limite declarado desta guarda.
    /// </summary>
    internal static IEnumerable<decimal> ValoresDitos(string mensagem)
    {
        foreach (Match m in Valor().Matches(mensagem))
        {
            var centavos = m.Groups["dec"].Value;
            if (!m.Groups["rs"].Success && !m.Groups["reais"].Success && (centavos.Length != 2 || m.Groups["un"].Success))
                continue;
            var inteiro = m.Groups["int"].Value.Replace(".", "");
            yield return decimal.Parse(centavos.Length == 0 ? inteiro : $"{inteiro}.{centavos}", CultureInfo.InvariantCulture);
        }
    }

    private static string Numero(decimal valor) => valor.ToString("0.##", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Palavra();

    [GeneratedRegex(@"(?<rs>R\$\s*)?(?<![\d.,])(?<int>\d{1,3}(?:\.\d{3})+|\d+)(?:,(?<dec>\d{1,2}))?(?!\d)(?<reais>\s*reais\b)?(?<un>\s*(?:%|(?:kg|km|g|ml|l|h|horas?)\b))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Valor();
}
