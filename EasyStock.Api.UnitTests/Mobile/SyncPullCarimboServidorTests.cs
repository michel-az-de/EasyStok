using System.Text.Json;
using EasyStock.Api.Mobile.Controllers;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Security;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Services.Operacao;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #1520 (ADR-0060): o pull filtrava pela hora do APARELHO (UpdatedAt do pedido, CreatedAt do
/// lote e do lancamento). Edicao feita offline com hora antiga ficava atras do cursor dos
/// outros aparelhos e nunca chegava; relogio adiantado gerava conflito falso. Agora o filtro,
/// o cursor e a deteccao de conflito usam o carimbo do servidor (server_updated_at), gravado
/// em toda insercao e alteracao pelo AuditTimestampsInterceptor.
/// </summary>
public sealed class SyncPullCarimboServidorTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly InMemoryDatabaseRoot _raiz = new();
    private readonly string _banco = $"carimbo-servidor-{Guid.NewGuid()}";
    private readonly EasyStockDbContext _db;
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly Guid _lojaId = Guid.NewGuid();
    private readonly DateTime _ontem = DateTime.UtcNow.AddDays(-1);
    private int _seq;

    public SyncPullCarimboServidorTests() => _db = Contexto(comCarimbo: true);

    public void Dispose() => _db.Dispose();

    // ---------- o pull enxerga o que mudou no servidor, nao a hora do aparelho ----------

    [Fact]
    public async Task PedidoEditadoOfflineComHoraAntiga_ChegaAoOutroAparelho()
    {
        var cursorDoOutro = HaCincoMinutos();

        await Push("dev-a", Pedido("o-1", "preparando", horaDoAparelho: _ontem), tsDoAparelho: _ontem);

        var recebido = await Pull("dev-b", cursorDoOutro);
        recebido.Should().ContainSingle(m => m.Type == "order.upsert" && Id(m) == "o-1",
            "o que conta e quando o servidor recebeu, nao a hora do aparelho que editou");
    }

    [Fact]
    public async Task LoteDescartadoDepois_ChegaAoOutroAparelho()
    {
        Semear(new Batch { Id = "b-1", Code = "LOT-1", CreatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-a", EmpresaId = _empresaId, LojaId = _lojaId });
        var cursorDoOutro = HaCincoMinutos();

        await Push("dev-a", Mutation("batch.upsert", new BatchDto(
            "b-1", "LOT-1", [], null, Ms(_ontem), Discarded: true, DiscardedAt: Ms(DateTime.UtcNow))));

        var recebido = await Pull("dev-b", cursorDoOutro);
        recebido.Should().ContainSingle(m => m.Type == "batch.upsert" && Id(m) == "b-1")
            .Which.Payload.GetProperty("discarded").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task LancamentoEditadoDepois_ChegaAoOutroAparelho()
    {
        Semear(new CashEntry { Id = "cash-1", Type = "expense", Amount = 30m, Description = "Gas", CreatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-a", EmpresaId = _empresaId, LojaId = _lojaId });
        var cursorDoOutro = HaCincoMinutos();

        await Push("dev-a", Mutation("cashEntry.upsert", new CashEntryDto("cash-1", "expense", 45m, "Gas", Ms(_ontem))));

        var recebido = await Pull("dev-b", cursorDoOutro);
        recebido.Should().ContainSingle(m => m.Type == "cashEntry.upsert" && Id(m) == "cash-1")
            .Which.Payload.GetProperty("amount").GetDecimal().Should().Be(45m);
    }

    [Fact]
    public async Task LancamentoExcluidoDepois_ChegaAoOutroAparelhoComoEstornado()
    {
        Semear(new CashEntry { Id = "cash-1", Type = "expense", Amount = 30m, Description = "Gas", CreatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-a", EmpresaId = _empresaId, LojaId = _lojaId });
        var cursorDoOutro = HaCincoMinutos();

        await Push("dev-a", Mutation("cashEntry.delete", new { id = "cash-1" }));

        var recebido = await Pull("dev-b", cursorDoOutro);
        recebido.Should().ContainSingle(m => m.Type == "cashEntry.upsert" && Id(m) == "cash-1")
            .Which.Payload.GetProperty("estornado").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task QuemExcluiuOLancamento_NaoRecebeDeVolta_OAparelhoQueCriouRecebe()
    {
        Semear(new CashEntry { Id = "cash-1", Type = "expense", Amount = 30m, Description = "Gas", CreatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-b", EmpresaId = _empresaId, LojaId = _lojaId });
        var cursor = HaCincoMinutos();

        await Push("dev-a", Mutation("cashEntry.delete", new { id = "cash-1" }));

        (await Pull("dev-a", cursor)).Should().BeEmpty("o aparelho que excluiu ja tirou o lancamento da tela");
        (await Pull("dev-b", cursor)).Should().ContainSingle(m => Id(m) == "cash-1");
    }

    [Fact]
    public async Task QuemDescartouOLote_NaoRecebeDeVolta_OAparelhoQueCriouRecebe()
    {
        Semear(new Batch { Id = "b-1", Code = "LOT-1", CreatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-b", EmpresaId = _empresaId, LojaId = _lojaId });
        var cursor = HaCincoMinutos();

        await Push("dev-a", Mutation("batch.upsert", new BatchDto(
            "b-1", "LOT-1", [], null, Ms(_ontem), Discarded: true, DiscardedAt: Ms(DateTime.UtcNow))));

        (await Pull("dev-a", cursor)).Should().BeEmpty("o aparelho que descartou ja tem a marca");
        (await Pull("dev-b", cursor)).Should().ContainSingle(m => Id(m) == "b-1");
    }

    [Fact]
    public async Task ReenvioDoLoteSemMudanca_NaoTrocaOAutorNemCarimba()
    {
        // "Sincronizar tudo" de outro aparelho reenvia o lote igual: ninguem precisa receber de novo.
        Semear(new Batch { Id = "b-1", Code = "LOT-1", CreatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-b", EmpresaId = _empresaId, LojaId = _lojaId });

        await Push("dev-a", Mutation("batch.upsert", new BatchDto("b-1", "LOT-1", [], null, Ms(_ontem))));

        (await Pull("dev-b", HaCincoMinutos())).Should().BeEmpty();
        _db.Set<Batch>().AsNoTracking().Single(b => b.Id == "b-1").LastDeviceId.Should().Be("dev-b");
    }

    [Fact]
    public async Task AlteracaoFeitaForaDoSync_TambemEntraNoPull()
    {
        // Ex.: reconciliacao de estoque pelo painel. O carimbo e do interceptor, nao de quem grava.
        Semear(new Product { Id = "p-1", Name = "Lasanha", Stock = 3, UpdatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-a", EmpresaId = _empresaId, LojaId = _lojaId });
        var cursorDoOutro = HaCincoMinutos();

        _db.Set<Product>().Single(p => p.Id == "p-1").Stock = 8;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        (await Pull("dev-b", cursorDoOutro)).Should().ContainSingle(m => Id(m) == "p-1");
    }

    [Fact]
    public async Task EstoqueReconciliado_ChegaAoMesmoAparelhoSemRepetirNemVazarEmpresaOuLoja()
    {
        var produtoId = Guid.NewGuid();
        var outraEmpresa = Guid.NewGuid();
        var outraLoja = Guid.NewGuid();
        Semear(new Produto { Id = produtoId, EmpresaId = _empresaId, Nome = "Lasanha", Status = StatusProduto.Ativo, CriadoEm = _ontem, AlteradoEm = _ontem });
        Semear(new Product { Id = "p-reconciliar", ErpProductId = produtoId, Name = "Lasanha", Stock = 3, UpdatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-a", EmpresaId = _empresaId, LojaId = _lojaId });
        Semear(new Product { Id = "p-outra-empresa", Name = "Outra empresa", Stock = 90, ServerUpdatedAt = DateTime.UtcNow, EmpresaId = outraEmpresa, LojaId = _lojaId });
        Semear(new Product { Id = "p-outra-loja", Name = "Outra loja", Stock = 90, ServerUpdatedAt = DateTime.UtcNow, EmpresaId = _empresaId, LojaId = outraLoja });
        foreach (var (empresa, loja, saldo) in new[] { (outraEmpresa, _lojaId, 90), (_empresaId, outraLoja, 90), (_empresaId, _lojaId, 8) })
            Semear(new ItemEstoque
            {
                Id = Guid.NewGuid(), EmpresaId = empresa, LojaId = loja, ProdutoId = produtoId,
                QuantidadeInicial = Quantidade.From(saldo), QuantidadeAtual = Quantidade.From(saldo), CustoUnitario = Dinheiro.FromDecimal(1m)
            });

        var usuario = Substitute.For<ICurrentUserAccessor>();
        usuario.IsAuthenticated.Returns(true);
        usuario.EmpresaId.Returns(_empresaId);
        usuario.TemPermissao(Permissao.GerenciarEstoque).Returns(true);
        var produtos = new MobileProductsController(_db, usuario, NullLogger<MobileProductsController>.Instance);
        var cursor = HaCincoMinutos();
        (await produtos.ReconcileStock("p-outra-empresa", _empresaId, CancellationToken.None)).Should().BeOfType<NotFoundResult>();
        (await produtos.ReconcileStock("p-reconciliar", _empresaId, CancellationToken.None)).Should().BeOfType<OkObjectResult>();
        _db.ChangeTracker.Clear();

        var reconciliado = await _db.Set<Product>().SingleAsync(p => p.Id == "p-reconciliar");
        reconciliado.Stock.Should().Be(8);
        reconciliado.ServerUpdatedAt.Should().BeAfter(DateTimeOffset.FromUnixTimeMilliseconds(cursor).UtcDateTime);
        // O pull ocorre depois da gravação, com relógio fixo para não depender da precisão em milissegundos.
        var sync = Controller("dev-a", new RelogioFixo(DateTimeOffset.UtcNow.AddSeconds(1)), pullReverso: true);
        var resultado = await sync.Pull(cursor, "dev-a");
        var resposta = (resultado.Result as OkObjectResult)!.Value.Should().BeOfType<SyncPullResponse>().Subject;
        var mutacao = resposta.Mutations.Should().ContainSingle().Subject;
        Id(mutacao).Should().Be("p-reconciliar");
        mutacao.DeviceId.Should().Be("server");
        mutacao.Payload.GetProperty("stock").GetInt32().Should().Be(8);
        mutacao.Ts.Should().BeGreaterThan(cursor).And.BeLessThan(resposta.ServerTime);
        _db.ChangeTracker.Clear();

        // #2477: o pull rele a faixa de SobreposicaoDoCursor antes do cursor; passada a folga, nada se repete.
        var depoisDaFolga = resposta.ServerTime + (long)SyncController.SobreposicaoDoCursor.TotalMilliseconds;
        var seguinte = await sync.Pull(depoisDaFolga, "dev-a");
        (seguinte.Result as OkObjectResult)!.Value.Should().BeOfType<SyncPullResponse>().Subject.Mutations.Should().BeEmpty();
        (await _db.Set<Product>().SingleAsync(p => p.Id == "p-outra-empresa")).Stock.Should().Be(90);
        (await _db.Set<Product>().SingleAsync(p => p.Id == "p-outra-loja")).Stock.Should().Be(90);
    }

    // ---------- #2431: pedido do app pago no ERP leva o que falta receber ----------

    [Fact]
    public async Task PedidoDoAppPagoNoErp_LevaOAReceber_InclusiveAoAparelhoQueCriou()
    {
        var pedidoId = SemearPedidoDoApp("o-1", total: 50m, deviceQueCriou: "dev-a");
        var cursor = HaCincoMinutos();

        // O pagamento (console ou Mercado Pago) grava o pagamento e o evento; nao toca o mobile_orders.
        RegistrarPagamentoNoErp(pedidoId, 50m);

        foreach (var aparelho in new[] { "dev-a", "dev-b" })
            (await Pull(aparelho, cursor)).Should().ContainSingle(m => m.Type == "order.aReceber" && Id(m) == "o-1",
                    "o card de {0} precisa saber que o pedido foi pago", aparelho)
                .Which.Payload.GetProperty("aReceber").GetDecimal().Should().Be(0m);
    }

    [Fact]
    public async Task PedidoDoAppSemMudancaNoErp_NaoVoltaNoPull()
    {
        SemearPedidoDoApp("o-1", total: 50m, deviceQueCriou: "dev-a");

        (await Pull("dev-a", HaCincoMinutos())).Should().BeEmpty();
    }

    [Fact]
    public async Task PedidoDoAppDeOutraLoja_NaoLevaOAReceber()
    {
        var pedidoId = SemearPedidoDoApp("o-1", total: 50m, deviceQueCriou: "dev-a", loja: Guid.NewGuid());
        var cursor = HaCincoMinutos();

        RegistrarPagamentoNoErp(pedidoId, 50m);

        (await Pull("dev-a", cursor)).Should().BeEmpty();
    }

    [Fact]
    public async Task PedidoDoAppQueJaVoltaInteiro_NaoRepeteOAReceber()
    {
        var pedidoId = SemearPedidoDoApp("o-1", total: 50m, deviceQueCriou: "dev-a");
        var cursor = HaCincoMinutos();

        RegistrarPagamentoNoErp(pedidoId, 20m);
        await Push("dev-a", Pedido("o-1", "preparando", horaDoAparelho: DateTime.UtcNow));

        var recebido = await Pull("dev-b", cursor);
        recebido.Should().ContainSingle(m => m.Type == "order.upsert" && Id(m) == "o-1")
            .Which.Payload.GetProperty("aReceber").GetDecimal().Should().Be(30m);
        recebido.Should().NotContain(m => m.Type == "order.aReceber");
    }

    [Fact]
    public async Task RegistroQueNaoMudou_NaoVoltaNoPull()
    {
        Semear(new Product { Id = "p-1", Name = "Lasanha", UpdatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = "dev-a", EmpresaId = _empresaId, LojaId = _lojaId });

        (await Pull("dev-b", HaCincoMinutos())).Should().BeEmpty();
    }

    [Fact]
    public async Task PullDevolveOCarimboDoServidor_NuncaOQueOAparelhoMandou()
    {
        var antes = DateTime.UtcNow.AddSeconds(-2);

        // O aparelho tenta ditar a hora: pedido "de ontem" e um campo de carimbo no payload.
        await Push("dev-a", Mutation("order.upsert", new
        {
            id = "o-1", clientSnapshot = new { name = "Ana" }, items = Array.Empty<object>(), total = 10m,
            status = "preparando", createdAt = Ms(_ontem), updatedAt = Ms(_ontem), serverUpdatedAt = 0
        }), tsDoAparelho: _ontem);

        var carimbo = _db.Set<Order>().AsNoTracking().Single(o => o.Id == "o-1").ServerUpdatedAt;
        carimbo.Should().BeAfter(antes).And.BeOnOrBefore(DateTime.UtcNow);
        (await Pull("dev-b", 0)).Should().ContainSingle(m => Id(m) == "o-1")
            .Which.Ts.Should().Be(Ms(carimbo), "o ts da mutation do pull e o carimbo do servidor");
    }

    // ---------- conflito compara com o carimbo do servidor ----------

    [Fact]
    public async Task RelogioAdiantadoDeUmAparelho_NaoGeraConflitoFalsoNoOutro()
    {
        var daquiADuasHoras = DateTime.UtcNow.AddHours(2);
        await Push("dev-a", Pedido("o-1", "preparando", horaDoAparelho: daquiADuasHoras), tsDoAparelho: daquiADuasHoras);

        // Aparelho B, relogio certo, edita depois de A ter sincronizado.
        var resposta = await Push("dev-b", Pedido("o-1", "pronto", horaDoAparelho: DateTime.UtcNow.AddSeconds(30)),
            tsDoAparelho: DateTime.UtcNow.AddSeconds(30));

        resposta.Rejected.Should().BeNullOrEmpty("a hora adiantada do aparelho A nao e a hora em que o servidor recebeu");
        _db.Set<Order>().AsNoTracking().Single(o => o.Id == "o-1").Status.Should().Be("pronto");
    }

    [Fact]
    public async Task EdicaoAnteriorAoQueOServidorJaTem_ContinuaConflito_MesmoComRelogioAtrasadoNoOutro()
    {
        // Aparelho A, relogio um dia atrasado, sincroniza agora.
        await Push("dev-a", Pedido("o-1", "pronto", horaDoAparelho: _ontem), tsDoAparelho: _ontem);

        // Aparelho B manda uma edicao feita dez minutos antes de A sincronizar.
        var resposta = await Push("dev-b", Pedido("o-1", "preparando", horaDoAparelho: DateTime.UtcNow.AddMinutes(-10)),
            tsDoAparelho: DateTime.UtcNow.AddMinutes(-10));

        resposta.Rejected.Should().ContainSingle().Which.Reason.Should().StartWith("conflict:");
        _db.Set<Order>().AsNoTracking().Single(o => o.Id == "o-1").Status.Should().Be("pronto");
    }

    /// <summary>#4146: a data de alteração e o carimbo do servidor saem do relógio registrado na aplicação.</summary>
    [Fact]
    public void DatasDeAuditoriaSaemDoRelogioDaAplicacao()
    {
        var agora = new DateTimeOffset(2026, 3, 15, 15, 0, 0, TimeSpan.Zero);
        using var db = Contexto(comCarimbo: true, new RelogioFixo(agora));
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = _empresaId, Nome = "Massas" };
        var lote = new Batch { Id = "b-1", Code = "LOT-1", CreatedAt = _ontem, EmpresaId = _empresaId, LojaId = _lojaId };
        db.AddRange(categoria, lote);
        db.SaveChanges();
        categoria.Nome = "Molhos";
        db.SaveChanges();

        (categoria.CriadoEm, categoria.AlteradoEm, lote.ServerUpdatedAt)
            .Should().Be((agora.UtcDateTime, agora.UtcDateTime, agora.UtcDateTime));
    }

    // ---------- apoio ----------

    private EasyStockDbContext Contexto(bool comCarimbo, TimeProvider? relogio = null)
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        var opcoes = new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase(_banco, _raiz);
        // Em producao o interceptor entra pelo AddDbContext (ServiceCollectionExtensions).
        if (comCarimbo) opcoes.AddInterceptors(new ServiceCollection().AddSingleton(relogio ?? TimeProvider.System)
            .AddSingleton<AuditTimestampsInterceptor>().BuildServiceProvider().GetRequiredService<AuditTimestampsInterceptor>());
        return new EasyStockDbContext(opcoes.Options, currentUser);
    }

    /// <summary>Grava linha "antiga" sem o interceptor, para o carimbo ficar no passado.</summary>
    private void Semear(object entidade)
    {
        using var semCarimbo = Contexto(comCarimbo: false);
        semCarimbo.Add(entidade);
        semCarimbo.SaveChanges();
    }

    private SyncController Controller(string deviceId, TimeProvider? relogio = null, bool pullReverso = false)
    {
        var produtoRepo = Substitute.For<IProdutoRepository>();
        produtoRepo.GetTipoEmbalagemMapAsync(Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, TipoEmbalagem>());
        var broker = new OperacaoEventBroker(NullLogger<OperacaoEventBroker>.Instance);
        var dispatcher = new SyncMutationDispatcher(
            _db,
            new MobileStockReconciler(_db, new MobileSystemUserResolver(_db), NullLogger<MobileStockReconciler>.Instance),
            new LoteMobileEstadoReconciler(_db, NullLogger<LoteMobileEstadoReconciler>.Instance),
            new MobileSaleSyncService(_db, NullLogger<MobileSaleSyncService>.Instance),
            broker,
            produtoRepo,
            DispatcherDeTeste.EstornoDeCaixa(_db),
            NullLogger<SyncMutationDispatcher>.Instance);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MobileSync:AutoLink:Product"] = "false", ["MobileSync:AutoLink:Client"] = "false",
            ["MobileSync:AutoLink:Order"] = "false", ["MobileSync:AutoLink:Batch"] = "false",
            ["MobileSync:AutoLink:CashEntry"] = "false", ["MobileSync:PullReverse:Enabled"] = pullReverso.ToString()
        }).Build();
        var http = new DefaultHttpContext();
        http.Items[MobileAuth.HttpContextItemDevice] = new MobileDevice
        {
            Id = deviceId, ApiKeyHash = "h", EmpresaId = _empresaId, LojaId = _lojaId
        };
        var numerosCurtos = new NumeroCurtoDosLotesMobile(_db, Substitute.For<ILoteNumeroCurtoRepository>(), NullLogger<NumeroCurtoDosLotesMobile>.Instance);
        return new SyncController(
            _db, dispatcher,
            new SyncAutoLinker(_db, config, NullLogger<SyncAutoLinker>.Instance, null!, null!, null!, null!, null!),
            new SyncReversePullService(_db, config, NullLogger<SyncReversePullService>.Instance, numerosCurtos), broker, produtoRepo, config, relogio ?? TimeProvider.System,
            numerosCurtos,
            NullLogger<SyncController>.Instance, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private async Task<SyncPushResponse> Push(string deviceId, MutationDto mutation, DateTime? tsDoAparelho = null)
    {
        if (tsDoAparelho is { } ts) mutation = mutation with { Ts = Ms(ts) };
        var resultado = await Controller(deviceId).Push(new SyncPushRequest(deviceId, [mutation], "Thati"));
        _db.ChangeTracker.Clear();
        return (resultado.Result as OkObjectResult)!.Value.Should().BeOfType<SyncPushResponse>().Subject;
    }

    private async Task<List<MutationDto>> Pull(string deviceId, long since)
    {
        var resultado = await Controller(deviceId).Pull(since, deviceId);
        _db.ChangeTracker.Clear();
        return (resultado.Result as OkObjectResult)!.Value.Should().BeOfType<SyncPullResponse>().Subject.Mutations;
    }

    private MutationDto Mutation(string tipo, object payload) => new(
        $"mut_{++_seq}_{Guid.NewGuid():N}", "dev", tipo,
        JsonSerializer.SerializeToElement(payload, Json), Ms(DateTime.UtcNow));

    private MutationDto Pedido(string id, string status, DateTime horaDoAparelho) => Mutation("order.upsert", new OrderDto(
        id, null, new ClientSnapshotDto("Ana", null), [], null, 10m, status, Ms(horaDoAparelho), Ms(horaDoAparelho)));

    /// <summary>Pedido criado no app e ja ligado ao Pedido do ERP, tudo gravado "ontem".</summary>
    private Guid SemearPedidoDoApp(string orderId, decimal total, string deviceQueCriou, Guid? loja = null)
    {
        var pedido = EasyStock.Domain.Entities.Pedido.Criar(_empresaId);
        pedido.LojaId = loja ?? _lojaId;
        pedido.MobileOrderId = orderId;
        pedido.Total = Dinheiro.FromDecimal(total);
        pedido.AlteradoEm = _ontem;
        Semear(pedido);
        Semear(new Order
        {
            Id = orderId, ClientSnapshotName = "Ana", Total = total, Status = "aguardando",
            CreatedAt = _ontem, UpdatedAt = _ontem, ServerUpdatedAt = _ontem, LastDeviceId = deviceQueCriou,
            EmpresaId = _empresaId, LojaId = loja ?? _lojaId, ErpPedidoId = pedido.Id
        });
        return pedido.Id;
    }

    /// <summary>O que o RegistrarPagamentoPedidoUseCase grava: pagamento e evento, sem mexer no AlteradoEm.</summary>
    private void RegistrarPagamentoNoErp(Guid pedidoId, decimal valor)
    {
        Semear(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedidoId, Metodo = "pix", Valor = valor, PagoEm = DateTime.UtcNow });
        Semear(new PedidoEvento { Id = Guid.NewGuid(), PedidoId = pedidoId, Tipo = "pagamento", OcorridoEm = DateTime.UtcNow, Origem = "console" });
    }

    private static string? Id(MutationDto m) => m.Payload.GetProperty("id").GetString();
    private static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    private static long HaCincoMinutos() => Ms(DateTime.UtcNow.AddMinutes(-5));

    private sealed class RelogioFixo(DateTimeOffset agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => agora;
    }
}
