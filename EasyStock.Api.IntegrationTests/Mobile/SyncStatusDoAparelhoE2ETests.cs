using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Domain.Entities;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3776 (pwa-mobile-3, hora no futuro) no ponto de uso: o envio do aparelho passa pelo vínculo e chega ao Pedido do
/// ERP com o <c>ExecuteUpdate</c> real (Postgres), não só pelas funções puras.
/// </summary>
[Collection("MobileE2E")]
public class SyncStatusDoAparelhoE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [SkippableFact]
    public async Task EntregaComRelogioDoAparelhoNoFuturo_GravaOAgoraDoServidor()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (aparelho, pedido, produto) = await PedidoNoErpAsync();

        await PushAsync(aparelho, Pedido(pedido, produto, "entregue", DateTime.UtcNow.AddHours(1)));

        (await StatusAsync(pedido)).Should().Be("entregue");
        (await LerAsync(db => db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.MobileOrderId == pedido).Select(p => p.EntreguEm).SingleAsync()))
            .Should().BeBefore(DateTime.UtcNow.AddMinutes(1));
    }

    // ---------- preparo ----------

    private sealed record Aparelho(string DeviceId, HttpClient Http);
    private sealed record Envio(string Id, string Type, JsonElement Payload, long Ts);

    /// <summary>Aparelho que enviou um pedido "aguardando" já vinculado ao Pedido do ERP.</summary>
    private async Task<(Aparelho Aparelho, string Pedido, string Produto)> PedidoNoErpAsync()
    {
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var aparelho = new Aparelho(cred.DeviceId, fixture.CreateMobileClient(cred.ApiKey));
        var (produto, pedido) = (NovoId("p"), NovoId("o"));
        await PushAsync(aparelho,
            Mutation("product.upsert", new { id = produto, name = "Talharim " + produto, category = "massa", unit = "300g", price = 30m, stock = 0, custom = true }),
            Pedido(pedido, produto, "aguardando", DateTime.UtcNow.AddMinutes(-20)));
        (await StatusAsync(pedido)).Should().Be("aguardando");
        return (aparelho, pedido, produto);
    }

    private Task<string> StatusAsync(string mobileOrderId) => LerAsync(db =>
        db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().Where(p => p.MobileOrderId == mobileOrderId).Select(p => p.Status).SingleAsync());

    // ---------- HTTP e mutations como o PWA manda ----------

    private static async Task PushAsync(Aparelho aparelho, params Envio[] mutations)
    {
        var resp = await aparelho.Http.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = aparelho.DeviceId,
            operatorName = "Thati",
            mutations = mutations.Select(m => new { id = m.Id, deviceId = aparelho.DeviceId, type = m.Type, payload = m.Payload, ts = m.Ts })
        }, Json);
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
    }

    private static Envio Mutation(string tipo, object payload) => new(
        "mut_" + Guid.NewGuid(), tipo, JsonSerializer.SerializeToElement(payload, Json), Ms(DateTime.UtcNow));

    private static Envio Pedido(string id, string produto, string status, DateTime atualizadoEm, string? cliente = null, string nome = "Thatiane") =>
        Mutation("order.upsert", new
        {
            id, clientId = cliente, clientSnapshot = new { name = nome, @ref = (string?)null },
            items = new[] { new { productId = produto, name = "Lasanha", emoji = (string?)null, unit = "300g", qty = 1, unitPrice = 30m } },
            notes = (string?)null, total = 30m, status, createdAt = Ms(DateTime.UtcNow.AddMinutes(-30)), updatedAt = Ms(atualizadoEm),
            scheduledDeliveryAt = (long?)null
        });

    private static string NovoId(string prefixo) => $"{prefixo}-{Guid.NewGuid():N}"[..24];
    private static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    private async Task<T> LerAsync<T>(Func<EasyStockDbContext, Task<T>> consulta)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass(); // teste lê entre empresas
        return await consulta(db);
    }
}
