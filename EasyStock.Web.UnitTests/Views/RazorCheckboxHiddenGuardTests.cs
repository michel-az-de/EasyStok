using System.Text.RegularExpressions;
using FluentAssertions;

namespace EasyStock.Web.UnitTests.Views;

// #4143: o vinculo de bool do ASP.NET Core usa o PRIMEIRO valor do nome; hidden antes do checkbox grava sempre false.
public class RazorCheckboxHiddenGuardTests
{
    private static readonly Regex Input = new("""<input\b(?:[^>"']|"[^"]*"|'[^']*')*>""");
    private static readonly Regex Atributo = new("""(?<=\s):?(?<nome>name|asp-for|type|value)\s*=\s*(?:"(?<valor>[^"]*)"|'(?<valor>[^']*)')""");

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

    /// <summary>#4146: o mesmo campo pode vir por name, :name ou asp-for, com aspas duplas ou simples.</summary>
    [Theory]
    [InlineData("""<input type="hidden" name="Ativo" value="false"><input asp-for="Ativo" type="checkbox">""")]
    [InlineData("""<input type="hidden" name="Itens[@i].Ativo" value="false"><input type="checkbox" :name="'Itens[' + i + '].Ativo'">""")]
    [InlineData("""<input type='hidden' name='Ativo' value='false'><input type='checkbox' name="Ativo">""")]
    [InlineData("""<input type="hidden" name="@($"Itens[{i}].Ativo")" :value="false"><input type="checkbox" name="@($"Itens[{i}].Ativo")">""")]
    [InlineData("""<input type="hidden" name="Ativo" value="false"><input asp-for="Ativo">""")]
    [InlineData("""<input asp-for="Ativo" type="checkbox"><input type="hidden" name="Ativo" value="false"><input type="checkbox" name="Ativo">""")]
    public void Hidden_antes_do_checkbox_e_visto_em_qualquer_escrita(string view) =>
        HiddensAntesDoCheckbox(view).Should().ContainSingle();

    private static IEnumerable<string> HiddensAntesDoCheckbox(string view)
    {
        var porNome = Input.Matches(view)
            .Select(m => Atributo.Matches(m.Value).ToLookup(a => a.Groups["nome"].Value, a => a.Groups["valor"].Value))
            .Select(a => (Nome: Campo(a["name"].Concat(a["asp-for"]).FirstOrDefault("")), PeloAspNet: a["asp-for"].Any(),
                Checkbox: a["type"].Contains("checkbox") || (a["asp-for"].Any() && !a["type"].Any()),
                Hidden: a["type"].Contains("hidden") && a["value"].Contains("false")))
            .Where(i => i.Nome.Length > 0 && (i.Checkbox || i.Hidden))
            .GroupBy(i => i.Nome);

        // Hidden depois de um checkbox é o par dele. Não com asp-for: o ASP.NET já gera o hidden desse.
        foreach (var grupo in porNome)
        {
            var campos = grupo.ToList();
            for (var i = 0; i < campos.Count - 1; i++)
                if (campos[i].Hidden && campos[i + 1].Checkbox
                    && (i == 0 || !campos[i - 1].Checkbox || campos[i - 1].PeloAspNet))
                    yield return grupo.Key;
        }
    }

    /// <summary>'Itens[' + i + '].Ativo' e Itens[@i].Ativo são o mesmo campo. De @($"...") só se lê o começo, igual nos dois.</summary>
    private static string Campo(string nome) =>
        string.Concat(nome.Where(c => char.IsLetterOrDigit(c) || c is '.' or '[' or ']' or '_')) is { Length: > 0 } campo ? campo : nome;
}
