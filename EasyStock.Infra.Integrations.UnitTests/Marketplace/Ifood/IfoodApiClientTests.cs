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
        await c.Handler.TokenPedido.Task; // a primeira está dentro da trava, com o pedido de token no handler
        var b = c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m2"); // devolve já esperando a trava (tudo antes dela é síncrono)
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

    private static HttpResponseMessage Limitado(System.Net.Http.Headers.RetryConditionHeaderValue? retryAfter)
    {
        var resposta = Json((HttpStatusCode)429, "{}");
        resposta.Headers.RetryAfter = retryAfter;
        return resposta;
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
            return Limitado(new(TimeSpan.FromSeconds(2)));
        });

        await c.Api.LerAsync<Loja>("order/v1.0/orders/p1");

        c.Relogio.Esperas.Should().Equal(TimeSpan.FromSeconds(2));
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(60, 10)]
    public async Task Retry_After_em_data_HTTP_espera_ate_a_data_com_teto_de_10_s(int segundosAdiante, int esperado)
    {
        var limitou = true;
        var c = new Cenario(r =>
        {
            if (EhToken(r)) return Token("tk");
            if (!limitou) return Json(HttpStatusCode.OK, """{"id":"m1","state":"OK"}""");
            limitou = false;
            return Limitado(new(DateTimeOffset.UnixEpoch.AddSeconds(segundosAdiante)));
        });

        await c.Api.LerAsync<Loja>("order/v1.0/orders/p1");

        c.Relogio.Esperas.Should().Equal(TimeSpan.FromSeconds(esperado));
    }

    [Fact]
    public async Task Leitura_espera_1_2_e_4_s_entre_as_tentativas()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.ServiceUnavailable, "{}"));

        var act = () => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        await act.Should().ThrowAsync<IfoodApiException>();
        c.Relogio.Esperas.Should().Equal(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task Rate_limit_429_seguido_nao_abre_o_disjuntor()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Limitado(null));

        for (var i = 0; i < 3; i++) // 3 leituras x 4 tentativas = 12 respostas 429, acima do mínimo do disjuntor (8)
            await FluentActions.Awaiting(() => c.Api.LerAsync<Loja>("order/v1.0/orders/p1")).Should().ThrowAsync<IfoodApiException>();
        await FluentActions.Awaiting(() => c.Api.LerAsync<Loja>("order/v1.0/orders/p1")).Should().ThrowAsync<IfoodApiException>();

        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(16, "o circuito segue fechado e a quarta leitura saiu");
    }

    [Fact]
    public async Task Disjuntor_aberto_por_5xx_nao_deixa_a_chamada_sair_e_vira_HttpRequestException()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.ServiceUnavailable, "{}"));
        for (var i = 0; i < 8; i++)
            await FluentActions.Awaiting(() => c.Api.EscreverAsync(HttpMethod.Post, "order/v1.0/orders/p1/confirm")).Should().ThrowAsync<IfoodApiException>();

        var act = () => c.Api.EscreverAsync(HttpMethod.Post, "order/v1.0/orders/p1/confirm");

        await act.Should().ThrowAsync<HttpRequestException>();
        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(8);
    }

    [Fact]
    public async Task Falha_de_token_com_5_chamadas_concorrentes_faz_um_POST_so()
    {
        var portao = new TaskCompletionSource();
        var c = new Cenario(r => EhToken(r) ? Json(HttpStatusCode.Unauthorized, """{"code":"Unauthorized"}""") : Json(HttpStatusCode.OK, "{}"));
        c.Handler.PortaoDoToken = portao.Task;

        var chamadas = new List<Task<Loja?>> { c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m0") };
        await c.Handler.TokenPedido.Task;
        for (var i = 1; i < 5; i++) chamadas.Add(c.Api.LerAsync<Loja>($"merchant/v1.0/merchants/m{i}"));
        portao.SetResult();

        foreach (var chamada in chamadas)
            await FluentActions.Awaiting(() => chamada).Should().ThrowAsync<IfoodApiException>();
        c.Handler.Pedidos.Count(EhToken).Should().Be(1);
    }

    [Fact]
    public async Task Falha_de_token_e_esquecida_depois_da_memoria_da_falha()
    {
        var c = new Cenario(r => EhToken(r) ? Json(HttpStatusCode.ServiceUnavailable, "{}") : Json(HttpStatusCode.OK, "{}"));
        await FluentActions.Awaiting(() => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1")).Should().ThrowAsync<IfoodApiException>();

        c.Relogio.Avancar(IfoodTokenArmazem.MemoriaDaFalha + TimeSpan.FromSeconds(1));
        await FluentActions.Awaiting(() => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1")).Should().ThrowAsync<IfoodApiException>();

        c.Handler.Pedidos.Count(EhToken).Should().Be(2);
    }

    [Fact]
    public async Task Timeout_do_POST_de_token_tambem_fica_na_memoria_da_falha()
    {
        var c = new Cenario(r => EhToken(r)
            ? throw new TaskCanceledException("timeout", new TimeoutException())
            : Json(HttpStatusCode.OK, "{}"));

        await FluentActions.Awaiting(() => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1")).Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m2")).Should().ThrowAsync<OperationCanceledException>();

        c.Handler.Pedidos.Count(EhToken).Should().Be(1, "a segunda chamada reaproveita a falha sem esperar outro timeout");
    }

    [Fact]
    public async Task Cancelamento_de_quem_chama_nao_fica_na_memoria_da_falha()
    {
        var portao = new TaskCompletionSource();
        var c = new Cenario(r => EhToken(r) ? Token("tk") : Json(HttpStatusCode.OK, "{}"));
        c.Handler.PortaoDoToken = portao.Task;
        using var cts = new CancellationTokenSource();

        var cancelada = c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1", cts.Token);
        await c.Handler.TokenPedido.Task; // cancela com o POST do token em voo, dentro do catch do armazém
        await cts.CancelAsync();
        await FluentActions.Awaiting(() => cancelada).Should().ThrowAsync<OperationCanceledException>();
        portao.SetResult();
        await c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1");

        c.Handler.Pedidos.Count(EhToken).Should().Be(2);
        c.Handler.Pedidos.Count(r => !EhToken(r)).Should().Be(1);
    }

    [Fact]
    public async Task Token_com_corpo_vazio_vira_SEM_TOKEN()
    {
        var c = new Cenario(r => EhToken(r) ? Json(HttpStatusCode.OK, "{}") : Json(HttpStatusCode.OK, "{}"));

        var ex = (await FluentActions.Awaiting(() => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1")).Should().ThrowAsync<IfoodApiException>()).Which;

        ex.Codigo.Should().Be("SEM_TOKEN");
    }

    [Fact]
    public async Task Erro_com_corpo_html_fica_so_com_o_status()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk")
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>nao achei</html>", Encoding.UTF8, "text/html") });

        var ex = (await FluentActions.Awaiting(() => c.Api.LerAsync<Loja>("order/v1.0/orders/p1")).Should().ThrowAsync<IfoodApiException>()).Which;

        ex.Status.Should().Be(HttpStatusCode.NotFound);
        ex.Codigo.Should().BeNull();
    }

    [Fact]
    public async Task Timeout_do_HttpClient_sai_como_cancelamento_e_nao_como_tipo_do_Polly()
    {
        var c = new Cenario(r => EhToken(r) ? Token("tk") : throw new TaskCanceledException("estouro", new TimeoutException()));

        var act = () => c.Api.EscreverAsync(HttpMethod.Post, "order/v1.0/orders/p1/confirm");

        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.InnerException.Should().BeOfType<TimeoutException>();
    }

    [Fact]
    public async Task Cancelamento_de_quem_chama_nao_chega_ao_iFood()
    {
        var c = new Cenario(r => Json(HttpStatusCode.OK, "{}"));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => c.Api.LerAsync<Loja>("merchant/v1.0/merchants/m1", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        c.Handler.Pedidos.Should().BeEmpty();
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task EscreverAsync_recusa_verbo_de_leitura(string verbo)
    {
        var c = new Cenario(r => Json(HttpStatusCode.OK, "{}"));

        var act = () => c.Api.EscreverAsync(new HttpMethod(verbo), "merchant/v1.0/merchants/m1");

        await act.Should().ThrowAsync<ArgumentException>();
        c.Handler.Pedidos.Should().BeEmpty();
    }

    [Theory]
    [InlineData("http://ifood.teste/")]
    [InlineData("merchant-api.ifood.com.br")]
    public async Task BaseUrl_invalida_desliga_com_erro_citando_a_chave_sem_derrubar_o_host(string baseUrl)
    {
        var logs = new ProvedorDeLogDeTeste();
        using var host = new HostBuilder()
            .ConfigureLogging(l => l.AddProvider(logs))
            .ConfigureServices(s => s.AddIfoodClient(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ifood:ClientId"] = ClientId, ["Ifood:ClientSecret"] = ClientSecret, ["Ifood:BaseUrl"] = baseUrl,
            }).Build()))
            .Build();

        await host.StartAsync();

        host.Services.GetRequiredService<IIfoodApi>().Habilitado.Should().BeFalse();
        logs.Avisos.Should().ContainSingle().Which.Should().Contain("Ifood:BaseUrl").And.NotContain(ClientSecret);
        await host.StopAsync();
    }

    [Fact]
    public void BaseUrl_http_em_loopback_e_aceita_para_teste()
    {
        var c = new Cenario(r => Json(HttpStatusCode.OK, "{}"), "http://localhost:5099/");

        c.Api.Habilitado.Should().BeTrue();
    }

    [Fact]
    public void Modo_so_Worker_deixa_o_host_sem_falar_com_o_iFood()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ifood:ClientId"] = ClientId, ["Ifood:ClientSecret"] = ClientSecret, ["Ifood:ModoSoWorker"] = "true",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIfoodClient(config);

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IIfoodApi>().Should().BeOfType<IfoodDesligado>().Which.Habilitado.Should().BeFalse();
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

        /// <summary>Completa quando o pedido de token chega ao handler: prova determinística de que a trava está tomada.</summary>
        public TaskCompletionSource TokenPedido { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var corpo = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            lock (Pedidos) { Pedidos.Add(request); Corpos.Add(corpo); }
            if (request.RequestUri!.AbsolutePath.EndsWith("/oauth/token"))
            {
                TokenPedido.TrySetResult();
                if (PortaoDoToken is not null) await PortaoDoToken.WaitAsync(ct);
            }
            return roteiro(request);
        }
    }

    /// <summary>
    /// Relógio do teste. Espera de retry (menos de 30 s) passa na hora: o relógio anda o que foi pedido e o valor fica
    /// em <see cref="Esperas"/>, sem dormir. O timeout de 30 s do pipeline não dispara sozinho.
    /// </summary>
    private sealed class RelogioControlavel : TimeProvider
    {
        private DateTimeOffset _agora = DateTimeOffset.UnixEpoch;
        public List<TimeSpan> Esperas { get; } = [];
        public void Avancar(TimeSpan t) => _agora += t;
        public override DateTimeOffset GetUtcNow() => _agora;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime >= TimeSpan.Zero && dueTime < TimeSpan.FromSeconds(30))
            {
                lock (Esperas) Esperas.Add(dueTime);
                _agora += dueTime;
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
            return new TemporizadorInerte();
        }

        private sealed class TemporizadorInerte : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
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
                if (nivel >= LogLevel.Warning) pai.Avisos.Add(msg);
            }
        }
    }
}
