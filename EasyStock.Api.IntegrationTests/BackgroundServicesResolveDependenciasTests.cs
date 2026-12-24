using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests;

/// <summary>
/// #4027: a rotina das 4h pedia ao contêiner um use case que ninguém registrou e falhava a cada tick, só em produção.
/// Lê de EasyStock.Api/BackgroundServices cada <c>GetRequiredService&lt;T&gt;</c> e cada helper <c>XxxAsync&lt;...UseCase&gt;</c> (o Lalamove resolve assim) e confere, no contêiner da API de verdade,
/// que o <c>T</c> resolve: o próximo use case esquecido cai no CI.
/// </summary>
[Collection("SubidaEmProduction")]
public sealed class BackgroundServicesResolveDependenciasTests : IAsyncLifetime
{
    private static readonly Regex Pedido = new(@"GetRequiredService<([A-Za-z0-9_.]+)>|\w+Async<([A-Za-z0-9_.]*UseCase)>", RegexOptions.Compiled);
    private BancoDeTeste? _pg;
    private bool _isAvailable;
    private readonly VariaveisDeProcesso _variaveis = new();

    public async Task InitializeAsync()
    {
        try
        {
            _pg = new BancoDeTeste();
            await _pg.StartAsync();
            _isAvailable = true;
        }
        catch (DockerUnavailableException)
        {
            _isAvailable = false;
        }
    }

    public async Task DisposeAsync()
    {
        _variaveis.Dispose();
        if (_pg is not null) await _pg.DisposeAsync();
    }

    [SkippableFact]
    public async Task TodoTipoPedidoPeloBackgroundService_ResolveNoConteinerDaApi()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var pedidos = TiposPedidos();
        pedidos.Should().HaveCountGreaterThan(30, "a leitura do código-fonte dos jobs não pode voltar vazia");
        await using var factory = CriarFactory();
        using var _ = factory.CreateClient();
        using var escopo = factory.Services.CreateScope();

        var naoResolvidos = pedidos.Where(t => escopo.ServiceProvider.GetService(t) is null).Select(t => t.FullName).ToList();

        naoResolvidos.Should().BeEmpty("o job pede ao contêiner e quebra no tick se faltar registro");
    }

    // #4044: a baixa do Pix resolve a quitação só na hora; se o grafo não montar, a baixa desfaz e a Efí reenvia sem fim.
    [SkippableFact]
    public async Task QuitacaoPreguicosaDaBaixaDaConta_ResolveNoConteinerDaApi()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        using var _ = factory.CreateClient();
        using var escopo = factory.Services.CreateScope();

        var montar = () => escopo.ServiceProvider
            .GetRequiredService<Lazy<EasyStock.Application.Services.Pedidos.QuitacaoPedido>>().Value;

        montar.Should().NotThrow().Which.Should().NotBeNull();
    }

    private static List<Type> TiposPedidos()
    {
        var pasta = new DirectoryInfo(AppContext.BaseDirectory);
        while (pasta is not null && !Directory.Exists(Path.Combine(pasta.FullName, "EasyStock.Api", "BackgroundServices")))
            pasta = pasta.Parent;
        pasta.Should().NotBeNull("o teste lê o código-fonte dos jobs a partir da raiz do repositório");
        var tipos = typeof(Program).Assembly.GetReferencedAssemblies().Where(a => a.Name!.StartsWith("EasyStock.", StringComparison.Ordinal))
            .Select(System.Reflection.Assembly.Load).Append(typeof(Program).Assembly).Append(typeof(IServiceScopeFactory).Assembly)
            .SelectMany(a => a.GetTypes()).ToList();
        return Directory.EnumerateFiles(Path.Combine(pasta!.FullName, "EasyStock.Api", "BackgroundServices"), "*.cs")
            .SelectMany(f => Pedido.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value))
            .Distinct()
            .Where(nome => nome != "T")
            .Select(nome => tipos.FirstOrDefault(t => t.FullName == nome || t.Name == nome)
                ?? throw new InvalidOperationException($"Tipo {nome} não encontrado nos assemblies EasyStock."))
            .Distinct().ToList();
    }

    private WebApplicationFactory<Program> CriarFactory()
    {
        if (_pg is null) throw new InvalidOperationException("Container Postgres indisponivel.");

        _variaveis
            .Definir("SEED_SUPERADMIN_EMAIL", "jobs-test@easystok.test")
            .Definir("SEED_SUPERADMIN_PASSWORD", "ForteOK!2026XyzZ")
            .Definir("SEED_DEMO_DATA", null)
            .Definir("ConnectionStrings__DefaultConnection", _pg.GetConnectionString())
            .Definir("Database__Provider", "PostgreSql")
            .Definir("Mobile__ApiKey", "easystock-integration-test-mobile-key-0001");

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Production");
                b.UseSetting("Database:Provider", "PostgreSql");
                b.UseSetting("ConnectionStrings:DefaultConnection", _pg.GetConnectionString());
                b.UseSetting("Email:Provider", "console");
                b.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:Provider"] = "PostgreSql",
                    ["ConnectionStrings:DefaultConnection"] = _pg.GetConnectionString(),
                    ["ConnectionStrings:Redis"] = "localhost:6379",
                    ["Jwt:Issuer"] = "EasyStock",
                    ["Jwt:Audience"] = "EasyStock",
                    ["Jwt:SecretKey"] = "EasyStock-Health-Test-SuperSecretKey-Min32Chars!!",
                    ["Jwt:ExpirationMinutes"] = "60",
                    ["Anthropic:Enabled"] = "false",
                    ["FileStorage:Provider"] = "Local",
                    ["RunMigrationsOnStartup"] = "true",
                    ["Crypto:CurrentKekId"] = "kek-teste",
                    ["Crypto:Keks:kek-teste"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                }));
            });
    }
}
