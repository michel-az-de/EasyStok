using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using EasyStock.Api.Authorization;
using EasyStock.Api.Configuration;
using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Analytics.Dia;
using EasyStock.Application.UseCases.Painel;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Authentication;
using NSubstitute;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>#3599: números do dia para o deck, autenticados só pela chave <c>X-Painel-Deck-Api-Key</c>.</summary>
public class PainelDeckControllerTests
{
    private const string Chave = "chave-do-deck-de-teste";

    /// <summary>Rota de operador do console, no lugar de api/pedidos/resumo: a chave do deck não pode abri-la.</summary>
    [ApiController]
    [Route("api/pedidos/resumo")]
    [Authorize(Policy = "Operador")]
    public sealed class RotaDoOperadorController : ControllerBase
    {
        [HttpGet] public IActionResult Get() => Ok();
    }

    private sealed class Rotas : ControllerFeatureProvider
    {
        protected override bool IsController(TypeInfo typeInfo) =>
            typeInfo.AsType() == typeof(PainelDeckController) || typeInfo.AsType() == typeof(RotaDoOperadorController);
    }

    private static readonly DateTime Agora = new(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ProximoAgendado = Agora.AddHours(2);
    private static readonly DateTime EsperandoDesde = Agora.AddMinutes(-35);

    private sealed class RelogioFixo(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private static async Task<(WebApplication App, HttpClient Http)> Subir(Guid empresaId, string? chaveConfigurada, Guid? empresaConfigurada)
    {
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ObterPulsoAsync(empresaId, Agora, Arg.Any<CancellationToken>()).Returns(new PulsoDePedidos(ProximoAgendado, 2));
        var conversas = Substitute.For<IConversaRepository>();
        conversas.ContarAguardandoAtendimentoAsync(empresaId, Arg.Any<CancellationToken>()).Returns(new ConversasAguardando(3, EsperandoDesde));

        var analytics = Substitute.For<IAnalyticsRepository>();
        analytics.GetResumoDiaAsync(empresaId, null).Returns(new ResumoDia(
            3, 1500.50m, 500m, 7, 900m, true, false, 320.25m, 2, 80m, true, 4, 9));

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var cfg = new Dictionary<string, string?>();
        if (chaveConfigurada is not null) cfg["PainelDeck:ApiKey"] = chaveConfigurada;
        if (empresaConfigurada is { } e) cfg["PainelDeck:EmpresaId"] = e.ToString();
        builder.Configuration.AddInMemoryCollection(cfg);
        builder.Services.AddSingleton(analytics);
        builder.Services.AddScoped<ObterResumoDiaUseCase>();
        builder.Services.AddSingleton<ILogger<ObterResumoDiaUseCase>>(NullLogger<ObterResumoDiaUseCase>.Instance);
        builder.Services.AddSingleton(pedidos);
        builder.Services.AddSingleton(conversas);
        builder.Services.AddSingleton<TimeProvider>(new RelogioFixo(Agora));
        builder.Services.AddScoped<ObterPulsoDaLojaUseCase>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUserAccessor, EasyStock.Api.Services.CurrentUserAccessor>();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o => o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = "teste",
                ValidAudience = "teste",
                IssuerSigningKey = new SymmetricSecurityKey(new byte[32]),
            })
            .AddPainelDeckApiKeyScheme(builder.Configuration);
        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy("Operador", p => p.RequireClaim("nivel", "SuperAdmin", "Admin", "Gerente", "Operador"));
            o.AddPainelDeckPolicy();
        });
        builder.Services.AddControllers().ConfigureApplicationPartManager(m =>
        {
            m.ApplicationParts.Add(new Microsoft.AspNetCore.Mvc.ApplicationParts.AssemblyPart(typeof(PainelDeckController).Assembly));
            m.ApplicationParts.Add(new Microsoft.AspNetCore.Mvc.ApplicationParts.AssemblyPart(typeof(PainelDeckControllerTests).Assembly));
            m.FeatureProviders.Clear();
            m.FeatureProviders.Add(new Rotas());
        });

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        var endereco = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(endereco) });
    }

    private static HttpRequestMessage Get(string url, string? chave)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (chave is not null) req.Headers.Add(PainelDeckApiKeyAuthHandler.HeaderName, chave);
        return req;
    }

    [Fact]
    public async Task SemHeader401()
    {
        var empresa = Guid.NewGuid();
        var (app, http) = await Subir(empresa, Chave, empresa);
        await using var _ = app; using var __ = http;

        (await http.SendAsync(Get("api/painel/deck", null))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChaveErrada401()
    {
        var empresa = Guid.NewGuid();
        var (app, http) = await Subir(empresa, Chave, empresa);
        await using var _ = app; using var __ = http;

        (await http.SendAsync(Get("api/painel/deck", "outra-chave"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SemConfiguracaoNoServidor401MesmoComHeader()
    {
        var (app, http) = await Subir(Guid.NewGuid(), null, null);
        await using var _ = app; using var __ = http;

        (await http.SendAsync(Get("api/painel/deck", Chave))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChaveCertaDevolveSoOsOitoAgregadosDaEmpresaConfigurada()
    {
        var empresa = Guid.NewGuid();
        var (app, http) = await Subir(empresa, Chave, empresa);
        await using var _ = app; using var __ = http;

        var resp = await http.SendAsync(Get("api/painel/deck", Chave));

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        data.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("pedidosPendentes", "faturamentoHoje", "saldoCaixaAtual", "caixaAbertaHoje",
            "proximoAgendadoEm", "pedidosAtrasados", "conversasAguardando", "aguardandoDesde");
        data.GetProperty("pedidosPendentes").GetInt32().Should().Be(7);
        data.GetProperty("faturamentoHoje").GetDecimal().Should().Be(1500.50m);
        data.GetProperty("saldoCaixaAtual").GetDecimal().Should().Be(320.25m);
        data.GetProperty("caixaAbertaHoje").GetBoolean().Should().BeTrue();
        data.GetProperty("proximoAgendadoEm").GetDateTime().ToUniversalTime().Should().Be(ProximoAgendado);
        data.GetProperty("pedidosAtrasados").GetInt32().Should().Be(2);
        data.GetProperty("conversasAguardando").GetInt32().Should().Be(3);
        data.GetProperty("aguardandoDesde").GetDateTime().ToUniversalTime().Should().Be(EsperandoDesde);
    }

    [Fact]
    public async Task ChaveDoDeckNaoAbreOutraRota()
    {
        var empresa = Guid.NewGuid();
        var (app, http) = await Subir(empresa, Chave, empresa);
        await using var _ = app; using var __ = http;

        (await http.SendAsync(Get("api/pedidos/resumo", Chave))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task JwtValidoSemChave401()
    {
        var empresa = Guid.NewGuid();
        var (app, http) = await Subir(empresa, Chave, empresa);
        await using var _ = app; using var __ = http;
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            "teste", "teste", [new Claim("nivel", "Admin"), new Claim("empresaId", empresa.ToString())],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(new byte[32]), SecurityAlgorithms.HmacSha256)));
        HttpRequestMessage Com(string url) => new(HttpMethod.Get, url) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };

        (await http.SendAsync(Com("api/pedidos/resumo"))).StatusCode.Should().Be(HttpStatusCode.OK, "o JWT é válido na rota do operador");
        (await http.SendAsync(Com("api/painel/deck"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a policy PainelDeck não aceita JWT");
    }

    [Fact]
    public async Task RegistroRealDeAuthTemSchemeEPolicyDoDeckEControllerFicaForaDoFiltroDeModulo()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ConfigurationKeys.JwtSecretKey] = new string('k', 64),
            [ConfigurationKeys.JwtIssuer] = "teste",
            [ConfigurationKeys.JwtAudience] = "teste",
        }).Build();
        var services = new ServiceCollection().AddLogging();
        EasyStock.Api.Configuration.ApiServiceCollectionExtensions.AddEasyStockAuth(services, cfg);
        await using var sp = services.BuildServiceProvider();

        (await sp.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(PainelDeckApiKeyAuthHandler.SchemeName))
            .Should().NotBeNull();
        (await sp.GetRequiredService<IAuthenticationSchemeProvider>().GetDefaultAuthenticateSchemeAsync())!.Name
            .Should().Be(JwtBearerDefaults.AuthenticationScheme);
        var policy = await sp.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(PainelDeckApiKeyAuthHandler.Policy);
        policy!.AuthenticationSchemes.Should().Equal(PainelDeckApiKeyAuthHandler.SchemeName);

        ModulosConvention.Classificado(typeof(PainelDeckController)).Should().BeTrue();
        ModulosConvention.ModulosDe(typeof(PainelDeckController), "Get").Should().BeNull();
    }
}
