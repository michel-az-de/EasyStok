using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3892: o console reagenda o pedido e o aparelho que criou o pedido (autor do espelho) recebe a data nova no próximo
/// pull. O espelho filtra <c>LastDeviceId != deviceId</c>: sem soltar o autor, a data nova nunca desce a ele.
/// </summary>
[Collection("MobileE2E")]
public class SyncReagendamentoConsoleE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [SkippableFact]
    public async Task ReagendarNoConsole_DesceADataNovaAoAparelhoDeOrigemNoProximoPull()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = fixture.CreateMobileClient(cred.ApiKey);
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var nova = antiga.AddDays(1);
        var (pedidoId, orderId) = await SemearAsync(empresaId, lojaId, cred.DeviceId, antiga);
        var cursor = (await PullDesdeAsync(http, cred.DeviceId, 0)).Cursor;
        var (_, antes) = await PullDesdeAsync(http, cred.DeviceId, cursor);
        antes.Any(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == orderId).Should().BeFalse("o espelho é do próprio aparelho");

        await AlterarNoConsoleAsync(empresaId, pedidoId, nova);

        var (_, depois) = await PullDesdeAsync(http, cred.DeviceId, cursor);
        var upsert = depois.Single(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == orderId);
        upsert.Payload.GetProperty("scheduledDeliveryAt").GetInt64()
            .Should().Be(new DateTimeOffset(nova).ToUnixTimeMilliseconds());
    }

    [SkippableFact]
    public async Task ReagendarNoConsole_PushVelhoDoAparelhoDeOrigemCaiNoConflito()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = fixture.CreateMobileClient(cred.ApiKey);
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedidoId, orderId) = await SemearAsync(empresaId, lojaId, cred.DeviceId, antiga);
        var cursor = (await PullDesdeAsync(http, cred.DeviceId, 0)).Cursor;
        var tsAntigo = DateTimeOffset.UtcNow.AddSeconds(-30).ToUnixTimeMilliseconds();
        var daConsole = antiga.AddDays(1);
        await AlterarNoConsoleAsync(empresaId, pedidoId, daConsole);
        var espelho = (await PullDesdeAsync(http, "outro-aparelho", cursor)).Mutations
            .Single(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == orderId).Payload;
        // O aparelho de origem ainda tem a data velha: o push leva o espelho com ela.
        var velho = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(espelho.GetRawText(), Json)!;
        velho["scheduledDeliveryAt"] = JsonSerializer.SerializeToElement(new DateTimeOffset(antiga).ToUnixTimeMilliseconds());

        var resp = await http.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = cred.DeviceId,
            mutations = new[] { new { id = "mut_" + Guid.NewGuid(), deviceId = cred.DeviceId, type = "order.upsert", payload = velho, ts = tsAntigo } }
        });

        resp.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var resposta = JsonSerializer.Deserialize<SyncPushResponse>(await resp.Content.ReadAsStringAsync(), Json)!;
        resposta.Rejected.Should().ContainSingle().Which.Reason.Should().StartWith("conflict", "o push velho não pode atropelar a data do console");
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        var order = await db.Set<Order>().IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
        order.ScheduledDeliveryAt.Should().Be(daConsole, "a data do console continua depois do push velho");
    }

    private async Task<(Guid Pedido, string Order)> SemearAsync(Guid empresaId, Guid lojaId, string deviceId, DateTime entrega)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        var pedido = Pedido.Criar(empresaId, cliente: null, lojaId: lojaId, "console");
        pedido.AgendadoParaEm = entrega;
        var order = new Order
        {
            Id = $"ord-{Guid.NewGuid():N}", ClientSnapshotName = "Maria", Status = "aguardando", EmpresaId = empresaId, LojaId = lojaId,
            ErpPedidoId = pedido.Id, ScheduledDeliveryAt = entrega, LastDeviceId = deviceId
        };
        pedido.MobileOrderId = order.Id;
        db.Add(pedido);
        db.Add(order);
        await db.SaveChangesAsync();
        return (pedido.Id, order.Id);
    }

    private async Task AlterarNoConsoleAsync(Guid empresaId, Guid pedidoId, DateTime nova)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        db.SetMobileTenantContext(empresaId);
        var resultado = await scope.ServiceProvider.GetRequiredService<AlterarAgendamentoPedidoUseCase>()
            .ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresaId, pedidoId, nova));
        resultado.Should().NotBeNull();
    }

    private static async Task<(long Cursor, List<MutationDto> Mutations)> PullDesdeAsync(HttpClient http, string deviceId, long since)
    {
        var resp = await http.GetAsync($"/api/mobile/sync/pull?since={since}&deviceId={deviceId}");
        resp.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return (doc.RootElement.GetProperty("serverTime").GetInt64(),
            doc.RootElement.GetProperty("mutations").Deserialize<List<MutationDto>>(Json)!);
    }
}
