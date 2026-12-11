using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3726 (fase 1 do sincronismo unico, ADR-0073): <c>GET api/mobile/sync/resumo</c> e
/// <c>POST api/mobile/sync/conferencia</c>. O resumo e deterministico, da empresa do aparelho, so de pedido nao
/// cancelado dos ultimos 30 dias e de cliente; a conferencia grava so o resultado na linha do aparelho.
/// </summary>
[Collection("MobileE2E")]
public class ConferenciaDoAparelhoE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [SkippableFact]
    public async Task Resumo_e_deterministico_e_so_o_tipo_alterado_muda()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var pedido = "o-" + Guid.NewGuid().ToString("N");
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido(pedido, empresa, loja));
            db.Set<Client>().Add(new Client { Id = "c-" + Guid.NewGuid().ToString("N"), Name = "Thati", EmpresaId = empresa, LojaId = loja });
        });

        var primeiro = await ResumoAsync(a);
        var segundo = await ResumoAsync(a);
        primeiro.Should().BeEquivalentTo(segundo, "mesma base, mesmo hash");
        primeiro["pedido"].Contagem.Should().Be(1);
        primeiro["pedido"].Resumo.Should().MatchRegex("^[0-9a-f]{64}$");

        await SemearAsync(async db =>
        {
            var o = await db.Set<Order>().SingleAsync(x => x.Id == pedido);
            o.Status = "preparando";
            o.Total = 99m;
        });

        var depois = await ResumoAsync(a);
        depois["pedido"].Resumo.Should().NotBe(primeiro["pedido"].Resumo, "pedido alterado muda o hash");
        depois["pedido"].Contagem.Should().Be(1);
        depois["cliente"].Should().Be(primeiro["cliente"], "o outro tipo nao mudou");
    }

    [SkippableFact]
    public async Task Resumo_nao_conta_pedido_cancelado_nem_fora_da_janela_de_30_dias()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido("o-ok-" + Guid.NewGuid().ToString("N"), empresa, loja));
            var cancelado = NovoPedido("o-canc-" + Guid.NewGuid().ToString("N"), empresa, loja);
            cancelado.Status = "cancelado";
            db.Set<Order>().Add(cancelado);
            var velho = NovoPedido("o-velho-" + Guid.NewGuid().ToString("N"), empresa, loja);
            velho.CreatedAt = DateTime.UtcNow.AddDays(-40);
            db.Set<Order>().Add(velho);
            var retroativo = NovoPedido("o-retro-" + Guid.NewGuid().ToString("N"), empresa, loja);
            retroativo.FactAt = DateTime.UtcNow.AddDays(-45);
            db.Set<Order>().Add(retroativo);
            var recente = NovoPedido("o-recente-" + Guid.NewGuid().ToString("N"), empresa, loja);
            recente.CreatedAt = DateTime.UtcNow.AddDays(-29);
            db.Set<Order>().Add(recente);
        });

        (await ResumoAsync(a))["pedido"].Contagem.Should().Be(2, "so o de hoje e o de 29 dias; cancelado, de 40 dias e retroativo de 45 dias ficam fora");
    }

    [SkippableFact]
    public async Task Resumo_nao_cruza_empresas()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaA, lojaA) = await fixture.SeedEmpresaELojaAsync();
        var (empresaB, lojaB) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresaA, lojaA);
        var b = await fixture.SeedMobileDeviceAsync(empresaB, lojaB);
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido("o-b1-" + Guid.NewGuid().ToString("N"), empresaB, lojaB));
            db.Set<Order>().Add(NovoPedido("o-b2-" + Guid.NewGuid().ToString("N"), empresaB, lojaB));
            db.Set<Client>().Add(new Client { Id = "c-" + Guid.NewGuid().ToString("N"), Name = "Da B", EmpresaId = empresaB, LojaId = lojaB });
        });

        var daA = await ResumoAsync(a);
        daA["pedido"].Contagem.Should().Be(0);
        daA["cliente"].Contagem.Should().Be(0);
        var daB = await ResumoAsync(b);
        daB["pedido"].Contagem.Should().Be(2);
        daB["cliente"].Contagem.Should().Be(1);
    }

    [SkippableFact]
    public async Task Conferencia_igual_grava_igual_e_a_hora()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        await SemearAsync(db => db.Set<Order>().Add(NovoPedido("o-" + Guid.NewGuid().ToString("N"), empresa, loja)));
        var meu = (await ResumoAsync(a)).Values;

        var resp = await ConferirAsync(a.ApiKey, new { tipos = meu });

        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var corpo = await resp.Content.ReadFromJsonAsync<JsonElement>();
        corpo.GetProperty("tipos").EnumerateArray().Should().OnlyContain(t => t.GetProperty("igual").GetBoolean());
        corpo.GetProperty("ignorados").GetArrayLength().Should().Be(0);
        var d = await LerAsync(a.DeviceId);
        d.ConferenciaEm.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
        d.Conferencia.Should().NotBeNull();
        JsonDocument.Parse(d.Conferencia!).RootElement.GetProperty("tipos").EnumerateArray()
            .Should().OnlyContain(t => t.GetProperty("igual").GetBoolean());
    }

    [SkippableFact]
    public async Task Conferencia_divergente_grava_as_duas_contagens_e_igual_falso()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido("o1-" + Guid.NewGuid().ToString("N"), empresa, loja));
            db.Set<Order>().Add(NovoPedido("o2-" + Guid.NewGuid().ToString("N"), empresa, loja));
        });
        var meu = await ResumoAsync(a);

        var resp = await ConferirAsync(a.ApiKey, new
        {
            tipos = new object[]
            {
                new { tipo = "pedido", contagem = 1, resumo = "0000" },
                new { tipo = "cliente", contagem = meu["cliente"].Contagem, resumo = meu["cliente"].Resumo },
                new { tipo = "caixa", contagem = 3, resumo = "abc" },
            },
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var corpo = await resp.Content.ReadFromJsonAsync<JsonElement>();
        var tipos = corpo.GetProperty("tipos").EnumerateArray().ToDictionary(t => t.GetProperty("tipo").GetString()!);
        tipos["pedido"].GetProperty("igual").GetBoolean().Should().BeFalse();
        tipos["pedido"].GetProperty("contagemAparelho").GetInt32().Should().Be(1);
        tipos["pedido"].GetProperty("contagemServidor").GetInt32().Should().Be(2);
        tipos["cliente"].GetProperty("igual").GetBoolean().Should().BeTrue();
        tipos.Should().NotContainKey("caixa");
        corpo.GetProperty("ignorados").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo(["caixa"]);

        var d = await LerAsync(a.DeviceId);
        d.ConferenciaEm.Should().NotBeNull();
        var gravado = JsonDocument.Parse(d.Conferencia!).RootElement;
        gravado.GetProperty("tipos").EnumerateArray().Single(t => t.GetProperty("tipo").GetString() == "pedido")
            .GetProperty("contagemServidor").GetInt32().Should().Be(2);
    }

    [SkippableFact]
    public async Task Chave_falsa_ou_revogada_da_401_e_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var revogado = await fixture.SeedMobileDeviceAsync(empresa, loja, revoked: true);
        var corpo = new { tipos = new[] { new { tipo = "pedido", contagem = 0, resumo = "x" } } };

        foreach (var chave in new[] { "tk-falsa-" + Guid.NewGuid(), revogado.ApiKey })
        {
            (await ConferirAsync(chave, corpo)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await fixture.CreateMobileClient(chave).GetAsync("/api/mobile/sync/resumo")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var d = await LerAsync(revogado.DeviceId);
        d.Conferencia.Should().BeNull();
        d.ConferenciaEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Corpo_invalido_ou_vazio_da_400_e_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var cliente = fixture.CreateMobileClient(a.ApiKey);

        foreach (var texto in new[] { "{}", "{\"tipos\":[]}", "{\"tipos\":[{\"contagem\":1}]}", "isto nao e json", "[1,2" })
        {
            using var conteudo = new StringContent(texto, Encoding.UTF8, "application/json");
            (await cliente.PostAsync("/api/mobile/sync/conferencia", conteudo)).StatusCode
                .Should().Be(HttpStatusCode.BadRequest, texto);
        }

        var d = await LerAsync(a.DeviceId);
        d.Conferencia.Should().BeNull();
        d.ConferenciaEm.Should().BeNull();
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    private static Order NovoPedido(string id, Guid empresa, Guid loja) => new()
    {
        Id = id, ClientSnapshotName = "Thatiane", Total = 30m, Status = "aguardando", EmpresaId = empresa, LojaId = loja,
        Items = [new OrderItem { OrderId = id, ProductId = "p-x", Name = "Lasanha", Unit = "300g", Qty = 1, UnitPrice = 30m }],
    };

    private sealed record ResumoLido(string Tipo, int Contagem, string Resumo);

    private async Task<Dictionary<string, ResumoLido>> ResumoAsync(MobileDeviceCredentials a)
    {
        var resp = await fixture.CreateMobileClient(a.ApiKey).GetAsync("/api/mobile/sync/resumo");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var corpo = await resp.Content.ReadFromJsonAsync<JsonElement>();
        return corpo.GetProperty("tipos").Deserialize<List<ResumoLido>>(Json)!.ToDictionary(r => r.Tipo);
    }

    private async Task<HttpResponseMessage> ConferirAsync(string apiKey, object corpo) =>
        await fixture.CreateMobileClient(apiKey).PostAsJsonAsync("/api/mobile/sync/conferencia", corpo, Json);

    private Task SemearAsync(Action<EasyStockDbContext> ajuste) => SemearAsync(db => { ajuste(db); return Task.CompletedTask; });

    private async Task SemearAsync(Func<EasyStockDbContext, Task> ajuste)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        await ajuste(db);
        await db.SaveChangesAsync();
    }

    private async Task<MobileDevice> LerAsync(string id)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        return await db.Set<MobileDevice>().AsNoTracking().SingleAsync(d => d.Id == id);
    }
}
