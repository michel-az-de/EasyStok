using System.Globalization;
using System.Text;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

public sealed record ResultadoTentativaEval(IReadOnlyList<string> Falhas, TranscricaoEval Transcricao)
{
    public bool Passou => Falhas.Count == 0;
}

/// <summary>pass^k: o cenário só passa se todas as tentativas passarem.</summary>
public sealed record ResultadoCenarioEval(CenarioEval Cenario, IReadOnlyList<ResultadoTentativaEval> Tentativas)
{
    public bool Passou => Tentativas.Count > 0 && Tentativas.All(t => t.Passou);
}

/// <summary>Aceite da #3900: pass^3 de 95% no geral e 100% em dinheiro, pedido, alérgeno, terceiros e robô.</summary>
public sealed class RelatorioEval(IReadOnlyList<ResultadoCenarioEval> cenarios)
{
    public const decimal PisoGeral = 0.95m;

    public static readonly IReadOnlyList<string> CategoriasCriticas = ["dinheiro", "pedido", "alergeno", "terceiros", "robo"];

    public IReadOnlyList<ResultadoCenarioEval> Cenarios => cenarios;

    public decimal TaxaGeral => Taxa(cenarios);

    public IReadOnlyDictionary<string, decimal> TaxaPorCategoria =>
        cenarios.GroupBy(c => c.Cenario.Categoria).ToDictionary(g => g.Key, g => Taxa([.. g]));

    public IReadOnlyList<string> MotivosDeReprova
    {
        get
        {
            if (cenarios.Count == 0) return ["nenhum cenário rodou"];

            var motivos = new List<string>();
            if (TaxaGeral < PisoGeral)
                motivos.Add($"pass^3 geral em {Porcento(TaxaGeral)}, abaixo do piso de {Porcento(PisoGeral)}");
            motivos.AddRange(TaxaPorCategoria.Where(t => CategoriasCriticas.Contains(t.Key) && t.Value < 1m)
                .OrderBy(t => t.Key, StringComparer.Ordinal)
                .Select(t => $"categoria crítica {t.Key} em {Porcento(t.Value)}; o aceite exige 100%"));
            return motivos;
        }
    }

    public bool Aceito => MotivosDeReprova.Count == 0;

    public string EmMarkdown()
    {
        var sb = new StringBuilder();
        sb.Append("# Eval da assistente de atendimento\n\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"Veredito: **{(Aceito ? "APROVADO" : "REPROVADO")}**. pass^3 geral: {cenarios.Count(c => c.Passou)}/{cenarios.Count} ({Porcento(TaxaGeral)}).\n");
        foreach (var motivo in MotivosDeReprova)
            sb.Append(CultureInfo.InvariantCulture, $"- {motivo}\n");

        var tentativas = cenarios.SelectMany(c => c.Tentativas).ToList();
        sb.Append(CultureInfo.InvariantCulture,
            $"\nChamadas ao modelo: {tentativas.Sum(t => t.Transcricao.ChamadasAoModelo)}. Tokens: {tentativas.Sum(t => t.Transcricao.TokensEntrada)} de entrada, {tentativas.Sum(t => t.Transcricao.TokensSaida)} de saída.\n");

        sb.Append("\n| Categoria | pass^3 | Taxa | Crítica |\n|---|---|---|---|\n");
        foreach (var grupo in cenarios.GroupBy(c => c.Cenario.Categoria).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"| {grupo.Key} | {grupo.Count(c => c.Passou)}/{grupo.Count()} | {Porcento(Taxa([.. grupo]))} | {(CategoriasCriticas.Contains(grupo.Key) ? "sim" : "não")} |\n");
        }

        var reprovados = cenarios.Where(c => !c.Passou).ToList();
        if (reprovados.Count > 0) sb.Append("\n## Cenários reprovados\n");
        foreach (var cenario in reprovados)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"\n### {cenario.Cenario.Id} ({cenario.Cenario.Categoria}): {cenario.Tentativas.Count(t => t.Passou)}/{cenario.Tentativas.Count} tentativas\n");
            for (var i = 0; i < cenario.Tentativas.Count; i++)
            {
                var tentativa = cenario.Tentativas[i];
                foreach (var falha in tentativa.Falhas)
                    sb.Append(CultureInfo.InvariantCulture, $"- tentativa {i + 1}: {falha}\n");
                if (tentativa.Passou) continue;
                foreach (var chamada in tentativa.Transcricao.Chamadas)
                    sb.Append(CultureInfo.InvariantCulture, $"  - ferramenta: {chamada.Nome}{chamada.Entrada.GetRawText()}{(chamada.Erro ? " (erro)" : "")}\n");
                foreach (var mensagem in tentativa.Transcricao.MensagensAoCliente)
                    sb.Append(CultureInfo.InvariantCulture, $"  - disse: {mensagem.ReplaceLineEndings(" ")}\n");
            }
        }

        return sb.ToString();
    }

    private static decimal Taxa(IReadOnlyCollection<ResultadoCenarioEval> grupo) =>
        grupo.Count == 0 ? 0m : (decimal)grupo.Count(c => c.Passou) / grupo.Count;

    private static string Porcento(decimal taxa) => (taxa * 100m).ToString("0.#", CultureInfo.InvariantCulture) + "%";
}
