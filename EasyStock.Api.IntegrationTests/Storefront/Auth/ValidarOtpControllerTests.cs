using DotNet.Testcontainers.Builders;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.Services.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using System.Text.Json;
using Npgsql;

namespace EasyStock.Api.IntegrationTests.Storefront.Auth;

/// <summary>
/// Testes de integração do fluxo validar-OTP (EZ-AUTH-002, ADR-0012).
///
/// Requer Docker: o banco vem de um clone do modelo já migrado (BancoDeTeste, #2976). Sem Docker,
/// os testes retornam sem Assert e não falham como falso-positivo.
/// </summary>
public sealed class ValidarOtpControllerTests : IAsyncLifetime
{
    private BancoDeTeste? _pg;
    private bool _isAvailable;
    private string? _connString;

    private const string JwtIssuer = "EasyStock";
    private const string JwtAudience = "EasyStock";
    private const string JwtSecret = "EasyStock-Test-SuperSecretKey-Min32Chars!!";

    private const string SlugTeste = "test-storefront-validar-otp";
    private const string TelefoneE164 = "+5511987654321";
    private const string CodigoValido = "654321";

    public async Task InitializeAsync()
    {
        try
        {
            _pg = new BancoDeTeste();
            await _pg.StartAsync();
            _connString = _pg.GetConnectionString();
            _isAvailable = true;
        }
        catch (DockerUnavailableException)
        {
            _isAvailable = false;
        }
    }

    public async Task DisposeAsync()
    {
        if (_pg is not null)
            await _pg.DisposeAsync();
    }

    private WebApplicationFactory<Program> CriarFactory() =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.UseSetting("Database:Provider", "PostgreSql");
                b.UseSetting("ConnectionStrings:DefaultConnection", _connString);
                b.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:Provider"] = "PostgreSql",
                        ["ConnectionStrings:DefaultConnection"] = _connString,
                        ["ConnectionStrings:Redis"] = "localhost:6379",
                        ["Jwt:Issuer"] = JwtIssuer,
                        ["Jwt:Audience"] = JwtAudience,
                        ["Jwt:SecretKey"] = JwtSecret,
                        ["Jwt:ExpirationMinutes"] = "60",
                        ["Anthropic:Enabled"] = "false",
                        ["FileStorage:Provider"] = "Local",
                        ["RunMigrationsOnStartup"] = _pg is null ? "true" : "false",
                        ["Mobile:ApiKey"] = "easystock-integration-test-mobile-key-0001",
                    });
                });
            });

    private static async Task<Guid> SeedDadosAsync(IServiceProvider services, string codigoHash)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var _ = db.UseRowLevelSecurityBypass();

        var empresa = Empresa.Criar("Empresa Teste ValidarOtp", null);
        db.Empresas.Add(empresa);

        var storefront = EasyStock.Domain.Entities.Storefront.Storefront.Criar(
            empresaId: empresa.Id,
            slug: SlugTeste,
            tituloPublico: "Storefront Teste Auth",
            pedidoMinimoEntrega: 0m);
        storefront.Ativar();
        db.Storefronts.Add(storefront);

        var telefoneHash = ClienteOtp.CalcularTelefoneHash(TelefoneE164);
        var otp = ClienteOtp.Criar(
            empresaId: empresa.Id,
            telefoneHash: telefoneHash,
            codigoHash: codigoHash,
            time: TimeProvider.System);
        db.ClienteOtps.Add(otp);

        await db.SaveChangesAsync();
        return empresa.Id;
    }

    [SkippableFact]
    public async Task ValidarOtp_CodigoCorreto_Retorna200_ComCookieDeSession()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");

        await using var factory = CriarFactory();
        var codigoHash = BCrypt.Net.BCrypt.HashPassword(CodigoValido);
        await SeedDadosAsync(factory.Services, codigoHash);

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            $"/api/storefront/{SlugTeste}/auth/validar-otp",
            new { Telefone = TelefoneE164, Codigo = CodigoValido });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var setCookieHeader = response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? string.Join("; ", cookies)
            : string.Empty;
        setCookieHeader.Should().Contain("__Host-cdb_session", "cookie de sessão deve ser setado");
        setCookieHeader.Should().Contain("httponly", because: "cookie deve ter flag HttpOnly");
        setCookieHeader.Should().Contain("samesite=lax", because: "cookie deve ter SameSite=Lax");

        var body = await response.Content.ReadFromJsonAsync<ValidarOtpResponseDto>();
        body.Should().NotBeNull();
        body!.TelefoneOfuscado.Should().Contain("*", because: "telefone deve ser ofuscado na resposta");
        body.PrimeiroNome.Should().NotBeNullOrEmpty();
    }

    [SkippableFact]
    public async Task ValidarOtp_CodigoErrado_Retorna401_SemCookie()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");

        await using var factory = CriarFactory();
        var codigoHash = BCrypt.Net.BCrypt.HashPassword(CodigoValido);
        await SeedDadosAsync(factory.Services, codigoHash);

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            $"/api/storefront/{SlugTeste}/auth/validar-otp",
            new { Telefone = TelefoneE164, Codigo = "000000" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.Contains("Set-Cookie").Should().BeFalse("cookie não deve ser setado em erro");
    }

    [SkippableFact]
    public async Task ValidarOtp_StorefrontInexistente_Retorna404()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");

        await using var factory = CriarFactory();

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/storefront/slug-que-nao-existe-xyzxyz/auth/validar-otp",
            new { Telefone = TelefoneE164, Codigo = CodigoValido });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [SkippableFact]
    public async Task ValidarOtp_OtpInexistente_Retorna401()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");

        await using var factory = CriarFactory();

        // Seed apenas storefront, sem OTP
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var _ = db.UseRowLevelSecurityBypass();
        var empresa = Empresa.Criar("Empresa Sem OTP", null);
        db.Empresas.Add(empresa);
        var storefront = EasyStock.Domain.Entities.Storefront.Storefront.Criar(
            empresa.Id, SlugTeste + "-sem-otp", "Sem OTP", 0m);
        storefront.Ativar();
        db.Storefronts.Add(storefront);
        await db.SaveChangesAsync();

        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            $"/api/storefront/{SlugTeste}-sem-otp/auth/validar-otp",
            new { Telefone = TelefoneE164, Codigo = CodigoValido });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// #1259: a requisição do site é anônima. Sem o tenant fixado pelo slug, a sessão recém-criada
    /// não era encontrada e "meus pedidos" devolvia 401 logo depois do login.
    /// </summary>
    [SkippableFact]
    public async Task ValidarOtp_CookieDaSessao_AbreMeusPedidos()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");

        await using var factory = CriarFactory();
        await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));

        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync(
            $"/api/storefront/{SlugTeste}/auth/validar-otp",
            new { Telefone = TelefoneE164, Codigo = CodigoValido });
        login.StatusCode.Should().Be(HttpStatusCode.OK);

        var cookie = login.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("__Host-cdb_session=", StringComparison.Ordinal))
            .Split(';')[0];

        using var pedidos = new HttpRequestMessage(HttpMethod.Get, $"/api/storefront/{SlugTeste}/pedidos");
        pedidos.Headers.Add("Cookie", cookie);
        var response = await client.SendAsync(pedidos);

        response.StatusCode.Should().Be(HttpStatusCode.OK, "a sessão criada no login precisa valer na requisição seguinte");
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logout_exige_par_csrf_e_so_revoga_com_token_valido(bool autenticado)
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            { BaseAddress = new Uri(autenticado ? "https://localhost" : "http://localhost") });
        Guid? sessionId = null;
        if (autenticado)
        {
            var login = await client.PostAsJsonAsync($"/api/storefront/{SlugTeste}/auth/validar-otp",
                new { Telefone = TelefoneE164, Codigo = CodigoValido });
            login.StatusCode.Should().Be(HttpStatusCode.OK);
            var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-cdb_session=", StringComparison.Ordinal));
            sessionId = Guid.Parse(cookie.Split(';')[0].Split('=')[1]);
        }
        var chatToken = AcessoChatSite.NovoToken();
        var chatHash = AcessoChatSite.HashDoToken(chatToken);
        Guid chatId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var loja = await db.Storefronts.IgnoreQueryFilters().SingleAsync(s => s.Slug == SlugTeste);
            var chat = SessaoChatSite.Abrir(loja.EmpresaId, loja.Id, chatHash, DateTime.UtcNow);
            chatId = chat.Id;
            db.SessoesChatSite.Add(chat);
            await db.SaveChangesAsync();
        }
        client.DefaultRequestHeaders.Add("X-Chat-Token", chatToken);
        client.DefaultRequestHeaders.Add("Origin", "https://outro-site.example");
        (await client.PostAsync($"/api/storefront/{SlugTeste}/auth/logout", null)).StatusCode.Should()
            .Be(autenticado ? HttpStatusCode.Forbidden : HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Remove("Origin");
        (await client.PostAsync($"/api/storefront/{SlugTeste}/auth/logout", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var csrf = await client.GetAsync($"/api/storefront/{SlugTeste}/auth/csrf");
        csrf.StatusCode.Should().Be(HttpStatusCode.OK);
        csrf.Headers.CacheControl!.NoStore.Should().BeTrue();
        var token = (await csrf.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("requestToken").GetString();
        token.Should().NotBeNullOrWhiteSpace();
        client.DefaultRequestHeaders.Add("X-CSRF-Token", "token-invalido");
        (await client.PostAsync($"/api/storefront/{SlugTeste}/auth/logout", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var semCookie = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }))
        {
            semCookie.DefaultRequestHeaders.Add("X-Chat-Token", chatToken);
            semCookie.DefaultRequestHeaders.Add("X-CSRF-Token", token);
            (await semCookie.PostAsync($"/api/storefront/{SlugTeste}/auth/logout", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            (await db.SessoesChatSite.IgnoreQueryFilters().SingleAsync(s => s.Id == chatId)).TokenHash.Should().Be(chatHash);
            if (sessionId is { } id) (await db.ClienteSessions.IgnoreQueryFilters().SingleAsync(s => s.Id == id)).Revogada.Should().BeFalse();
        }
        client.DefaultRequestHeaders.Remove("X-CSRF-Token");
        client.DefaultRequestHeaders.Add("X-CSRF-Token", token);
        (await client.PostAsync($"/api/storefront/{SlugTeste}/auth/logout", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            (await db.SessoesChatSite.IgnoreQueryFilters().SingleAsync(s => s.Id == chatId)).TokenHash.Should().NotBe(chatHash);
            if (sessionId is { } id) (await db.ClienteSessions.IgnoreQueryFilters().SingleAsync(s => s.Id == id)).Revogada.Should().BeTrue();
        }
    }

    [SkippableTheory]
    [InlineData("valido")]
    [InlineData("outro-tenant")]
    [InlineData("codigo-invalido")]
    [InlineData("corrida")]
    public async Task OTP_com_token_comanda_vincula_somente_posse_e_mesmo_tenant(string cenario)
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        var empresaId = await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        var sucesso = cenario is "valido" or "corrida";
        if (cenario == "corrida")
        {
            async Task<bool> Inserir()
            {
                using var scope = factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
                using var bypass = db.UseRowLevelSecurityBypass();
                var cliente = Cliente.Criar(empresaId, "Cadastro preservado");
                cliente.Telefone = TelefoneE164; cliente.TelefoneHash = ClienteOtp.CalcularTelefoneHash(TelefoneE164);
                db.Clientes.Add(cliente);
                try { await db.SaveChangesAsync(); return true; }
                catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505", ConstraintName: "ix_clientes_empresa_telefone_hash" }) { return false; }
            }
            (await Task.WhenAll(Inserir(), Inserir())).Should().BeEquivalentTo([true, false]);
        }
        var token = AcessoChatSite.NovoToken();
        Guid conversaId;
        string rascunho;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var empresaLink = empresaId;
            if (cenario == "valido")
            {
                var cliente = Cliente.Criar(empresaId, "Cadastro preservado");
                cliente.Telefone = TelefoneE164; db.Clientes.Add(cliente);
            }
            if (cenario == "outro-tenant")
            {
                var outra = Empresa.Criar("Outra loja", null);
                db.Empresas.Add(outra); empresaLink = outra.Id;
            }
            var conversa = Conversa.Abrir(empresaLink, "visitante-otp", DateTime.UtcNow, canal: CanalConversa.ChatSite);
            var link = LinkCardapioConversa.Gerar(empresaLink, conversa.Id, AcessoChatSite.HashDoToken(token), DateTime.UtcNow);
            rascunho = JsonSerializer.Serialize(new RascunhoComandaCliente([new ItemPedidoCheckout(Guid.NewGuid(), 2, "Molho à parte")],
                Observacoes: "Sem talheres", Nome: "Maria", Telefone: TelefoneE164), ComandaClienteUseCase.Json);
            link.SalvarRascunho(0, rascunho, DateTime.UtcNow);
            db.AtendimentoConversas.Add(conversa); db.LinksCardapioConversa.Add(link);
            await db.SaveChangesAsync(); conversaId = conversa.Id;
        }
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync($"/api/storefront/{SlugTeste}/auth/validar-otp", new
        {
            Telefone = TelefoneE164, Codigo = cenario == "codigo-invalido" ? "000000" : CodigoValido, TokenComanda = token,
        });
        response.StatusCode.Should().Be(sucesso ? HttpStatusCode.OK : cenario == "outro-tenant" ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized);
        if (!sucesso) response.Headers.Contains("Set-Cookie").Should().BeFalse();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var conversa = await db.AtendimentoConversas.IgnoreQueryFilters().SingleAsync(c => c.Id == conversaId);
            if (sucesso)
            {
                var cliente = await db.Clientes.IgnoreQueryFilters().SingleAsync(c => c.EmpresaId == empresaId);
                conversa.ClienteId.Should().Be(cliente.Id); cliente.Nome.Should().Be("Cadastro preservado");
            }
            else conversa.ClienteId.Should().BeNull();
            var link = await db.LinksCardapioConversa.IgnoreQueryFilters().SingleAsync(c => c.ConversaId == conversaId);
            ComandaClienteUseCase.Ler<RascunhoComandaCliente>(link.RascunhoJson).Should().BeEquivalentTo(
                ComandaClienteUseCase.Ler<RascunhoComandaCliente>(rascunho), o => o.WithStrictOrdering());
            link.Revisao.Should().Be(1); link.UsadoEm.Should().BeNull();
            // seguranca-sessao-2 (#3756): login recusado (403/401) não deixa sessão válida sem dono no banco.
            if (!sucesso)
                (await db.ClienteSessions.IgnoreQueryFilters().Where(s => s.EmpresaId == empresaId).ToListAsync())
                    .Should().OnlyContain(s => s.Revogada);
        }
    }

    private static async Task<string> LogarAsync(HttpClient client, string? cookieAnterior = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/storefront/{SlugTeste}/auth/validar-otp")
        {
            Content = JsonContent.Create(new { Telefone = TelefoneE164, Codigo = CodigoValido }),
        };
        if (cookieAnterior is not null) req.Headers.Add("Cookie", cookieAnterior);
        var login = await client.SendAsync(req);
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        return login.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("__Host-cdb_session=", StringComparison.Ordinal)).Split(';')[0];
    }

    private static async Task<HttpStatusCode> MeusPedidosAsync(HttpClient client, string cookie)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/storefront/{SlugTeste}/pedidos");
        req.Headers.Add("Cookie", cookie);
        return (await client.SendAsync(req)).StatusCode;
    }

    [SkippableFact]
    public async Task Cliente_bloqueado_depois_do_login_perde_a_sessao_de_30_dias()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        var empresaId = await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        using var client = factory.CreateClient();
        var cookie = await LogarAsync(client);
        (await MeusPedidosAsync(client, cookie)).Should().Be(HttpStatusCode.OK);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var cliente = await db.Clientes.IgnoreQueryFilters().SingleAsync(c => c.EmpresaId == empresaId);
            cliente.Bloquear("teste", DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        (await MeusPedidosAsync(client, cookie)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [SkippableFact]
    public async Task Cliente_desativado_depois_do_login_perde_a_sessao()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        var empresaId = await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        using var client = factory.CreateClient();
        var cookie = await LogarAsync(client);
        (await MeusPedidosAsync(client, cookie)).Should().Be(HttpStatusCode.OK);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var cliente = await db.Clientes.IgnoreQueryFilters().SingleAsync(c => c.EmpresaId == empresaId);
            cliente.Desativar();
            await db.SaveChangesAsync();
        }

        (await MeusPedidosAsync(client, cookie)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [SkippableFact]
    public async Task Loja_desativada_depois_do_login_perde_a_sessao()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        using var client = factory.CreateClient();
        var cookie = await LogarAsync(client);
        (await MeusPedidosAsync(client, cookie)).Should().Be(HttpStatusCode.OK);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var loja = await db.Storefronts.IgnoreQueryFilters().SingleAsync(s => s.Slug == SlugTeste);
            loja.Desativar();
            await db.SaveChangesAsync();
        }

        (await MeusPedidosAsync(client, cookie)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Vinculo_de_comanda_invalido_devolve_403_e_preserva_a_sessao_anterior(bool encerramentoFalha)
    {
        // seguranca-sessao-2/13 (#3756): o 403 não derruba quem já estava logado, nem vira 500 se o encerramento falhar.
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        var empresaId = await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        using var client = factory.CreateClient();
        var cookieA = await LogarAsync(client);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        db.ClienteOtps.Add(ClienteOtp.Criar(empresaId, ClienteOtp.CalcularTelefoneHash(TelefoneE164),
            BCrypt.Net.BCrypt.HashPassword(CodigoValido), TimeProvider.System));
        await db.SaveChangesAsync();
        if (encerramentoFalha)
            await db.Database.ExecuteSqlRawAsync(
                "CREATE FUNCTION falha_update_sessao() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'falha'; END $$ LANGUAGE plpgsql; " +
                "CREATE TRIGGER trg_falha_update_sessao BEFORE UPDATE ON cliente_session FOR EACH ROW EXECUTE FUNCTION falha_update_sessao();");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/storefront/{SlugTeste}/auth/validar-otp")
            {
                Content = JsonContent.Create(new { Telefone = TelefoneE164, Codigo = CodigoValido, TokenComanda = AcessoChatSite.NovoToken() }),
            };
            req.Headers.Add("Cookie", cookieA);

            var response = await client.SendAsync(req);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            response.Headers.Contains("Set-Cookie").Should().BeFalse();
            (await MeusPedidosAsync(client, cookieA)).Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            if (encerramentoFalha)
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER trg_falha_update_sessao ON cliente_session; DROP FUNCTION falha_update_sessao();");
        }
    }

    [SkippableFact]
    public async Task Novo_login_com_cookie_anterior_revoga_a_sessao_antiga()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        var empresaId = await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        using var client = factory.CreateClient();
        var cookieA = await LogarAsync(client);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            db.ClienteOtps.Add(ClienteOtp.Criar(empresaId, ClienteOtp.CalcularTelefoneHash(TelefoneE164),
                BCrypt.Net.BCrypt.HashPassword(CodigoValido), TimeProvider.System));
            await db.SaveChangesAsync();
        }

        var cookieB = await LogarAsync(client, cookieA);

        cookieB.Should().NotBe(cookieA);
        (await MeusPedidosAsync(client, cookieA)).Should().Be(HttpStatusCode.Unauthorized);
        (await MeusPedidosAsync(client, cookieB)).Should().Be(HttpStatusCode.OK);
    }

    private static async Task<HttpResponseMessage> PedidosAsync(HttpClient client, string cookie)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/storefront/{SlugTeste}/pedidos");
        req.Headers.Add("Cookie", cookie);
        return await client.SendAsync(req);
    }

    private static async Task<DateTime> UltimoUsoAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        return await db.ClienteSessions.IgnoreQueryFilters().AsNoTracking().Select(s => s.UltimoUsoEm).SingleAsync();
    }

    private static async Task RecuarUsoAsync(IServiceProvider services, TimeSpan quanto)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        var alvo = DateTime.UtcNow - quanto;
        await db.ClienteSessions.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(x => x.UltimoUsoEm, alvo));
    }

    private static void ReemitiuCookie(HttpResponseMessage r) =>
        r.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith("__Host-cdb_session=", StringComparison.Ordinal));

    [SkippableFact]
    public async Task Uso_regrava_o_ultimo_uso_so_depois_de_um_dia_e_sempre_reemite_o_cookie()
    {
        // #3773: prova o UPDATE real. Inverter a comparação do repositório quebra os dois lados deste teste.
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        using var client = factory.CreateClient();
        var cookie = await LogarAsync(client);
        var inicial = await UltimoUsoAsync(factory.Services);

        var mesmoDia = await PedidosAsync(client, cookie);
        mesmoDia.StatusCode.Should().Be(HttpStatusCode.OK);
        ReemitiuCookie(mesmoDia);
        (await UltimoUsoAsync(factory.Services)).Should().Be(inicial, "no mesmo dia não regrava");

        await RecuarUsoAsync(factory.Services, TimeSpan.FromDays(2));
        var recuado = await UltimoUsoAsync(factory.Services);
        var depoisDeDoisDias = await PedidosAsync(client, cookie);
        depoisDeDoisDias.StatusCode.Should().Be(HttpStatusCode.OK);
        ReemitiuCookie(depoisDeDoisDias);
        var renovado = await UltimoUsoAsync(factory.Services);
        renovado.Should().BeAfter(recuado.AddDays(1), "passado mais de um dia, regrava");

        (await PedidosAsync(client, cookie)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await UltimoUsoAsync(factory.Services)).Should().Be(renovado, "logo depois da renovação não regrava");
    }

    [SkippableFact]
    public async Task Checkout_renova_a_sessao_e_reemite_o_cookie()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        using var client = factory.CreateClient();
        var cookie = await LogarAsync(client);
        await RecuarUsoAsync(factory.Services, TimeSpan.FromDays(2));
        var recuado = await UltimoUsoAsync(factory.Services);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/storefront/{SlugTeste}/checkout")
        {
            Content = JsonContent.Create(new
            {
                Items = new[] { new { CardapioItemId = Guid.NewGuid(), Qtd = 1 } },
                JanelaId = Guid.NewGuid(),
                DataEntrega = DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-dd"),
                Cep = "01001000",
            }),
        };
        req.Headers.Add("Cookie", cookie);
        req.Headers.Add("Sec-Fetch-Site", "same-origin");
        var response = await client.SendAsync(req);

        // O pedido em si falha (item e janela não existem); o que importa é a sessão ter sido aceita e renovada.
        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized).And.NotBe(HttpStatusCode.Forbidden);
        ReemitiuCookie(response);
        (await UltimoUsoAsync(factory.Services)).Should().BeAfter(recuado.AddDays(1));
    }

    [SkippableFact]
    public async Task Sessao_vale_so_para_a_loja_da_rota_mesmo_com_outra_loja_ativa_na_empresa()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        var empresaId = await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        const string outraLoja = "outra-loja-validar-otp";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var segunda = EasyStock.Domain.Entities.Storefront.Storefront.Criar(empresaId, outraLoja, "Segunda loja", 0m);
            segunda.Ativar();
            db.Storefronts.Add(segunda);
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        var cookie = await LogarAsync(client);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            (await db.Storefronts.IgnoreQueryFilters().SingleAsync(l => l.Slug == SlugTeste)).Desativar();
            await db.SaveChangesAsync();
        }

        (await MeusPedidosAsync(client, cookie)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [SkippableFact]
    public async Task Falha_inesperada_no_vinculo_da_comanda_revoga_a_sessao_recem_criada_e_nao_entrega_cookie()
    {
        // #3773 (AuthController): sem cookie na resposta, a sessão criada não pode ficar válida sem dono.
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        var empresaId = await SeedDadosAsync(factory.Services, BCrypt.Net.BCrypt.HashPassword(CodigoValido));
        var token = AcessoChatSite.NovoToken();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        var cliente = Cliente.Criar(empresaId, "Cadastro preservado");
        cliente.Telefone = TelefoneE164;
        db.Clientes.Add(cliente);
        var conversa = Conversa.Abrir(empresaId, "visitante-otp", DateTime.UtcNow, canal: CanalConversa.ChatSite);
        var link = LinkCardapioConversa.Gerar(empresaId, conversa.Id, AcessoChatSite.HashDoToken(token), DateTime.UtcNow);
        link.SalvarRascunho(0, JsonSerializer.Serialize(new RascunhoComandaCliente([new ItemPedidoCheckout(Guid.NewGuid(), 2, null)],
            Observacoes: null, Nome: "Maria", Telefone: TelefoneE164), ComandaClienteUseCase.Json), DateTime.UtcNow);
        db.AtendimentoConversas.Add(conversa); db.LinksCardapioConversa.Add(link);
        await db.SaveChangesAsync();
        // Erro que não é de domínio: gravar o vínculo na conversa estoura no banco.
        await db.Database.ExecuteSqlRawAsync(
            "CREATE FUNCTION falha_update_conversa() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'falha'; END $$ LANGUAGE plpgsql; " +
            "CREATE TRIGGER trg_falha_update_conversa BEFORE UPDATE ON atendimento_conversas FOR EACH ROW EXECUTE FUNCTION falha_update_conversa();");
        try
        {
            using var client = factory.CreateClient();
            var response = await client.PostAsJsonAsync($"/api/storefront/{SlugTeste}/auth/validar-otp",
                new { Telefone = TelefoneE164, Codigo = CodigoValido, TokenComanda = token });

            ((int)response.StatusCode).Should().BeGreaterThanOrEqualTo(500);
            response.Headers.Contains("Set-Cookie").Should().BeFalse();
            (await db.ClienteSessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.EmpresaId == empresaId).ToListAsync())
                .Should().NotBeEmpty().And.OnlyContain(s => s.Revogada);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER trg_falha_update_conversa ON atendimento_conversas; DROP FUNCTION falha_update_conversa();");
        }
    }

    private sealed record ValidarOtpResponseDto(string TelefoneOfuscado, string PrimeiroNome);
}
