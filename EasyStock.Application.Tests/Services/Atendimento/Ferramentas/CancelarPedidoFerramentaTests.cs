using System.Text.Json;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.Services.Atendimento.Ferramentas;

/// <summary>
/// #2993: o Assistente cancela pedido não pago da própria conversa, depois do sim do cliente. Pedido pago, parcial ou de
/// outro cliente fica com a equipe. Usa o <see cref="CancelarPedidoUseCase"/> real: a regra de cancelamento não se duplica.
/// </summary>
public sealed class CancelarPedidoFerramentaTests
{
    private static readonly DateTime Agora = new(2026, 12, 6, 15, 0, 0, DateTimeKind.Utc);

    private readonly CobrancaPedidoFixture _f = new(StatusPedidoMapper.AguardandoPagamento);
    private readonly Guid _clienteId = Guid.NewGuid();
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();

    public CancelarPedidoFerramentaTests()
    {
        _f.Pedido.ClienteId = _clienteId;
        _f.PedidoRepo.ListarEstornosManuaisAsync(_f.EmpresaId, _f.Pedido.Id, Arg.Any<CancellationToken>()).Returns([]);
    }

    private CancelarPedidoFerramenta Criar()
    {
        _f.Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<PedidoResult?>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<PedidoResult?>>>()(ci.Arg<CancellationToken>()));
        var estoque = new PedidoEstoqueIntegrationService(Substitute.For<IItemEstoqueRepository>(),
            Substitute.For<IMovimentacaoEstoqueRepository>(), _f.Publicador, Options.Create(new PedidoEstoqueOptions()),
            NullLogger<PedidoEstoqueIntegrationService>.Instance);
        var saldos = new SaldoFinanceiroPedido(_f.PedidoRepo, Substitute.For<IEstornoOnlineRepository>(), _f.Creditos);
        var cancelar = new CancelarPedidoUseCase(_f.PedidoRepo, estoque,
            new EfeitosCancelamentoPedido(Substitute.For<IContaReceberRepository>(), _f.VagaRepo, NullLogger<EfeitosCancelamentoPedido>.Instance),
            _f.Uow, NullLogger<CancelarPedidoUseCase>.Instance, _f.CobrancaRepo, _f.Publicador, _f.OperacaoEventos, saldos);
        return new CancelarPedidoFerramenta(_f.PedidoRepo, new Lazy<CancelarPedidoUseCase>(cancelar), _f.CobrancaRepo, saldos, _notificador);
    }

    private ContextoTurnoAgente Contexto(Guid? clienteId, bool comPedidoEmAndamento = true, DateTime? agora = null)
    {
        var conversa = Conversa.Abrir(_f.EmpresaId, "5511999990000", Agora.AddMinutes(-3), "Maria Souza");
        if (clienteId is { } id) conversa.VincularCliente(id);
        if (comPedidoEmAndamento) conversa.DefinirPedidoEmAndamento(_f.Pedido.Id);
        return new ContextoTurnoAgente(_f.EmpresaId, conversa, agora ?? Agora);
    }

    /// <summary>Turno seguinte da mesma conversa: o cliente escreveu <paramref name="depoisDeMin"/> minutos depois do anterior.</summary>
    private static ContextoTurnoAgente ProximoTurno(ContextoTurnoAgente anterior, int depoisDeMin)
    {
        anterior.Conversa.RegistrarEntrada(anterior.Agora.AddMinutes(depoisDeMin));
        return new ContextoTurnoAgente(anterior.EmpresaId, anterior.Conversa, anterior.Agora.AddMinutes(depoisDeMin + 1));
    }

    /// <summary>Turno que pergunta ("confirma?") e turno seguinte, depois do sim do cliente.</summary>
    private async Task<ContextoTurnoAgente> PerguntarEResponderAsync(CancelarPedidoFerramenta sut, Guid clienteId, int minutosAteOSim = 1)
    {
        var pergunta = Contexto(clienteId);
        await sut.ExecutarAsync(pergunta, Entrada(confirmado: false));
        return ProximoTurno(pergunta, minutosAteOSim);
    }

    private static JsonElement Entrada(bool? confirmado, string? motivo = null, Guid? pedidoId = null) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new { confirmado, motivo, pedido_id = pedidoId?.ToString() })).RootElement;

    [Fact]
    public async Task SemConfirmacaoDoClienteNaoCancelaEMandaPerguntar()
    {
        var r = await Criar().ExecutarAsync(Contexto(_clienteId), Entrada(confirmado: false));

        r.Should().Contain("aguardando_confirmacao");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
        _f.Eventos.Should().BeEmpty();
    }

    [Fact]
    public async Task CancelaPedidoNaoPagoDaConversaComOrigemNoHistoricoEAvisaAEquipe()
    {
        var sut = Criar();
        var cobranca = _f.AdicionarOnline();
        var contexto = await PerguntarEResponderAsync(sut, _clienteId);

        var r = await sut.ExecutarAsync(contexto, Entrada(confirmado: true, motivo: "Mudou de ideia"));

        r.Should().Contain("cancelado");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.Cancelado);
        cobranca.Status.Should().Be(EasyStock.Domain.Enums.Pagamentos.StatusCobrancaPedido.Cancelada);
        var evento = _f.Eventos.Should().ContainSingle(e => e.Tipo == "cancelado").Subject;
        evento.Origem.Should().Be("assistente");
        evento.Detalhes.Should().Contain("Mudou de ideia");
        contexto.Conversa.PedidoEmAndamentoId.Should().BeNull();
        await _notificador.ReceivedWithAnyArgs(1).EnfileirarEventoAsync(default, default, default!, default, default);
    }

    [Fact]
    public async Task PedidoComPagamentoParcialOuTotalNaoCancelaEEncaminha()
    {
        _f.AdicionarPagamento("pix-direto", 10m);

        var r = await Criar().ExecutarAsync(Contexto(_clienteId), Entrada(confirmado: true));

        r.Should().Contain("pedido_pago").And.Contain("escalar_para_dona");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
        _f.Eventos.Should().NotContain(e => e.Tipo == "cancelado");
        _notificador.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task CobrancaPagaSemPagamentoLancadoTambemRecusa()
    {
        var cobranca = _f.AdicionarOnline();
        cobranca.MarcarPaga("mp-1", 25m, "pix", Agora.AddMinutes(-1));

        var r = await Criar().ExecutarAsync(Contexto(_clienteId), Entrada(confirmado: true));

        r.Should().Contain("pedido_pago");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
    }

    [Fact]
    public async Task PedidoDeOutroClienteOuConversaSemClienteNaoCancela()
    {
        var outro = await Criar().ExecutarAsync(Contexto(Guid.NewGuid()), Entrada(confirmado: true));
        var semCliente = await Criar().ExecutarAsync(Contexto(null), Entrada(confirmado: true));

        outro.Should().Contain("pedido_nao_encontrado");
        semCliente.Should().Contain("cliente_sem_pedidos");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
    }

    [Fact]
    public async Task PedidoQueJaSeguiuParaOPreparoFicaComAEquipe()
    {
        _f.Pedido.Status = StatusPedidoMapper.Preparando;

        var r = await Criar().ExecutarAsync(Contexto(_clienteId), Entrada(confirmado: true));

        r.Should().Contain("status_nao_permite").And.Contain("escalar_para_dona");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.Preparando);
    }

    [Fact]
    public async Task PedidoJaCanceladoNaoCancelaDeNovo()
    {
        _f.Pedido.Status = StatusPedidoMapper.Cancelado;

        var r = await Criar().ExecutarAsync(Contexto(_clienteId), Entrada(confirmado: true));

        r.Should().Contain("ja_cancelado");
        _f.Eventos.Should().BeEmpty();
    }

    [Fact]
    public async Task SemPedidoEmAndamentoNemIdPedeAEquipe()
    {
        var r = await Criar().ExecutarAsync(Contexto(_clienteId, comPedidoEmAndamento: false), Entrada(confirmado: true));

        r.Should().Contain("pedido_nao_informado");
    }

    [Fact]
    public async Task TrueSemPerguntaAnteriorNaoCancelaEPerguntaPrimeiro()
    {
        var sut = Criar();
        var contexto = Contexto(_clienteId);

        var r = await sut.ExecutarAsync(contexto, Entrada(confirmado: true));

        r.Should().Contain("aguardando_confirmacao");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
        _f.Eventos.Should().BeEmpty();
        // A pergunta ficou registrada, mas o sim precisa vir numa mensagem posterior do cliente.
        (await sut.ExecutarAsync(contexto, Entrada(confirmado: true))).Should().Contain("aguardando_confirmacao");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
    }

    [Fact]
    public async Task TrueNoMesmoTurnoOuSemMensagemNovaDoClienteNaoCancela()
    {
        var sut = Criar();
        var pergunta = Contexto(_clienteId);
        await sut.ExecutarAsync(pergunta, Entrada(confirmado: false));
        // Nenhuma mensagem do cliente depois da pergunta: o modelo respondeu "sim" por ele.
        var semResposta = new ContextoTurnoAgente(_f.EmpresaId, pergunta.Conversa, Agora.AddMinutes(1));

        var r = await sut.ExecutarAsync(semResposta, Entrada(confirmado: true));

        r.Should().Contain("aguardando_confirmacao");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
    }

    [Fact]
    public async Task PerguntaComMaisDeTrintaMinutosNaoValeMais()
    {
        var sut = Criar();

        var contexto = await PerguntarEResponderAsync(sut, _clienteId, minutosAteOSim: 31);
        var r = await sut.ExecutarAsync(contexto, Entrada(confirmado: true));

        r.Should().Contain("aguardando_confirmacao");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
    }

    [Fact]
    public async Task PerguntaDeOutroPedidoNaoValeParaEste()
    {
        var sut = Criar();
        var contexto = await PerguntarEResponderAsync(sut, _clienteId);
        contexto.Conversa.RegistrarPerguntaCancelamento(Guid.NewGuid(), Agora);
        contexto.Conversa.RegistrarEntrada(Agora.AddMinutes(2));

        var r = await sut.ExecutarAsync(contexto, Entrada(confirmado: true));

        r.Should().Contain("aguardando_confirmacao");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
    }

    [Fact]
    public async Task PedidoQueViraPreparoDepoisDaChecagemNaoEhCancelado()
    {
        var sut = Criar();
        var contexto = await PerguntarEResponderAsync(sut, _clienteId);
        // A equipe passa o pedido para Preparando entre a leitura da ferramenta e o lock do cancelamento.
        _f.PedidoRepo.When(r => r.TravarAsync(_f.EmpresaId, _f.Pedido.Id, Arg.Any<CancellationToken>()))
            .Do(_ => _f.Pedido.Status = StatusPedidoMapper.Preparando);

        var r = await sut.ExecutarAsync(contexto, Entrada(confirmado: true));

        r.Should().Contain("cancelamento_recusado").And.Contain("escalar_para_dona");
        _f.Pedido.StatusEnum.Should().Be(StatusPedido.Preparando);
        _f.Eventos.Should().NotContain(e => e.Tipo == "cancelado");
    }

    [Fact]
    public async Task PedidoPagoNaPerguntaJaEncaminhaSemPerguntar()
    {
        _f.AdicionarPagamento("pix-direto", 10m);
        var contexto = Contexto(_clienteId);

        var r = await Criar().ExecutarAsync(contexto, Entrada(confirmado: false));

        r.Should().Contain("pedido_pago");
        contexto.Conversa.CancelamentoFoiPerguntado(_f.Pedido.Id, Agora, TimeSpan.FromMinutes(30)).Should().BeFalse();
    }

    [Fact]
    public async Task PedidoIdDoModeloDeOutroClienteOuOutraEmpresaNaoCancela()
    {
        var sut = Criar();
        var deOutroCliente = Pedido.Criar(_f.EmpresaId, origem: "whatsapp");
        deOutroCliente.ClienteId = Guid.NewGuid();
        deOutroCliente.Status = StatusPedidoMapper.AguardandoPagamento;
        var deOutraEmpresa = Pedido.Criar(Guid.NewGuid(), origem: "whatsapp");
        deOutraEmpresa.ClienteId = _clienteId;
        deOutraEmpresa.Status = StatusPedidoMapper.AguardandoPagamento;
        _f.PedidoRepo.GetByIdWithDetailsAsync(_f.EmpresaId, deOutroCliente.Id).Returns(deOutroCliente);
        // Mesmo que o repositório devolvesse o pedido de outra empresa, a ferramenta recusa.
        _f.PedidoRepo.GetByIdWithDetailsAsync(_f.EmpresaId, deOutraEmpresa.Id).Returns(deOutraEmpresa);

        var cliente = await sut.ExecutarAsync(Contexto(_clienteId), Entrada(true, pedidoId: deOutroCliente.Id));
        var empresa = await sut.ExecutarAsync(Contexto(_clienteId), Entrada(true, pedidoId: deOutraEmpresa.Id));
        var inexistente = await sut.ExecutarAsync(Contexto(_clienteId), Entrada(true, pedidoId: Guid.NewGuid()));

        new[] { cliente, empresa, inexistente }.Should().OnlyContain(r => r.Contains("pedido_nao_encontrado"));
        deOutroCliente.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
        deOutraEmpresa.StatusEnum.Should().Be(StatusPedido.AguardandoPagamento);
        _f.Eventos.Should().BeEmpty();
    }
}
