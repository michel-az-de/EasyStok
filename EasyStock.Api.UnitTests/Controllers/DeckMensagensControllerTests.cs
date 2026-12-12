using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using EasyStock.Api.Authorization;
using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Application.UseCases.Analytics.Dia;
using EasyStock.Application.UseCases.Operacao.Deck;
using EasyStock.Domain.Entities.Operacao;
using EasyStock.Domain.Enums.Operacao;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>
/// #3612: mensagens do deck pelo pipeline HTTP real (autenticação, policy e controller). Duas chaves no mesmo
/// header: a do deck lê e responde, a de envio cria e consulta; uma não faz o papel da outra.
/// </summary>
public class DeckMensagensControllerTests
{
    private const string ChaveDeck = "chave-do-deck-de-teste";
    private const string ChaveEnvio = "chave-de-envio-de-teste";
    private const string Base = "api/painel/deck/mensagens";

    private sealed class Rotas : ControllerFeatureProvider
    {
        protected override bool IsController(TypeInfo typeInfo) =>
            typeInfo.AsType() == typeof(DeckMensagensController) || typeInfo.AsType() == typeof(PainelDeckController);
    }

    private sealed class RelogioAvancavel(DateTimeOffset inicio) : TimeProvider
    {
        private DateTimeOffset _agora = inicio;
        public override DateTimeOffset GetUtcNow() => _agora;
        public void Advance(TimeSpan delta) => _agora += delta;
    }

    /// <summary>Repositório em memória com a mesma regra do UPDATE condicional do Postgres (aberta e não vencida).</summary>
    private sealed class RepoEmMemoria(TimeProvider relogio) : IDeckMensagemRepository
    {
        public readonly List<DeckMensagem> Linhas = [];
        private DateTime Agora => relogio.GetUtcNow().UtcDateTime;

        public Task<DeckMensagem?> ObterAsync(Guid empresaId, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Linhas.FirstOrDefault(m => m.EmpresaId == empresaId && m.Id == id));

        public Task<DeckMensagem?> ObterPorChaveAsync(Guid empresaId, string chave, CancellationToken ct = default) =>
            Task.FromResult(Linhas.FirstOrDefault(m => m.EmpresaId == empresaId && m.ChaveIdempotencia == chave));

        public Task<int> ContarAbertasAsync(Guid empresaId, DateTime agora, CancellationToken ct = default) =>
            Task.FromResult(Linhas.Count(m => m.EmpresaId == empresaId && m.Estado != EstadoDeckMensagem.Respondida && m.ExpiraEm > agora));

        public Task<IReadOnlyList<DeckMensagem>> ListarAbertasAsync(Guid empresaId, DateTime agora, int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DeckMensagem>>(Linhas
                .Where(m => m.EmpresaId == empresaId && m.Estado != EstadoDeckMensagem.Respondida && m.ExpiraEm > agora)
                .OrderBy(m => m.CriadaEm).Take(limite).ToList());

        public Task<bool> AdicionarAsync(DeckMensagem m, CancellationToken ct = default)
        {
            Linhas.Add(m);
            return Task.FromResult(true);
        }

        public Task<bool> MarcarEntregueAsync(Guid empresaId, Guid id, DateTime agora, CancellationToken ct = default) =>
            Task.FromResult(Linhas.FirstOrDefault(m => m.EmpresaId == empresaId && m.Id == id)?.Entregar(agora) ?? false);

        public Task<bool> ResponderAsync(Guid empresaId, Guid id, string? opcao, DateTime agora, CancellationToken ct = default) =>
            Task.FromResult(Linhas.FirstOrDefault(m => m.EmpresaId == empresaId && m.Id == id)?.Responder(opcao, agora) ?? false);
    }

    private sealed class LogsCapturados : ILoggerProvider
    {
        public readonly List<string> Linhas = [];
        public ILogger CreateLogger(string categoria) => new Coletor(this);
        public void Dispose() { }

        private sealed class Coletor(LogsCapturados dono) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (dono.Linhas)
                    dono.Linhas.Add(formatter(state, exception) + " " + string.Join(' ', (state as IEnumerable<KeyValuePair<string, object?>>)?.Select(p => p.Value) ?? []));
            }
        }
    }

    private sealed record Ambiente(WebApplication App, HttpClient Http, RepoEmMemoria Repo, RelogioAvancavel Relogio, LogsCapturados Logs, Guid Empresa)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.DisposeAsync();
        }
    }

    private static async Task<Ambiente> Subir(string? chaveDeck = ChaveDeck, string? chaveEnvio = ChaveEnvio, bool comEmpresa = true)
    {
        var empresa = Guid.NewGuid();
        var relogio = new RelogioAvancavel(new DateTimeOffset(2026, 12, 3, 15, 0, 0, TimeSpan.Zero));
        var repo = new RepoEmMemoria(relogio);
        var logs = new LogsCapturados();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(logs);
        builder.Services.Configure<LoggerFilterOptions>(o => { o.Rules.Clear(); o.MinLevel = LogLevel.Information; });
        var cfg = new Dictionary<string, string?>();
        if (chaveDeck is not null) cfg["PainelDeck:ApiKey"] = chaveDeck;
        if (chaveEnvio is not null) cfg["PainelDeck:ApiKeyEnvio"] = chaveEnvio;
        if (comEmpresa) cfg["PainelDeck:EmpresaId"] = empresa.ToString();
        builder.Configuration.AddInMemoryCollection(cfg);

        builder.Services.AddSingleton<TimeProvider>(relogio);
        builder.Services.AddSingleton<IDeckMensagemRepository>(repo);
        builder.Services.AddScoped<DeckMensagemService>();
        builder.Services.AddSingleton(Substitute.For<IAnalyticsRepository>());
        builder.Services.AddScoped<ObterResumoDiaUseCase>();
        builder.Services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPedidoRepository>());
        builder.Services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Persistence.Atendimento.IConversaRepository>());
        builder.Services.AddScoped<EasyStock.Application.UseCases.Painel.ObterPulsoDaLojaUseCase>();
        builder.Services.AddSingleton<ILogger<ObterResumoDiaUseCase>>(NullLogger<ObterResumoDiaUseCase>.Instance);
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
        builder.Services.AddAuthorization(o => o.AddPainelDeckPolicy());
        builder.Services.AddControllers().ConfigureApplicationPartManager(m =>
        {
            m.ApplicationParts.Add(new Microsoft.AspNetCore.Mvc.ApplicationParts.AssemblyPart(typeof(DeckMensagensController).Assembly));
            m.FeatureProviders.Clear();
            m.FeatureProviders.Add(new Rotas());
        });

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        var endereco = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new Ambiente(app, new HttpClient { BaseAddress = new Uri(endereco) }, repo, relogio, logs, empresa);
    }

    private static Task<HttpResponseMessage> Enviar(Ambiente a, HttpMethod metodo, string url, string? chave, object? corpo = null)
    {
        var req = new HttpRequestMessage(metodo, url);
        if (chave is not null) req.Headers.Add(PainelDeckApiKeyAuthHandler.HeaderName, chave);
        if (corpo is not null) req.Content = JsonContent.Create(corpo);
        return a.Http.SendAsync(req);
    }

    private static object Nova(string? chave = null, string[]? opcoes = null, int? expiraEmMinutos = null) => new
    {
        origem = "agente-backup",
        titulo = "Backup falhou",
        texto = "O backup noturno não terminou. Rodar de novo?",
        nivel = "aviso",
        opcoes = opcoes ?? ["Sim", "Depois"],
        expiraEmMinutos,
        chaveIdempotencia = chave,
    };

    private static async Task<Guid> Criar(Ambiente a, object? corpo = null)
    {
        var resp = await Enviar(a, HttpMethod.Post, Base, ChaveEnvio, corpo ?? Nova());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> Dados(HttpResponseMessage resp) =>
        (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");

    // ── Autenticação e papéis ────────────────────────────────────────────────

    [Theory]
    [InlineData("POST", Base)]
    [InlineData("GET", Base)]
    [InlineData("GET", Base + "/00000000-0000-0000-0000-000000000001")]
    [InlineData("POST", Base + "/00000000-0000-0000-0000-000000000001/entrega")]
    [InlineData("POST", Base + "/00000000-0000-0000-0000-000000000001/resposta")]
    public async Task SemHeader401(string metodo, string url)
    {
        await using var a = await Subir();
        (await Enviar(a, new HttpMethod(metodo), url, null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChaveErrada401()
    {
        await using var a = await Subir();
        (await Enviar(a, HttpMethod.Get, Base, "outra-chave")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChavesDeDeckEEnvioIguaisNaoAutenticamNenhuma401()
    {
        const string mesma = "chave-repetida-nas-duas-configs";
        await using var a = await Subir(chaveDeck: mesma, chaveEnvio: mesma);
        (await Enviar(a, HttpMethod.Get, Base, mesma)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Enviar(a, HttpMethod.Post, Base, mesma, Nova())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        a.Repo.Linhas.Should().BeEmpty();
        string[] avisos;
        lock (a.Logs.Linhas) avisos = a.Logs.Linhas.ToArray();
        avisos.Should().Contain(l => l.Contains("PainelDeckApiKey") && l.Contains("iguais"));
        avisos.Should().NotContain(l => l.Contains(mesma), "o aviso não pode trazer a chave");
    }

    [Fact]
    public async Task SemConfiguracaoNoServidor401MesmoComHeader()
    {
        await using var a = await Subir(chaveDeck: null, chaveEnvio: null, comEmpresa: false);
        (await Enviar(a, HttpMethod.Get, Base, ChaveDeck)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Enviar(a, HttpMethod.Post, Base, ChaveEnvio, Nova())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SemChaveDeEnvioConfiguradaEssaChaveNaoEntra()
    {
        await using var a = await Subir(chaveEnvio: null);
        (await Enviar(a, HttpMethod.Post, Base, ChaveEnvio, Nova())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Enviar(a, HttpMethod.Get, Base, ChaveDeck)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ChaveDeEnvioCriaEConsultaMasNaoLeNemResponde()
    {
        await using var a = await Subir();
        var id = await Criar(a);

        (await Enviar(a, HttpMethod.Get, $"{Base}/{id}", ChaveEnvio)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Enviar(a, HttpMethod.Get, Base, ChaveEnvio)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/entrega", ChaveEnvio)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/resposta", ChaveEnvio, new { opcao = "Sim" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChaveDeEnvioNaoAbreOsNumerosDoDeck()
    {
        await using var a = await Subir();
        (await Enviar(a, HttpMethod.Get, "api/painel/deck", ChaveEnvio)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ChaveDoDeckNaoCria()
    {
        await using var a = await Subir();
        (await Enviar(a, HttpMethod.Post, Base, ChaveDeck, Nova())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        a.Repo.Linhas.Should().BeEmpty();
    }

    // ── Fluxo ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CriaDevolve201ComIdEListaParaOdeckEntregaERespondeEQuemEnviouLeAResposta()
    {
        await using var a = await Subir();
        var id = await Criar(a);

        var lista = await Dados(await Enviar(a, HttpMethod.Get, Base, ChaveDeck));
        lista.GetArrayLength().Should().Be(1);
        lista[0].GetProperty("id").GetGuid().Should().Be(id);
        lista[0].GetProperty("estado").GetString().Should().Be("pendente");

        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/entrega", ChaveDeck)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/resposta", ChaveDeck, new { opcao = "Sim" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var estado = await Dados(await Enviar(a, HttpMethod.Get, $"{Base}/{id}", ChaveEnvio));
        estado.GetProperty("estado").GetString().Should().Be("respondida");
        estado.GetProperty("opcaoEscolhida").GetString().Should().Be("Sim");
        estado.GetProperty("respondidaEm").ValueKind.Should().NotBe(JsonValueKind.Null);
        (await Dados(await Enviar(a, HttpMethod.Get, Base, ChaveDeck))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task OpcaoForaDasEnviadas400ESegundaResposta409()
    {
        await using var a = await Subir();
        var id = await Criar(a);

        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/resposta", ChaveDeck, new { opcao = "Nunca" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/resposta", ChaveDeck, new { opcao = "Sim" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/resposta", ChaveDeck, new { opcao = "Depois" })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var estado = await Dados(await Enviar(a, HttpMethod.Get, $"{Base}/{id}", ChaveEnvio));
        estado.GetProperty("opcaoEscolhida").GetString().Should().Be("Sim");
    }

    [Fact]
    public async Task SemOpcoesAMensagemSeResponderComoVistoSemCorpo()
    {
        await using var a = await Subir();
        var id = await Criar(a, Nova(opcoes: []));

        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/resposta", ChaveDeck)).StatusCode.Should().Be(HttpStatusCode.OK);

        var estado = await Dados(await Enviar(a, HttpMethod.Get, $"{Base}/{id}", ChaveEnvio));
        estado.GetProperty("estado").GetString().Should().Be("respondida");
        estado.GetProperty("opcaoEscolhida").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task VencidaApareceComoExpiradaSomeDaListaERespostaEEntregaDevolvem410()
    {
        await using var a = await Subir();
        var id = await Criar(a, Nova(expiraEmMinutos: 10));
        a.Relogio.Advance(TimeSpan.FromMinutes(11));

        (await Dados(await Enviar(a, HttpMethod.Get, $"{Base}/{id}", ChaveEnvio))).GetProperty("estado").GetString().Should().Be("expirada");
        (await Dados(await Enviar(a, HttpMethod.Get, Base, ChaveDeck))).GetArrayLength().Should().Be(0);
        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/resposta", ChaveDeck, new { opcao = "Sim" })).StatusCode.Should().Be(HttpStatusCode.Gone);
        (await Enviar(a, HttpMethod.Post, $"{Base}/{id}/entrega", ChaveDeck)).StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task EntregaRepetidaEIdempotente()
    {
        await using var a = await Subir();
        var id = await Criar(a);
        a.Repo.Linhas.Single().Should().NotBeNull();

        var primeira = await Dados(await Enviar(a, HttpMethod.Post, $"{Base}/{id}/entrega", ChaveDeck));
        a.Relogio.Advance(TimeSpan.FromMinutes(1));
        var segunda = await Dados(await Enviar(a, HttpMethod.Post, $"{Base}/{id}/entrega", ChaveDeck));

        segunda.GetProperty("estado").GetString().Should().Be("entregue");
        segunda.GetProperty("entregueEm").GetDateTime().Should().Be(primeira.GetProperty("entregueEm").GetDateTime());
    }

    [Fact]
    public async Task MesmaChaveDeIdempotenciaDevolveOMesmoIdSemDuplicarEConteudoDiferente409()
    {
        await using var a = await Subir();
        var primeiro = await Criar(a, Nova(chave: "k1"));

        var repetida = await Enviar(a, HttpMethod.Post, Base, ChaveEnvio, Nova(chave: "k1"));
        repetida.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Dados(repetida)).GetProperty("id").GetGuid().Should().Be(primeiro);
        a.Repo.Linhas.Should().HaveCount(1);

        var diferente = await Enviar(a, HttpMethod.Post, Base, ChaveEnvio, Nova(chave: "k1", opcoes: ["Outra"]));
        diferente.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("titulo")]
    [InlineData("texto")]
    [InlineData("origem")]
    [InlineData("opcoes")]
    [InlineData("nivel")]
    public async Task CriacaoInvalida400(string campo)
    {
        await using var a = await Subir();
        object corpo = campo switch
        {
            "titulo" => new { origem = "x", titulo = new string('t', 41), texto = "ok", opcoes = Array.Empty<string>() },
            "texto" => new { origem = "x", titulo = "ok", texto = new string('t', 281), opcoes = Array.Empty<string>() },
            "origem" => new { origem = new string('o', 61), titulo = "ok", texto = "ok", opcoes = Array.Empty<string>() },
            "opcoes" => new { origem = "x", titulo = "ok", texto = "ok", opcoes = new[] { "a", "b", "c", "d" } },
            _ => new { origem = "x", titulo = "ok", texto = "ok", nivel = "critico", opcoes = Array.Empty<string>() },
        };
        (await Enviar(a, HttpMethod.Post, Base, ChaveEnvio, corpo)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        a.Repo.Linhas.Should().BeEmpty();
    }

    [Fact]
    public async Task MaisDeCinquentaAbertasDevolve429()
    {
        await using var a = await Subir();
        for (var i = 0; i < 50; i++) await Criar(a);

        (await Enviar(a, HttpMethod.Post, Base, ChaveEnvio, Nova())).StatusCode.Should().Be((HttpStatusCode)429);

        a.Relogio.Advance(TimeSpan.FromDays(2));
        (await Enviar(a, HttpMethod.Post, Base, ChaveEnvio, Nova())).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task MensagemDeOutraEmpresaNuncaApareceNemPorId()
    {
        await using var a = await Subir();
        var deOutra = DeckMensagem.Criar(Guid.NewGuid(), "x", "outra", "outra", NivelDeckMensagem.Info, [], null, null, a.Relogio.GetUtcNow().UtcDateTime);
        a.Repo.Linhas.Add(deOutra);

        (await Enviar(a, HttpMethod.Get, $"{Base}/{deOutra.Id}", ChaveEnvio)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Enviar(a, HttpMethod.Get, $"{Base}/{deOutra.Id}", ChaveDeck)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Enviar(a, HttpMethod.Post, $"{Base}/{deOutra.Id}/resposta", ChaveDeck)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Dados(await Enviar(a, HttpMethod.Get, Base, ChaveDeck))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task LogNaoTrazTituloTextoOpcoesNemChave()
    {
        await using var a = await Subir();
        var id = await Criar(a, Nova(chave: "chave-idem-secreta", opcoes: ["Opcao-Unica"]));
        await Enviar(a, HttpMethod.Post, $"{Base}/{id}/entrega", ChaveDeck);
        await Enviar(a, HttpMethod.Post, $"{Base}/{id}/resposta", ChaveDeck, new { opcao = "Opcao-Unica" });
        await Enviar(a, HttpMethod.Get, Base, "chave-errada-no-log");

        string[] proibidos = ["Backup falhou", "O backup noturno", "Opcao-Unica", "chave-idem-secreta", ChaveDeck, ChaveEnvio, "chave-errada-no-log"];
        string todo;
        lock (a.Logs.Linhas) todo = string.Join('\n', a.Logs.Linhas);
        todo.Should().Contain(id.ToString()).And.Contain("agente-backup");
        foreach (var p in proibidos) todo.Should().NotContain(p);
    }
}
