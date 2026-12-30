using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Integration.Logistica;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.Tests.UseCases.Atendimento.Entregas;
using EasyStock.Application.UseCases.Atendimento.Entregas;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #3842: o cancelamento do pedido do site pela cobrança vencida roda numa transação externa. A expiração do link
/// e o cancelamento da corrida no provedor (irreversíveis) só podem sair depois do commit definitivo dela.
/// </summary>
public class CobrancaVencidaEfeitosExternosTests
{
    private readonly List<string> _ordem = [];
    private readonly ILogisticaGateway _gateway = Substitute.For<ILogisticaGateway>();
    private readonly CobrancaPedidoFixture _f = new(StatusPedidoMapper.AguardandoPagamento);
    private readonly Viagem _viagem;
    private readonly CorridaExterna _corrida;

    public CobrancaVencidaEfeitosExternosTests()
    {
        var agora = DateTime.UtcNow;
        _f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        _viagem = Viagem.Criar(_f.EmpresaId, agora);
        _viagem.IncluirParada(_f.Pedido.Id, clienteBloqueado: false);
        _corrida = CorridaExterna.SolicitarPorApi(_viagem, EmpresaEntregador.Lalamove, VeiculoCorrida.Moto, "cot", 1000, Guid.NewGuid(), agora);
        _corrida.ConfirmarNoProvedor("ord-1", null);
        _gateway.Provedor.Returns(EmpresaEntregador.Lalamove);
        _gateway.ConsultarAsync(_f.EmpresaId, "ord-1", Arg.Any<CancellationToken>())
            .Returns(new SituacaoCorridaProvedor("ord-1", StatusCorrida.ProcurandoMotorista, null, null, null, null));
        _gateway.CancelarAsync(_f.EmpresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _ordem.Add("corrida");
            _gateway.ConsultarAsync(_f.EmpresaId, "ord-1", Arg.Any<CancellationToken>())
                .Returns(new SituacaoCorridaProvedor("ord-1", StatusCorrida.Cancelada, null, null, null, null));
            return Task.CompletedTask;
        });
        _f.MpClient.ExpirarPreferenciaAsync("pref-aberta", Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(_ => { _ordem.Add("expiracao"); return Task.CompletedTask; });
    }

    [Fact]
    public async Task Corrida_e_link_so_saem_depois_do_commit_da_transacao_externa()
    {
        var vencida = _f.AdicionarOnline(tentativa: 1, conversaId: null, referencia: "pref-vencida");
        _f.AdicionarOnline(tentativa: 1, conversaId: null, referencia: "pref-aberta"); // outro link pendente: o cancelamento o expira
        _f.Uow.ExecuteInTransactionSemRetryAsync(
                Arg.Any<Func<CancellationToken, Task<(ResultadoExpiracaoCobranca, Guid?, string?, DateTime)>>>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                var r = await ci.Arg<Func<CancellationToken, Task<(ResultadoExpiracaoCobranca, Guid?, string?, DateTime)>>>()(ci.Arg<CancellationToken>());
                _ordem.Add("commit-externo");
                return r;
            });

        var r = await _f.ProcessarVencida(_f.Expiracao(), CorridaDoPedido()).ExecuteAsync(Item(vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        _ordem.Should().Equal("commit-externo", "expiracao", "corrida");
    }

    [Fact]
    public async Task Transacao_externa_que_falha_depois_do_cancelamento_nao_cancela_corrida_nem_link()
    {
        var vencida = _f.AdicionarOnline(tentativa: 1, conversaId: null, referencia: "pref-vencida");
        _f.AdicionarOnline(tentativa: 1, conversaId: null, referencia: "pref-aberta"); // outro link pendente: o cancelamento o expira
        _f.Uow.ExecuteInTransactionSemRetryAsync(
                Arg.Any<Func<CancellationToken, Task<(ResultadoExpiracaoCobranca, Guid?, string?, DateTime)>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => CommitExternoFalha(ci.Arg<Func<CancellationToken, Task<(ResultadoExpiracaoCobranca, Guid?, string?, DateTime)>>>(), ci.Arg<CancellationToken>()));

        var act = () => _f.ProcessarVencida(_f.Expiracao(), CorridaDoPedido()).ExecuteAsync(Item(vencida.Id));

        await act.Should().ThrowAsync<InvalidOperationException>();
        _ordem.Should().BeEmpty("a corrida e o link seguem ativos quando o pedido não foi cancelado de verdade");
        await _gateway.DidNotReceiveWithAnyArgs().CancelarAsync(default, default!, default);
        await _f.MpClient.DidNotReceiveWithAnyArgs().ExpirarPreferenciaAsync(default!, default, default);
    }

    [Fact]
    public async Task Cancelar_pedido_sem_transacao_externa_segue_cancelando_a_corrida()
    {
        await CancelarDireto().ExecuteAsync(new CancelarPedidoCommand(_f.EmpresaId, _f.Pedido.Id));

        _ordem.Should().Equal("corrida");
    }

    private static async Task<(ResultadoExpiracaoCobranca, Guid?, string?, DateTime)> CommitExternoFalha(
        Func<CancellationToken, Task<(ResultadoExpiracaoCobranca, Guid?, string?, DateTime)>> acao, CancellationToken ct)
    {
        await acao(ct);
        throw new InvalidOperationException("commit externo falhou");
    }

    private CobrancaPedidoVencida Item(Guid cobrancaId) => new(cobrancaId, _f.EmpresaId, _f.Pedido.Id);

    private CancelarCorridaDoPedidoUseCase CorridaDoPedido()
    {
        var viagens = Substitute.For<IViagemRepository>();
        viagens.ObterAtivaDoPedidoAsync(_f.EmpresaId, _f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(_viagem);
        viagens.ObterAsync(_f.EmpresaId, _viagem.Id, Arg.Any<CancellationToken>()).Returns(_viagem);
        var corridas = Substitute.For<ICorridaExternaRepository>().ExecutaSemTrava();
        corridas.ListarDaViagemAsync(_f.EmpresaId, _viagem.Id, Arg.Any<CancellationToken>()).Returns(_ => new[] { _corrida });
        corridas.ObterAsync(_f.EmpresaId, _corrida.Id, Arg.Any<CancellationToken>()).Returns(_corrida);
        var sincronizar = new SincronizarCorridaUseCase(corridas, viagens, _f.PedidoRepo,
            Substitute.For<IPublicadorEventoIntegracao>(), _gateway, _f.Uow, TimeProvider.System, NullLogger<SincronizarCorridaUseCase>.Instance);
        return new CancelarCorridaDoPedidoUseCase(viagens, corridas,
            new CancelarCorridaUseCase(corridas, _gateway, sincronizar, TimeProvider.System), _f.PedidoRepo, _f.Uow, TimeProvider.System,
            NullLogger<CancelarCorridaDoPedidoUseCase>.Instance);
    }

    private CancelarPedidoUseCase CancelarDireto()
    {
        var estoque = new PedidoEstoqueIntegrationService(Substitute.For<IItemEstoqueRepository>(),
            Substitute.For<IMovimentacaoEstoqueRepository>(), _f.Publicador, Options.Create(new PedidoEstoqueOptions()),
            NullLogger<PedidoEstoqueIntegrationService>.Instance);
        return new CancelarPedidoUseCase(_f.PedidoRepo, estoque,
            new EfeitosCancelamentoPedido(Substitute.For<IContaReceberRepository>(), _f.VagaRepo, NullLogger<EfeitosCancelamentoPedido>.Instance, SaldoComBaixaDaConta.SemEstorno()),
            _f.Uow, NullLogger<CancelarPedidoUseCase>.Instance, _f.CobrancaRepo, _f.Publicador, _f.OperacaoEventos,
            SaldoComBaixaDaConta.SemEstorno(), corridaDoPedido: CorridaDoPedido());
    }
}
