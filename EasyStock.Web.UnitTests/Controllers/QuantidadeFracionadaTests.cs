using System.Globalization;
using System.Net;
using System.Text;
using EasyStock.Web.Controllers;
using EasyStock.Web.Models.ViewModels.Estoque;
using EasyStock.Web.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Web.UnitTests.Controllers;

/// <summary>
/// #3840: a reposição fracionada (2,5 kg) aparece inteira em Entradas e nos CSVs, e a saída
/// rápida recusa o lote fracionado em vez de truncar.
/// </summary>
public class QuantidadeFracionadaTests
{
    private sealed class RespostaFixa(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }

    private sealed class SessaoEmMemoria : ISession
    {
        private readonly Dictionary<string, byte[]> _store = new(StringComparer.Ordinal);
        public bool IsAvailable => true;
        public string Id => "test";
        public IEnumerable<string> Keys => _store.Keys;
        public void Clear() => _store.Clear();
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string key) => _store.Remove(key);
        public void Set(string key, byte[] value) => _store[key] = value;
        public bool TryGetValue(string key, out byte[] value) => _store.TryGetValue(key, out value!);
    }

    private static (ApiClient Api, SessionService Session, DefaultHttpContext Http) Montar(string json)
    {
        var api = new ApiClient(new HttpClient(new RespostaFixa(json)) { BaseAddress = new Uri("http://api.test/") },
            NullLogger<ApiClient>.Instance);
        var http = new DefaultHttpContext { Session = new SessaoEmMemoria() };
        http.Session.SetString("empresa_atual_id", "11111111-1111-1111-1111-111111111111");
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);
        return (api, new SessionService(accessor), http);
    }

    private const string Movimentacoes = """
        {"data":[
          {"id":"a","produtoId":"p","tipo":"Entrada","natureza":"reposicao","quantidade":2.5,"dataMovimentacao":"2026-12-10T10:00:00"},
          {"id":"b","produtoId":"p","tipo":"Entrada","natureza":"reposicao","quantidade":{"value":0.5},"dataMovimentacao":"2026-12-10T11:00:00"},
          {"id":"c","produtoId":"p","tipo":"Entrada","natureza":"reposicao","quantidade":2.000,"dataMovimentacao":"2026-12-10T12:00:00"},
          {"id":"d","produtoId":"p","tipo":"Entrada","natureza":"reposicao","quantidade":0.125,"dataMovimentacao":"2026-12-10T13:00:00"}
        ],"meta":{"page":1,"pages":1,"total":4,"limit":1000}}
        """;

    private static string LerCsv(IActionResult r) =>
        Encoding.UTF8.GetString(r.Should().BeOfType<FileContentResult>().Subject.FileContents);

    [Fact]
    public async Task Csv_de_entradas_mostra_a_quantidade_fracionada()
    {
        var (api, session, http) = Montar(Movimentacoes);
        var ctrl = new EntradasController(new EntradasService(api, session), new EstoqueService(api, session), session)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };

        var csv = LerCsv(await ctrl.ExportarCsv());

        var sep = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        csv.Should().Contain($";2{sep}5;").And.Contain($";0{sep}5;").And.Contain($";0{sep}125;").And.Contain(";2;").And.NotContain($"2{sep}000");
    }

    [Fact]
    public async Task Csv_de_saidas_mostra_a_quantidade_fracionada()
    {
        var (api, session, http) = Montar(Movimentacoes);
        var ctrl = new SaidasController(new SaidasService(api, session), session)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };

        var csv = LerCsv(await ctrl.ExportarCsv());

        var sep = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        csv.Should().Contain($";2{sep}5;").And.Contain($";0{sep}5;").And.Contain($";0{sep}125;").And.Contain(";2;").And.NotContain($"2{sep}000");
    }

    [Theory]
    [InlineData("2.5", 2.5)]
    [InlineData("0.5", 0.5)]
    public void Movimentacao_le_a_quantidade_como_decimal(string json, double esperado)
    {
        var m = System.Text.Json.JsonSerializer.Deserialize<EasyStock.Web.Models.Api.Movimentacao>(
            $$"""{"id":"a","produtoId":"p","quantidade":{{json}} }""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        m.Qty.Should().Be((decimal)esperado);
    }

    private static async Task<IActionResult> QuickSaida(decimal qty)
    {
        var (api, session, http) = Montar($$"""
            {"data":{"id":"i","produtoId":"p","varId":"v","sku":"s","qty":{{qty.ToString(CultureInfo.InvariantCulture)}},"status":"ok"} }
            """);
        var ctrl = new EstoqueController(new EstoqueService(api, session), new SaidasService(api, session), session,
            NullLogger<EstoqueController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };
        return await ctrl.QuickSaida(new QuickSaidaRequest { EstoqueId = "i", Qty = 1, Natureza = "perda", Motivo = "x" });
    }

    [Theory]
    [InlineData(3.5)]
    [InlineData(0.5)]
    public async Task Saida_rapida_recusa_lote_fracionado_e_manda_para_o_console(decimal qty)
    {
        var r = await QuickSaida(qty);

        var bad = r.Should().BeOfType<BadRequestObjectResult>().Subject;
        bad.Value!.ToString().Should().Contain("console");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    public async Task Saida_rapida_nao_recusa_lote_inteiro(decimal qty)
    {
        var r = await QuickSaida(qty);

        (r is BadRequestObjectResult b && b.Value!.ToString()!.Contains("console")).Should().BeFalse();
    }
}
