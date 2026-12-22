using System.Net;
using System.Text;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Infra.Integrations.Ia;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Infra.Integrations.UnitTests.Ia;

/// <summary>HTTP stubado por <see cref="CapturaHandler"/>: nenhuma chamada de rede real, nenhuma chave real.</summary>
public class AnthropicMessagesClientTests
{
    private const string RespostaToolUse = """
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-sonnet-5",
         "content":[
           {"type":"thinking","thinking":"","signature":"sig-abc"},
           {"type":"text","text":"Vou verificar."},
           {"type":"tool_use","id":"toolu_1","name":"consultar_pedido","input":{"pedido_id":"p-1"}}],
         "stop_reason":"tool_use","usage":{"input_tokens":120,"output_tokens":30}}
        """;

    private static AnthropicMessagesClient Criar(CapturaHandler handler, AnthropicAgenteOptions? opcoes = null)
    {
        opcoes ??= new AnthropicAgenteOptions { Enabled = true, ApiKey = "chave-de-teste", ModeloAgente = "claude-sonnet-5" };
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://anthropic.test/") };
        return new AnthropicMessagesClient(http, Options.Create(opcoes), PipelinesDeTeste.Reais(), NullLogger<AnthropicMessagesClient>.Instance);
    }

    [Fact]
    public async Task MontaCorpoComTools()
    {
        var handler = new CapturaHandler(HttpStatusCode.OK, RespostaToolUse);
        var client = Criar(handler);

        var resposta = await client.EnviarAsync(new RequisicaoLlm(
            "Você é o atendente.",
            [new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("quanto tempo falta?")])],
            [new FerramentaLlm("consultar_pedido", "Consulta o pedido", """{"type":"object","properties":{"pedido_id":{"type":"string"}}}""")]));

        handler.Requisicao!.RequestUri!.AbsoluteUri.Should().Be("https://anthropic.test/v1/messages");
        handler.Requisicao.Headers.GetValues("x-api-key").Should().ContainSingle("chave-de-teste");
        handler.Requisicao.Headers.GetValues("anthropic-version").Should().ContainSingle("2023-06-01");

        using var corpo = JsonDocument.Parse(handler.Corpo!);
        var raiz = corpo.RootElement;
        raiz.GetProperty("model").GetString().Should().Be("claude-sonnet-5");
        raiz.GetProperty("max_tokens").GetInt32().Should().BePositive();
        var system = raiz.GetProperty("system");
        system.ValueKind.Should().Be(JsonValueKind.Array);
        system[0].GetProperty("text").GetString().Should().Be("Você é o atendente.");
        system[0].GetProperty("cache_control").GetProperty("type").GetString().Should().Be("ephemeral");

        var ferramenta = raiz.GetProperty("tools")[0];
        ferramenta.GetProperty("name").GetString().Should().Be("consultar_pedido");
        ferramenta.GetProperty("description").GetString().Should().Be("Consulta o pedido");
        ferramenta.GetProperty("input_schema").GetProperty("type").GetString().Should().Be("object");
        ferramenta.GetProperty("cache_control").GetProperty("type").GetString().Should().Be("ephemeral");

        var mensagens = raiz.GetProperty("messages");
        mensagens.GetArrayLength().Should().Be(1);
        mensagens[0].GetProperty("role").GetString().Should().Be("user");
        mensagens[0].GetProperty("content")[0].GetProperty("type").GetString().Should().Be("text");
        mensagens[0].GetProperty("content")[0].GetProperty("text").GetString().Should().Be("quanto tempo falta?");

        resposta.StopReason.Should().Be("tool_use");
        resposta.TokensEntrada.Should().Be(120);
        resposta.TokensSaida.Should().Be(30);
        resposta.Conteudo[0].Should().BeOfType<BlocoOpacoLlm>();
        resposta.Conteudo[1].Should().Be(new BlocoTextoLlm("Vou verificar."));
        var uso = resposta.Conteudo[2].Should().BeOfType<BlocoUsoFerramentaLlm>().Subject;
        uso.Id.Should().Be("toolu_1");
        uso.Nome.Should().Be("consultar_pedido");
        uso.Entrada.GetProperty("pedido_id").GetString().Should().Be("p-1");
    }

    [Fact]
    public async Task CacheControlSoNaUltimaFerramenta()
    {
        var handler = new CapturaHandler(HttpStatusCode.OK, RespostaToolUse);

        await Criar(handler).EnviarAsync(new RequisicaoLlm(
            "Você é o atendente.",
            [new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("oi")])],
            [
                new FerramentaLlm("consultar_pedido", "Consulta o pedido", """{"type":"object"}"""),
                new FerramentaLlm("chamar_humano", "Chama a dona", """{"type":"object"}""")
            ]));

        using var corpo = JsonDocument.Parse(handler.Corpo!);
        var tools = corpo.RootElement.GetProperty("tools");
        tools[0].TryGetProperty("cache_control", out _).Should().BeFalse("só a última ferramenta leva o breakpoint do cache");
        tools[1].GetProperty("cache_control").GetProperty("type").GetString().Should().Be("ephemeral");
    }

    /// <summary>#3900: a continuação do laço de ferramentas, com os blocos que a resposta anterior trouxe.</summary>
    internal static MensagemLlm[] ContinuacaoDoLaco()
    {
        using var entrada = JsonDocument.Parse("""{"pedido_id":"p-1"}""");
        using var pensamento = JsonDocument.Parse("""{"type":"thinking","thinking":"","signature":"sig-abc"}""");
        return
        [
            new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("quanto tempo falta?")]),
            new MensagemLlm(MensagemLlm.Assistente,
            [
                new BlocoOpacoLlm(pensamento.RootElement.Clone()),
                new BlocoTextoLlm("Vou verificar."),
                new BlocoUsoFerramentaLlm("toolu_1", "consultar_pedido", entrada.RootElement.Clone())
            ]),
            new MensagemLlm(MensagemLlm.Usuario,
            [
                new BlocoResultadoFerramentaLlm("toolu_1", """{"status":"em preparo"}"""),
                new BlocoResultadoFerramentaLlm("toolu_2", """{"erro":"pedido_nao_encontrado"}""", EhErro: true)
            ])
        ];
    }

    internal static void ConferirContinuacaoDoLaco(string corpoEnviado)
    {
        using var corpo = JsonDocument.Parse(corpoEnviado);
        var mensagens = corpo.RootElement.GetProperty("messages");
        mensagens.EnumerateArray().Select(m => m.GetProperty("role").GetString()).Should().Equal("user", "assistant", "user");

        var assistente = mensagens[1].GetProperty("content");
        assistente[0].GetRawText().Should().Be("""{"type":"thinking","thinking":"","signature":"sig-abc"}""");
        assistente[1].GetProperty("text").GetString().Should().Be("Vou verificar.");
        assistente[2].GetProperty("type").GetString().Should().Be("tool_use");
        assistente[2].GetProperty("id").GetString().Should().Be("toolu_1");
        assistente[2].GetProperty("name").GetString().Should().Be("consultar_pedido");
        assistente[2].GetProperty("input").GetProperty("pedido_id").GetString().Should().Be("p-1");

        var resultados = mensagens[2].GetProperty("content");
        resultados[0].GetProperty("type").GetString().Should().Be("tool_result");
        resultados[0].GetProperty("tool_use_id").GetString().Should().Be("toolu_1");
        resultados[0].GetProperty("content").GetString().Should().Be("""{"status":"em preparo"}""");
        resultados[0].TryGetProperty("is_error", out _).Should().BeFalse();
        resultados[1].GetProperty("is_error").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ContinuacaoDoLacoLevaToolUseToolResultEBlocoOpaco()
    {
        var handler = new CapturaHandler(HttpStatusCode.OK, RespostaToolUse);

        await Criar(handler).EnviarAsync(new RequisicaoLlm("s", ContinuacaoDoLaco(), []));

        ConferirContinuacaoDoLaco(handler.Corpo!);
    }

    [Theory]
    [InlineData(false, "chave")]
    [InlineData(true, "")]
    public void IndisponivelDesligadoOuSemChave(bool enabled, string chave)
    {
        var client = Criar(new CapturaHandler(HttpStatusCode.OK, "{}"),
            new AnthropicAgenteOptions { Enabled = enabled, ApiKey = chave });

        client.Disponivel.Should().BeFalse();
    }

    [Fact]
    public async Task ChaveDoAgenteSubstituiChaveCompartilhada()
    {
        var handler = new CapturaHandler(HttpStatusCode.OK, RespostaToolUse);
        var client = Criar(handler, new AnthropicAgenteOptions
        {
            Enabled = true, ApiKey = "chave-anthropic", ApiKeyAgente = "chave-do-agente", ModeloAgente = "m"
        });

        await client.EnviarAsync(new RequisicaoLlm("s", [new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("oi")])], []));

        handler.Requisicao!.Headers.GetValues("x-api-key").Should().ContainSingle("chave-do-agente");
    }

    [Fact]
    public void ChaveDoAgenteBastaParaFicarDisponivel()
    {
        var client = Criar(new CapturaHandler(HttpStatusCode.OK, "{}"),
            new AnthropicAgenteOptions { Enabled = true, ApiKey = "", ApiKeyAgente = "chave-do-agente" });

        client.Disponivel.Should().BeTrue();
    }

    [Fact]
    public async Task AutenticacaoBearerEnviaAuthorizationSemXApiKey()
    {
        var handler = new CapturaHandler(HttpStatusCode.OK, RespostaToolUse);
        var client = Criar(handler, new AnthropicAgenteOptions
        {
            Enabled = true, ApiKeyAgente = "chave-do-agente", AutenticacaoBearer = true, ModeloAgente = "m"
        });

        await client.EnviarAsync(new RequisicaoLlm("s", [new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("oi")])], []));

        handler.Requisicao!.Headers.Authorization!.Scheme.Should().Be("Bearer");
        handler.Requisicao.Headers.Authorization.Parameter.Should().Be("chave-do-agente");
        handler.Requisicao.Headers.Contains("x-api-key").Should().BeFalse();
    }

    [Fact]
    public async Task ErroHttpLancaSemVazarChave()
    {
        var client = Criar(new CapturaHandler(HttpStatusCode.TooManyRequests, """{"type":"error","error":{"type":"rate_limit_error"}}"""));

        var acao = () => client.EnviarAsync(new RequisicaoLlm("s", [new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("oi")])], []));

        var ex = await acao.Should().ThrowAsync<HttpRequestException>();
        ex.Which.Message.Should().Contain("429").And.NotContain("chave-de-teste");
    }

    private const string RespostaComCache = """
        {"id":"msg_3","type":"message","role":"assistant","model":"claude-sonnet-5",
         "content":[{"type":"text","text":"Oi"}],"stop_reason":"end_turn",
         "usage":{"input_tokens":40,"output_tokens":8,"cache_creation_input_tokens":1200,"cache_read_input_tokens":900}}
        """;

    [Fact]
    public async Task LeCacheEscritaDaResposta()
    {
        var client = Criar(new CapturaHandler(HttpStatusCode.OK, RespostaComCache));

        var resposta = await client.EnviarAsync(RequisicaoSimples());

        resposta.TokensCacheEscrito.Should().Be(1200);
        resposta.TokensCacheLido.Should().Be(900);
    }

    [Fact]
    public async Task RegistraUsoDaRespostaSemTextoDaMensagem()
    {
        var logger = new CapturaLogger();
        var http = new HttpClient(new CapturaHandler(HttpStatusCode.OK, RespostaComCache)) { BaseAddress = new Uri("https://anthropic.test/") };
        var client = new AnthropicMessagesClient(http,
            Options.Create(new AnthropicAgenteOptions { Enabled = true, ApiKey = "chave-de-teste", ModeloAgente = "claude-sonnet-5" }),
            PipelinesDeTeste.Reais(), logger);

        await client.EnviarAsync(new RequisicaoLlm("s",
            [new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("texto-secreto-do-cliente")])], []));

        var linha = logger.Mensagens.Should().ContainSingle(m => m.StartsWith("Anthropic uso")).Subject;
        linha.Should().Contain("modelo=claude-sonnet-5").And.Contain("entrada=40").And.Contain("saida=8")
            .And.Contain("cache_escrito=1200").And.Contain("cache_lido=900");
        linha.Should().NotContain("texto-secreto-do-cliente");
    }

    private sealed class CapturaLogger : ILogger<AnthropicMessagesClient>
    {
        public List<string> Mensagens { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Mensagens.Add(formatter(state, exception));
    }

    private static RequisicaoLlm RequisicaoSimples() =>
        new("Você é o atendente.", [new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("oi")])], []);

    [Fact]
    public async Task DevolveOModeloQueRespondeuEOCacheLido()
    {
        // S67 (#2534): o registro da chamada guarda o modelo que respondeu e o cache lido, que tem preço próprio.
        const string corpo = """
            {"id":"msg_2","type":"message","role":"assistant","model":"claude-sonnet-5-20261101",
             "content":[{"type":"text","text":"Oi"}],"stop_reason":"end_turn",
             "usage":{"input_tokens":40,"output_tokens":8,"cache_read_input_tokens":900}}
            """;

        var resposta = await Criar(new CapturaHandler(HttpStatusCode.OK, corpo)).EnviarAsync(RequisicaoSimples());

        resposta.Modelo.Should().Be("claude-sonnet-5-20261101");
        resposta.TokensEntrada.Should().Be(40);
        resposta.TokensSaida.Should().Be(8);
        resposta.TokensCacheLido.Should().Be(900);
    }

    [Fact]
    public async Task ModeloDaRequisicaoSubstituiOConfigurado()
    {
        var handler = new CapturaHandler(HttpStatusCode.OK, """{"content":[],"stop_reason":"end_turn"}""");

        var resposta = await Criar(handler).EnviarAsync(RequisicaoSimples() with { Modelo = "claude-haiku-5" });

        using var corpo = JsonDocument.Parse(handler.Corpo!);
        corpo.RootElement.GetProperty("model").GetString().Should().Be("claude-haiku-5");
        resposta.Modelo.Should().Be("claude-haiku-5");
    }

    [Fact]
    public async Task SemModeloNaRespostaFicaOConfiguradoESemCacheZero()
    {
        var resposta = await Criar(new CapturaHandler(HttpStatusCode.OK, """{"content":[],"stop_reason":"end_turn"}"""))
            .EnviarAsync(RequisicaoSimples());

        resposta.Modelo.Should().Be("claude-sonnet-5");
        resposta.TokensCacheLido.Should().Be(0);
    }

    [Fact]
    public async Task SemFerramentasOCorpoSaiSemToolsEComOTetoConfigurado()
    {
        var handler = new CapturaHandler(HttpStatusCode.OK, """{"content":[],"stop_reason":"end_turn"}""");
        var cliente = Criar(handler, new AnthropicAgenteOptions { Enabled = true, ApiKey = "k", MaxTokensAgente = 4096 });

        await cliente.EnviarAsync(RequisicaoSimples());

        using var corpo = JsonDocument.Parse(handler.Corpo!);
        corpo.RootElement.GetProperty("max_tokens").GetInt32().Should().Be(4096);
        corpo.RootElement.TryGetProperty("tools", out _).Should().BeFalse();
    }

    [Fact]
    public async Task CorpoDeErroNaoLevaAChaveParaOLog()
    {
        // #3273 (R12): o provedor pode ecoar a chave; o log sai sanitizado, como no caminho por loja.
        var logger = new CapturaLogger();
        var http = new HttpClient(new CapturaHandler(HttpStatusCode.Unauthorized, """{"error":"chave invalida: chave-secreta-xyz"}"""))
        { BaseAddress = new Uri("https://anthropic.test/") };
        var client = new AnthropicMessagesClient(http,
            Options.Create(new AnthropicAgenteOptions { Enabled = true, ApiKey = "chave-secreta-xyz", ModeloAgente = "claude-sonnet-5" }),
            PipelinesDeTeste.Reais(), logger);

        var act = () => client.EnviarAsync(RequisicaoSimples());

        var erro = await act.Should().ThrowAsync<HttpRequestException>();
        erro.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        logger.Mensagens.Should().NotBeEmpty().And.OnlyContain(m => !m.Contains("chave-secreta-xyz"));
    }

    private sealed class CapturaHandler(HttpStatusCode status, string resposta) : HttpMessageHandler
    {
        public HttpRequestMessage? Requisicao { get; private set; }
        public string? Corpo { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requisicao = request;
            Corpo = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(resposta, Encoding.UTF8, "application/json") };
        }
    }
}
