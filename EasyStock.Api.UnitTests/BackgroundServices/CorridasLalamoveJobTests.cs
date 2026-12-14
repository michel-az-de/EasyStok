using EasyStock.Api.BackgroundServices;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Integration.Logistica;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Entregas;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.BackgroundServices;

public sealed class CorridasLalamoveJobTests
{
    [Theory]
    [InlineData(StatusPedidoMapper.Cancelado, 1)] // #3789: a Lalamove falhou junto com o cancelamento do pedido
    [InlineData(StatusPedidoMapper.Pronto, 0)]
    public async Task Rodada_tenta_cancelar_de_novo_so_a_corrida_de_pedido_cancelado(string statusDoPedido, int cancelamentos)
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.Status = statusDoPedido;
        var viagem = Viagem.Criar(empresaId, DateTime.UtcNow);
        viagem.IncluirParada(pedido.Id, clienteBloqueado: false);
        var corrida = CorridaExterna.SolicitarPorApi(viagem, EmpresaEntregador.Lalamove, VeiculoCorrida.Moto, "cot", 1000, Guid.NewGuid(), DateTime.UtcNow);
        corrida.ConfirmarNoProvedor("ord-1", null);

        var corridas = Substitute.For<ICorridaExternaRepository>();
        corridas.ListarEmCursoAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([new CorridaLocalizada(empresaId, corrida.Id)]);
        corridas.ObterAsync(empresaId, corrida.Id, Arg.Any<CancellationToken>()).Returns(corrida);
        corridas.ComTravaAsync(empresaId, corrida.Id, Arg.Any<Func<CancellationToken, Task<ResultadoCancelamento>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.ArgAt<Func<CancellationToken, Task<ResultadoCancelamento>>>(2)(c.ArgAt<CancellationToken>(3)));
        var viagens = Substitute.For<IViagemRepository>();
        viagens.ObterAsync(empresaId, viagem.Id, Arg.Any<CancellationToken>()).Returns(viagem);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListarPorIdsAsync(empresaId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(new[] { pedido });
        var gateway = Substitute.For<ILogisticaGateway>();
        gateway.Provedor.Returns(EmpresaEntregador.Lalamove);
        gateway.ConsultarAsync(empresaId, "ord-1", Arg.Any<CancellationToken>())
            .Returns(new SituacaoCorridaProvedor("ord-1", StatusCorrida.ProcurandoMotorista, null, null, null, null));
        await using var provider = new ServiceCollection().AddLogging().AddOptions()
            .AddSingleton(corridas).AddSingleton(viagens).AddSingleton(pedidos).AddSingleton(gateway).AddSingleton(TimeProvider.System)
            .AddSingleton(Substitute.For<ITenantContextAccessor>()).AddSingleton(Substitute.For<IUnitOfWork>())
            .AddSingleton(Substitute.For<IPublicadorEventoIntegracao>()).AddSingleton(Substitute.For<INotificadorService>())
            .AddSingleton(Substitute.For<IEventoNotificacaoRepository>())
            .AddScoped<SincronizarCorridaUseCase>().AddScoped<CancelarCorridaUseCase>().AddScoped<ReconciliarCorridaDePedidoCanceladoUseCase>()
            .BuildServiceProvider();

        await new CorridasLalamoveJob(provider, NullLogger<CorridasLalamoveJob>.Instance).ProcessarAsync(CancellationToken.None);

        await gateway.Received(cancelamentos).CancelarAsync(empresaId, "ord-1", Arg.Any<CancellationToken>());
    }
}
