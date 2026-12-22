using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3835: pedido do cardapio ainda nao aceito pela Baba (aguardando_aprovacao_baba) nao e da cozinha. O aparelho
/// que chegou a ter o pedido reenvia "cancelado" no pushAll; o ERP nao pode cancelar por isso, e o "cancelado" do
/// espelho nao pode voltar depois da aprovacao (backfill) nem descer a outro aparelho.
/// </summary>
[Collection("MobileE2E")]
public class SyncPedidoPreOperacionalE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Aparelho(string DeviceId, HttpClient Http);

    [SkippableFact]
    public async Task EcoCanceladoDePedidoAguardandoAprovacao_NaoCancelaOErpNemEspalhaCanceladoAOutroAparelho()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var (aparelho, outro) = (await AparelhoAsync(empresaId, lojaId), await AparelhoAsync(empresaId, lojaId));
        var pedidoId = await SemearPedidoAsync(empresaId, lojaId, StatusPedidoMapper.AguardandoAprovacaoBaba);

        await PushCanceladoAsync(aparelho, pedidoId);

        (await StatusDoErpAsync(pedidoId)).Should().Be(StatusPedidoMapper.AguardandoAprovacaoBaba);
        (await VendaDoPedidoAsync(pedidoId)).Should().BeNull();
        var desceAoOutro = await PullAsync(outro);
        desceAoOutro.Any(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == pedidoId.ToString()
            && m.Payload.GetProperty("status").GetString() == "cancelado").Should().BeFalse();
        desceAoOutro.Should().Contain(m => m.Type == "order.delete" && m.Payload.GetProperty("id").GetString() == pedidoId.ToString());
    }

    [SkippableFact]
    public async Task EcoCanceladoDePedidoAguardandoAceiteDoCanal_NaoCancelaOErpNemEspalhaCanceladoAOutroAparelho()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var (aparelho, outro) = (await AparelhoAsync(empresaId, lojaId), await AparelhoAsync(empresaId, lojaId));
        var pedidoId = await SemearPedidoAsync(empresaId, lojaId, StatusPedidoMapper.AguardandoAceiteCanal);

        await PushCanceladoAsync(aparelho, pedidoId);

        (await StatusDoErpAsync(pedidoId)).Should().Be(StatusPedidoMapper.AguardandoAceiteCanal);
        (await VendaDoPedidoAsync(pedidoId)).Should().BeNull();
        var desceAoOutro = await PullAsync(outro);
        desceAoOutro.Any(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == pedidoId.ToString()).Should().BeFalse();
        desceAoOutro.Should().Contain(m => m.Type == "order.delete" && m.Payload.GetProperty("id").GetString() == pedidoId.ToString());
    }

    [SkippableFact]
    public async Task EcoCanceladoDePedidoAguardandoAprovacao_O_ProprioAparelhoRecebeOrderDelete()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var aparelho = await AparelhoAsync(empresaId, lojaId);
        var pedidoId = await SemearPedidoAsync(empresaId, lojaId, StatusPedidoMapper.AguardandoAprovacaoBaba);

        await PushCanceladoAsync(aparelho, pedidoId);

        var desceAoAutor = await PullAsync(aparelho);
        desceAoAutor.Should().Contain(m => m.Type == "order.delete" && m.Payload.GetProperty("id").GetString() == pedidoId.ToString());
        desceAoAutor.Any(m => m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == pedidoId.ToString()).Should().BeFalse();
    }

    [SkippableFact]
    public async Task EcoCancelado_DepoisAprovadoBaba_BackfillNaoCancelaOPedido()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var aparelho = await AparelhoAsync(empresaId, lojaId);
        var pedidoId = await SemearPedidoAsync(empresaId, lojaId, StatusPedidoMapper.AguardandoAprovacaoBaba);
        await PushCanceladoAsync(aparelho, pedidoId);

        await MudarStatusDoErpAsync(pedidoId, StatusPedidoMapper.AprovadoBaba);
        var resp = await aparelho.Http.PostAsync("/api/mobile/sync/backfill-erp-link", null);
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());

        (await StatusDoErpAsync(pedidoId)).Should().Be(StatusPedidoMapper.AprovadoBaba);
    }

    [SkippableFact]
    public async Task EcoCancelado_DePedidoAguardandoPagamento_AindaCancelaNoErp()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var aparelho = await AparelhoAsync(empresaId, lojaId);
        var pedidoId = await SemearPedidoAsync(empresaId, lojaId, StatusPedidoMapper.AguardandoPagamento);

        await PushCanceladoAsync(aparelho, pedidoId);

        (await StatusDoErpAsync(pedidoId)).Should().Be(StatusPedidoMapper.Cancelado);
    }

    [SkippableFact]
    public async Task EcoCancelado_DepoisAprovadoBaba_PedidoVoltaNaRaiaAguardandoEmTodosOsAparelhos_ESeuEcoNaoRegrideOErp()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var (autor, outro) = (await AparelhoAsync(empresaId, lojaId), await AparelhoAsync(empresaId, lojaId));
        var pedidoId = await SemearPedidoAsync(empresaId, lojaId, StatusPedidoMapper.AguardandoAprovacaoBaba);
        var cursorAutor = (await PullDesdeAsync(autor, 0)).Cursor;
        var cursorOutro = (await PullDesdeAsync(outro, 0)).Cursor;

        await PushCanceladoAsync(autor, pedidoId);
        (await LerAsync(db => db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == pedidoId)
            .Select(p => p.MobileOrderId).SingleAsync())).Should().NotBeNullOrEmpty("o eco grava o vinculo do aparelho");
        var (cursorAutor2, aposEco) = await PullDesdeAsync(autor, cursorAutor);
        Delete(aposEco, pedidoId).Should().BeTrue("o autor do eco recebe o delete no pull incremental");
        var (cursorOutro2, doOutro) = await PullDesdeAsync(outro, cursorOutro);
        Upsert(doOutro, pedidoId, "cancelado").Should().BeFalse();

        // Passa o tempo: os carimbos do eco ficam alem da sobreposicao de 30 s do cursor (SyncController.SobreposicaoDoCursor),
        // senao a janela de sobreposicao devolveria o espelho e esconderia a perda do pedido aprovado.
        await AtrasarCarimbosAsync(pedidoId);
        await AprovarNoConsoleAsync(pedidoId);

        var (_, autorAposAprovar) = await PullDesdeAsync(autor, cursorAutor2);
        var (_, outroAposAprovar) = await PullDesdeAsync(outro, cursorOutro2);
        Upsert(autorAposAprovar, pedidoId, "aguardando").Should().BeTrue("aprovado_baba volta na raia aguardando, no autor do eco");
        Upsert(outroAposAprovar, pedidoId, "aguardando").Should().BeTrue("e nos demais aparelhos");

        // O aparelho aplicou o upsert e o reenvia (push, pushAll e backfill): o ERP segue aprovado_baba.
        await PushStatusAsync(autor, pedidoId, "aguardando");
        var resp = await autor.Http.PostAsync("/api/mobile/sync/backfill-erp-link", null);
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        (await StatusDoErpAsync(pedidoId)).Should().Be(StatusPedidoMapper.AprovadoBaba);
        (await VendaDoPedidoAsync(pedidoId)).Should().BeNull();
    }

    [SkippableFact]
    public async Task PedidoDeOutraEmpresaAprovado_NaoDesceParaOAparelho()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var (outraEmpresa, outraLoja) = await fixture.SeedEmpresaELojaAsync();
        var aparelho = await AparelhoAsync(empresaId, lojaId);
        var alheio = await SemearPedidoAsync(outraEmpresa, outraLoja, StatusPedidoMapper.AguardandoAprovacaoBaba);
        await MarcarMobileOrderIdAsync(alheio);
        var cursor = (await PullDesdeAsync(aparelho, 0)).Cursor;
        await AtrasarCarimbosAsync(alheio);
        await AprovarNoConsoleAsync(alheio);

        var (_, mutacoes) = await PullDesdeAsync(aparelho, cursor);

        mutacoes.Any(m => m.Payload.TryGetProperty("id", out var id) && id.GetString() == alheio.ToString()).Should().BeFalse();
    }

    // ---------- preparo ----------

    private async Task<Aparelho> AparelhoAsync(Guid empresaId, Guid lojaId)
    {
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        return new Aparelho(cred.DeviceId, fixture.CreateMobileClient(cred.ApiKey));
    }

    private async Task<Guid> SemearPedidoAsync(Guid empresaId, Guid lojaId, string status)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass(); // teste semeia entre empresas
        var pedido = Pedido.Criar(empresaId, cliente: null, lojaId: lojaId, "console");
        pedido.Itens.Add(new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Nhoque", Quantidade = 1m,
            PrecoUnitario = 30m, Subtotal = 30m, CriadoEm = DateTime.UtcNow
        });
        pedido.RecalcularTotal();
        pedido.Status = status;
        db.Add(pedido);
        await db.SaveChangesAsync();
        return pedido.Id;
    }

    private static Task PushCanceladoAsync(Aparelho aparelho, Guid pedidoId) => PushStatusAsync(aparelho, pedidoId, "cancelado");

    private static async Task PushStatusAsync(Aparelho aparelho, Guid pedidoId, string status)
    {
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var payload = JsonSerializer.SerializeToElement(new
        {
            id = pedidoId.ToString(), clientId = (string?)null, clientSnapshot = new { name = "Thatiane", @ref = (string?)null },
            items = new[] { new { productId = "", name = "Nhoque", emoji = (string?)null, unit = "un", qty = 1, unitPrice = 30m } },
            notes = (string?)null, total = 30m, status, createdAt = agora - 60_000, updatedAt = agora,
            scheduledDeliveryAt = (long?)null
        }, Json);
        var resp = await aparelho.Http.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = aparelho.DeviceId,
            operatorName = "Thati",
            mutations = new[] { new { id = "mut_" + Guid.NewGuid(), deviceId = aparelho.DeviceId, type = "order.upsert", payload, ts = agora } }
        }, Json);
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
    }

    private static async Task<List<MutationDto>> PullAsync(Aparelho aparelho) => (await PullDesdeAsync(aparelho, 0)).Mutations;

    /// <summary>Pull incremental: devolve o cursor do servidor para o aparelho usar no pull seguinte, como o PWA.</summary>
    private static async Task<(long Cursor, List<MutationDto> Mutations)> PullDesdeAsync(Aparelho aparelho, long since)
    {
        var resp = await aparelho.Http.GetAsync($"/api/mobile/sync/pull?since={since}&deviceId={aparelho.DeviceId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return (doc.RootElement.GetProperty("serverTime").GetInt64(),
            doc.RootElement.GetProperty("mutations").Deserialize<List<MutationDto>>(Json)!);
    }

    private static bool Upsert(IEnumerable<MutationDto> ms, Guid pedidoId, string status) => ms.Any(m =>
        m.Type == "order.upsert" && m.Payload.GetProperty("id").GetString() == pedidoId.ToString()
        && m.Payload.GetProperty("status").GetString() == status);

    private static bool Delete(IEnumerable<MutationDto> ms, Guid pedidoId) => ms.Any(m =>
        m.Type == "order.delete" && m.Payload.GetProperty("id").GetString() == pedidoId.ToString());

    private Task<string> StatusDoErpAsync(Guid pedidoId) => LerAsync(db =>
        db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == pedidoId).Select(p => p.Status).SingleAsync());

    private Task<Guid?> VendaDoPedidoAsync(Guid pedidoId) => LerAsync(db =>
        db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == pedidoId).Select(p => p.VendaId).SingleAsync());

    private async Task MudarStatusDoErpAsync(Guid pedidoId, string status)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.Id == pedidoId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, status));
    }

    /// <summary>A aprovacao da Baba no console: muda o status e carimba AlteradoEm, como o caso de uso.</summary>
    private async Task AprovarNoConsoleAsync(Guid pedidoId)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.Id == pedidoId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, StatusPedidoMapper.AprovadoBaba)
                .SetProperty(p => p.AlteradoEm, DateTime.UtcNow));
    }

    private async Task AtrasarCarimbosAsync(Guid pedidoId)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        var antes = DateTime.UtcNow.AddMinutes(-10);
        await db.Set<Order>().IgnoreQueryFilters().Where(o => o.ErpPedidoId == pedidoId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.ServerUpdatedAt, antes));
        await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.Id == pedidoId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.AlteradoEm, antes));
    }

    private async Task MarcarMobileOrderIdAsync(Guid pedidoId)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.Id == pedidoId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.MobileOrderId, "mobile-" + pedidoId));
    }

    private async Task<T> LerAsync<T>(Func<EasyStockDbContext, Task<T>> consulta)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        return await consulta(db);
    }
}
