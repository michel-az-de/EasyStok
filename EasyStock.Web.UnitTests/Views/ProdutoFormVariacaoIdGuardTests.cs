using FluentAssertions;

namespace EasyStock.Web.UnitTests.Views;

// #4143: sem o Id no formulário a edição volta a casar variação só por SKU e nome.
public class ProdutoFormVariacaoIdGuardTests
{
    [Fact]
    public void Formulario_devolve_o_id_de_cada_variacao()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "EasyStock.Web", "Views")))
            dir = dir.Parent;
        var form = File.ReadAllText(Path.Combine(dir!.FullName, "EasyStock.Web", "Views", "Produtos", "Form.cshtml"));

        form.Should().Contain(""":name="'VariacoesRich[' + i + '].Id'" :value="v.id || ''" """.Trim());
        form.Should().Contain("id = v.Id,", "o JS inicial precisa receber o Id gravado");
        // #4146: o mesmo vale para a variação ligada a cada característica.
        form.Should().Contain(""":name="'Caracteristicas[' + i + '].VariacaoId'" :value="c.variacaoId || ''" """.Trim());
        form.Should().Contain("variacaoId = c.VariacaoId", "o JS inicial precisa receber a variação ligada");
    }
}
