using System.Net;
using System.Text;
using EasyStock.Web.Controllers;
using EasyStock.Web.Models.ViewModels.Analytics;
using EasyStock.Web.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Web.UnitTests.Controllers;

/// <summary>
/// #3905: a quantidade dos alertas de validade vem decimal (escala 3) e a mensagem não pode
/// mostrar "5,000 un." onde antes mostrava "5 un.".
/// </summary>
public class AnalyticsAlertaValidadeFracionadaTests
{
    private sealed class AlertasFixos(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var ehAlerta = request.RequestUri!.AbsolutePath.EndsWith("analytics/alertas", StringComparison.Ordinal);
            return Task.FromResult(ehAlerta
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.Forbidden));
        }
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

    private static async Task<string> MensagemAsync(params string[] quantidades)
    {
        var lotes = string.Join(",", quantidades.Select((q, i) =>
            $"{{\"itemEstoqueId\":\"i{i}\",\"produtoId\":\"p1\",\"nomeProduto\":\"Leite\",\"quantidadeAtual\":{q},\"dataValidade\":\"2026-12-30T00:00:00\",\"diasAteVencimento\":3,\"valorEmRisco\":1}}"));
        var api = new ApiClient(new HttpClient(new AlertasFixos($"{{\"data\":[{lotes}]}}")) { BaseAddress = new Uri("http://api.test/") },
            NullLogger<ApiClient>.Instance);
        var http = new DefaultHttpContext { Session = new SessaoEmMemoria() };
        http.Session.SetString("empresa_atual_id", "11111111-1111-1111-1111-111111111111");
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);
        var session = new SessionService(accessor);
        var controller = new AnalyticsController(new AnalyticsService(api, session), session)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };

        var resultado = await controller.Index();

        var vm = resultado.Should().BeOfType<ViewResult>().Subject.Model.Should().BeOfType<AnalyticsViewModel>().Subject;
        return vm.Alertas.Should().ContainSingle().Subject.Mensagem;
    }

    [Fact]
    public async Task Lote_inteiro_com_escala_tres_sai_sem_casas()
    {
        var msg = await MensagemAsync("5.000");
        msg.Should().Be("Vence em 3 dia(s) — 5 un. em risco");
    }

    [Fact]
    public async Task Lotes_fracionados_somam_sem_arredondar()
    {
        var msg = await MensagemAsync("0.400", "0.400");
        msg.Should().Be("Vence em 3 dia(s) — 0,8 un. em risco em 2 lotes");
    }
}
