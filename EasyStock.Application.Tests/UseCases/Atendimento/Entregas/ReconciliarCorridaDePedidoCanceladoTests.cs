using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Integration.Logistica;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.Atendimento.Entregas;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Entregas;

/// <summary>#3789: a nova tentativa de cancelar a corrida cujo pedido foi cancelado (chamada pelo CorridasLalamoveJob).</summary>
public class ReconciliarCorridaDePedidoCanceladoTests
{
    private static readonly DateTime Agora = new(2026, 12, 14, 15, 0, 0, DateTimeKind.Utc);

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly ILogisticaGateway _gateway = Substitute.For<ILogisticaGateway>();
    private readonly IViagemRepository _viagens = Substitute.For<IViagemRepository>();
    private readonly IPedidoRepository _pedidos = Substitute.For<IPedidoRepository>();
    private readonly ICorridaExternaRepository _corridas = Substitute.For<ICorridaExternaRepository>().ExecutaSemTrava();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();
    private readonly IEventoNotificacaoRepository _eventos = Substitute.For<IEventoNotificacaoRepository>();
    private readonly List<string> _avisos = [];
    private readonly List<string> _textos = [];
    private readonly List<PedidoEvento> _trilha = [];
    private readonly Viagem _viagem;
    private readonly CorridaExterna _corrida;
    private readonly List<Pedido> _pedidosDaViagem = [];

    public ReconciliarCorridaDePedidoCanceladoTests()
    {
        _viagem = Viagem.Criar(_empresaId, Agora);
        _pedidosDaViagem.Add(NovoPedido(StatusPedidoMapper.Cancelado));
        _corrida = CorridaExterna.SolicitarPorApi(_viagem, EmpresaEntregador.Lalamove, VeiculoCorrida.Moto, "cot", 1000, Guid.NewGuid(), Agora);
        _corrida.ConfirmarNoProvedor("ord-1", null);

        _viagens.ObterAsync(_empresaId, _viagem.Id, Arg.Any<CancellationToken>()).Returns(_viagem);
        _corridas.ObterAsync(_empresaId, _corrida.Id, Arg.Any<CancellationToken>()).Returns(_corrida);
        _pedidos.ListarPorIdsAsync(_empresaId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(_ => _pedidosDaViagem.ToList());
        _pedidos.GetByIdAsync(_empresaId, Arg.Any<Guid>()).Returns(c => _pedidosDaViagem.Single(p => p.Id == c.ArgAt<Guid>(1)));
        _pedidos.When(p => p.AddEventoAsync(Arg.Any<PedidoEvento>())).Do(c => _trilha.Add(c.Arg<PedidoEvento>()));
        _pedidos.ExisteEventoAsync(_empresaId, Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => _trilha.Any(e => e.PedidoId == c.ArgAt<Guid>(1) && e.Tipo == c.ArgAt<string>(2)));
        _gateway.Provedor.Returns(EmpresaEntregador.Lalamove);
        Provedor(StatusCorrida.ProcurandoMotorista);
        _eventos.ExisteCorrelacaoAsync(_empresaId, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c => _avisos.Contains(c.ArgAt<string>(1)));
        _notificador.When(n => n.EnfileirarEventoAsync(Arg.Any<EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao>(), _empresaId,
                Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()))
            .Do(c => { _textos.Add(c.ArgAt<string>(2)); _avisos.Add(c.ArgAt<string>(5)); });
    }

    private Pedido NovoPedido(string status)
    {
        var pedido = Pedido.Criar(_empresaId);
        pedido.Status = status;
        _viagem.IncluirParada(pedido.Id, clienteBloqueado: false);
        return pedido;
    }

    private void Provedor(StatusCorrida status) =>
        _gateway.ConsultarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>())
            .Returns(new SituacaoCorridaProvedor("ord-1", status, null, null, null, null));

    private sealed class Relogio : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Agora, TimeSpan.Zero);
    }

    private Task Rodar()
    {
        var relogio = new Relogio();
        var sincronizar = new SincronizarCorridaUseCase(_corridas, _viagens, _pedidos, Substitute.For<IPublicadorEventoIntegracao>(),
            _gateway, _uow, relogio, NullLogger<SincronizarCorridaUseCase>.Instance);
        return new ReconciliarCorridaDePedidoCanceladoUseCase(_viagens, _corridas, _pedidos,
            new CancelarCorridaUseCase(_corridas, _gateway, sincronizar, relogio), _uow, _notificador, _eventos,
            Options.Create(new PrazosOptions()), relogio, NullLogger<ReconciliarCorridaDePedidoCanceladoUseCase>.Instance).ExecuteAsync(_empresaId, _corrida.Id);
    }

    private void ConsultaFalha(Exception erro) =>
        _gateway.ConsultarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns<SituacaoCorridaProvedor?>(_ => throw erro);

    private void CancelarNoProvedorMuda() =>
        _gateway.CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ => { Provedor(StatusCorrida.Cancelada); return Task.CompletedTask; });

    [Fact]
    public async Task Todos_os_pedidos_cancelados_cancela_a_corrida_e_grava_o_evento()
    {
        CancelarNoProvedorMuda();

        await Rodar();

        await _gateway.Received(1).CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>());
        _corrida.Ativa.Should().BeFalse();
        _trilha.Should().ContainSingle(e => e.PedidoId == _pedidosDaViagem[0].Id && e.Tipo == CancelarCorridaDoPedidoUseCase.EventoCancelada);
        _avisos.Should().BeEmpty();
    }

    [Fact]
    public async Task Um_pedido_que_vale_na_viagem_nao_cancela_a_corrida()
    {
        _pedidosDaViagem.Add(NovoPedido(StatusPedidoMapper.Pronto));

        await Rodar();

        await _gateway.DidNotReceiveWithAnyArgs().CancelarAsync(default, default!, default);
        _corrida.Ativa.Should().BeTrue();
        _trilha.Should().BeEmpty();
        _avisos.Should().BeEmpty();
    }

    [Fact]
    public async Task Consulta_que_falhou_nao_autoriza_o_cancelamento_e_avisa_uma_vez()
    {
        _gateway.ConsultarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns<SituacaoCorridaProvedor?>(_ => throw new LogisticaIndisponivelException("fora"));

        await Rodar();
        await Rodar();

        await _gateway.DidNotReceiveWithAnyArgs().CancelarAsync(default, default!, default);
        _textos.Should().ContainSingle().Which.Should().Contain("a cada 2 minutos");
    }

    [Fact]
    public async Task Consulta_vazia_nao_autoriza_o_cancelamento_e_avisa()
    {
        _gateway.ConsultarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns((SituacaoCorridaProvedor?)null);

        await Rodar();

        await _gateway.DidNotReceiveWithAnyArgs().CancelarAsync(default, default!, default);
        _textos.Should().ContainSingle().Which.Should().Contain("a cada 2 minutos");
    }

    [Fact]
    public async Task Corrida_ja_cancelada_no_provedor_nao_recebe_segundo_cancelamento_e_fecha_a_trilha()
    {
        Provedor(StatusCorrida.Cancelada);

        await Rodar();

        await _gateway.DidNotReceiveWithAnyArgs().CancelarAsync(default, default!, default);
        _trilha.Should().ContainSingle(e => e.Tipo == CancelarCorridaDoPedidoUseCase.EventoCancelada);
        _avisos.Should().BeEmpty();
    }

    /// <summary>O cancelamento do pedido já gravou a trilha enquanto o job esperava a trava da corrida.</summary>
    [Fact]
    public async Task Trilha_que_ja_diz_cancelada_nao_recebe_o_segundo_evento()
    {
        _trilha.Add(new PedidoEvento { PedidoId = _pedidosDaViagem[0].Id, Tipo = CancelarCorridaDoPedidoUseCase.EventoCancelada });
        Provedor(StatusCorrida.Cancelada);

        await Rodar();

        _corrida.Status.Should().Be(StatusCorrida.Cancelada);
        _trilha.Should().ContainSingle();
    }

    /// <summary>A Lalamove aceitou e só a reconsulta falhou: a trilha fecha já, porque o sincronismo pode tirar a corrida da lista.</summary>
    [Fact]
    public async Task Cancelamento_aceito_sem_reconsulta_grava_a_trilha_uma_vez()
    {
        _gateway.CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ => { ConsultaFalha(new LogisticaIndisponivelException("fora")); return Task.CompletedTask; });
        await Rodar();
        _trilha.Should().ContainSingle(e => e.Tipo == CancelarCorridaDoPedidoUseCase.EventoCancelada);

        Provedor(StatusCorrida.Cancelada);
        await Rodar();

        _trilha.Should().ContainSingle();
        _avisos.Should().BeEmpty();
        await _gateway.Received(1).CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>());
    }

    /// <summary>Chave recusada não volta sozinha: o aviso diz o motivo, senão a operação só espera.</summary>
    [Fact]
    public async Task Aviso_de_nova_tentativa_leva_o_motivo_da_lalamove()
    {
        ConsultaFalha(new LogisticaRecusadaException("A Lalamove recusou a chave da loja.", "401"));

        await Rodar();

        _textos.Should().ContainSingle().Which.Should().Contain("recusou a chave da loja").And.Contain("a cada 2 minutos");
    }

    [Fact]
    public async Task Consulta_que_falha_com_a_janela_fechada_manda_falar_com_o_motorista()
    {
        _corrida.AplicarStatus(StatusCorrida.MotoristaACaminho, Agora.AddMinutes(-6));
        ConsultaFalha(new LogisticaIndisponivelException("fora"));

        await Rodar();
        await Rodar();

        _textos.Should().ContainSingle().Which.Should().Contain("Fale com o motorista").And.NotContain("a cada 2 minutos");
    }

    [Fact]
    public async Task Corrida_que_entregou_avisa_que_foi_cobrada()
    {
        Provedor(StatusCorrida.Entregue);

        await Rodar();

        _textos.Should().ContainSingle().Which.Should().Contain("entregado e foi cobrada").And.NotContain("segue ativa");
        _trilha.Should().NotContain(e => e.Tipo == CancelarCorridaDoPedidoUseCase.EventoCancelada);
    }

    [Theory]
    [InlineData("408")]
    [InlineData("429")]
    public async Task Recusa_passageira_nao_gasta_o_aviso_final(string codigo)
    {
        _gateway.CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ => throw new LogisticaRecusadaException("A Lalamove recusou o pedido.", codigo));

        await Rodar();

        _textos.Should().ContainSingle().Which.Should().Contain("a cada 2 minutos");
    }

    [Fact]
    public async Task Recusa_de_corrida_que_ja_expirou_nao_avisa_que_ela_segue_ativa()
    {
        _gateway.CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Provedor(StatusCorrida.Expirada);
            throw new LogisticaRecusadaException("A Lalamove não deixa mais cancelar esta corrida.", "ERR_CANCELLATION_FORBIDDEN");
        });

        await Rodar();

        _corrida.Status.Should().Be(StatusCorrida.Expirada);
        _avisos.Should().BeEmpty();
    }

    /// <summary>O commit do aviso não pode levar o status sem o custo e sem a viagem: corrida encerrada não sincroniza mais.</summary>
    [Fact]
    public async Task Motorista_que_nao_carregou_nao_deixa_a_corrida_pela_metade()
    {
        _gateway.ConsultarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>())
            .Returns(new SituacaoCorridaProvedor("ord-1", StatusCorrida.Entregue, null, 2500, "mot-1", null));
        _gateway.ObterMotoristaAsync(_empresaId, "ord-1", "mot-1", Arg.Any<CancellationToken>()).Returns<MotoristaCorrida?>(_ => throw new LogisticaIndisponivelException("fora"));

        await Rodar();

        _corrida.Status.Should().Be(StatusCorrida.ProcurandoMotorista);
        _avisos.Should().ContainSingle();
    }

    /// <summary>O provedor cancelou e só a resposta se perdeu: a reconsulta decide, sem aviso nem segundo cancelamento.</summary>
    [Fact]
    public async Task Resposta_perdida_do_cancelamento_vale_o_que_a_reconsulta_diz()
    {
        _gateway.CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Provedor(StatusCorrida.Cancelada);
            throw new LogisticaIndisponivelException("fora");
        });

        await Rodar();

        _corrida.Status.Should().Be(StatusCorrida.Cancelada);
        _trilha.Should().ContainSingle(e => e.Tipo == CancelarCorridaDoPedidoUseCase.EventoCancelada);
        _avisos.Should().BeEmpty();
    }

    /// <summary>O aviso que pede ação da equipe sai mesmo que a 1ª rodada já tenha avisado "o sistema tenta de novo".</summary>
    [Theory]
    [InlineData(true)]  // a Lalamove recusou: tentar de novo não adianta
    [InlineData(false)] // o motorista coletou: a janela fechou
    public async Task Depois_de_uma_falha_o_aviso_final_ainda_sai(bool recusado)
    {
        _gateway.CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ => throw new LogisticaIndisponivelException("fora"));
        await Rodar();
        if (recusado) _gateway.CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ => throw new LogisticaRecusadaException("A Lalamove não deixa mais cancelar esta corrida.", "ERR_CANCELLATION_FORBIDDEN"));
        else Provedor(StatusCorrida.Coletada);

        await Rodar();
        await Rodar();

        _textos.Should().HaveCount(2);
        _textos[0].Should().Contain("a cada 2 minutos");
        _textos[1].Should().Contain("suporte da Lalamove").And.Contain(recusado ? "deixa mais cancelar" : "cancela mais por aqui").And.NotContain("a cada 2 minutos");
        _textos.Should().OnlyContain(t => t.Contains(CodigoCurto.De(_pedidosDaViagem[0].Id)));
    }

    [Fact]
    public async Task Falha_no_cancelamento_avisa_uma_vez_e_a_segunda_rodada_nao_repete_aviso_nem_evento()
    {
        _gateway.CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>()).Returns(_ => throw new LogisticaIndisponivelException("fora"));

        await Rodar();
        await Rodar();

        await _gateway.Received(2).CancelarAsync(_empresaId, "ord-1", Arg.Any<CancellationToken>());
        _avisos.Should().ContainSingle();
        _trilha.Should().BeEmpty();
        await _notificador.Received(1).EnfileirarEventoAsync(Arg.Any<EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao>(), _empresaId,
            Arg.Is<string>(p => p.Contains("a cada 2 minutos") && !p.Contains("Ana")), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }

    [Fact]
    public async Task Fora_da_janela_nao_chama_o_provedor_e_avisa_uma_vez()
    {
        Provedor(StatusCorrida.Coletada);

        await Rodar();
        await Rodar();

        await _gateway.DidNotReceiveWithAnyArgs().CancelarAsync(default, default!, default);
        _avisos.Should().ContainSingle();
        await _notificador.Received(1).EnfileirarEventoAsync(Arg.Any<EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao>(), _empresaId,
            Arg.Is<string>(p => p.Contains("suporte da Lalamove")), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }
}
