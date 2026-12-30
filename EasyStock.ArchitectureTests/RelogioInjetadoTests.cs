using System.Text.RegularExpressions;
using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #4141: quem recebe <c>TimeProvider</c> usa o relógio recebido. Ler a hora da máquina no mesmo arquivo
/// faz prazo e hora de alteração saírem de dois relógios no mesmo fluxo.
/// </summary>
[Trait("Category", "Architecture")]
public class RelogioInjetadoTests
{
    private static readonly Regex RecebeRelogio = new(@"\bTimeProvider\??\s+\w+\s*[,);=]", RegexOptions.Compiled);

    // DateTime direto ou pelo auxiliar do HorarioBrasil que lê a máquina; a forma que recebe o instante passa.
    private static readonly Regex LeHoraDaMaquina = new(
        @"\bDateTime(Offset)?\.(UtcNow|Now)\b|\bHorarioBrasil\.(Hoje|Agora|HojeInstanteUtc|JanelaDiaUtc)\(\s*\)"
        + @"|\bHorarioBrasil\.JanelaUltimosDiasUtc\(\s*(?:[^,()]|\([^()]*\))+\)",
        RegexOptions.Compiled);

    // Na ordem: texto bruto, verbatim, texto comum, caractere, comentário de linha e de bloco.
    private static readonly Regex TextoOuComentario = new(
        """"
        \$*"""[\s\S]*?"""|(?:\$@|@\$|@)"(?:""|[^"])*"|\$?"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])+'|//[^\n]*|/\*[\s\S]*?\*/
        """",
        RegexOptions.Compiled);

    /// <summary>Caminho relativo à raiz, leituras toleradas e motivo. A contagem só diminui.</summary>
    private static readonly Dictionary<string, (int Leituras, string Motivo)> Excecoes = new(StringComparer.Ordinal)
    {
        ["EasyStock.Domain/Entities/Cliente.cs"] =
            (8, "os métodos que leem a hora não recebem relógio; mudar a assinatura espalha para todos os chamadores"),
    };

    [Fact]
    public void QuemRecebeTimeProvider_NaoLeAHoraDaMaquina()
    {
        var achados = LeiturasDeQuemRecebeORelogio();

        var divergencias = achados.Keys.Union(Excecoes.Keys)
            .Select(c => (Caminho: c, Achadas: achados.GetValueOrDefault(c), Toleradas: Excecoes.GetValueOrDefault(c).Leituras))
            .Where(d => d.Achadas != d.Toleradas)
            .Select(d => $"{d.Caminho}: {d.Achadas} no código, {d.Toleradas} na lista")
            .Order(StringComparer.Ordinal);

        string.Join(Environment.NewLine, divergencias).Should().BeEmpty(
            "a classe já recebe TimeProvider: use GetUtcNow() dele, e passe o instante aos auxiliares do HorarioBrasil. "
            + "Quem diminuiu as leituras de um arquivo da lista diminui o número ou tira a entrada");
    }

    private static Dictionary<string, int> LeiturasDeQuemRecebeORelogio()
    {
        var root = RepoPaths.FindRepoRoot();
        return Directory.GetDirectories(root, "EasyStock.Infra.*")
            .Where(d => !d.EndsWith("Tests", StringComparison.Ordinal))
            .Concat(new[] { "EasyStock.Domain", "EasyStock.Application", "EasyStock.Api", "EasyStock.Worker" }.Select(p => Path.Combine(root, p)))
            .SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(r => !r.Split('/').Any(parte => parte is "Migrations" or "obj" or "bin" or ".nuget"))
            .Select(r => (Caminho: r, Codigo: SoCodigo(File.ReadAllText(Path.Combine(root, r)))))
            // Classe parcial (Nome.cs, Nome.Assunto.cs) conta junta: o relógio chega num arquivo e é lido em outro.
            .GroupBy(a => $"{Path.GetDirectoryName(a.Caminho)}/{Path.GetFileName(a.Caminho).Split('.')[0]}")
            .Where(classe => classe.Any(a => RecebeRelogio.IsMatch(a.Codigo)))
            .SelectMany(classe => classe)
            .Select(a => (a.Caminho, Leituras: LeHoraDaMaquina.Matches(a.Codigo).Count))
            .Where(a => a.Leituras > 0)
            .ToDictionary(a => a.Caminho, a => a.Leituras);
    }

    // Texto interpolado fica: a leitura dentro das chaves é código.
    private static string SoCodigo(string fonte) =>
        TextoOuComentario.Replace(fonte, m => m.Value.StartsWith('$') ? m.Value : " ");
}
