using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Integration.Logistica;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Atendimento.Entregas;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Entregas;

/// <summary>entregas-3: a fiação do <see cref="CancelarPedidoUseCase"/> com o cancelamento da corrida (depois do commit, só uma vez).</summary>
public class CancelarPedidoCancelaCorridaTests
{
    private readonly List<string> _ordem = [];
    private readonly ILogisticaGateway _gateway = Substitute.For<ILogisticaGateway>();
    private readonly CobrancaPedidoFixture _f = new(StatusPedidoMapper.AguardandoPagamento);
    private readonly Viagem _viagem;
    private readonly CorridaExterna _corrida;
    private readonly TimeProvider _relogio = TimeProvider.System;

    public CancelarPedidoCancelaCorridaTests()
    {
        var agora = DateTime.UtcNow;
        _viagem = Viagem.Criar(_f.EmpresaId, agora);
        _viagem.IncluirParada(_f.Pedido.Id, clienteBloqueado: false);
        _corrida = CorridaExterna.SolicitarPorApi(_viagem, EmpresaEntregador.Lalamove, VeiculoCorrida.Moto, "cot", 1000, Guid.NewGuid(), agora);
        _corrida.ConfirmarNoProvedor("ord-1", null);
        _f.Uow.CommitAsync().Returns(1).AndDoes(_ => _ordem.Add("commit"));
        _gateway.Provedor.Returns(EmpresaEntregador.Lalamove);
        _gateway.ConsultarAsync(_f.EmpresaId, "ord-1", Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _ordem.Add("consulta");
                return new SituacaoCorridaProvedor("ord-1", StatusCorrida.ProcurandoMotorista, null, null, null, null);
            });
        _gateway.CancelarAsync(_f.EmpresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _ordem.Add("provedor");
            _gateway.ConsultarAsync(_f.EmpresaId, "ord-1", Arg.Any<CancellationToken>())
                .Returns(new SituacaoCorridaProvedor("ord-1", StatusCorrida.Cancelada, null, null, null, null));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Cancelar_o_pedido_cancela_a_corrida_no_provedor_depois_do_commit()
    {
        await Cancelar().ExecuteAsync(new CancelarPedidoCommand(_f.EmpresaId, _f.Pedido.Id));

        await _gateway.Received(1).CancelarAsync(_f.EmpresaId, "ord-1", Arg.Any<CancellationToken>());
        _ordem.IndexOf("consulta").Should().BeGreaterThan(_ordem.IndexOf("commit"), "nenhuma chamada ao provedor roda com o pedido travado");
        _ordem.IndexOf("provedor").Should().BeGreaterThan(_ordem.IndexOf("consulta"));
    }

    [Fact]
    public async Task Pedido_ja_cancelado_nao_cancela_a_corrida_de_novo()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Cancelado);
        var uc = Cancelar(f);

        await uc.ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id));

        await _gateway.DidNotReceiveWithAnyArgs().CancelarAsync(default, default!, default);
    }

    private CancelarPedidoUseCase Cancelar(CobrancaPedidoFixture? f = null)
    {
        f ??= _f;
        var viagens = Substitute.For<IViagemRepository>();
        viagens.ObterAtivaDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(_viagem);
        viagens.ObterAsync(f.EmpresaId, _viagem.Id, Arg.Any<CancellationToken>()).Returns(_viagem);
        var corridas = Substitute.For<ICorridaExternaRepository>().ExecutaSemTrava();
        corridas.ListarDaViagemAsync(f.EmpresaId, _viagem.Id, Arg.Any<CancellationToken>()).Returns(_ => new[] { _corrida });
        corridas.ObterAsync(f.EmpresaId, _corrida.Id, Arg.Any<CancellationToken>()).Returns(_corrida);
        var sincronizar = new SincronizarCorridaUseCase(corridas, viagens, f.PedidoRepo,
            Substitute.For<IPublicadorEventoIntegracao>(), _gateway, f.Uow, _relogio, NullLogger<SincronizarCorridaUseCase>.Instance);
        var corridaDoPedido = new CancelarCorridaDoPedidoUseCase(viagens, corridas,
            new CancelarCorridaUseCase(corridas, _gateway, sincronizar, _relogio), f.PedidoRepo, f.Uow, _relogio,
            NullLogger<CancelarCorridaDoPedidoUseCase>.Instance);
        var estoque = new PedidoEstoqueIntegrationService(Substitute.For<IItemEstoqueRepository>(),
            Substitute.For<IMovimentacaoEstoqueRepository>(), f.Publicador, Options.Create(new PedidoEstoqueOptions()),
            NullLogger<PedidoEstoqueIntegrationService>.Instance);
        return new CancelarPedidoUseCase(f.PedidoRepo, estoque,
            new EfeitosCancelamentoPedido(Substitute.For<IContaReceberRepository>(), f.VagaRepo, NullLogger<EfeitosCancelamentoPedido>.Instance, SaldoComBaixaDaConta.SemEstorno()),
            f.Uow, NullLogger<CancelarPedidoUseCase>.Instance, f.CobrancaRepo, f.Publicador, f.OperacaoEventos,
            SaldoComBaixaDaConta.SemEstorno(), corridaDoPedido: corridaDoPedido);
    }
}
