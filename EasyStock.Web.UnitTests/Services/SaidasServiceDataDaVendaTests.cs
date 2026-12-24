using System.Net;
using System.Text;
using System.Text.Json;
using EasyStock.Web.Helpers;
using EasyStock.Web.Models.ViewModels.Saidas;
using EasyStock.Web.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Web.UnitTests.Services;

/// <summary>
/// #3809: o dia escolhido na saída é o dia de Brasília. Meia-noite UTC caía às 21h do dia anterior.
/// </summary>
public class SaidasServiceDataDaVendaTests
{
    private static readonly DateOnly Dia = new(2026, 12, 10);
    private static readonly DateTime InicioDoDia = new(2026, 12, 10, 3, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Dia_escolhido_vira_meia_noite_de_Brasilia_na_venda_saida_e_envio()
    {
        var corpo = await EnviarAsync(new SaidaFormViewModel
        {
            DtVenda = Dia,
            DtSaida = Dia.AddDays(1),
            DtEnvio = Dia.AddDays(2),
        });

        Data(corpo, "dataVenda").Should().Be(InicioDoDia);
        Data(corpo, "dataSaida").Should().Be(InicioDoDia.AddDays(1));
        Data(corpo, "dataEnvio").Should().Be(InicioDoDia.AddDays(2));
    }

    [Fact]
    public async Task Envio_no_mesmo_dia_nao_fica_antes_da_venda()
    {
        var corpo = await EnviarAsync(new SaidaFormViewModel { DtVenda = Dia, DtEnvio = Dia });

        Data(corpo, "dataVenda").Should().Be(InicioDoDia);
        Data(corpo, "dataSaida").Should().Be(InicioDoDia);
        Data(corpo, "dataEnvio").Should().Be(InicioDoDia);
    }

    [Fact]
    public async Task Venda_de_hoje_cai_dentro_do_dia_de_Brasilia_ate_agora()
    {
        var hoje = BrazilTime.Today();

        var corpo = await EnviarAsync(new SaidaFormViewModel { DtVenda = hoje });

        var inicioDeHoje = BrazilTime.DeBrasiliaParaUtc(hoje.ToDateTime(TimeOnly.MinValue));
        Data(corpo, "dataVenda").Should().BeOnOrAfter(inicioDeHoje).And.BeOnOrBefore(DateTime.UtcNow);
    }

    private static DateTime Data(JsonElement corpo, string campo) =>
        corpo.GetProperty(campo).GetDateTime().ToUniversalTime();

    private static async Task<JsonElement> EnviarAsync(SaidaFormViewModel vm)
    {
        var handler = new CorpoHandler();
        var api = new ApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://api.test/") },
            NullLogger<ApiClient>.Instance);
        var http = new DefaultHttpContext { Session = new SessaoEmMemoria() };
        http.Session.SetString("empresa_atual_id", "11111111-1111-1111-1111-111111111111");
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);

        await new SaidasService(api, new SessionService(accessor)).CriarAsync(vm);

        return JsonDocument.Parse(handler.Corpo!).RootElement;
    }

    private sealed class CorpoHandler : HttpMessageHandler
    {
        public string? Corpo { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Corpo = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":{}}", Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class SessaoEmMemoria : ISession
    {
        private readonly Dictionary<string, byte[]> _store = [];

        public bool IsAvailable => true;
        public string Id => "teste";
        public IEnumerable<string> Keys => _store.Keys;
        public void Clear() => _store.Clear();
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string key) => _store.Remove(key);
        public void Set(string key, byte[] value) => _store[key] = value;
        public bool TryGetValue(string key, out byte[] value) => _store.TryGetValue(key, out value!);
    }
}
