using System.Net;
using System.Text.RegularExpressions;
using EasyStock.Web.Models.Api;
using EasyStock.Web.Models.ViewModels.Inteligencia;
using EasyStock.Web.Models.ViewModels.Produtos;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Web.UnitTests.Views;

/// <summary>#3913: a tela mostra "0,4" onde mostrava "0", e o inteiro com escala 3 continua sem casas ("5", não "5,000").</summary>
public class QuantidadeFracionadaNasViewsTests
{
    [Theory]
    [InlineData("0.400", "0,4")]
    [InlineData("5.000", "5")]
    public async Task Inteligencia_mostra_a_quantidade_em_todas_as_tabelas(string saldo, string esperado)
    {
        var quantidade = decimal.Parse(saldo, System.Globalization.CultureInfo.InvariantCulture);

        var html = await RenderizarAsync("/Views/Inteligencia/Index.cshtml", new InteligenciaViewModel
        {
            ProjecaoRuptura = [new() { NomeProduto = "QUEIJO", QuantidadeAtual = quantidade, TaxaSaidaDiaria = 0.1m }],
            EstoqueBaixo = [new() { NomeProduto = "QUEIJO", QuantidadeAtual = quantidade, LimiteMinimo = 6 }],
            ProximoVencimento = [new() { NomeProduto = "QUEIJO", QuantidadeAtual = quantidade }],
            ItensParados = [new() { NomeProduto = "QUEIJO", QuantidadeAtual = quantidade }],
            SugestoesReposicao = [new() { NomeProduto = "QUEIJO", QuantidadeAtual = quantidade }],
        });

        var linhas = Regex.Matches(html, @"<tr[^>]*>(?:(?!</tr>).)*QUEIJO(?:(?!</tr>).)*</tr>", RegexOptions.Singleline)
            .Select(m => Regex.Matches(m.Value, @"<td[^>]*>\s*([^<]*?)\s*</td>").Select(c => c.Groups[1].Value).ToList())
            .ToList();
        linhas.Should().HaveCount(5);
        linhas.Should().OnlyContain(celulas => celulas.Contains(esperado));
    }

    [Fact]
    public async Task Inteligencia_calcula_o_deficit_sem_truncar_o_saldo()
    {
        var item = new EstoqueBaixoApi { NomeProduto = "QUEIJO", QuantidadeAtual = 0.4m, LimiteMinimo = 1 };

        var html = await RenderizarAsync("/Views/Inteligencia/Index.cshtml", new InteligenciaViewModel { EstoqueBaixo = [item] });

        html.Should().Contain("""<span class="badge-critical">-0,6</span>""");
    }

    [Theory]
    [InlineData("0.400", "0,4")]
    [InlineData("5.000", "5")]
    public async Task Produto_sem_variacao_mostra_o_total_sem_zeros_de_escala(string saldo, string esperado)
    {
        var quantidade = decimal.Parse(saldo, System.Globalization.CultureInfo.InvariantCulture);

        var html = await RenderizarAsync("/Views/Produtos/Detail.cshtml",
            new ProdutoDetailViewModel { Produto = new ProdutoDetalhe { Nome = "Queijo", QuantidadeTotalEstoque = quantidade } });

        Regex.Match(html, @"<span class=""text-lg font-extrabold [^""]*"">\s*([^<]*?)\s*</span>").Groups[1].Value.Should().Be(esperado);
    }

    internal static async Task<string> RenderizarAsync(string caminho, object model)
    {
        await using var factory = new WebApplicationFactory<WebTestEntryPoint>();
        using var scope = factory.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(), "Render"));
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var view = (RazorView)scope.ServiceProvider.GetRequiredService<IRazorViewEngine>().GetView(null, caminho, isMainPage: false).View!;
        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var data = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
        // Só a página, sem o _Layout: ele lê a sessão do usuário, que aqui não existe.
        var pagina = view.RazorPage;
        pagina.ViewContext = new ViewContext(action, view, data,
            new TempDataDictionary(http, scope.ServiceProvider.GetRequiredService<ITempDataProvider>()), writer, new HtmlHelperOptions());
        scope.ServiceProvider.GetRequiredService<IRazorPageActivator>().Activate(pagina, pagina.ViewContext);
        await pagina.ExecuteAsync();
        return WebUtility.HtmlDecode(writer.ToString());
    }
}
