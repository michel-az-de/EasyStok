using System.Net;
using System.Text;
using EasyStock.Application.Ports.Output;
using EasyStock.Infra.Integrations.DependencyInjection;
using EasyStock.Infra.Integrations.Marketplace.Ifood;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Integrations.UnitTests.Marketplace.Ifood;

/// <summary>F1.2 (#3858): cliente HTTP do iFood contra handler falso. Nenhum teste chama o iFood real.</summary>
public class IfoodApiClientTests
{
    // Valores de teste, sem relação com credencial real.
    private const string ClientId = "id-de-teste";
    private const string ClientSecret = "segredo-de-teste";

    private sealed class Cenario
    {
        public HandlerRoteirizado Handler { get; }
        public CacheEmMemoria Cache { get; } = new();
        public ServiceProvider Provider { get; }
        public IIfoodApi Api => Provider.GetRequiredService<IIfoodApi>();

        public Cenario(Func<HttpRequestMessage, HttpResponseMessage> roteiro, bool comSegredo = true)
        {
            Handler = new HandlerRoteirizado(roteiro);
            var config = new ConfigurationBuilder().AddInMemoryCollection(comSegredo
                ? new Dictionary<string, string?> { ["Ifood:ClientId"] = ClientId, ["Ifood:ClientSecret"] = ClientSecret, ["Ifood:BaseUrl"] = "https://ifood.teste/" }
                : []).Build();
            var services = new ServiceCollection();
            services.AddLogging(b => b.AddProvider(Logs));
            services.AddSingleton<ICacheService>(Cache);
            services.AddIfoodClient(config);
            services.AddHttpClient<IfoodApiClient>().ConfigurePrimaryHttpMessageHandler(() => Handler);
            Provider = services.BuildServiceProvider();
        }

        public ProvedorDeLogDeTeste Logs { get; } = new();
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string corpo) =>
        new(status) { Content = new StringContent(corpo, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Token(string valor, int expira = 21600) =>
        Json(HttpStatusCode.OK, $$"""{"accessToken":"{{valor}}","type":"bearer","expiresIn":{{expira}}}""");

    private static bool EhToken(HttpRequestMessage r) => r.RequestUri!.AbsolutePath.EndsWith("/oauth/token");

    private sealed record Loja(string Id, EstadoLoja State);
    private enum EstadoLoja { Desconhecido = 0, OK, CLOSED }

    [Fact]
    public async Task Token_e_reusado_ate_expirar()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk", expira: 3600) : Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}"""));

        await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");
        await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");
        c.Handler.Pedidos.Count(EhToken).Should().Be(1);

        c.Cache.Avancar(TimeSpan.FromHours(2));
        await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");
        c.Handler.Pedidos.Count(EhToken).Should().Be(2, "passou o prazo do token e o cache o descartou");
    }

    [Fact]
    public async Task Resposta_401_renova_e_repete_uma_vez()
    {
        var tokens = new Queue<string>(["velho", "novo"]);
        var c = new Cenario(r =>
        {
            if (EhToken(r)) return Token(tokens.Dequeue());
            return r.Headers.Authorization!.Parameter == "velho"
                ? Json(HttpStatusCode.Unauthorized, "{}")
                : Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}""");
        });

        var loja = await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        loja!.State.Should().Be(EstadoLoja.OK);
        c.Handler.Pedidos.Count(EhToken).Should().Be(2);
        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(2);
    }

    [Fact]
    public async Task Resposta_401_persistente_falha_apos_uma_repeticao()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.Unauthorized, "{}"));

        var act = () => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        (await act.Should().ThrowAsync<IfoodApiException>()).Which.Status.Should().Be(HttpStatusCode.Unauthorized);
        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(2);
    }

    [Fact]
    public async Task Enum_desconhecido_nao_quebra()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.OK, """{"id":"m1","state":"ESTADO_NOVO_DO_IFOOD"}"""));

        var loja = await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        loja!.State.Should().Be(EstadoLoja.Desconhecido);
    }

    [Fact]
    public async Task Leitura_repete_5xx()
    {
        var falhas = 2;
        var c = new Cenario(r => EhToken(r) ? Token("tk")
            : falhas-- > 0 ? Json(HttpStatusCode.ServiceUnavailable, "{}") : Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}"""));

        var loja = await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        loja!.Id.Should().Be("m1");
        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(3);
    }

    [Fact]
    public async Task Escrita_nao_repete_5xx()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.ServiceUnavailable, "{}"));

        var act = () => c.Api.EscreverAsync(HttpMethod.Post, "order/v1.0/orders/p1/confirm");

        await act.Should().ThrowAsync<IfoodApiException>();
        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(1);
    }

    [Fact]
    public async Task Quatro_xx_nao_repete_salvo_429()
    {
        var c404 = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.NotFound, "{}"));
        var act = () => c404.Api.LerAsync<Loja>("order/v1.0/orders/p1");
        await act.Should().ThrowAsync<IfoodApiException>();
        c404.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(1);

        var limitou = true;
        var c429 = new Cenario(r =>
        {
            if (EhToken(r)) return Token("tk");
            var resposta = limitou ? Json((HttpStatusCode)429, "{}") : Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}""");
            limitou = false;
            return resposta;
        });
        (await c429.Api.LerAsync<Loja>("order/v1.0/orders/p1"))!.Id.Should().Be("m1");
        c429.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(2);
    }

    [Fact]
    public async Task Sem_conteudo_na_leitura_devolve_nulo()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : new HttpResponseMessage(HttpStatusCode.NoContent));

        (await c.Api.LerAsync<Loja>("events/v1.0/events")).Should().BeNull();
    }

    [Fact]
    public void Segredo_ausente_desliga_com_aviso_sem_derrubar_o_host()
    {
        var c = new Cenario(_ => throw new InvalidOperationException("não deve chamar"), comSegredo: false);

        c.Api.Habilitado.Should().BeFalse();
        c.Logs.Avisos.Should().ContainSingle().Which.Should().Contain("Ifood:ClientId").And.NotContain(ClientSecret);
    }

    [Fact]
    public async Task Segredo_e_token_ficam_fora_da_excecao_e_do_log()
    {
        var c = new Cenario(r => EhToken(r)
            ? Json(HttpStatusCode.Unauthorized, $$"""{"code":"Unauthorized","message":"clientSecret {{ClientSecret}} invalido"}""")
            : Json(HttpStatusCode.OK, "{}"));

        var act = () => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        var ex = (await act.Should().ThrowAsync<IfoodApiException>()).Which;
        ex.ToString().Should().NotContain(ClientSecret).And.NotContain(ClientId);
        c.Logs.Todos.Should().OnlyContain(m => !m.Contains(ClientSecret) && !m.Contains("tk"));
    }

    // ─── apoios ──────────────────────────────────────────────────────────────

    private sealed class HandlerRoteirizado(Func<HttpRequestMessage, HttpResponseMessage> roteiro) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Pedidos { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Pedidos.Add(request);
            return Task.FromResult(roteiro(request));
        }
    }

    private sealed class CacheEmMemoria : ICacheService
    {
        private readonly Dictionary<string, (object Valor, DateTimeOffset Expira)> _itens = [];
        private DateTimeOffset _agora = DateTimeOffset.UnixEpoch;

        public void Avancar(TimeSpan t) => _agora += t;

        public Task SetAsync<T>(string key, T value, TimeSpan? ttl = null)
        {
            _itens[key] = (value!, _agora + (ttl ?? TimeSpan.FromDays(1)));
            return Task.CompletedTask;
        }

        public Task<T?> GetAsync<T>(string key) =>
            Task.FromResult(_itens.TryGetValue(key, out var i) && i.Expira > _agora ? (T?)i.Valor : default);

        public Task RemoveAsync(string key) { _itens.Remove(key); return Task.CompletedTask; }
        public Task RemoveAsync(IEnumerable<string> keys) { foreach (var k in keys) _itens.Remove(k); return Task.CompletedTask; }
        public Task<bool> ExistsAsync(string key) => Task.FromResult(_itens.ContainsKey(key));
        public Task<long> IncrementAsync(string key, TimeSpan janela) => Task.FromResult(1L);
    }

    internal sealed class ProvedorDeLogDeTeste : ILoggerProvider
    {
        public List<string> Todos { get; } = [];
        public List<string> Avisos { get; } = [];
        public ILogger CreateLogger(string categoria) => new Registro(this);
        public void Dispose() { }

        private sealed class Registro(ProvedorDeLogDeTeste pai) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel nivel, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
            {
                var msg = fmt(state, ex) + ex;
                pai.Todos.Add(msg);
                if (nivel == LogLevel.Warning) pai.Avisos.Add(msg);
            }
        }
    }
}
