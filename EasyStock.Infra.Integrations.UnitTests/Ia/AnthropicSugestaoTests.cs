using System.Net;
using System.Text;
using System.Text.Json;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Integration.Crypto;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities.Ia;
using EasyStock.Domain.Enums.Ia;
using EasyStock.Infra.Integrations.DependencyInjection;
using EasyStock.Infra.Integrations.Ia;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace EasyStock.Infra.Integrations.UnitTests.Ia;

/// <summary>#4074: com e sem <c>AnthropicSugestao</c>, pela composição de produção.</summary>
public class AnthropicSugestaoTests
{
    private sealed class Captura : HttpMessageHandler
    {
        public string? Corpo;
        public Uri? Destino;
        public string? Chave;
        public HttpStatusCode Status = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Destino = request.RequestUri;
            Chave = request.Headers.TryGetValues("x-api-key", out var v) ? v.Single() : null;
            Corpo = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent("""
                    {"model":"claude-haiku-5-5","stop_reason":"end_turn",
                     "content":[{"type":"thinking","thinking":"","signature":"x"},{"type":"text","text":"Oi!"}],
                     "usage":{"input_tokens":1000000,"output_tokens":1000000}}
                    """, Encoding.UTF8, "application/json"),
            };
        }
    }

    private readonly Captura _proprio = new();
    private readonly Captura _padrao = new();
    private readonly List<ChamadaIa> _gravadas = [];
    private readonly Guid _empresaId = Guid.NewGuid();

    /// <summary>Composição de produção, com os preços lidos do <c>appsettings.json</c> real da API.</summary>
    private ServiceProvider Compor(string? chaveDaSugestao, bool ligada = true, bool flagPorLoja = false)
    {
        var dados = new Dictionary<string, string?>
        {
            ["Anthropic:Enabled"] = "true", ["Anthropic:ApiKey"] = "chave-padrao",
            ["AnthropicSugestao:Enabled"] = ligada.ToString(), ["AnthropicSugestao:ApiKey"] = chaveDaSugestao,
        };
        var config = new ConfigurationBuilder().AddJsonFile(AppSettingsDaApi()).AddInMemoryCollection(dados).Build();
        var registro = Substitute.For<IRegistroChamadaIa>();
        registro.RegistrarAsync(Arg.Do<ChamadaIa>(_gravadas.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddEasyStockAtendimentoUseCases();
        services.AddEasyStockAgenteLlm(config);
        services.AddHttpClient<AnthropicMessagesClient>().ConfigurePrimaryHttpMessageHandler(() => _padrao);
        services.AddHttpClient(AnthropicSugestaoOptions.Secao).ConfigurePrimaryHttpMessageHandler(() => _proprio);
        services.AddSingleton(registro);
        if (flagPorLoja)
        {
            // Flag ligada e nenhuma rota cadastrada: o que o roteador precisa para existir na composição.
            var flags = Substitute.For<ITenantFeatureFlagRepository>();
            flags.ListarAtivasAsync(_empresaId, Arg.Any<CancellationToken>()).Returns([FeatureCatalogo.IaProvedorPorLoja]);
            var tenant = Substitute.For<ITenantAtual>();
            tenant.EmpresaId.Returns(_empresaId);
            services.AddSingleton(flags);
            services.AddSingleton(tenant);
            services.AddSingleton(Substitute.For<IRotasIa>());
            services.AddSingleton(Substitute.For<IIntegrationCredentialResolver>());
        }
        return services.BuildServiceProvider();
    }

    private static string AppSettingsDaApi()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "EasyStok.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "EasyStock.Api", "appsettings.json");
    }

    private RequisicaoLlm Requisicao() =>
        new("regras", [new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("oi")])], [])
        { EmpresaId = _empresaId, Finalidade = FinalidadeIa.SugestaoAtendimento };

    private async Task<RespostaLlm> Enviar(string? chaveDaSugestao)
    {
        await using var provider = Compor(chaveDaSugestao);
        await using var escopo = provider.CreateAsyncScope();
        return await escopo.ServiceProvider.GetRequiredService<ISugestaoAtendimentoLlmClient>().EnviarAsync(Requisicao());
    }

    [Theory]
    [InlineData("chave-da-sugestao", false)]
    [InlineData("chave-da-sugestao", true)]
    [InlineData(null, false)]
    public async Task Desligada_fica_indisponivel_e_nao_cai_no_outro_provedor(string? chave, bool flagPorLoja)
    {
        await using var provider = Compor(chave, ligada: false, flagPorLoja);
        await using var escopo = provider.CreateAsyncScope();
        var sugestao = escopo.ServiceProvider.GetRequiredService<ISugestaoAtendimentoLlmClient>();

        (await sugestao.DisponivelAsync(_empresaId)).Should().BeFalse();
        await FluentActions.Awaiting(() => sugestao.EnviarAsync(Requisicao())).Should()
            .ThrowAsync<ProvedorIaIndisponivelException>();
        _proprio.Corpo.Should().BeNull();
        _padrao.Corpo.Should().BeNull();
    }

    /// <summary>
    /// Fixa o comportamento atual do roteador (#3064): com a flag, quem decide é a rota da loja, para qualquer finalidade.
    /// Sem rota, a sugestão fica indisponível; não volta para o cliente da Claude.
    /// </summary>
    [Fact]
    public async Task Com_a_flag_por_loja_a_sugestao_passa_pelo_roteador()
    {
        await using var provider = Compor("chave-da-sugestao", flagPorLoja: true);
        await using var escopo = provider.CreateAsyncScope();

        (await escopo.ServiceProvider.GetRequiredService<ISugestaoAtendimentoLlmClient>().DisponivelAsync(_empresaId))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Disjuntor_aberto_pela_sugestao_nao_derruba_o_agente()
    {
        _proprio.Status = HttpStatusCode.InternalServerError;
        await using var provider = Compor("chave-da-sugestao");
        await using var escopo = provider.CreateAsyncScope();
        var sugestao = escopo.ServiceProvider.GetRequiredService<ISugestaoAtendimentoLlmClient>();
        for (var i = 0; i < 8; i++)
            await FluentActions.Awaiting(() => sugestao.EnviarAsync(Requisicao())).Should().ThrowAsync<HttpRequestException>();
        await FluentActions.Awaiting(() => sugestao.EnviarAsync(Requisicao())).Should()
            .ThrowAsync<ProvedorIaIndisponivelException>();

        await escopo.ServiceProvider.GetRequiredService<IAgenteLlmClient>().EnviarAsync(Requisicao());

        _padrao.Corpo.Should().NotBeNull();
    }

    [Fact]
    public async Task Preco_do_Haiku_vem_do_appsettings_da_API()
    {
        await using var provider = Compor(null);

        provider.GetRequiredService<IOptions<PrecosModelosAgenteOptions>>().Value
            .Estimar("claude-haiku-5-5", 1_000_000, 1_000_000, 1_000_000).Should().Be(0.61m);
    }

    [Fact]
    public async Task Com_chave_chama_o_Haiku_com_esforco_baixo_sem_amostragem_e_grava_o_custo()
    {
        var resposta = await Enviar("chave-da-sugestao");

        _padrao.Corpo.Should().BeNull();
        _proprio.Destino.Should().Be(new Uri("https://api.anthropic.com/v1/messages"));
        _proprio.Chave.Should().Be("chave-da-sugestao");
        using var corpo = JsonDocument.Parse(_proprio.Corpo!);
        var raiz = corpo.RootElement;
        raiz.EnumerateObject().Select(p => p.Name).Should()
            .BeEquivalentTo("model", "max_tokens", "output_config", "system", "messages");
        raiz.GetProperty("model").GetString().Should().Be("claude-haiku-5-5");
        raiz.GetProperty("max_tokens").GetInt32().Should().Be(2048);
        raiz.GetProperty("output_config").GetProperty("effort").GetString().Should().Be("low");
        raiz.GetProperty("system")[0].GetProperty("cache_control").GetProperty("type").GetString().Should().Be("ephemeral");
        resposta.Conteudo.OfType<BlocoTextoLlm>().Should().ContainSingle().Which.Texto.Should().Be("Oi!");
        var linha = _gravadas.Should().ContainSingle().Which;
        linha.Finalidade.Should().Be(FinalidadeIa.SugestaoAtendimento);
        linha.CustoUsd.Should().Be(0.60m);
    }

    [Fact]
    public async Task Sem_chave_usa_o_provedor_que_a_API_ja_tem_sem_output_config()
    {
        await Enviar(null);

        _proprio.Corpo.Should().BeNull();
        _padrao.Chave.Should().Be("chave-padrao");
        _padrao.Corpo.Should().NotContain("output_config").And.NotContain("claude-haiku");
        _gravadas.Should().ContainSingle().Which.Finalidade.Should().Be(FinalidadeIa.SugestaoAtendimento);
    }
}
