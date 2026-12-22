using System.Net;
using System.Text;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Integration.Conexao;
using EasyStock.Infra.Integrations.DependencyInjection;
using EasyStock.Infra.Integrations.Marketplace.Ifood;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Infra.Integrations.UnitTests.Marketplace.Ifood;

/// <summary>B-2: a lista de merchants do iFood contra HTTP falso. Nenhum teste chama o iFood real (prova em loja: #3855).</summary>
public class LojasDoIfoodTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> roteiro) : HttpMessageHandler
    {
        public List<string> Caminhos { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Caminhos.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(roteiro(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string corpo) =>
        new(status) { Content = new StringContent(corpo, Encoding.UTF8, "application/json") };

    private static (ILojasDoMarketplace Lojas, Handler Handler) Montar(Func<HttpRequestMessage, HttpResponseMessage> roteiro, bool configurado = true)
    {
        var handler = new Handler(r => r.RequestUri!.AbsolutePath.EndsWith("/oauth/token")
            ? Json(HttpStatusCode.OK, """{"accessToken":"tk","type":"bearer","expiresIn":3600}""")
            : roteiro(r));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ifood:ClientId"] = configurado ? "id-de-teste" : null,
            ["Ifood:ClientSecret"] = configurado ? "segredo-de-teste" : null,
            ["Ifood:BaseUrl"] = "https://ifood.teste/",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddIfoodClient(config);
        services.AddHttpClient<IfoodApiClient>().ConfigurePrimaryHttpMessageHandler(() => handler);
        return (services.BuildServiceProvider().GetRequiredService<ILojasDoMarketplace>(), handler);
    }

    [Fact]
    public async Task Lista_os_merchants_autorizados_pelo_contrato_da_doc()
    {
        var (lojas, handler) = Montar(_ => Json(HttpStatusCode.OK,
            """[{"id":"6f1d1f0e-3c1b-4c55-9a7e-0b8f3f6a1111","name":"Casa","corporateName":"Casa LTDA"},{"id":"","name":"sem id"}]"""));

        var lista = await lojas.ListarAsync("ifood");

        lista.Should().ContainSingle().Which.Should().Be(new LojaDoMarketplace("6f1d1f0e-3c1b-4c55-9a7e-0b8f3f6a1111", "Casa"));
        handler.Caminhos.Should().Contain("/merchant/v1.0/merchants");
    }

    [Fact]
    public async Task Sem_conteudo_devolve_lista_vazia_e_nao_nulo()
    {
        var (lojas, _) = Montar(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        (await lojas.ListarAsync("ifood")).Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task Cliente_desligado_ou_outro_provedor_nao_confere()
    {
        var (desligado, handler) = Montar(_ => Json(HttpStatusCode.OK, "[]"), configurado: false);
        (await desligado.ListarAsync("ifood")).Should().BeNull();
        handler.Caminhos.Should().BeEmpty();

        var (ligado, _) = Montar(_ => Json(HttpStatusCode.OK, "[]"));
        (await ligado.ListarAsync("rappi")).Should().BeNull();
    }

    [Fact]
    public async Task Erro_do_iFood_vira_lojas_indisponiveis()
    {
        var (lojas, _) = Montar(_ => Json(HttpStatusCode.Forbidden, """{"code":"Forbidden"}"""));

        var act = () => lojas.ListarAsync("ifood");

        await act.Should().ThrowAsync<LojasIndisponiveisException>();
    }
}
