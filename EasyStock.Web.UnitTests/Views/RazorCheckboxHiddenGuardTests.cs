using System.Text.RegularExpressions;
using FluentAssertions;

namespace EasyStock.Web.UnitTests.Views;

// #4143: o vinculo de bool do ASP.NET Core usa o PRIMEIRO valor do nome; hidden antes do checkbox grava sempre false.
public class RazorCheckboxHiddenGuardTests
{
    private static readonly Regex Input = new("""<input\b(?:[^>"']|"[^"]*"|'[^']*')*>""");
    private static readonly Regex Nome = new("""(?<=\s):?name="([^"]*)"|(?<=\s):?name='([^']*)'""");

    [Fact]
    public void Hidden_false_vem_sempre_depois_do_checkbox_de_mesmo_nome()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "EasyStock.Web", "Views")))
            dir = dir.Parent;
        dir.Should().NotBeNull("as views do Web precisam existir na arvore do repositorio");
        var web = Path.Combine(dir!.FullName, "EasyStock.Web");

        var trocados = Directory.EnumerateFiles(web, "*.cshtml", SearchOption.AllDirectories)
            .SelectMany(arquivo => HiddensAntesDoCheckbox(File.ReadAllText(arquivo))
                .Select(nome => $"{Path.GetRelativePath(web, arquivo)}: {nome}"))
            .ToList();

        string.Join(" | ", trocados).Should().BeEmpty("o hidden value=\"false\" precisa vir depois do checkbox");
    }

    private static IEnumerable<string> HiddensAntesDoCheckbox(string view)
    {
        var porNome = Input.Matches(view)
            .Select(m => (Tag: m.Value, Nome: Nome.Match(m.Value).Value))
            .Where(i => i.Nome.Length > 0)
            .Select(i => (i.Nome, Checkbox: i.Tag.Contains("type=\"checkbox\""),
                Hidden: i.Tag.Contains("type=\"hidden\"") && i.Tag.Contains("value=\"false\"")))
            .Where(i => i.Checkbox || i.Hidden)
            .GroupBy(i => i.Nome);

        foreach (var grupo in porNome)
        {
            var campos = grupo.ToList();
            for (var i = 0; i < campos.Count - 1; i++)
                if (campos[i].Hidden && campos[i + 1].Checkbox && (i == 0 || !campos[i - 1].Checkbox))
                    yield return grupo.Key;
        }
    }
}
