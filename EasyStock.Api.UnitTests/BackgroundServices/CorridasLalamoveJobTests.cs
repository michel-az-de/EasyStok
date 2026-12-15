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
using EasyStock.Domain.Enums.Notifications;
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
        var (gateway, _, tenantsPorPasso) = await RodarAsync(statusDoPedido, () => StatusCorrida.ProcurandoMotorista);

        await gateway.ReceivedWithAnyArgs(cancelamentos).CancelarAsync(default, default!, default);
        Assert.Equal(2, tenantsPorPasso); // cada passo tem escopo próprio e fixa nele a loja da corrida
    }

    /// <summary>#3789: com a Lalamove fora o sincronismo lança; a tentativa de cancelar roda antes e a operação é avisada.</summary>
    [Fact]
    public async Task Lalamove_fora_do_ar_avisa_a_operacao_da_corrida_de_pedido_cancelado()
    {
        var (gateway, notificador, _) = await RodarAsync(StatusPedidoMapper.Cancelado, () => throw new LogisticaIndisponivelException("fora"));

        await gateway.DidNotReceiveWithAnyArgs().CancelarAsync(default, default!, default);
        await notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.AlertaOperacao, Arg.Any<Guid>(),
            Arg.Is<string>(p => p.Contains("a cada 2 minutos")), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }

    private static async Task<(ILogisticaGateway Gateway, INotificadorService Notificador, int TenantsDaLoja)> RodarAsync(string statusDoPedido, Func<StatusCorrida> provedorDiz)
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
            .Returns(_ => new SituacaoCorridaProvedor("ord-1", provedorDiz(), null, null, null, null));
        var notificador = Substitute.For<INotificadorService>();
        var tenant = Substitute.For<ITenantContextAccessor>();
        await using var provider = new ServiceCollection().AddLogging().AddOptions()
            .AddSingleton(corridas).AddSingleton(viagens).AddSingleton(pedidos).AddSingleton(gateway).AddSingleton(TimeProvider.System)
            .AddSingleton(tenant).AddSingleton(Substitute.For<IUnitOfWork>())
            .AddSingleton(Substitute.For<IPublicadorEventoIntegracao>()).AddSingleton(notificador)
            .AddSingleton(Substitute.For<IEventoNotificacaoRepository>())
            .AddScoped<SincronizarCorridaUseCase>().AddScoped<CancelarCorridaUseCase>().AddScoped<ReconciliarCorridaDePedidoCanceladoUseCase>()
            .BuildServiceProvider();

        await new CorridasLalamoveJob(provider, NullLogger<CorridasLalamoveJob>.Instance).ProcessarAsync(CancellationToken.None);

        return (gateway, notificador, tenant.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(ITenantContextAccessor.SetCurrentTenant) && empresaId.Equals(c.GetArguments()[0])));
    }
}
