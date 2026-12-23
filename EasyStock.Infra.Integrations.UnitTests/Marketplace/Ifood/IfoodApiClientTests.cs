using System.Net;
using System.Text;
using EasyStock.Application.Ports.Output;
using EasyStock.Infra.Integrations.DependencyInjection;
using EasyStock.Infra.Integrations.Marketplace.Ifood;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;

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
        public RelogioControlavel Relogio { get; } = new();
        public ICacheService CacheDistribuido { get; } = Substitute.For<ICacheService>();
        public ServiceProvider Provider { get; }
        public IIfoodApi Api => Provider.GetRequiredService<IIfoodApi>();
        public ProvedorDeLogDeTeste Logs { get; } = new();

        public Cenario(Func<HttpRequestMessage, HttpResponseMessage> roteiro, string? baseUrl = "https://ifood.teste/")
        {
            Handler = new HandlerRoteirizado(roteiro);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ifood:ClientId"] = ClientId, ["Ifood:ClientSecret"] = ClientSecret, ["Ifood:BaseUrl"] = baseUrl,
            }).Build();
            var services = new ServiceCollection();
            services.AddLogging(b => b.AddProvider(Logs));
            services.AddSingleton<TimeProvider>(Relogio);
            services.AddSingleton(CacheDistribuido);
            services.AddIfoodClient(config);
            services.AddHttpClient<IfoodApiClient>().ConfigurePrimaryHttpMessageHandler(() => Handler);
            Provider = services.BuildServiceProvider();
        }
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

        c.Relogio.Avancar(TimeSpan.FromHours(2));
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
    public async Task Segredo_ausente_desliga_com_aviso_na_partida_sem_derrubar_o_host()
    {
        var logs = new ProvedorDeLogDeTeste();
        using var host = new HostBuilder()
            .ConfigureLogging(b => b.AddProvider(logs))
            .ConfigureServices(s => s.AddIfoodClient(new ConfigurationBuilder().Build()))
            .Build();

        await host.StartAsync();

        // O aviso sai sem ninguém resolver IIfoodApi.
        logs.Avisos.Should().ContainSingle().Which.Should().Contain("Ifood:ClientId");
        host.Services.GetRequiredService<IIfoodApi>().Habilitado.Should().BeFalse();
        await host.StopAsync();
    }

    [Fact]
    public async Task BaseUrl_vazia_cai_no_padrao()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}"""), baseUrl: "");

        await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        c.Handler.Pedidos.Should().OnlyContain(r => r.RequestUri!.Host == "merchant-api.ifood.com.br");
    }

    [Fact]
    public async Task Token_fica_na_memoria_do_processo_e_nao_vai_para_o_cache_distribuido()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}"""));

        await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        await c.CacheDistribuido.DidNotReceiveWithAnyArgs().SetAsync<string>(default!, default!, default);
        c.Handler.Pedidos.Count(EhToken).Should().Be(1);
    }

    [Fact]
    public async Task Chamadas_simultaneas_com_cache_vazio_pedem_um_token_so()
    {
        var portao = new TaskCompletionSource();
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}"""));
        c.Handler.PortaoDoToken = portao.Task;

        var a = c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");
        var b = c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m2");
        await Task.Delay(300); // as duas passam pela primeira checagem e a segunda espera a trava
        portao.SetResult();
        await Task.WhenAll(a, b);

        c.Handler.Pedidos.Count(EhToken).Should().Be(1);
    }

    [Theory]
    [InlineData(50, 1)]
    [InlineData(56, 2)]
    public async Task Token_de_1h_renova_com_a_margem_de_5_min(int minutos, int pedidosDeToken)
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk", expira: 3600) : Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}"""));
        await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        c.Relogio.Avancar(TimeSpan.FromMinutes(minutos));
        await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        c.Handler.Pedidos.Count(EhToken).Should().Be(pedidosDeToken);
    }

    [Fact]
    public async Task Resposta_401_numa_escrita_renova_e_repete_uma_vez_com_o_corpo_integro()
    {
        var tokens = new Queue<string>(["velho", "novo"]);
        var c = new Cenario(r =>
        {
            if (EhToken(r)) return Token(tokens.Dequeue());
            return r.Headers.Authorization!.Parameter == "velho"
                ? Json(HttpStatusCode.Unauthorized, "{}")
                : new HttpResponseMessage(HttpStatusCode.Accepted);
        });

        await c.Api.EscreverAsync(HttpMethod.Post, "order/v1.0/orders/p1/cancel", new { reason = "motivo", codigo = 501 });

        var escritas = c.Handler.Pedidos.Zip(c.Handler.Corpos).Where(p => !EhToken(p.First)).ToList();
        escritas.Should().HaveCount(2);
        escritas.Select(p => p.Second).Distinct().Should().ContainSingle().Which.Should().Contain("motivo").And.Contain("501");
        c.Handler.Pedidos.Count(EhToken).Should().Be(2);
    }

    [Fact]
    public async Task Resposta_429_respeita_o_Retry_After()
    {
        var limitou = true;
        var c = new Cenario(r =>
        {
            if (EhToken(r)) return Token("tk");
            if (!limitou) return Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}""");
            limitou = false;
            var resposta = Json((HttpStatusCode)429, "{}");
            resposta.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
            return resposta;
        });

        var relogio = System.Diagnostics.Stopwatch.StartNew();
        await c.Api.LerAsync<Loja>("order/v1.0/orders/p1");

        relogio.Elapsed.Should().BeGreaterThan(TimeSpan.FromMilliseconds(1800), "o backoff padrão esperaria cerca de 200 ms");
    }

    [Theory]
    [InlineData("\"1\"")]
    [InlineData("1")]
    [InlineData("\"OK,CLOSED\"")]
    [InlineData("\"\"")]
    public async Task Enum_numerico_ou_em_lista_vira_Desconhecido(string valor)
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.OK, $$"""{"id":"m1","state":{{valor}}}"""));

        (await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1"))!.State.Should().Be(EstadoLoja.Desconhecido);
    }

    [Fact]
    public async Task Enum_conhecido_e_lido_sem_diferenciar_caixa()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.OK, """{"id":"m1","state":"closed"}"""));

        (await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1"))!.State.Should().Be(EstadoLoja.CLOSED);
    }

    [Fact]
    public async Task Segredo_e_token_ficam_fora_da_excecao_e_do_log()
    {
        const string tokenEmitido = "token-emitido-abc123";
        var c = new Cenario(r => EhToken(r)
            ? Json(HttpStatusCode.Unauthorized, $$"""{"code":"Unauthorized","message":"clientSecret {{ClientSecret}} invalido"}""")
            : Json(HttpStatusCode.OK, "{}"));

        var act = () => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        var ex = (await act.Should().ThrowAsync<IfoodApiException>()).Which;
        ex.ToString().Should().NotContain(ClientSecret).And.NotContain(ClientId);
        c.Logs.Todos.Should().NotBeEmpty().And.OnlyContain(m => !m.Contains(ClientSecret) && !m.Contains(ClientId) && !m.Contains(tokenEmitido));
    }

    [Fact]
    public async Task Caminho_feliz_nao_deixa_token_nem_segredo_no_log_nem_na_excecao()
    {
        const string tokenEmitido = "token-emitido-abc123";
        var c = new Cenario(r => EhToken(r) ? Token(tokenEmitido) : Json(HttpStatusCode.NotFound, $$"""{"code":"NF","message":"{{tokenEmitido}} {{ClientSecret}}"}"""));

        var act = () => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        var ex = (await act.Should().ThrowAsync<IfoodApiException>()).Which;
        ex.ToString().Should().NotContain(tokenEmitido).And.NotContain(ClientSecret);
        c.Logs.Todos.Should().OnlyContain(m => !m.Contains(tokenEmitido) && !m.Contains(ClientSecret));
        c.Handler.Pedidos.Should().Contain(r => r.Headers.Authorization != null, "o token foi de fato usado na chamada");
    }

    // ─── eventos: polling e ack (F1.3, #3859) ────────────────────────────────

    private const string EventoJson =
        """[{"id":"e1","code":"PLC","fullCode":"PLACED","orderId":"p1","merchantId":"m1","createdAt":"2026-12-22T10:00:00.000Z"}]""";

    [Fact]
    public async Task Polling_manda_as_lojas_no_header_e_le_os_eventos()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.OK, EventoJson));

        var eventos = await c.Api.BuscarEventosAsync(["m1", "m2"], CancellationToken.None);

        var pedido = c.Handler.Pedidos.Single(r => !EhToken(r));
        pedido.Method.Should().Be(HttpMethod.Get);
        pedido.RequestUri!.AbsolutePath.Should().EndWith("/events/v1.0/events:polling");
        pedido.Headers.GetValues("x-polling-merchants").Should().ContainSingle().Which.Should().Be("m1,m2");
        eventos.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new IfoodEvento("e1", "PLC", "PLACED", "p1", "m1", new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public async Task Polling_403_com_lojas_recusadas_leva_a_lista_na_excecao_sem_repetir()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk")
            : Json(HttpStatusCode.Forbidden, """{"code":"Forbidden","unauthorizedMerchants":["m2","M3"]}"""));

        var act = () => c.Api.BuscarEventosAsync(["m1", "m2", "m3"], CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<IfoodApiException>()).Which;
        ex.Status.Should().Be(HttpStatusCode.Forbidden);
        ex.LojasRecusadas.Should().Equal("m2", "M3");
        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(1);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"unauthorizedMerchants":[]}""")]
    [InlineData("""{"unauthorizedMerchants":"m2"}""")]
    [InlineData("nao e json")]
    public async Task Polling_403_sem_lista_legivel_tem_lista_vazia(string corpo)
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.Forbidden, corpo));

        var act = () => c.Api.BuscarEventosAsync(["m1"], CancellationToken.None);

        (await act.Should().ThrowAsync<IfoodApiException>()).Which.LojasRecusadas.Should().BeEmpty();
    }

    [Fact]
    public async Task Polling_401_renova_o_token_e_repete_uma_vez()
    {
        var chamadas = 0;
        var c = new Cenario(r => EhToken(r) ? Token("tk" + ++chamadas)
            : r.Headers.Authorization!.Parameter == "tk1" ? Json(HttpStatusCode.Unauthorized, "{}") : Json(HttpStatusCode.OK, EventoJson));

        (await c.Api.BuscarEventosAsync(["m1"], CancellationToken.None)).Should().HaveCount(1);
        c.Handler.Pedidos.Count(EhToken).Should().Be(2);
    }

    [Fact]
    public async Task Polling_429_nao_repete_e_falha_para_o_proximo_ciclo()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json((HttpStatusCode)429, "{}"));

        var act = () => c.Api.BuscarEventosAsync(["m1"], CancellationToken.None);

        (await act.Should().ThrowAsync<IfoodApiException>()).Which.Status.Should().Be((HttpStatusCode)429);
        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(1);
    }

    [Fact]
    public async Task Polling_sem_evento_204_devolve_lista_vazia()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : new HttpResponseMessage(HttpStatusCode.NoContent));

        (await c.Api.BuscarEventosAsync(["m1"], CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task Polling_nao_para_quando_o_disjuntor_de_leitura_das_lojas_abriu()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk")
            : r.RequestUri!.AbsolutePath.Contains("events:polling") ? Json(HttpStatusCode.OK, EventoJson)
            : Json(HttpStatusCode.ServiceUnavailable, "{}"));
        for (var i = 0; i < 4; i++)
        {
            try { await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m-com-falha"); }
            catch (Exception) { /* abre o disjuntor de leitura */ }
        }
        var leitura = () => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m-com-falha");
        (await leitura.Should().ThrowAsync<HttpRequestException>()).Which.Message.Should().Contain("temporariamente");

        (await c.Api.BuscarEventosAsync(["m1"], CancellationToken.None)).Should().HaveCount(1);
    }

    [Fact]
    public async Task Ack_envia_os_ids_e_aceita_202()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : new HttpResponseMessage(HttpStatusCode.Accepted));

        await c.Api.ConfirmarEventosAsync(["e1", "e2"], CancellationToken.None);

        var i = c.Handler.Pedidos.FindIndex(r => !EhToken(r));
        c.Handler.Pedidos[i].Method.Should().Be(HttpMethod.Post);
        c.Handler.Pedidos[i].RequestUri!.AbsolutePath.Should().EndWith("/events/v1.0/events/acknowledgment");
        c.Handler.Corpos[i].Should().Be("""[{"id":"e1"},{"id":"e2"}]""");
    }

    [Fact]
    public async Task Ack_de_mais_de_2000_ids_vai_em_lotes()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : new HttpResponseMessage(HttpStatusCode.Accepted));

        await c.Api.ConfirmarEventosAsync(Enumerable.Range(0, 2001).Select(n => $"e{n}").ToList(), CancellationToken.None);

        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(2);
    }

    // ─── apoios ──────────────────────────────────────────────────────────────

    private sealed class HandlerRoteirizado(Func<HttpRequestMessage, HttpResponseMessage> roteiro) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Pedidos { get; } = [];
        public List<string?> Corpos { get; } = [];

        /// <summary>Quando definido, a resposta do token só sai depois dele (para sobrepor chamadas).</summary>
        public Task? PortaoDoToken { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var corpo = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            lock (Pedidos) { Pedidos.Add(request); Corpos.Add(corpo); }
            if (PortaoDoToken is not null && request.RequestUri!.AbsolutePath.EndsWith("/oauth/token")) await PortaoDoToken;
            return roteiro(request);
        }
    }

    private sealed class RelogioControlavel : TimeProvider
    {
        private DateTimeOffset _agora = DateTimeOffset.UnixEpoch;
        public void Avancar(TimeSpan t) => _agora += t;
        public override DateTimeOffset GetUtcNow() => _agora;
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
