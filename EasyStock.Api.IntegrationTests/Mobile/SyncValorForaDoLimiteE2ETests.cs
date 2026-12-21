using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3907: um valor que não cabe em numeric(10,2) falhava só no SaveChanges (SqlState 22003) e derrubava o lote inteiro
/// com 500; o aparelho reenviava o mesmo lote para sempre e as vendas seguintes ficavam presas. Os campos de preço e de
/// caixa do PWA são texto livre sem teto (<c>parseMoneyInput</c> só converte), então quem barra é o dispatcher.
/// </summary>
[Collection("MobileE2E")]
public class SyncValorForaDoLimiteE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Um real a mais que o teto de numeric(10,2) (99.999.999,99): o banco recusa com 22003.</summary>
    private const decimal ValorQueNaoCabe = 100_000_000m;

    [SkippableFact]
    public async Task LoteDePedidos_ComUmValorQueNaoCabe_GravaOsOutrosERecusaSoEle()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var aparelho = await NovoAparelhoAsync();
        var (p1, p2, p3) = (NovoId("o"), NovoId("o"), NovoId("o"));
        var lote = new[] { Pedido(p1), Pedido(p2, ValorQueNaoCabe), Pedido(p3) };

        var resposta = await EnviarAsync(aparelho, lote);

        VerificarRecusaSoDoSegundo(resposta, lote);
        (await PedidosGravadosAsync(p1, p2, p3)).Should().Equal(new Dictionary<string, int> { [p1] = 1, [p2] = 0, [p3] = 1 });
    }

    [SkippableFact]
    public async Task ProdutoComCodigoDeBarrasNoPreco_EntraSemPreco_EAProducaoDeleChegaVinculadaAoErp()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var aparelho = await NovoAparelhoAsync();
        var (produto, producao, pedido) = (NovoId("p"), NovoId("b"), NovoId("o"));
        var lote = new[]
        {
            Mutation("product.upsert", new { id = produto, name = "Talharim " + produto, category = "massa", unit = "300g", price = 7_891_234_567_895m, stock = 0, custom = true }),
            Mutation("batch.upsert", new { id = producao, code = producao, createdAt = Ms(DateTime.UtcNow), items = new[] { new { productId = produto, name = "Talharim", unit = "300g", qty = 5 } } }),
            Pedido(pedido)
        };

        var resposta = await EnviarAsync(aparelho, lote);

        resposta.Status.Should().Be(HttpStatusCode.OK, resposta.Corpo);
        Aceitas(resposta).Should().BeEquivalentTo(lote.Select(m => m.Id));
        (await LerAsync(db => db.Set<Product>().IgnoreQueryFilters().Where(p => p.Id == produto).Select(p => p.Price).SingleAsync())).Should().BeNull();
        (await LerAsync(db => db.Set<Lote>().IgnoreQueryFilters().Where(l => l.MobileBatchId == producao).SelectMany(l => l.Itens).Select(i => i.ProdutoId).SingleAsync()))
            .Should().NotBeNull("sem o produto, a produção não entra no estoque do ERP");

        // O operador corrige o preço no app depois do cadastro: o produto já vinculado leva o preço ao ERP.
        var corrigido = await EnviarAsync(aparelho,
            Mutation("product.upsert", new { id = produto, name = "Talharim " + produto, category = "massa", unit = "300g", price = 30m, stock = 0, custom = true }));

        corrigido.Status.Should().Be(HttpStatusCode.OK, corrigido.Corpo);
        var erpId = await LerAsync(db => db.Set<Product>().IgnoreQueryFilters().Where(p => p.Id == produto).Select(p => p.ErpProductId).SingleAsync());
        erpId.Should().NotBeNull();
        (await LerAsync(db => db.Set<Produto>().IgnoreQueryFilters().Where(p => p.Id == erpId).Select(p => p.PrecoReferencia!.Valor).SingleAsync())).Should().Be(30m);
        (await LerAsync(db => db.Set<MovimentacaoEstoque>().IgnoreQueryFilters()
            .CountAsync(m => m.ProdutoId == erpId && m.Natureza == NaturezaMovimentacaoEstoque.Producao)))
            .Should().Be(1, "a produção do lote entrou no estoque do produto");
    }

    [SkippableFact]
    public async Task LoteComCaixa_ComLancamentoQueNaoCabe_GravaOsOutrosERecusaSoEle()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var aparelho = await NovoAparelhoAsync();
        var (pedido, caixaRuim, caixaBom) = (NovoId("o"), NovoId("c"), NovoId("c"));
        var lote = new[] { Pedido(pedido), Caixa(caixaRuim, ValorQueNaoCabe), Caixa(caixaBom, 12.5m) };

        var resposta = await EnviarAsync(aparelho, lote);

        VerificarRecusaSoDoSegundo(resposta, lote);
        (await PedidosGravadosAsync(pedido)).Should().Equal(new Dictionary<string, int> { [pedido] = 1 });
        (await LerAsync(db => db.Set<CashEntry>().IgnoreQueryFilters().Where(c => c.Id == caixaBom || c.Id == caixaRuim).Select(c => c.Id).ToListAsync()))
            .Should().Equal(caixaBom);
    }

    [SkippableFact]
    public async Task ReenvioDoLoteComRecusa_NaoDuplicaPedidoNemMutationProcessada()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var aparelho = await NovoAparelhoAsync();
        var (p1, p2, p3) = (NovoId("o"), NovoId("o"), NovoId("o"));
        var lote = new[] { Pedido(p1), Pedido(p2, ValorQueNaoCabe), Pedido(p3) };

        var primeira = await EnviarAsync(aparelho, lote);
        var doErpAntes = await PedidosDoErpAsync(p1, p2, p3);
        var segunda = await EnviarAsync(aparelho, lote);

        primeira.Status.Should().Be(HttpStatusCode.OK, primeira.Corpo);
        segunda.Status.Should().Be(HttpStatusCode.OK, segunda.Corpo);
        VerificarRecusaSoDoSegundo(segunda, lote);
        (await PedidosGravadosAsync(p1, p2, p3)).Should().Equal(new Dictionary<string, int> { [p1] = 1, [p2] = 0, [p3] = 1 });
        (await PedidosDoErpAsync(p1, p2, p3)).Should().Be(doErpAntes, "o vínculo com o ERP também não pode duplicar no reenvio");
        var ids = lote.Select(m => m.Id).ToArray();
        (await LerAsync(db => db.MobileProcessedMutations.IgnoreQueryFilters().Where(x => ids.Contains(x.MutationId))
            .GroupBy(x => x.MutationId).Select(g => g.Count()).ToListAsync()))
            .Should().OnlyContain(n => n == 1).And.HaveCount(3, "cada mutation fica registrada uma vez só, inclusive a recusada");
    }

    [SkippableFact]
    public async Task PedidoComValorExatamenteNoTetoDaColuna_EAceito()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var aparelho = await NovoAparelhoAsync();
        var id = NovoId("o");
        var lote = new[] { Pedido(id, 99_999_999.99m) };

        var resposta = await EnviarAsync(aparelho, lote);

        resposta.Status.Should().Be(HttpStatusCode.OK, resposta.Corpo);
        Aceitas(resposta).Should().Equal(lote[0].Id);
        (await PedidosGravadosAsync(id)).Should().Equal(new Dictionary<string, int> { [id] = 1 });
    }

    // ---------- verificação ----------

    private static IEnumerable<string?> Aceitas(Resposta resposta) =>
        JsonDocument.Parse(resposta.Corpo).RootElement.GetProperty("acceptedIds").EnumerateArray().Select(e => e.GetString());

    // Motivo sem "conflict:" nem "migrate:" é recusa permanente: o app tira a mutação da fila e avisa o operador.
    private static void VerificarRecusaSoDoSegundo(Resposta resposta, Envio[] lote)
    {
        resposta.Status.Should().Be(HttpStatusCode.OK, resposta.Corpo);
        Aceitas(resposta).Should().BeEquivalentTo(lote[0].Id, lote[2].Id);
        JsonDocument.Parse(resposta.Corpo).RootElement.GetProperty("rejected").EnumerateArray()
            .Select(r => (r.GetProperty("mutationId").GetString(), r.GetProperty("reason").GetString()))
            .Should().Equal((lote[1].Id, "Valor acima do limite de R$ 99.999.999,99. Confira e lance de novo."));
    }

    /// <summary>Quantos registros mobile existem para cada id de pedido (0 = não gravado).</summary>
    private Task<Dictionary<string, int>> PedidosGravadosAsync(params string[] ids) => LerAsync(async db =>
    {
        var achados = await db.Set<Order>().IgnoreQueryFilters().AsNoTracking().Where(o => ids.Contains(o.Id)).Select(o => o.Id).ToListAsync();
        return ids.ToDictionary(id => id, id => achados.Count(a => a == id));
    });

    private Task<int> PedidosDoErpAsync(params string[] ids) => LerAsync(db =>
        db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().CountAsync(p => p.MobileOrderId != null && ids.Contains(p.MobileOrderId)));

    // ---------- preparo ----------

    private sealed record Aparelho(string DeviceId, HttpClient Http);
    private sealed record Envio(string Id, string Type, JsonElement Payload, long Ts);
    private sealed record Resposta(HttpStatusCode Status, string Corpo);

    private async Task<Aparelho> NovoAparelhoAsync()
    {
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var cred = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        return new Aparelho(cred.DeviceId, fixture.CreateMobileClient(cred.ApiKey));
    }

    // ---------- HTTP e mutations como o PWA manda ----------

    private static async Task<Resposta> EnviarAsync(Aparelho aparelho, params Envio[] mutations)
    {
        var resp = await aparelho.Http.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = aparelho.DeviceId,
            operatorName = "Thati",
            mutations = mutations.Select(m => new { id = m.Id, deviceId = aparelho.DeviceId, type = m.Type, payload = m.Payload, ts = m.Ts })
        }, Json);
        return new Resposta(resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    private static Envio Mutation(string tipo, object payload) => new(
        "mut_" + Guid.NewGuid(), tipo, JsonSerializer.SerializeToElement(payload, Json), Ms(DateTime.UtcNow));

    /// <summary>Pedido de um item avulso; <paramref name="valor"/> é o preço digitado e o total do pedido.</summary>
    private static Envio Pedido(string id, decimal valor = 30m) =>
        Mutation("order.upsert", new
        {
            id, clientId = (string?)null, clientSnapshot = new { name = "Thatiane", @ref = (string?)null },
            items = new[] { new { productId = NovoId("p"), name = "Lasanha", emoji = (string?)null, unit = "300g", qty = 1, unitPrice = valor } },
            notes = (string?)null, total = valor, status = "aguardando", createdAt = Ms(DateTime.UtcNow.AddMinutes(-30)),
            updatedAt = Ms(DateTime.UtcNow.AddMinutes(-20)), scheduledDeliveryAt = (long?)null
        });

    private static Envio Caixa(string id, decimal valor) =>
        Mutation("cashEntry.upsert", new { id, type = "expense", amount = valor, description = "Gelo", createdAt = Ms(DateTime.UtcNow) });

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
