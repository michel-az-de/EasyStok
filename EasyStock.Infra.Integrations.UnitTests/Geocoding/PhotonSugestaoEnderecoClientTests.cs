using System.Net;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Infra.Integrations.Cep;
using EasyStock.Infra.Integrations.DependencyInjection;
using EasyStock.Infra.Integrations.Geocoding;
using EasyStock.TestHelpers.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Infra.Integrations.UnitTests.Geocoding;

/// <summary>Sugestão de endereço (#4043): Photon para o texto, ViaCEP para o CEP, sem rede.</summary>
public class PhotonSugestaoEnderecoClientTests
{
    private const string Texto = "Rua Augusta 1500";

    private readonly HttpFalso _http = new();
    private readonly LogEmMemoria _log = new();
    private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());

    private sealed class LogEmMemoria : ILogger<PhotonSugestaoEnderecoClient>
    {
        public List<string> Linhas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Linhas.Add($"{formatter(state, exception)} {exception}");
    }

    private PhotonSugestaoEnderecoClient Cliente(TimeSpan? timeout = null)
    {
        var client = _http.CriarClient("https://photon.test/");
        if (timeout is { } t) client.Timeout = t;
        var viaCep = new ViaCepLookupClient(
            _http.CriarClient("https://viacep.test/"), NullLogger<ViaCepLookupClient>.Instance);
        return new PhotonSugestaoEnderecoClient(client, viaCep, _cache, _log);
    }

    private void Responde(params string[] features) =>
        _http.Quando(HttpMethod.Get, "/api/").Responde(HttpStatusCode.OK,
            $$"""{"type":"FeatureCollection","features":[{{string.Join(",", features)}}]}""");

    private static string Feature(string propriedades) =>
        """{"type":"Feature","geometry":{"type":"Point","coordinates":[-46.6566,-23.5614]},"properties":{""" + propriedades + "}}";

    private const string Casa =
        """
        "countrycode":"BR","type":"house","street":"Avenida Paulista","housenumber":"1000","district":"Bela Vista",
        "city":"São Paulo","state":"São Paulo","postcode":"01310-100"
        """;

    [Fact]
    public async Task Casa_com_numero_e_mapeada_com_uf_cep_e_coordenada()
    {
        Responde(Feature(Casa));

        var r = Assert.Single((await Cliente().PorTextoAsync(Texto, null)).Itens);

        Assert.Equal(new SugestaoEndereco(
            "Avenida Paulista", "1000", "Bela Vista", "São Paulo", "SP", "01310100", -23.5614, -46.6566), r);
    }

    [Fact]
    public async Task Rua_usa_o_nome_como_logradouro_e_locality_como_bairro()
    {
        Responde(Feature("""
            "countrycode":"BR","type":"street","name":"Rua Augusta","locality":"Consolação",
            "city":"São Paulo","state":"sao paulo","postcode":"01304"
            """));

        var r = Assert.Single((await Cliente().PorTextoAsync(Texto, null)).Itens);

        Assert.Equal("Rua Augusta", r.Logradouro);
        Assert.Null(r.Numero);
        Assert.Equal("Consolação", r.Bairro);
        Assert.Equal("SP", r.Uf);
        Assert.Null(r.Cep);
    }

    [Theory]
    [InlineData("Ceará", "CE")]
    [InlineData("DISTRITO FEDERAL", "DF")]
    [InlineData("Mato Grosso do Sul", "MS")]
    [InlineData("Rondonia", "RO")]
    [InlineData("Bavaria", null)]
    public async Task Estado_por_extenso_vira_sigla(string estado, string? uf)
    {
        Responde(Feature($"\"countrycode\":\"BR\",\"type\":\"street\",\"name\":\"Rua X\",\"state\":\"{estado}\""));

        Assert.Equal(uf, Assert.Single((await Cliente().PorTextoAsync(Texto, null)).Itens).Uf);
    }

    [Fact]
    public async Task Fora_do_brasil_sem_logradouro_e_duplicata_sao_descartados()
    {
        Responde(
            Feature("\"countrycode\":\"AR\",\"type\":\"street\",\"name\":\"Calle Augusta\""),
            Feature("\"countrycode\":\"BR\",\"type\":\"house\",\"name\":\"Padaria\",\"city\":\"São Paulo\""),
            Feature(Casa),
            Feature(Casa));

        var r = Assert.Single((await Cliente().PorTextoAsync(Texto, null)).Itens);

        Assert.Equal("Avenida Paulista", r.Logradouro);
    }

    [Fact]
    public async Task Sem_vies_a_url_leva_texto_limite_camadas_e_caixa_do_brasil()
    {
        Responde();

        await Cliente().PorTextoAsync(Texto, null);

        Assert.Equal(
            "?q=Rua%20Augusta%201500&limit=6&layer=street&layer=house&bbox=-73.99,-33.75,-34.79,5.27",
            _http.UltimaChamada!.Uri.Query);
    }

    [Fact]
    public async Task Com_vies_a_url_leva_o_ponto_em_cultura_invariante()
    {
        Responde();
        var cultura = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("pt-BR");
        try
        {
            await Cliente().PorTextoAsync(Texto, (-23.55, -46.63));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = cultura;
        }

        Assert.EndsWith("&lat=-23.55&lon=-46.63&zoom=12&location_bias_scale=0.4", _http.UltimaChamada!.Uri.Query);
    }

    [Fact]
    public async Task Falha_timeout_e_html_viram_indisponivel_sem_o_texto_no_log()
    {
        _http.Quando(HttpMethod.Get, "/api/")
            .Responde(HttpStatusCode.InternalServerError)
            .Lanca(new HttpRequestException($"sem rota para {Texto}"))
            .Responde(HttpStatusCode.OK, "<html>fora do ar</html>")
            .Demora(TimeSpan.FromSeconds(10));

        for (var i = 0; i < 3; i++) ForaDoAr(await Cliente().PorTextoAsync(Texto, null));
        ForaDoAr(await Cliente(TimeSpan.FromMilliseconds(50)).PorTextoAsync(Texto, null));

        Assert.Equal(4, _log.Linhas.Count);
        Assert.DoesNotContain(_log.Linhas, l => l.Contains("Augusta"));
    }

    [Fact]
    public async Task Resultado_vem_do_cache_para_o_mesmo_texto_e_vies_aproximado()
    {
        Responde(Feature(Casa));

        await Cliente().PorTextoAsync("Avenida  Paulista", (-23.551, -46.632));
        var segunda = await Cliente().PorTextoAsync(" avenida paulista ", (-23.549, -46.628));

        Assert.Single(segunda.Itens);
        Assert.Single(_http.Chamadas);
    }

    [Fact]
    public async Task Vazio_nao_fica_no_cache()
    {
        Responde();

        var primeira = await Cliente().PorTextoAsync(Texto, null);
        await Cliente().PorTextoAsync(Texto, null);

        Assert.False(primeira.Indisponivel);
        Assert.Equal(2, _http.Chamadas.Count);
    }

    [Fact]
    public async Task Indisponivel_nao_fica_no_cache()
    {
        _http.Quando(HttpMethod.Get, "/api/").Responde(HttpStatusCode.ServiceUnavailable);
        _http.Quando(HttpMethod.Get, "/ws/01310100/json/").Responde(HttpStatusCode.ServiceUnavailable);

        for (var i = 0; i < 2; i++)
        {
            ForaDoAr(await Cliente().PorTextoAsync(Texto, null));
            ForaDoAr(await Cliente().PorCepAsync("01310100"));
        }

        Assert.Equal(4, _http.Chamadas.Count);
    }

    [Fact]
    public async Task Cep_vem_do_viacep_e_a_segunda_vez_do_cache()
    {
        _http.Quando(HttpMethod.Get, "/ws/01310100/json/").Responde(HttpStatusCode.OK,
            """{"logradouro":"Avenida Paulista","bairro":"Bela Vista","localidade":"São Paulo","uf":"SP"}""");

        var primeira = await Cliente().PorCepAsync("01310100");
        var segunda = await Cliente().PorCepAsync("01310100");

        Assert.Equal(new SugestaoEndereco(
            "Avenida Paulista", null, "Bela Vista", "São Paulo", "SP", "01310100", null, null), Assert.Single(primeira.Itens));
        Assert.False(primeira.Indisponivel);
        Assert.Equal(primeira.Itens, segunda.Itens);
        Assert.Single(_http.Chamadas);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"erro":true}""")]
    [InlineData(HttpStatusCode.OK, """{"erro":"true"}""")]
    [InlineData(HttpStatusCode.NotFound, "")]
    public async Task Cep_inexistente_e_nada_achado(HttpStatusCode status, string corpo)
    {
        _http.Quando(HttpMethod.Get, "/ws/99999999/json/").Responde(status, corpo);

        var r = await Cliente().PorCepAsync("99999999");

        Assert.Empty(r.Itens);
        Assert.False(r.Indisponivel);
    }

    [Fact]
    public async Task Viacep_com_erro_rede_corpo_invalido_ou_timeout_e_indisponivel()
    {
        _http.Quando(HttpMethod.Get, "/ws/01310100/json/")
            .Responde(HttpStatusCode.TooManyRequests)
            .Lanca(new HttpRequestException("sem rota"))
            .Responde(HttpStatusCode.OK, "<html>fora do ar</html>")
            .Lanca(new TaskCanceledException());

        for (var i = 0; i < 4; i++) ForaDoAr(await Cliente().PorCepAsync("01310100"));
    }

    [Fact]
    public async Task Busca_desligada_nao_e_indisponibilidade()
    {
        var desligada = new NoOpSugestaoEnderecoClient();

        Assert.Equal(SugestoesDeEndereco.Nada, await desligada.PorCepAsync("01310100"));
        Assert.Equal(SugestoesDeEndereco.Nada, await desligada.PorTextoAsync(Texto, null));
    }

    private static void ForaDoAr(SugestoesDeEndereco resposta)
    {
        Assert.True(resposta.Indisponivel);
        Assert.Empty(resposta.Itens);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("photon")]
    [InlineData("ftp://photon.test/")]
    public void Base_do_photon_vazia_ou_invalida_cai_no_padrao(string baseUrl)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [GeocodingServiceCollectionExtensions.PhotonBaseUrlKey] = baseUrl,
        }).Build();
        var services = new ServiceCollection();
        services.AddEasyStockGeocoding(configuration);

        var cliente = services.BuildServiceProvider()
            .GetRequiredService<IHttpClientFactory>().CreateClient(nameof(PhotonSugestaoEnderecoClient));

        Assert.Equal(new Uri(GeocodingServiceCollectionExtensions.PhotonDefaultBaseUrl), cliente.BaseAddress);
    }

    [Theory]
    [InlineData(null, typeof(PhotonSugestaoEnderecoClient))]
    [InlineData("false", typeof(NoOpSugestaoEnderecoClient))]
    public void Registro_liga_por_padrao_e_desliga_por_configuracao(string? habilitado, Type esperado)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Enderecos:Sugestoes:Habilitado"] = habilitado,
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));

        services.AddEasyStockGeocoding(configuration);

        using var scope = services.BuildServiceProvider(validateScopes: true).CreateScope();
        Assert.IsType(esperado, scope.ServiceProvider.GetRequiredService<ISugestaoEnderecoClient>());
    }
}
