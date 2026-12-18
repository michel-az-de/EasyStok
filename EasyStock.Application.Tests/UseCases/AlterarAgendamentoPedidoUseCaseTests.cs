using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using Microsoft.Extensions.Logging;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.Services.Auth;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Pedidos;

namespace EasyStock.Application.Tests.UseCases;

// issue 958: AlterarAgendamentoPedidoUseCase trocou GetByIdAsync por GetByIdWithDetailsAsync
// (era o único dos 14 call-sites de Map() sem Itens/Pagamentos) -- os mocks abaixo precisam
// configurar o metodo que o use case REALMENTE chama, senao NSubstitute devolve default(Pedido?)
// = null e todo teste falha com "pedido nao encontrado" mesmo com o pedido setado.
public class AlterarAgendamentoPedidoUseCaseTests
{
    private readonly IPedidoRepository _pedidoRepo = Substitute.For<IPedidoRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly IPrazoPreparoPedidoQueries _prazoQueries = Substitute.For<IPrazoPreparoPedidoQueries>();

    private AlterarAgendamentoPedidoUseCase Sut() => new(_pedidoRepo, _uow.SetupExecuteInTransactionSemRetry<PedidoResult?>(),
        Substitute.For<ILogger<AlterarAgendamentoPedidoUseCase>>(),
        new CalculadoraInicioPrevistoPedido(_prazoQueries), Substitute.For<IVagaOcupadaRepository>());

    [Fact]
    public async Task RecalculaInicioPrevisto()
    {
        // S21: pedido sem vaga, reagendado → início previsto = novo horário − prazo (60 + 40), aviso zerado.
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.DefinirInicioPrevisto(DateTime.UtcNow.AddHours(-1));
        pedido.MarcarAtrasoNotificado(DateTime.UtcNow).Should().BeTrue();
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        _prazoQueries.ObterAsync(empresaId, pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new PrazoPreparoPedidoLeitura(null, null, [null], TempoPreparoPadraoMinutos: 60, RespiroMinutos: 40));
        var novaData = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(2).AddHours(15), DateTimeKind.Utc);

        await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresaId, pedido.Id, novaData));

        pedido.InicioPrevistoEm.Should().Be(novaData.AddMinutes(-100));
        pedido.AtrasoNotificadoEm.Should().BeNull("prazo novo, aviso novo");
        await _pedidoRepo.Received(1).UpdateAsync(pedido);
    }

    [Theory]
    [InlineData(DateTimeKind.Utc, 17)]
    [InlineData(DateTimeKind.Unspecified, 14)]
    public async Task EventoMostraAHoraDeBrasilia_ParaUtcEUnspecified(DateTimeKind kind, int hora)
    {
        // #3841: 17:00Z (Utc) e 14:00 digitado (Unspecified) sao o mesmo instante; a trilha mostra 14:00 de Brasilia.
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        var data = new DateTime(2030, 12, 20, hora, 0, 0, kind);

        await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresaId, pedido.Id, data));

        await _pedidoRepo.Received(1).AddEventoAsync(Arg.Is<PedidoEvento>(
            e => e.Tipo == "agendamento_alterado" && e.Detalhes == "Agendado para 20/12/2030 14:00"));
    }

    [Fact]
    public async Task LogMostraAHoraDeBrasilia_NaoOUtc()
    {
        // #3841: o log do agendamento segue a trilha (14:00 de Brasilia), nao 17:00Z.
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        var logger = new LoggerQueGuarda<AlterarAgendamentoPedidoUseCase>();
        var sut = new AlterarAgendamentoPedidoUseCase(_pedidoRepo, _uow.SetupExecuteInTransactionSemRetry<PedidoResult?>(),
            logger, new CalculadoraInicioPrevistoPedido(_prazoQueries), Substitute.For<IVagaOcupadaRepository>());

        await sut.ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresaId, pedido.Id,
            new DateTime(2030, 12, 20, 17, 0, 0, DateTimeKind.Utc)));

        logger.Linhas.Should().ContainSingle(l => l.Contains("null → 20/12/2030 14:00"));
    }

    [Fact]
    public async Task DataSemOffset_EHorarioDeBrasilia()
    {
        // #3763 (entregas-7): 14:00 digitado sem offset é 14:00 em Brasília (17:00Z), não 14:00Z.
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        var digitado = new DateTime(2030, 12, 20, 14, 0, 0, DateTimeKind.Unspecified);

        await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresaId, pedido.Id, digitado));

        pedido.AgendadoParaEm.Should().Be(new DateTime(2030, 12, 20, 17, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task DeveReagendarPedido_QuandoDataFutura()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        var novaData = DateTime.UtcNow.AddHours(3);
        var result = await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(
            empresaId, pedido.Id, novaData));

        result.Should().NotBeNull();
        pedido.AgendadoParaEm.Should().Be(novaData);
        result!.AgendadoParaEm.Should().Be(novaData);
        await _pedidoRepo.Received(1).AddEventoAsync(Arg.Is<PedidoEvento>(e => e.Tipo == "agendamento_alterado"));
        await _pedidoRepo.Received(1).UpdateAsync(pedido);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task DeveRemoverAgendamento_QuandoAgendadoParaEmNull()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.AgendadoParaEm = DateTime.UtcNow.AddHours(5);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        var result = await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(
            empresaId, pedido.Id, AgendadoParaEm: null));

        result.Should().NotBeNull();
        pedido.AgendadoParaEm.Should().BeNull();
        result!.AgendadoParaEm.Should().BeNull();
        await _pedidoRepo.Received(1).AddEventoAsync(Arg.Is<PedidoEvento>(
            e => e.Tipo == "agendamento_alterado" && e.Detalhes!.Contains("removido")));
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoDataNoPassado()
    {
        var empresaId = Guid.NewGuid();
        var dataPassada = DateTime.UtcNow.AddMinutes(-5);

        var act = () => Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(
            empresaId, Guid.NewGuid(), dataPassada));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*futuro*");
        await _pedidoRepo.DidNotReceive().UpdateAsync(Arg.Any<Pedido>());
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoPedidoEntregue()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.MudarStatus(Domain.Sales.StatusPedido.Preparando);
        pedido.MudarStatus(Domain.Sales.StatusPedido.Pronto);
        pedido.MudarStatus(Domain.Sales.StatusPedido.Entregue);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        var act = () => Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(
            empresaId, pedido.Id, DateTime.UtcNow.AddHours(2)));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*entregue ou cancelado*");
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoPedidoCancelado()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.Cancelar();
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        var act = () => Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(
            empresaId, pedido.Id, DateTime.UtcNow.AddHours(2)));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*entregue ou cancelado*");
    }

    [Fact]
    public async Task DeveRetornarNull_QuandoPedidoNaoEncontrado()
    {
        var empresaId = Guid.NewGuid();
        var pedidoId = Guid.NewGuid();
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedidoId).Returns((Pedido?)null);

        var result = await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(
            empresaId, pedidoId, DateTime.UtcNow.AddHours(1)));

        result.Should().BeNull();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task DeveNormalizarAgendamentoParaUtc_QuandoClienteEnviaSemFuso()
    {
        // Regressão: a data agendada chega do cliente com Kind=Unspecified e o Postgres
        // timestamptz rejeita no save. O caminho de EDIÇÃO deve normalizar pra UTC
        // (espelha o fix do CriarPedido — antes este path reintroduzia o bug).
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        var futuroSemFuso = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(1), DateTimeKind.Unspecified);
        await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresaId, pedido.Id, futuroSemFuso));

        pedido.AgendadoParaEm.Should().NotBeNull();
        pedido.AgendadoParaEm!.Value.Kind.Should().Be(DateTimeKind.Utc);
        await _uow.Received(1).CommitAsync();
    }

    // ── #3892: o lembrete do celular lê o Order; o console leva a data a ele ──

    private static readonly DateTime CarimboAntigo = new(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static EasyStock.Domain.Entities.Mobile.Order OrderLigado(DateTime? entrega) => new()
    {
        Id = "ord-ligado", ScheduledDeliveryAt = entrega, LastDeviceId = "aparelho-origem", LastOperatorName = "Joana",
        AgendamentoNotificadoDiaEm = CarimboAntigo, AgendamentoNotificado1hEm = CarimboAntigo, AgendamentoNotificado10minEm = CarimboAntigo
    };

    private (Guid Empresa, Pedido Pedido) PedidoComOrder(DateTime? agendado, params EasyStock.Domain.Entities.Mobile.Order[] orders)
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.AgendadoParaEm = agendado;
        pedido.MobileOrderId = "ord-ligado";
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        _pedidoRepo.GetOrdersDoCelularAsync(empresaId, pedido.Id, "ord-ligado", Arg.Any<CancellationToken>()).Returns(orders);
        return (empresaId, pedido);
    }

    [Fact]
    public async Task DataNova_LevaADataAoOrderLigadoEZeraOsCarimbos()
    {
        var antiga = DateTime.UtcNow.AddDays(2);
        var order = OrderLigado(antiga);
        var (empresa, pedido) = PedidoComOrder(antiga, order);
        var nova = DateTime.UtcNow.AddDays(3);

        await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresa, pedido.Id, nova, UsuarioNome: "Ana"));

        order.ScheduledDeliveryAt.Should().Be(nova);
        order.AgendamentoNotificadoDiaEm.Should().BeNull();
        order.AgendamentoNotificado1hEm.Should().BeNull();
        order.AgendamentoNotificado10minEm.Should().BeNull();
        order.LastDeviceId.Should().Be(EasyStock.Domain.Entities.Mobile.Order.AlteradoPeloConsole, "o pull do aparelho de origem precisa trazer a data nova");
        order.LastOperatorName.Should().Be("Joana", "o OrderLinker usa o operador do aparelho como autor");
    }

    [Fact]
    public async Task RemoverOAgendamento_TiraADataDoOrderLigadoEZeraOsCarimbos()
    {
        var antiga = DateTime.UtcNow.AddDays(2);
        var order = OrderLigado(antiga);
        var (empresa, pedido) = PedidoComOrder(antiga, order);

        await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresa, pedido.Id, AgendadoParaEm: null));

        order.ScheduledDeliveryAt.Should().BeNull();
        order.AgendamentoNotificadoDiaEm.Should().BeNull();
        order.AgendamentoNotificado1hEm.Should().BeNull();
        order.AgendamentoNotificado10minEm.Should().BeNull();
    }

    [Fact]
    public async Task SemOrderLigado_NadaMudaENaoQuebra()
    {
        var (empresa, pedido) = PedidoComOrder(DateTime.UtcNow.AddDays(2));
        var nova = DateTime.UtcNow.AddDays(3);

        var resultado = await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresa, pedido.Id, nova));

        resultado.Should().NotBeNull();
        pedido.AgendadoParaEm.Should().Be(nova);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task SalvarSemMudarAData_NaoAtropelaOReagendamentoFeitoNoCelular()
    {
        var agendado = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(2), DateTimeKind.Utc);
        var reagendadoNoCelular = agendado.AddDays(1);
        var order = OrderLigado(reagendadoNoCelular);
        var (empresa, pedido) = PedidoComOrder(agendado, order);

        await Sut().ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresa, pedido.Id, agendado));

        order.ScheduledDeliveryAt.Should().Be(reagendadoNoCelular);
        order.AgendamentoNotificado1hEm.Should().Be(CarimboAntigo);
        order.LastDeviceId.Should().Be("aparelho-origem");
    }
}
