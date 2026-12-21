using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Services;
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

    [SkippableFact]
    public async Task ReenvioDoAparelhoComDataVelha_NaoDesfazOReagendamentoDoConsole()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = fixture.CreateMobileClient(cred.ApiKey);
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var daConsole = antiga.AddDays(1);
        var (pedidoId, orderId) = await SemearAsync(empresaId, lojaId, cred.DeviceId, antiga);
        var cursor = (await PullDesdeAsync(http, cred.DeviceId, 0)).Cursor;
        await AlterarNoConsoleAsync(empresaId, pedidoId, daConsole);
        var espelho = (await PullDesdeAsync(http, "outro-aparelho", cursor)).Mutations
            .Single(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == orderId).Payload;
        // #3895: o aparelho de origem leva o pull do console, mas o eco dele sobe com a data velha, com ts novo e outro status.
        var eco = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(espelho.GetRawText(), Json)!;
        eco["scheduledDeliveryAt"] = JsonSerializer.SerializeToElement(new DateTimeOffset(antiga).ToUnixTimeMilliseconds());
        eco["status"] = JsonSerializer.SerializeToElement("preparando");
        eco["updatedAt"] = JsonSerializer.SerializeToElement(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        var resp = await http.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = cred.DeviceId,
            mutations = new[] { new { id = "mut_" + Guid.NewGuid(), deviceId = cred.DeviceId, type = "order.upsert", payload = eco, ts = DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds() } }
        });

        resp.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        var order = await db.Set<Order>().IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
        order.Status.Should().Be("preparando", "o reenvio foi aplicado");
        order.ScheduledDeliveryAt.Should().Be(daConsole, "a data velha do aparelho não volta");
    }

    [SkippableFact]
    public async Task EcoSemVinculoComDataVelha_ConsoleReagendouSemOrder_OrderFicaNaDataDoConsoleEOPullDevolve()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = fixture.CreateMobileClient(cred.ApiKey);
        var d1 = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var d2 = d1.AddDays(1);
        Guid pedidoId;
        using (var scope = fixture.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var semRls = db.UseRowLevelSecurityBypass();
            var pedido = Pedido.Criar(empresaId, cliente: null, lojaId: lojaId, "console");
            pedido.AgendadoParaEm = d1;
            db.Add(pedido);
            await db.SaveChangesAsync();
            pedidoId = pedido.Id;
        }
        var orderId = pedidoId.ToString();
        // O aparelho puxa o pedido em D1; o console reagenda para D2 quando ainda não existe Order.
        await AlterarNoConsoleAsync(empresaId, pedidoId, d2);
        var eco = new OrderDto(orderId, null, new ClientSnapshotDto("Maria", null),
            [new OrderItemDto("p-1", "Massa", null, "un", 1, 80m)], null, 80m, "aguardando",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ScheduledDeliveryAt: new DateTimeOffset(d1).ToUnixTimeMilliseconds());

        var resp = await http.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = cred.DeviceId,
            mutations = new[] { new { id = "mut_" + Guid.NewGuid(), deviceId = cred.DeviceId, type = "order.upsert", payload = eco, ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() } }
        });

        resp.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        using (var scope = fixture.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var semRls = db.UseRowLevelSecurityBypass();
            var order = await db.Set<Order>().IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
            order.ScheduledDeliveryAt.Should().Be(d2);
            order.LastDeviceId.Should().Be(Order.ReenvioDe(cred.DeviceId), "#3918: o alinhamento veio do envio dele");
        }
        var (_, depois) = await PullDesdeAsync(http, cred.DeviceId, 0);
        depois.Single(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == orderId)
            .Payload.GetProperty("scheduledDeliveryAt").GetInt64().Should().Be(new DateTimeOffset(d2).ToUnixTimeMilliseconds());
    }

    [SkippableFact]
    public async Task ReenvioDoAparelhoComDataVelha_PedidoQueNasceuNoAparelho_ODispatcherMantemADataEODevolveAoMesmoAparelho()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = fixture.CreateMobileClient(cred.ApiKey);
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var daConsole = antiga.AddDays(1);
        // Origem "mobile": o vínculo não alinha, só o dispatcher protege a data do console.
        var (pedidoId, orderId) = await SemearAsync(empresaId, lojaId, cred.DeviceId, antiga, origem: "mobile");
        var cursor = (await PullDesdeAsync(http, cred.DeviceId, 0)).Cursor;
        await AlterarNoConsoleAsync(empresaId, pedidoId, daConsole);
        var espelho = (await PullDesdeAsync(http, "outro-aparelho", cursor)).Mutations
            .Single(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == orderId).Payload;
        var eco = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(espelho.GetRawText(), Json)!;
        eco["scheduledDeliveryAt"] = JsonSerializer.SerializeToElement(new DateTimeOffset(antiga).ToUnixTimeMilliseconds());
        eco["status"] = JsonSerializer.SerializeToElement("preparando");
        eco["updatedAt"] = JsonSerializer.SerializeToElement(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        var resp = await http.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = cred.DeviceId,
            mutations = new[] { new { id = "mut_" + Guid.NewGuid(), deviceId = cred.DeviceId, type = "order.upsert", payload = eco, ts = DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds() } }
        });

        resp.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        // O mesmo aparelho que reenviou a data velha puxa a do console (o pull exclui só o que ele mesmo gravou).
        var (_, depois) = await PullDesdeAsync(http, cred.DeviceId, cursor);
        var volta = depois.Single(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == orderId).Payload;
        volta.GetProperty("scheduledDeliveryAt").GetInt64().Should().Be(new DateTimeOffset(daConsole).ToUnixTimeMilliseconds());
        volta.GetProperty("status").GetString().Should().Be("preparando");
    }

    [SkippableFact]
    public async Task SegundoPushDoMesmoAparelho_DepoisDoReenvioComDataVelha_NaoViraConflito()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = fixture.CreateMobileClient(cred.ApiKey);
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedidoId, orderId) = await SemearAsync(empresaId, lojaId, cred.DeviceId, antiga, origem: "mobile");
        var cursor = (await PullDesdeAsync(http, cred.DeviceId, 0)).Cursor;
        await AlterarNoConsoleAsync(empresaId, pedidoId, antiga.AddDays(1));
        var espelho = (await PullDesdeAsync(http, "outro-aparelho", cursor)).Mutations
            .Single(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == orderId).Payload;
        var eco = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(espelho.GetRawText(), Json)!;
        eco["scheduledDeliveryAt"] = JsonSerializer.SerializeToElement(new DateTimeOffset(antiga).ToUnixTimeMilliseconds());

        async Task<SyncPushResponse> EnviarAsync(string deviceId, string nota, long ts)
        {
            eco["notes"] = JsonSerializer.SerializeToElement(nota);
            var resp = await http.PostAsJsonAsync("/api/mobile/sync", new
            {
                deviceId,
                mutations = new[] { new { id = "mut_" + Guid.NewGuid(), deviceId, type = "order.upsert", payload = eco, ts } }
            });
            resp.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
            return JsonSerializer.Deserialize<SyncPushResponse>(await resp.Content.ReadAsStringAsync(), Json)!;
        }

        async Task<Order> GravadoAsync()
        {
            using var scope = fixture.Factory!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var semRls = db.UseRowLevelSecurityBypass();
            return await db.Set<Order>().IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
        }

        (await EnviarAsync(cred.DeviceId, "primeira", DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds()))
            .Rejected.Should().BeNullOrEmpty();
        // Criada no aparelho com o primeiro envio ainda em trânsito: ts anterior ao carimbo que o servidor gravou.
        var carimbo = DateTime.SpecifyKind((await GravadoAsync()).ServerUpdatedAt, DateTimeKind.Utc);
        var emTransito = new DateTimeOffset(carimbo).ToUnixTimeMilliseconds() - 3000;

        (await EnviarAsync("outro-aparelho", "de outro", emTransito))
            .Rejected.Should().ContainSingle().Which.Reason.Should().StartWith("conflict");
        (await EnviarAsync(cred.DeviceId, "segunda", emTransito)).Rejected.Should().BeNullOrEmpty();
        (await GravadoAsync()).Notes.Should().Be("segunda");
    }

    [SkippableFact]
    public async Task EntregaNoLoteSeguinte_DepoisDoVinculoAlinharAData_NaoViraConflitoDoMesmoAparelho()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = fixture.CreateMobileClient(cred.ApiKey);
        var d1 = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var pedidoId = await SemearPedidoSemOrderAsync(empresaId, lojaId, d1);
        await AlterarNoConsoleAsync(empresaId, pedidoId, d1.AddDays(1));

        // #3908: o primeiro envio cria o Order com a data velha e o vínculo o alinha à do console, com carimbo do servidor.
        (await EnviarEcoAsync(http, cred.DeviceId, pedidoId, d1, "aguardando", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
            .Rejected.Should().BeNullOrEmpty();
        var alinhado = await LerOrderAsync(pedidoId.ToString());
        alinhado.ScheduledDeliveryAt.Should().Be(d1.AddDays(1));
        var emTransito = new DateTimeOffset(DateTime.SpecifyKind(alinhado.ServerUpdatedAt, DateTimeKind.Utc)).ToUnixTimeMilliseconds() - 5000;

        (await EnviarEcoAsync(http, "outro-aparelho", pedidoId, d1, "cancelado", emTransito))
            .Rejected.Should().ContainSingle().Which.Reason.Should().StartWith("conflict", "outro aparelho com dado velho continua no conflito");
        (await EnviarEcoAsync(http, cred.DeviceId, pedidoId, d1, "entregue", emTransito)).Rejected.Should().BeNullOrEmpty();

        var order = await LerOrderAsync(pedidoId.ToString());
        order.Status.Should().Be("entregue");
        order.ScheduledDeliveryAt.Should().Be(d1.AddDays(1), "a data segue a do console");
    }

    [SkippableTheory]
    [InlineData("console", true)]
    [InlineData("mobile", false)] // o pedido que nasceu no aparelho não manda na data dele
    [InlineData("mobile-import", false)] // o histórico da primeira carga também não
    public async Task VinculoManual_AlinhaADataSoAoPedidoQueNasceuNoErp(string origem, bool alinha)
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var doAparelho = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var doPedido = doAparelho.AddDays(1);
        var pedidoId = await SemearPedidoSemOrderAsync(empresaId, lojaId, doPedido, origem);
        var orderId = $"ord-{Guid.NewGuid():N}";
        using (var scope = fixture.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var semRls = db.UseRowLevelSecurityBypass();
            db.Add(new Order
            {
                Id = orderId, ClientSnapshotName = "Maria", Status = "aguardando", EmpresaId = empresaId, LojaId = lojaId,
                ScheduledDeliveryAt = doAparelho, LastDeviceId = cred.DeviceId
            });
            await db.SaveChangesAsync();
        }
        using var dona = await EscritaGestaoMobileAutorizacaoE2ETests.ClienteAsync(fixture, empresaId, PerfisCasaDaBaba.Administracao);

        var resp = await dona.PostAsJsonAsync($"/api/mobile/orders/{orderId}/link", new { erpPedidoId = pedidoId });

        resp.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var order = await LerOrderAsync(orderId);
        order.ErpPedidoId.Should().Be(pedidoId);
        order.ScheduledDeliveryAt.Should().Be(alinha ? doPedido : doAparelho);
        order.LastDeviceId.Should().Be(alinha ? Order.ReenvioDe(cred.DeviceId) : cred.DeviceId, "a data alinhada desce ao aparelho de origem");
    }

    private async Task<Guid> SemearPedidoSemOrderAsync(Guid empresaId, Guid lojaId, DateTime entrega, string origem = "console")
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        var pedido = Pedido.Criar(empresaId, cliente: null, lojaId: lojaId, origem);
        pedido.AgendadoParaEm = entrega;
        db.Add(pedido);
        await db.SaveChangesAsync();
        return pedido.Id;
    }

    private async Task<Order> LerOrderAsync(string orderId)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        return await db.Set<Order>().IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
    }

    private static async Task<SyncPushResponse> EnviarEcoAsync(HttpClient http, string deviceId, Guid pedidoId, DateTime entrega, string status, long ts)
    {
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var eco = new OrderDto(pedidoId.ToString(), null, new ClientSnapshotDto("Maria", null),
            [new OrderItemDto("p-1", "Massa", null, "un", 1, 80m)], null, 80m, status, agora, agora,
            ScheduledDeliveryAt: new DateTimeOffset(entrega).ToUnixTimeMilliseconds());
        var resp = await http.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId,
            mutations = new[] { new { id = "mut_" + Guid.NewGuid(), deviceId, type = "order.upsert", payload = eco, ts } }
        });
        resp.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        return JsonSerializer.Deserialize<SyncPushResponse>(await resp.Content.ReadAsStringAsync(), Json)!;
    }

    private async Task<(Guid Pedido, string Order)> SemearAsync(Guid empresaId, Guid lojaId, string deviceId, DateTime entrega, string origem = "console")
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        var pedido = Pedido.Criar(empresaId, cliente: null, lojaId: lojaId, origem);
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
