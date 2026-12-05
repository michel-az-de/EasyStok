using System.Net;
using System.Text.Json;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3638: celular novo copia o perfil de impressora de outro aparelho da mesma loja, sem backup manual.
/// A fonte é o snapshot que o app já envia (<c>devices/me/backup</c>); a cópia é só leitura, e a loja e a
/// empresa vêm do pareamento da chave <c>X-Mobile-Api-Key</c>, nunca da URL.
/// </summary>
[Collection("MobileE2E")]
public class MobileCopiaImpressorasE2ETests(MobileE2EFixture fixture)
{
    private const string Lista = "/api/mobile/impressoras/copias";

    private const string PerfilOasis =
        """{"versao":2,"impressoras":{"AA:BB:CC:DD:EE:01":{"address":"AA:BB:CC:DD:EE:01","nome":"OIA-8381-B","linguagem":"tspl"}},"papeis":{"etiqueta":"AA:BB:CC:DD:EE:01","cupom":null}}""";

    private const string PerfilWtp =
        """{"versao":2,"impressoras":{"BB:BB:CC:DD:EE:02":{"address":"BB:BB:CC:DD:EE:02","nome":"WTP05","linguagem":"escpos"}},"papeis":{"etiqueta":null,"cupom":"BB:BB:CC:DD:EE:02"}}""";

    [SkippableFact]
    public async Task SemChave_401_NaLista_ENoPerfil()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");

        (await fixture.CreateClient().GetAsync(Lista)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await fixture.CreateClient().GetAsync($"{Lista}/dev-qualquer")).StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "sem aparelho não há loja, e sem loja ninguém lê perfil de ninguém");
    }

    [SkippableFact]
    public async Task OutroAparelhoDaMesmaLoja_ApareceNaListaEOPerfilVem()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var antigo = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var novo = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        await GravarBackupAsync(antigo.DeviceId, empresaId, PerfilOasis);

        var http = fixture.CreateMobileClient(novo.ApiKey);

        var lista = await DataAsync(await http.GetAsync(Lista));
        lista.EnumerateArray().Should().HaveCount(1, "só o aparelho que tem perfil, e nunca o próprio");
        var item = lista.EnumerateArray().Single();
        item.GetProperty("deviceId").GetString().Should().Be(antigo.DeviceId);
        item.GetProperty("quantidade").GetInt32().Should().Be(1);
        item.GetProperty("capturadoEm").ValueKind.Should().Be(JsonValueKind.String);

        var perfil = await DataAsync(await http.GetAsync($"{Lista}/{antigo.DeviceId}"));
        perfil.GetProperty("impressoras").GetProperty("impressoras")
            .GetProperty("AA:BB:CC:DD:EE:01").GetProperty("nome").GetString().Should().Be("OIA-8381-B");
    }

    [SkippableFact]
    public async Task SoOUltimoBackupVale()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var antigo = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var novo = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        await GravarBackupAsync(antigo.DeviceId, empresaId, PerfilOasis, DateTime.UtcNow.AddDays(-2));
        await GravarBackupAsync(antigo.DeviceId, empresaId, PerfilWtp, DateTime.UtcNow);

        var perfil = await DataAsync(await fixture.CreateMobileClient(novo.ApiKey).GetAsync($"{Lista}/{antigo.DeviceId}"));

        perfil.GetProperty("impressoras").GetProperty("impressoras").EnumerateObject()
            .Select(p => p.Name).Should().Equal("BB:BB:CC:DD:EE:02");
    }

    [SkippableFact]
    public async Task AparelhoDeOutraLojaOuDeOutraEmpresa_NaoAparece_E404NoPerfil()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaA, lojaA1) = await fixture.SeedEmpresaELojaAsync();
        var lojaA2 = await NovaLojaAsync(empresaA);
        var (empresaB, lojaB) = await fixture.SeedEmpresaELojaAsync();

        var naOutraLoja = await fixture.SeedMobileDeviceAsync(empresaA, lojaA2);
        var naOutraEmpresa = await fixture.SeedMobileDeviceAsync(empresaB, lojaB);
        await GravarBackupAsync(naOutraLoja.DeviceId, empresaA, PerfilOasis);
        await GravarBackupAsync(naOutraEmpresa.DeviceId, empresaB, PerfilWtp);

        var novo = await fixture.SeedMobileDeviceAsync(empresaA, lojaA1);
        var http = fixture.CreateMobileClient(novo.ApiKey);

        (await DataAsync(await http.GetAsync(Lista))).EnumerateArray().Should().BeEmpty();
        foreach (var alheio in new[] { naOutraLoja.DeviceId, naOutraEmpresa.DeviceId })
        {
            (await http.GetAsync($"{Lista}/{alheio}")).StatusCode.Should().Be(HttpStatusCode.NotFound,
                "perfil de aparelho de fora não existe para este aparelho, e 404 não conta que existe");
        }
    }

    [SkippableFact]
    public async Task AparelhoSemBackupOuSemImpressora_NaoEntraNaLista()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var semBackup = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var semImpressora = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        await GravarBackupAsync(semImpressora.DeviceId, empresaId, """{"versao":2,"impressoras":{},"papeis":{"etiqueta":null,"cupom":null}}""");

        var novo = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = fixture.CreateMobileClient(novo.ApiKey);

        (await DataAsync(await http.GetAsync(Lista))).EnumerateArray().Should().BeEmpty();
        (await http.GetAsync($"{Lista}/{semBackup.DeviceId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await http.GetAsync($"{Lista}/{semImpressora.DeviceId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage resp)
    {
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var corpo = JsonSerializer.Deserialize<JsonElement>(await resp.Content.ReadAsStringAsync());
        return corpo.GetProperty("data");
    }

    private async Task GravarBackupAsync(string deviceId, Guid empresaId, string perfilJson, DateTime? quando = null)
    {
        var snapshot = JsonSerializer.Serialize(new
        {
            schema = "cdb-backup-v1",
            capturedAt = 1_764_000_000_000L,
            deviceId,
            data = new Dictionary<string, string>
            {
                ["cdb-theme"] = "claro",
                ["cdb-impressoras.v2"] = perfilJson
            }
        });

        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass(); // o teste semeia entre empresas
        db.Set<DeviceBackup>().Add(new DeviceBackup
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            EmpresaId = empresaId,
            SnapshotJson = snapshot,
            SizeBytes = System.Text.Encoding.UTF8.GetByteCount(snapshot),
            CreatedAt = quando ?? DateTime.UtcNow,
            Note = "teste"
        });
        await db.SaveChangesAsync();
    }

    private async Task<Guid> NovaLojaAsync(Guid empresaId)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        var loja = new Domain.Entities.Loja
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Loja 2", Ativa = true,
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
        };
        db.Lojas.Add(loja);
        await db.SaveChangesAsync();
        return loja.Id;
    }
}
