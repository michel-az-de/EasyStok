using System.Net;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Api.IntegrationTests;

/// <summary>
/// #3906: em Production o <c>/health/notificacoes</c> degradado (providers de teste ativos) precisa trazer a descrição,
/// sem o campo <c>error</c>. Sobe a API de verdade, com Postgres de Testcontainers.
/// </summary>
// SEED_* é do processo inteiro: as classes que sobem Production com seed rodam em série (#3906).
[Collection("SubidaEmProduction")]
public sealed class HealthNotificacoesProductionTests : IAsyncLifetime
{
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
    public async Task HealthNotificacoes_em_Production_degradado_traz_descricao()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactoryProduction();
        using var client = factory.CreateClient();

        using var resposta = await client.GetAsync("/health/notificacoes");

        var corpo = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, corpo);
        using var json = JsonDocument.Parse(corpo);
        json.RootElement.GetProperty("status").GetString().Should().Be("Degraded", corpo);
        var check = json.RootElement.GetProperty("checks").EnumerateArray().Single();
        check.GetProperty("description").GetString().Should().Contain("E-mail: provider console em Production", corpo);
        check.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private WebApplicationFactory<Program> CriarFactoryProduction()
    {
        if (_pg is null) throw new InvalidOperationException("Container Postgres indisponivel.");

        _variaveis
            .Definir("SEED_SUPERADMIN_EMAIL", "health-test@easystok.test")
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
