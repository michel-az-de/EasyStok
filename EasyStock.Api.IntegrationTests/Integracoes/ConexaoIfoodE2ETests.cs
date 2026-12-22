using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using EasyStock.Application.Ports.Output.Integration.Conexao;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;

namespace EasyStock.Api.IntegrationTests.Integracoes;

/// <summary>
/// F1.1 (#3857) ponta a ponta: a API sobe com o controller novo (ModulosConvention) e o Postgres real aplica o RLS
/// e o índice único global. Conectar, consultar, desconectar, a auditoria e o 409 neutro do merchant alheio.
/// </summary>
public sealed class ConexaoIfoodE2ETests : IAsyncLifetime
{
    private const string Rota = "/api/conexoes/ifood";
    private const string Merchant = "3c1b6f0e-5a77-4e0e-8d1e-3857aaaa0001";
    private const string Merchant2 = "7a2e2a1f-4d2c-4d66-8b8f-1c9a4a7b2222";
    private const string MerchantAlheio = "9d0c1e44-0b6a-4a52-9c52-3968aaaa0003";
    private const string JwtIssuer = "EasyStock";
    private const string JwtAudience = "EasyStock";
    private const string JwtSecret = "EasyStock-Test-SuperSecretKey-Min32Chars!!";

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

    private WebApplicationFactory<Program> CriarFactory()
    {
        var config = new Dictionary<string, string?>
        {
            ["Database:Provider"] = "PostgreSql",
            ["ConnectionStrings:DefaultConnection"] = _pg!.GetConnectionString(),
            ["ConnectionStrings:Redis"] = "localhost:6379",
            ["Jwt:Issuer"] = JwtIssuer,
            ["Jwt:Audience"] = JwtAudience,
            ["Jwt:SecretKey"] = JwtSecret,
            ["Jwt:ExpirationMinutes"] = "60",
            ["Anthropic:Enabled"] = "false",
            ["FileStorage:Provider"] = "Local",
            ["MercadoPago:UseStub"] = "true",
            ["BackgroundJobs:EnableVigiaIntegracoes"] = "false",
        };
        _variaveis
            .Definir("ConnectionStrings__DefaultConnection", _pg.GetConnectionString())
            .Definir("Database__Provider", "PostgreSql");

        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("Database:Provider", "PostgreSql");
            b.UseSetting("ConnectionStrings:DefaultConnection", _pg!.GetConnectionString());
            b.UseSetting("Jwt:SecretKey", JwtSecret);
            b.UseSetting("Jwt:Issuer", JwtIssuer);
            b.UseSetting("Jwt:Audience", JwtAudience);
            b.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(config));
            // B-2: o iFood real não é chamado; as lojas autorizadas da conta de integração são estas.
            b.ConfigureServices(services =>
            {
                services.RemoveAll<ILojasDoMarketplace>();
                services.AddSingleton<ILojasDoMarketplace>(new LojasFalsas(Merchant, Merchant2, MerchantAlheio));
            });
        });
    }

    private static string GerarJwt(Guid empresaId, Guid usuarioId, string nivel)
    {
        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256);
        var claims = new List<Claim>
        {
            new("sub", usuarioId.ToString()),
            new("nivel", nivel),
            new("empresaId", empresaId.ToString()),
            new("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
        };
        var token = new JwtSecurityToken(JwtIssuer, JwtAudience, claims, expires: DateTime.UtcNow.AddMinutes(30), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<HttpClient> ClienteDaEmpresaAsync(WebApplicationFactory<Program> factory, Guid empresaId, string nivel = "Admin")
    {
        Guid usuarioId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var _ = db.UseRowLevelSecurityBypass();
            db.Empresas.Add(new Empresa { Id = empresaId, Nome = "E2E Conexão iFood", CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
            var usuario = Usuario.Criar("E2E Conexão iFood", $"e2e-ifood-{empresaId:N}@example.test", "sem-login-por-senha");
            db.Usuarios.Add(usuario);
            await db.SaveChangesAsync();
            usuarioId = usuario.Id;
        }

        var http = factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", GerarJwt(empresaId, usuarioId, nivel));
        return http;
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage resposta)
    {
        var corpo = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, corpo);
        return JsonDocument.Parse(corpo).RootElement.GetProperty("data");
    }

    private static Task<HttpResponseMessage> ConectarAsync(HttpClient http, string merchant = Merchant) =>
        http.PutAsJsonAsync(Rota, new { identificadorExterno = merchant });

    private static async Task<(string Acao, string? Detalhes)[]> LinhasAuditadasAsync(WebApplicationFactory<Program> factory, Guid empresaId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var _ = db.UseRowLevelSecurityBypass();
        var linhas = await db.AuditLogs.IgnoreQueryFilters().Where(a => a.EmpresaId == empresaId).OrderBy(a => a.DataHora)
            .Select(a => new { a.Acao, a.Detalhes }).ToArrayAsync();
        return linhas.Select(l => (l.Acao, l.Detalhes)).ToArray();
    }

    private static async Task<string[]> AcoesAuditadasAsync(WebApplicationFactory<Program> factory, Guid empresaId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var _ = db.UseRowLevelSecurityBypass();
        return await db.AuditLogs.IgnoreQueryFilters().Where(a => a.EmpresaId == empresaId).OrderBy(a => a.DataHora).Select(a => a.Acao).ToArrayAsync();
    }

    [SkippableFact]
    public async Task ConsultarSemConexaoDevolveDataNula()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var http = await ClienteDaEmpresaAsync(factory, Guid.NewGuid());

        var resposta = await http.GetAsync(Rota);

        (await DataAsync(resposta)).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [SkippableFact]
    public async Task ConectarMerchantAutorizadoGravaProducaoSaudavelConsultaEAuditaOMerchant()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var empresa = Guid.NewGuid();
        var http = await ClienteDaEmpresaAsync(factory, empresa);

        var conectada = await DataAsync(await ConectarAsync(http));
        var consulta = await DataAsync(await http.GetAsync(Rota));

        conectada.GetProperty("modo").GetString().Should().Be("producao");
        consulta.GetProperty("modo").GetString().Should().Be("producao");
        consulta.GetProperty("saude").GetString().Should().Be("saudavel");
        consulta.GetProperty("identificadorExterno").GetString().Should().Be(Merchant);
        var linhas = await LinhasAuditadasAsync(factory, empresa);
        linhas.Select(l => l.Acao).Should().Equal("integracao.conectada");
        linhas[0].Detalhes.Should().Be($"provedor=ifood;identificador={Merchant}");
    }

    [SkippableFact]
    public async Task DesconectarSemPedidoAbertoDesconectaEAudita()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var empresa = Guid.NewGuid();
        var http = await ClienteDaEmpresaAsync(factory, empresa);
        await ConectarAsync(http);

        var desconectada = await DataAsync(await http.DeleteAsync(Rota));

        desconectada.GetProperty("modo").GetString().Should().Be("desconectado");
        (await AcoesAuditadasAsync(factory, empresa)).Should().Equal("integracao.conectada", "integracao.desconectada");
    }

    [SkippableFact]
    public async Task Desconectar_com_pedido_aberto_vira_somente_consulta_segura_o_merchant_e_religar_mantem_a_saude()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var empresa = Guid.NewGuid();
        var http = await ClienteDaEmpresaAsync(factory, empresa);
        var httpOutra = await ClienteDaEmpresaAsync(factory, Guid.NewGuid());
        (await ConectarAsync(http)).StatusCode.Should().Be(HttpStatusCode.OK);
        Guid pedidoId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var _ = db.UseRowLevelSecurityBypass();
            var pedido = Pedido.Criar(empresa);
            pedido.Canal = "ifood";
            pedido.Status = StatusPedidoMapper.Preparando;
            db.Pedidos.Add(pedido);
            db.PedidosCanal.Add(EasyStock.Domain.Integration.PedidoCanal.Criar(empresa, pedido.Id, "ifood", "ped-" + Guid.NewGuid().ToString("N"), DateTime.UtcNow));
            await db.SaveChangesAsync();
            pedidoId = pedido.Id;
        }

        (await DataAsync(await http.DeleteAsync(Rota))).GetProperty("modo").GetString().Should().Be("somenteConsulta");
        (await ConectarAsync(httpOutra)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var religada = await DataAsync(await ConectarAsync(http));
        religada.GetProperty("modo").GetString().Should().Be("producao");
        religada.GetProperty("saude").GetString().Should().Be("saudavel");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var _ = db.UseRowLevelSecurityBypass();
            (await db.Pedidos.IgnoreQueryFilters().SingleAsync(p => p.Id == pedidoId)).Status = StatusPedidoMapper.Entregue;
            await db.SaveChangesAsync();
        }

        (await DataAsync(await http.DeleteAsync(Rota))).GetProperty("modo").GetString().Should().Be("desconectado");
        (await ConectarAsync(httpOutra)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task Merchant_fora_das_lojas_autorizadas_responde_400_e_nao_grava()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var http = await ClienteDaEmpresaAsync(factory, Guid.NewGuid());

        var resposta = await ConectarAsync(http, "11111111-2222-4333-8444-555555555555");

        resposta.StatusCode.Should().Be(HttpStatusCode.BadRequest, await resposta.Content.ReadAsStringAsync());
        (await DataAsync(await http.GetAsync(Rota))).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [SkippableFact]
    public async Task Testar_a_conexao_confere_o_merchant_e_grava_a_saude()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var http = await ClienteDaEmpresaAsync(factory, Guid.NewGuid());
        (await ConectarAsync(http)).StatusCode.Should().Be(HttpStatusCode.OK);

        var testada = await DataAsync(await http.PostAsync(Rota + "/testar", null));

        testada.GetProperty("saude").GetString().Should().Be("saudavel");
    }

    private sealed class LojasFalsas(params string[] ids) : ILojasDoMarketplace
    {
        public Task<IReadOnlyList<LojaDoMarketplace>?> ListarAsync(string provedor, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LojaDoMarketplace>?>(ids.Select(i => new LojaDoMarketplace(i, null)).ToList());
    }

    [SkippableFact]
    public async Task DesconectarSemTerConectadoResponde404()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var http = await ClienteDaEmpresaAsync(factory, Guid.NewGuid());

        (await http.DeleteAsync(Rota)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [SkippableFact]
    public async Task MerchantDeOutraEmpresaResponde409NeutroSemDizerDeQuem()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var dona = Guid.NewGuid();
        var outra = Guid.NewGuid();
        var httpDona = await ClienteDaEmpresaAsync(factory, dona);
        var httpOutra = await ClienteDaEmpresaAsync(factory, outra);
        (await ConectarAsync(httpDona)).StatusCode.Should().Be(HttpStatusCode.OK);

        var resposta = await ConectarAsync(httpOutra);
        var corpo = await resposta.Content.ReadAsStringAsync();

        resposta.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        corpo.Should().NotContain(Merchant).And.NotContain(dona.ToString()).And.NotContain("23505");
        CodigoDoErro(corpo).Should().Be("CONEXAO_INDISPONIVEL");
        (await DataAsync(await httpOutra.GetAsync(Rota))).ValueKind.Should().Be(JsonValueKind.Null);
        var recusas = await LinhasAuditadasAsync(factory, outra);
        recusas.Should().ContainSingle().Which.Acao.Should().Be("integracao.vinculo_recusado");
        recusas[0].Detalhes.Should().Be($"provedor=ifood;identificador={Merchant}").And.NotContain(dona.ToString());
    }

    private static string? CodigoDoErro(string corpo) =>
        JsonDocument.Parse(corpo).RootElement.GetProperty("error").GetProperty("code").GetString();

    [SkippableFact]
    public async Task TrocarDeLojaComPedidoAbertoResponde409ComOCodigoPedidoAberto()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var empresa = Guid.NewGuid();
        var http = await ClienteDaEmpresaAsync(factory, empresa);
        (await ConectarAsync(http)).StatusCode.Should().Be(HttpStatusCode.OK);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var _ = db.UseRowLevelSecurityBypass();
            var pedido = Pedido.Criar(empresa);
            pedido.Canal = "ifood";
            pedido.Status = StatusPedidoMapper.Preparando;
            db.Pedidos.Add(pedido);
            // #3860: só o pedido que o canal mandou (com id externo em pedido_canal) bloqueia a troca de loja.
            db.PedidosCanal.Add(EasyStock.Domain.Integration.PedidoCanal.Criar(empresa, pedido.Id, "ifood", "ped-" + Guid.NewGuid().ToString("N"), DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var resposta = await ConectarAsync(http, "7a2e2a1f-4d2c-4d66-8b8f-1c9a4a7b2222");
        var corpo = await resposta.Content.ReadAsStringAsync();

        resposta.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        CodigoDoErro(corpo).Should().Be("CONEXAO_PEDIDO_ABERTO");
    }

    [SkippableFact]
    public async Task MerchantDeOutraEmpresaEmMaiusculasTambemResponde409()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var httpDona = await ClienteDaEmpresaAsync(factory, Guid.NewGuid());
        var httpOutra = await ClienteDaEmpresaAsync(factory, Guid.NewGuid());
        (await ConectarAsync(httpDona)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await ConectarAsync(httpOutra, Merchant.ToUpperInvariant())).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [SkippableFact]
    public async Task IdentificadorQueNaoEUuidResponde400()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var http = await ClienteDaEmpresaAsync(factory, Guid.NewGuid());

        (await ConectarAsync(http, "loja-do-bairro")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [SkippableFact]
    public async Task ConectarDuasVezesOMesmoMerchantEIdempotenteEAuditaUmaVez()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var empresa = Guid.NewGuid();
        var http = await ClienteDaEmpresaAsync(factory, empresa);

        (await ConectarAsync(http)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ConectarAsync(http, Merchant.ToUpperInvariant())).StatusCode.Should().Be(HttpStatusCode.OK);

        (await AcoesAuditadasAsync(factory, empresa)).Should().Equal("integracao.conectada");
    }

    [SkippableFact]
    public async Task DesconectarDeNovoRespondeSucessoSemNovaAuditoria()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var empresa = Guid.NewGuid();
        var http = await ClienteDaEmpresaAsync(factory, empresa);
        await ConectarAsync(http);
        await http.DeleteAsync(Rota);

        var segunda = await DataAsync(await http.DeleteAsync(Rota));

        segunda.GetProperty("modo").GetString().Should().Be("desconectado");
        (await AcoesAuditadasAsync(factory, empresa)).Should().Equal("integracao.conectada", "integracao.desconectada");
    }

    [SkippableFact]
    public async Task QuemNaoEAdminRecebe403()
    {
        Skip.IfNot(_isAvailable, "Docker indisponível");
        await using var factory = CriarFactory();
        var http = await ClienteDaEmpresaAsync(factory, Guid.NewGuid(), nivel: "Gerente");

        (await http.GetAsync(Rota)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ConectarAsync(http)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await http.PostAsync(Rota + "/testar", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await http.DeleteAsync(Rota)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
