using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Services.Operacao;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3895: a data do pedido existente é do console; o reenvio do aparelho não a troca nem zera os carimbos dos lembretes (#3886).
/// A criação grava a data do aparelho. O reagendar do domínio (#3886/#3892) segue coberto abaixo.
/// </summary>
public sealed class ReagendamentoPedidoMobileTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTime EntregaAntiga = new(2026, 3, 9, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Carimbo = new(2026, 3, 9, 12, 0, 0, DateTimeKind.Utc);

    private readonly EasyStockDbContext _db;
    private readonly SyncMutationDispatcher _dispatcher;
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly Guid _lojaId = Guid.NewGuid();

    public ReagendamentoPedidoMobileTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);

        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>()
                .UseInMemoryDatabase($"reagendamento-pedido-{Guid.NewGuid()}")
                .Options,
            currentUser);

        var produtoRepo = Substitute.For<IProdutoRepository>();
        produtoRepo.GetTipoEmbalagemMapAsync(Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, TipoEmbalagem>());

        _dispatcher = new SyncMutationDispatcher(
            _db,
            new MobileStockReconciler(_db, new MobileSystemUserResolver(_db), NullLogger<MobileStockReconciler>.Instance),
            new LoteMobileEstadoReconciler(_db, NullLogger<LoteMobileEstadoReconciler>.Instance),
            new MobileSaleSyncService(_db, NullLogger<MobileSaleSyncService>.Instance),
            new OperacaoEventBroker(NullLogger<OperacaoEventBroker>.Instance),
            produtoRepo,
            DispatcherDeTeste.EstornoDeCaixa(_db),
            NullLogger<SyncMutationDispatcher>.Instance);
    }

    public void Dispose() => _db.Dispose();

    private static long Agora() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static long Ms(DateTime utc) => new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static OrderDto Pedido(string id, long? entregaMs) => new(
        id, null, new ClientSnapshotDto("Cliente de teste", null),
        [new OrderItemDto("p-1", "Massa", null, "un", 1, 80m)],
        null, 80m, "aguardando", Agora(), Agora(), ScheduledDeliveryAt: entregaMs);

    private async Task AplicarAsync(OrderDto dto)
    {
        var mutation = new MutationDto(
            $"m-{Guid.NewGuid():N}", "dev-1", "order.upsert",
            JsonSerializer.SerializeToElement(dto, Json),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await _dispatcher.ApplyMutationAsync(mutation, "dev-1", "Operadora", _empresaId, _lojaId);
        await _db.SaveChangesAsync();
    }

    private async Task<Order> SemearComCarimbosAsync(string id)
    {
        await AplicarAsync(Pedido(id, Ms(EntregaAntiga)));
        var pedido = Gravado(id);
        pedido.AgendamentoNotificadoDiaEm = Carimbo;
        pedido.AgendamentoNotificado1hEm = Carimbo;
        pedido.AgendamentoNotificado10minEm = Carimbo;
        await _db.SaveChangesAsync();
        return pedido;
    }

    private Order Gravado(string id) =>
        _db.Set<Order>().IgnoreQueryFilters().Single(o => o.Id == id);

    [Fact]
    public async Task SyncComDataNova_MantemADataDoServidorEOsCarimbos()
    {
        // #3895: o aparelho não reagenda pedido existente; a data do reenvio é a velha ou eco, e o console é a fonte.
        await SemearComCarimbosAsync("o-novo");
        var doAparelho = EntregaAntiga.AddDays(1).AddMinutes(30);

        await AplicarAsync(Pedido("o-novo", Ms(doAparelho)));

        var gravado = Gravado("o-novo");
        gravado.ScheduledDeliveryAt.Should().Be(EntregaAntiga);
        gravado.AgendamentoNotificadoDiaEm.Should().Be(Carimbo);
        gravado.AgendamentoNotificado1hEm.Should().Be(Carimbo);
        gravado.AgendamentoNotificado10minEm.Should().Be(Carimbo);
        // A data do aparelho diverge da do console: o autor deixa de ser o id dele, para o pull devolver a data ao próprio aparelho.
        gravado.LastDeviceId.Should().Be(Order.ReenvioDe("dev-1"));
    }

    [Theory]
    [InlineData(5, 6)]
    [InlineData(64, 64)]
    public void ReenvioDe_MarcaOAparelhoSemEstourarAColuna(int tamanho, int esperado)
    {
        var autor = Order.ReenvioDe(new string('a', tamanho));

        autor.Should().StartWith("~a").And.HaveLength(esperado);
    }

    [Fact]
    public async Task CriacaoComData_GravaADataDoAparelho()
    {
        await AplicarAsync(Pedido("o-criado", Ms(EntregaAntiga)));

        Gravado("o-criado").ScheduledDeliveryAt.Should().Be(EntregaAntiga);
    }

    [Fact]
    public async Task SyncComAMesmaData_MantemOsCarimbos()
    {
        await SemearComCarimbosAsync("o-eco");

        await AplicarAsync(Pedido("o-eco", Ms(EntregaAntiga)));

        var gravado = Gravado("o-eco");
        gravado.ScheduledDeliveryAt.Should().Be(EntregaAntiga);
        gravado.AgendamentoNotificadoDiaEm.Should().Be(Carimbo);
        gravado.AgendamentoNotificado1hEm.Should().Be(Carimbo);
        gravado.AgendamentoNotificado10minEm.Should().Be(Carimbo);
        gravado.LastDeviceId.Should().Be("dev-1", "a data é a mesma: o autor é o aparelho");
    }

    [Fact]
    public async Task SyncSemData_MantemADataEOsCarimbos()
    {
        await SemearComCarimbosAsync("o-sem-data");

        await AplicarAsync(Pedido("o-sem-data", null));

        var gravado = Gravado("o-sem-data");
        gravado.ScheduledDeliveryAt.Should().Be(EntregaAntiga);
        gravado.AgendamentoNotificadoDiaEm.Should().Be(Carimbo);
        gravado.AgendamentoNotificado1hEm.Should().Be(Carimbo);
        gravado.AgendamentoNotificado10minEm.Should().Be(Carimbo);
    }

    private static Order ComCarimbos() => new()
    {
        Id = "o-modelo", ScheduledDeliveryAt = EntregaAntiga, LastDeviceId = "aparelho-origem", LastOperatorName = "Joana",
        AgendamentoNotificadoDiaEm = Carimbo, AgendamentoNotificado1hEm = Carimbo, AgendamentoNotificado10minEm = Carimbo
    };

    [Fact]
    public void Desagendar_ComData_TiraADataEZeraOsCarimbos()
    {
        var order = ComCarimbos();

        order.Desagendar();

        order.ScheduledDeliveryAt.Should().BeNull();
        order.AgendamentoNotificadoDiaEm.Should().BeNull();
        order.AgendamentoNotificado1hEm.Should().BeNull();
        order.AgendamentoNotificado10minEm.Should().BeNull();
    }

    [Fact]
    public void Desagendar_SemData_NaoFazNada()
    {
        var order = ComCarimbos();
        order.ScheduledDeliveryAt = null;

        order.Desagendar();

        order.AgendamentoNotificadoDiaEm.Should().Be(Carimbo);
        order.AgendamentoNotificado1hEm.Should().Be(Carimbo);
        order.AgendamentoNotificado10minEm.Should().Be(Carimbo);
    }

    [Fact]
    public void AplicarAgendamentoDoConsole_DataNova_ReagendaEMudaOAutorParaOPullDoAparelhoDeOrigem()
    {
        var order = ComCarimbos();
        var nova = EntregaAntiga.AddDays(1);

        order.AplicarAgendamentoDoConsole(nova);

        order.ScheduledDeliveryAt.Should().Be(nova);
        order.AgendamentoNotificadoDiaEm.Should().BeNull();
        order.AgendamentoNotificado1hEm.Should().BeNull();
        order.AgendamentoNotificado10minEm.Should().BeNull();
        order.LastDeviceId.Should().Be(Order.AlteradoPeloConsole, "o espelho do pull filtra LastDeviceId != deviceId e o conflito do push exige autor; o console é um autor que nenhum aparelho tem");
        order.LastOperatorName.Should().Be("Joana", "#3892: o autor do OrderLinker continua o do aparelho");
    }

    [Fact]
    public void AplicarAgendamentoDoConsole_Null_DesagendaEMudaOAutor()
    {
        var order = ComCarimbos();

        order.AplicarAgendamentoDoConsole(null);

        order.ScheduledDeliveryAt.Should().BeNull();
        order.AgendamentoNotificado1hEm.Should().BeNull();
        order.LastDeviceId.Should().Be(Order.AlteradoPeloConsole);
        order.LastOperatorName.Should().Be("Joana");
    }

    [Fact]
    public void AplicarAgendamentoDoConsole_MesmaData_NaoFazNada()
    {
        var order = ComCarimbos();

        order.AplicarAgendamentoDoConsole(EntregaAntiga);

        order.ScheduledDeliveryAt.Should().Be(EntregaAntiga);
        order.AgendamentoNotificado1hEm.Should().Be(Carimbo);
        order.LastDeviceId.Should().Be("aparelho-origem");
        order.LastOperatorName.Should().Be("Joana");
    }
}
