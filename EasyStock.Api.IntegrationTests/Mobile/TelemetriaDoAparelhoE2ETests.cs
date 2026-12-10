using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Services;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3713 (fase 1 do sincronismo unico, ADR-0073): o servidor guarda por aparelho o cursor do pull, a hora do
/// ultimo pull e push, o tamanho do lote, o atraso de envio, a fila e a versao de cache. Nada disso muda o sync.
/// A gravacao do pull e do heartbeat e em segundo plano ou fora do caminho critico: os testes esperam com prazo.
/// </summary>
[Collection("MobileE2E")]
public class TelemetriaDoAparelhoE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Prazo = TimeSpan.FromSeconds(5);

    [SkippableFact]
    public async Task Pull_grava_cursor_e_hora_do_ultimo_pull()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var cursor = DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeMilliseconds();

        var resp = await fixture.CreateMobileClient(a.ApiKey).GetAsync($"/api/mobile/sync/pull?since={cursor}&deviceId={a.DeviceId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());

        var d = await EsperarAsync(a.DeviceId, x => x.LastPullAt is not null);
        d.PullCursor.Should().Be(cursor);
        d.LastPullAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
        d.LastPushAt.Should().BeNull("o pull nao mexe nas colunas do push");
    }

    [SkippableFact]
    public async Task Push_grava_tamanho_do_lote_e_atraso_das_mutacoes_aceitas()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var resp = await PushAsync(a, Mutacao(a, agora - 20_000), Mutacao(a, agora - 4_000));
        resp.GetProperty("acceptedIds").GetArrayLength().Should().Be(2, resp.ToString());

        var d = await EsperarAsync(a.DeviceId, x => x.LastPushAt is not null);
        d.LastPushTamanho.Should().Be(2);
        d.LastPushAtrasoMs.Should().BeInRange(19_000, 60_000, "o maior atraso das aceitas");
        d.LastPushReenviadas.Should().Be(0);
        d.LastPushAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
    }

    [SkippableFact]
    public async Task Push_reenviado_conta_reenviadas_e_nao_infla_o_atraso()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var antiga = Mutacao(a, agora - 600_000);
        (await PushAsync(a, antiga)).GetProperty("acceptedIds").GetArrayLength().Should().Be(1);

        var resp = await PushAsync(a, antiga, Mutacao(a, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1_000));
        resp.GetProperty("acceptedIds").GetArrayLength().Should().Be(2, resp.ToString());

        var d = await EsperarAsync(a.DeviceId, x => x.LastPushReenviadas == 1);
        d.LastPushTamanho.Should().Be(2);
        d.LastPushAtrasoMs.Should().BeLessThan(60_000, "a reenviada tem Ts de 10 minutos atras e nao entra na medida");
    }

    [SkippableFact]
    public async Task Heartbeat_com_chave_valida_grava_fila_e_versao_de_cache()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var outro = await fixture.SeedMobileDeviceAsync(empresa, loja);

        // O DeviceId do corpo aponta o OUTRO aparelho: a linha escolhida e a da chave, nunca a do corpo.
        var resp = await HeartbeatAsync(a.ApiKey, outro.DeviceId, cache: "cdb-v9-teste", fila: 7);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var d = await EsperarAsync(a.DeviceId, x => x.QueueSize is not null);
        d.QueueSize.Should().Be(7);
        d.CacheVersion.Should().Be("cdb-v9-teste");
        (await LerAsync(outro.DeviceId)).QueueSize.Should().BeNull("o DeviceId do corpo nao escolhe a linha");
    }

    [SkippableFact]
    public async Task Heartbeat_com_chave_falsa_responde_igual_e_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);

        var resp = await HeartbeatAsync("tk-falsa-" + Guid.NewGuid(), a.DeviceId, cache: "cdb-falso", fila: 99);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("received").GetBoolean().Should().BeTrue();
        await Task.Delay(500);
        var d = await LerAsync(a.DeviceId);
        d.QueueSize.Should().BeNull();
        d.CacheVersion.Should().BeNull();
    }

    [SkippableFact]
    public async Task Heartbeat_com_chave_revogada_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja, revoked: true);

        var resp = await HeartbeatAsync(a.ApiKey, a.DeviceId, cache: "cdb-revogado", fila: 5);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        await Task.Delay(500);
        var d = await LerAsync(a.DeviceId);
        d.QueueSize.Should().BeNull();
        d.CacheVersion.Should().BeNull();
    }

    [SkippableFact]
    public async Task Aparelho_sem_campos_novos_continua_sincronizando()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        (await LerAsync(a.DeviceId)).PullCursor.Should().BeNull();

        var push = await PushAsync(a, Mutacao(a, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        push.GetProperty("acceptedIds").GetArrayLength().Should().Be(1, push.ToString());
        var pull = await fixture.CreateMobileClient(a.ApiKey).GetAsync($"/api/mobile/sync/pull?since=0&deviceId={a.DeviceId}");
        pull.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task Lista_de_aparelhos_traz_telemetria_e_nao_cruza_empresas()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaA, lojaA) = await fixture.SeedEmpresaELojaAsync();
        var (empresaB, lojaB) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresaA, lojaA);
        var b = await fixture.SeedMobileDeviceAsync(empresaB, lojaB);
        await GravarDiretoAsync(a.DeviceId, d => { d.QueueSize = 4; d.CacheVersion = "cdb-lista"; d.PullCursor = 123456789; d.LastPushAtrasoMs = 8000; });
        await GravarDiretoAsync(b.DeviceId, d => { d.QueueSize = 99; d.CacheVersion = "cdb-da-outra"; });
        using var gestora = await ClienteAdminAsync(empresaA);

        var resp = await gestora.GetAsync($"/api/mobile/devices?empresaId={empresaA}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var itens = (await resp.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();

        itens.Select(i => i.GetProperty("id").GetString()).Should().Contain(a.DeviceId).And.NotContain(b.DeviceId);
        var meu = itens.Single(i => i.GetProperty("id").GetString() == a.DeviceId);
        meu.GetProperty("queueSize").GetInt32().Should().Be(4);
        meu.GetProperty("cacheVersion").GetString().Should().Be("cdb-lista");
        meu.GetProperty("pullCursor").GetInt64().Should().Be(123456789);
        meu.GetProperty("lastPushAtrasoMs").GetInt64().Should().Be(8000);

        (await gestora.GetAsync($"/api/mobile/devices?empresaId={empresaB}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    private static object Mutacao(MobileDeviceCredentials a, long ts) => new
    {
        id = "mut_" + Guid.NewGuid(),
        deviceId = a.DeviceId,
        type = "product.upsert",
        payload = JsonSerializer.SerializeToElement(
            new { id = $"p-{Guid.NewGuid():N}"[..24], name = "Lasanha", category = "massa", unit = "300g", price = 30m, stock = 4, custom = true }, Json),
        ts,
    };

    private async Task<JsonElement> PushAsync(MobileDeviceCredentials a, params object[] mutacoes)
    {
        var resp = await fixture.CreateMobileClient(a.ApiKey).PostAsJsonAsync("/api/mobile/sync",
            new { deviceId = a.DeviceId, operatorName = "Thati", mutations = mutacoes }, Json);
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpResponseMessage> HeartbeatAsync(string apiKey, string deviceIdDoCorpo, string cache, int fila)
    {
        using var http = fixture.CreateClient();
        http.DefaultRequestHeaders.Add("X-Mobile-Api-Key", apiKey);
        return await http.PostAsJsonAsync("/api/mobile/diagnostics/heartbeat", new
        {
            deviceId = deviceIdDoCorpo, cacheVersion = cache, schemaVersion = 3, queueSize = fila,
            lastSyncAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), online = true,
        }, Json);
    }

    private async Task<MobileDevice> LerAsync(string id)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        return await db.Set<MobileDevice>().AsNoTracking().SingleAsync(d => d.Id == id);
    }

    private async Task<MobileDevice> EsperarAsync(string id, Func<MobileDevice, bool> pronto)
    {
        var limite = DateTime.UtcNow + Prazo;
        MobileDevice d;
        while (!pronto(d = await LerAsync(id)) && DateTime.UtcNow < limite)
            await Task.Delay(100);
        pronto(d).Should().BeTrue("a telemetria deveria ter sido gravada em ate 5 s");
        return d;
    }

    private async Task GravarDiretoAsync(string id, Action<MobileDevice> ajuste)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        var d = await db.Set<MobileDevice>().SingleAsync(x => x.Id == id);
        ajuste(d);
        await db.SaveChangesAsync();
    }

    private async Task<HttpClient> ClienteAdminAsync(Guid empresa)
    {
        Guid usuarioId;
        using (var scope = fixture.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var usuario = Usuario.Criar("Teste Admin", $"telemetria-{Guid.NewGuid():N}@example.test", "sem-login-por-senha");
            db.Usuarios.Add(usuario);
            await db.SaveChangesAsync();
            usuarioId = usuario.Id;
        }

        var definicao = PerfisCasaDaBaba.Iniciais.Single(p => p.Nome == PerfisCasaDaBaba.Administracao);
        var claims = new List<Claim>
        {
            new("sub", usuarioId.ToString()),
            new("nivel", definicao.Nivel.ToString()),
            new("empresaId", empresa.ToString()),
            new("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
        };
        claims.AddRange(definicao.Permissoes.Select(p => new Claim("permissao", p.ToString())));
        var chave = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("EasyStock-Test-SuperSecretKey-Min32Chars!!"));
        var jwt = new JwtSecurityToken("EasyStock", "EasyStock", claims, expires: DateTime.UtcNow.AddMinutes(20),
            signingCredentials: new SigningCredentials(chave, SecurityAlgorithms.HmacSha256));
        var cliente = fixture.CreateClient();
        cliente.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
        return cliente;
    }
}
