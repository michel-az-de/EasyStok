using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EasyStock.Application.UseCases.Inteligencia.EstoqueBaixo;
using EasyStock.Application.UseCases.Inteligencia.ItensParados;
using EasyStock.Application.UseCases.Inteligencia.ProjecaoRuptura;
using EasyStock.Application.UseCases.Inteligencia.ProximoVencimento;
using EasyStock.Application.UseCases.Inteligencia.SugestaoReposicao;
using EasyStock.Web.Controllers;
using EasyStock.Web.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Web.UnitTests.Views;

/// <summary>
/// #3916: do JSON da API à página. O corpo sai dos próprios records da API, então renomear ou trocar o tipo de um campo
/// quebra aqui; o lado do endpoint está em <c>PaineisDaInteligenciaE2ETests</c>.
/// </summary>
public class InteligenciaPaineisTests
{
    private const string NadaNoPainel = "Nenhum item|Nenhuma reposição|Nenhuma ruptura";
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly DateTime Data = new(2026, 12, 24);

    private static readonly Dictionary<string, object> Paineis = new()
    {
        ["estoque-baixo"] = new EstoqueBaixoResult(Guid.Empty, Id, "Baixo", null, 0.4m, 6),
        ["proximo-vencimento"] = new ProximoVencimentoResult(Id, Id, "Vencendo", null, 1.5m, Data, 3, 10m),
        ["parados"] = new ItensParadosResult(Id, Id, "Parado", null, 2.5m, Data, 95, 10m),
        ["sugestao-reposicao"] = new SugestaoReposicaoResult(Guid.Empty, Id, "Repor", null, 3.5m, 6, 10m, 50m, 0.7m, 5),
        ["projecao-ruptura"] = new ProjecaoRupturaResult(Id, Id, "Rompe", null, 4.5m, 0.9m, 5, Data),
    };

    [Fact]
    public async Task Cada_painel_mostra_o_item_que_a_API_devolveu()
    {
        var html = await AbrirAsync(_ => HttpStatusCode.OK);

        Celulas(html, "Baixo").Should().Equal("Baixo", "0,4", "6", "-5,6");
        Celulas(html, "Vencendo").Should().Equal("Vencendo", "3 d", "1,5", "R$ 15,00");
        Celulas(html, "Parado").Should().Equal("Parado", "95 d", "2,5", "R$ 25,00");
        Celulas(html, "Repor").Should().Equal("Repor", "3,5", "0,70", "5 d");
        Celulas(html, "Rompe").Should().Equal("Rompe", "4,5", "0,90", "5 d", "24/12/2026");
        html.Should().NotMatchRegex(NadaNoPainel).And.NotContain("Não foi possível carregar");
    }

    [Theory]
    [InlineData("estoque-baixo")]
    [InlineData("proximo-vencimento")]
    [InlineData("parados")]
    [InlineData("sugestao-reposicao")]
    [InlineData("projecao-ruptura")]
    public async Task Falha_de_uma_chamada_aparece_so_naquele_painel(string rota)
    {
        var html = await AbrirAsync(r => r == rota ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);

        html.Should().NotMatchRegex(NadaNoPainel);
        Regex.Count(html, "Não foi possível carregar").Should().Be(1);
        Regex.Count(html, "<table").Should().Be(4);
    }

    [Fact]
    public async Task Sem_permissao_de_relatorios_sai_um_aviso_so()
    {
        var html = await AbrirAsync(_ => HttpStatusCode.Forbidden);

        html.Should().Contain("Inteligência indisponível").And.NotMatchRegex(NadaNoPainel).And.NotContain("Tentar de novo");
    }

    [Fact]
    public async Task Falha_dos_indicadores_nao_vira_estoque_zerado()
    {
        var html = await AbrirAsync(r => r == "board" ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);

        html.Should().Contain("Não foi possível carregar os indicadores").And.NotContain("Itens em estoque");
        Regex.Count(html, "<table").Should().Be(5);
    }

    [Fact]
    public async Task Lista_vazia_continua_dizendo_que_nao_ha_item()
    {
        var html = await AbrirAsync(_ => HttpStatusCode.OK, Paineis.Keys.Select(r => (r, (object?)null)).ToArray());

        html.Should().MatchRegex(NadaNoPainel).And.NotContain("Não foi possível carregar").And.NotContain("<table");
    }

    [Fact]
    public async Task Item_ja_vencido_sai_como_vencido()
    {
        var html = await AbrirAsync(_ => HttpStatusCode.OK, ("proximo-vencimento",
            new ProximoVencimentoResult(Id, Id, "Vencendo", null, 1m, Data, -2, 10m)));

        Celulas(html, "Vencendo")[1].Should().Be("vencido");
    }

    private static List<string> Celulas(string html, string nome)
    {
        var linha = Regex.Matches(html, "<tr[^>]*>.*?</tr>", RegexOptions.Singleline).Single(m => Regex.IsMatch(m.Value, $@">\s*{nome}\s*<"));
        return Regex.Matches(linha.Value, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline)
            .Select(m => Regex.Replace(m.Groups[1].Value, "<[^>]+>", "").Trim()).ToList();
    }

    private static async Task<string> AbrirAsync(Func<string, HttpStatusCode> status, params (string Rota, object? Item)[] trocas)
    {
        var itens = Paineis.ToDictionary(p => p.Key, p => (object?)p.Value);
        foreach (var (rota, item) in trocas) itens[rota] = item;
        var api = new ApiClient(new HttpClient(new ApiFalsa(status, itens)) { BaseAddress = new Uri("http://api.test/") }, NullLogger<ApiClient>.Instance);
        var http = new DefaultHttpContext { Session = Substitute.For<ISession>() };
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);
        var session = new SessionService(accessor);
        var controller = new InteligenciaController(new InteligenciaService(api, session), session)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };

        var resultado = (ViewResult)await controller.Index();
        return await QuantidadeFracionadaNasViewsTests.RenderizarAsync("/Views/Inteligencia/Index.cshtml", resultado.Model!);
    }

    private sealed class ApiFalsa(Func<string, HttpStatusCode> status, Dictionary<string, object?> itens) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var rota = request.RequestUri!.Segments[^1];
            object data = itens.TryGetValue(rota, out var item) ? (item is null ? [] : new[] { item }) : new { quantidadeEmEstoque = 1 };
            var corpo = JsonSerializer.Serialize(new { data }, JsonSerializerOptions.Web);
            return Task.FromResult(new HttpResponseMessage(status(rota)) { Content = new StringContent(corpo, Encoding.UTF8, "application/json") });
        }
    }
}
