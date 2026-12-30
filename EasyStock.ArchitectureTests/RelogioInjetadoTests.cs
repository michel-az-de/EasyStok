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

    private static readonly Regex LeHoraDaMaquina = new(@"\bDateTime(Offset)?\.(UtcNow|Now)\b", RegexOptions.Compiled);

    // Na ordem: texto bruto, verbatim, texto comum, caractere, comentário de linha e de bloco.
    private static readonly Regex TextoOuComentario = new(
        """"
        \$*"""[\s\S]*?"""|(?:\$@|@\$|@)"(?:""|[^"])*"|\$?"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])+'|//[^\n]*|/\*[\s\S]*?\*/
        """",
        RegexOptions.Compiled);

    /// <summary>Caminho relativo à raiz e o motivo. A lista só diminui.</summary>
    private static readonly Dictionary<string, string> Excecoes = new(StringComparer.Ordinal)
    {
        ["EasyStock.Domain/Entities/Cliente.cs"] =
            "os métodos que leem a hora não recebem relógio; mudar a assinatura espalha para todos os chamadores",
    };

    [Fact]
    public void QuemRecebeTimeProvider_NaoLeAHoraDaMaquina()
    {
        string.Join(", ", LeemAHoraDaMaquina().Except(Excecoes.Keys)).Should().BeEmpty(
            "o arquivo já recebe TimeProvider: use GetUtcNow() dele em vez de DateTime/DateTimeOffset.UtcNow ou Now");
    }

    [Fact]
    public void Excecoes_SoContemArquivoQueAindaLeAHoraDaMaquina()
    {
        Excecoes.Keys.Except(LeemAHoraDaMaquina()).Should().BeEmpty(
            "entrada que não vale mais (arquivo limpo, sem TimeProvider ou inexistente) sai da lista");
    }

    private static List<string> LeemAHoraDaMaquina()
    {
        var root = RepoPaths.FindRepoRoot();
        return Directory.GetDirectories(root, "EasyStock.Infra.*")
            .Where(d => !d.EndsWith("Tests", StringComparison.Ordinal))
            .Concat(new[] { "EasyStock.Domain", "EasyStock.Application", "EasyStock.Api" }.Select(p => Path.Combine(root, p)))
            .SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(r => !r.Split('/').Any(parte => parte is "Migrations" or "obj" or "bin" or ".nuget"))
            .Where(r => LeSemUsarORelogio(File.ReadAllText(Path.Combine(root, r))))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static bool LeSemUsarORelogio(string fonte)
    {
        // Texto interpolado fica: a leitura dentro das chaves é código.
        var codigo = TextoOuComentario.Replace(fonte, m => m.Value.StartsWith('$') ? m.Value : " ");
        return RecebeRelogio.IsMatch(codigo) && LeHoraDaMaquina.IsMatch(codigo);
    }
}
