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
        return new CancelarPedidoFerramenta(_f.PedidoRepo, new Lazy<CancelarPedidoUseCase>(cancelar), _notificador);
    }

    private ContextoTurnoAgente Contexto(Guid? clienteId, bool comPedidoEmAndamento = true)
    {
        var conversa = Conversa.Abrir(_f.EmpresaId, "5511999990000", Agora.AddMinutes(-3), "Maria Souza");
        if (clienteId is { } id) conversa.VincularCliente(id);
        if (comPedidoEmAndamento) conversa.DefinirPedidoEmAndamento(_f.Pedido.Id);
        return new ContextoTurnoAgente(_f.EmpresaId, conversa, Agora);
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
        var contexto = Contexto(_clienteId);
        var cobranca = _f.AdicionarOnline();

        var r = await Criar().ExecutarAsync(contexto, Entrada(confirmado: true, motivo: "Mudou de ideia"));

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
}
