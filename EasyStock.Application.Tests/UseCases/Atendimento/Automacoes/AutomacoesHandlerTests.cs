using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Automacoes;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Storefront;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using ClienteEntity = EasyStock.Domain.Entities.Cliente;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Automacoes;

/// <summary>S42: automáticas por gatilho respeitam regra ligada, janela e consentimento, e só uma sai na entrada.</summary>
public class AutomacoesHandlerTests
{
    // 30/09/2026 15:00 UTC = 12:00 em São Paulo.
    private static readonly DateTime Agora = new(2026, 9, 30, 15, 0, 0, DateTimeKind.Utc);

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly ClienteEntity _cliente;
    private readonly Conversa _conversa;
    private readonly IRegraAutomaticaRepository _regras = Substitute.For<IRegraAutomaticaRepository>();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly IClienteRepository _clientes = Substitute.For<IClienteRepository>();
    private readonly IPedidoRepository _pedidos = Substitute.For<IPedidoRepository>();
    private readonly IExpedienteLojaRepository _expedientes = Substitute.For<IExpedienteLojaRepository>();
    private readonly IConsentimentoContatoRepository _consentimentos = Substitute.For<IConsentimentoContatoRepository>();
    private readonly ICanalMensageria _whats = Substitute.For<ICanalMensageria>();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(Agora));

    public AutomacoesHandlerTests()
    {
        _cliente = new ClienteEntity { Id = Guid.NewGuid(), EmpresaId = _empresaId, Nome = "Ana Souza", Telefone = "11988887777" };
        _clientes.GetByIdAsync(_empresaId, _cliente.Id).Returns(_cliente);
        _consentimentos.ListarDoClienteAsync(_empresaId, _cliente.Id, Arg.Any<CancellationToken>()).Returns(new List<ConsentimentoContato>());
        _whats.Canal.Returns(CanalConversa.WhatsApp);
        _whats.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.1");

        _conversa = Conversa.Abrir(_empresaId, "5511988887777", Agora.AddMinutes(-2));
        _conversa.RegistrarEntrada(Agora.AddMinutes(-1));
        _conversa.VincularCliente(_cliente.Id);
        _conversas.ObterPorIdAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_conversa);
    }

    private DispararAutomacaoUseCase UseCase() =>
        new(_regras, _conversas, _clientes, _expedientes, new VariaveisAtendimento(_clientes, _pedidos),
            new PoliticaEnvioCliente(_consentimentos), new ResolvedorCanal([_whats]), _uow, _relogio,
            NullLogger<DispararAutomacaoUseCase>.Instance, _pedidos);

    private void Regra(GatilhoAutomacao gatilho, string texto, bool ligada = true) =>
        _regras.ObterPorGatilhoAsync(_empresaId, gatilho, Arg.Any<CancellationToken>())
            .Returns(RegraAutomatica.Criar(_empresaId, gatilho, texto, ligada, Agora));

    private void Expediente(ControleManualLoja controle)
    {
        var expediente = ExpedienteLoja.CriarPadrao(_empresaId);
        expediente.DefinirHorarios([]);
        expediente.DefinirControle(controle, null, Agora);
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(expediente);
    }

    [Fact]
    public async Task ForaDoHorarioVencePrimeiroContato()
    {
        Regra(GatilhoAutomacao.PrimeiroContato, "Oi {nome}!");
        Regra(GatilhoAutomacao.ForaDoHorario, "Estamos fora do horário, {nome}.");
        Regra(GatilhoAutomacao.LojaFechada, "Hoje não abrimos.");
        // Sem turno cadastrado e sem controle manual: fora do horário.
        Expediente(ControleManualLoja.Automatico);

        var resultado = await UseCase().DispararPrimeiraEntradaAsync(_empresaId, _conversa.Id);

        resultado.Should().Be(ResultadoAutomacao.Enviada);
        await _whats.Received(1).EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _whats.Received(1).EnviarTextoAsync(_conversa.ContatoIdExterno, "Estamos fora do horário, Ana.", Arg.Any<CancellationToken>());
        await _conversas.Received(1).AddMensagemAsync(Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema), Arg.Any<CancellationToken>());
        _uow.CommitCount.Should().Be(1);
    }

    [Fact]
    public async Task LojaFechadaNaMaoVenceForaDoHorario()
    {
        Regra(GatilhoAutomacao.ForaDoHorario, "Fora do horário.");
        Regra(GatilhoAutomacao.LojaFechada, "Hoje não abrimos.");
        Expediente(ControleManualLoja.ForcarFechada);

        (await UseCase().DispararPrimeiraEntradaAsync(_empresaId, _conversa.Id)).Should().Be(ResultadoAutomacao.Enviada);

        await _whats.Received(1).EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _whats.Received(1).EnviarTextoAsync(_conversa.ContatoIdExterno, "Hoje não abrimos.", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LojaAbertaNaMaoDisparaPrimeiroContato()
    {
        Regra(GatilhoAutomacao.PrimeiroContato, "Oi {nome}!");
        Expediente(ControleManualLoja.ForcarAberta);

        (await UseCase().DispararPrimeiraEntradaAsync(_empresaId, _conversa.Id)).Should().Be(ResultadoAutomacao.Enviada);

        await _whats.Received(1).EnviarTextoAsync(_conversa.ContatoIdExterno, "Oi Ana!", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RegraDesligada()
    {
        Regra(GatilhoAutomacao.PosEntrega, "Chegou tudo bem?", ligada: false);

        var resultado = await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PosEntrega, _conversa.Id, null, null));

        resultado.Should().Be(ResultadoAutomacao.Desligada);
        await _whats.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
        _uow.CommitCount.Should().Be(0);
    }

    [Theory]
    [InlineData(GatilhoAutomacao.Encerramento)]
    [InlineData(GatilhoAutomacao.PagamentoConfirmado)]
    [InlineData(GatilhoAutomacao.PosEntrega)]
    public async Task ClienteBloqueadoNaoRecebeAutomatica(GatilhoAutomacao gatilho)
    {
        // #1292: bloqueio vale em todos os canais e mensagens (S24), não só na primeira entrada.
        Regra(gatilho, "Mensagem automática.");
        _cliente.Bloquear("calote", Agora);

        var resultado = await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, gatilho, _conversa.Id, null, null));

        resultado.Should().Be(ResultadoAutomacao.ClienteBloqueado);
        await _whats.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
        _uow.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task SemRegraNaoDispara()
    {
        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.Encerramento, _conversa.Id, null, null)))
            .Should().Be(ResultadoAutomacao.SemRegra);
    }

    [Fact]
    public async Task ForaDaJanelaNaoEnvia()
    {
        Regra(GatilhoAutomacao.PagamentoConfirmado, "Pagamento recebido!");
        var velha = Conversa.Abrir(_empresaId, "5511977776666", Agora.AddDays(-3));
        velha.RegistrarEntrada(Agora.AddDays(-2));
        _conversas.ObterPorIdAsync(_empresaId, velha.Id, Arg.Any<CancellationToken>()).Returns(velha);

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, velha.Id, null, null)))
            .Should().Be(ResultadoAutomacao.ForaDaJanela);
        await _whats.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    [Fact]
    public async Task VariavelSemValorNaoEnvia()
    {
        Regra(GatilhoAutomacao.PagamentoConfirmado, "Pedido {pedido} pago.");

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, null, null)))
            .Should().Be(ResultadoAutomacao.VariavelSemValor);
        await _whats.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    // #2781: o pago tem o aviso S13 como reserva; a nota de "não saiu" seria ruído.
    [Fact]
    public async Task VariavelSemValorNoPagoNaoDeixaNota()
    {
        Regra(GatilhoAutomacao.PagamentoConfirmado, "Pedido {pedido} pago.");
        Mensagem? gravada = null;
        await _conversas.AddMensagemAsync(Arg.Do<Mensagem>(m => gravada = m), Arg.Any<CancellationToken>());

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, null, null)))
            .Should().Be(ResultadoAutomacao.VariavelSemValor);

        gravada.Should().BeNull();
    }

    // #2781: a automática sem reserva (pós-entrega) que não saiu por falta de valor deixa na conversa uma nota interna que a API devolve.
    [Fact]
    public async Task VariavelSemValorDeixaNotaDoMotivoNaConversa()
    {
        Regra(GatilhoAutomacao.PosEntrega, "Pedido {pedido} pago.");
        Mensagem? gravada = null;
        await _conversas.AddMensagemAsync(Arg.Do<Mensagem>(m => gravada = m), Arg.Any<CancellationToken>());

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PosEntrega, _conversa.Id, null, null)))
            .Should().Be(ResultadoAutomacao.VariavelSemValor);

        gravada.Should().NotBeNull("o motivo precisa ficar na conversa, não só no log");
        gravada!.Autor.Should().Be(AutorMensagem.Sistema);
        gravada.ExternoId.Should().BeNull("nota interna: nada vai ao canal e o cliente do chat do site não a vê");
        gravada.Texto.Should().Contain("não saiu").And.Contain("{pedido}");
        gravada.PodeReenviar.Should().BeFalse();
        _uow.CommitCount.Should().Be(1);
        await _whats.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    [Fact]
    public async Task SemConversaPeloIdUsaAMaisRecenteDoCliente()
    {
        Regra(GatilhoAutomacao.PagamentoConfirmado, "Pedido {pedido} pago, {nome}.");
        var pedidoId = Guid.Parse("abcdef12-0000-0000-0000-000000000000");
        _conversas.ListarPorClienteAsync(_empresaId, _cliente.Id, 1, Arg.Any<CancellationToken>()).Returns(new List<Conversa> { _conversa });

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, null, _cliente.Id, pedidoId)))
            .Should().Be(ResultadoAutomacao.Enviada);

        await _whats.Received(1).EnviarTextoAsync(_conversa.ContatoIdExterno, "Pedido ABCDEF12 pago, Ana.", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SemConversaPeloIdReleAConversaRastreadaParaSubirNaInbox()
    {
        // #1787: a lista do cliente vem sem rastreio; sem reler, a saída não atualiza UltimaMensagemEm.
        Regra(GatilhoAutomacao.PosEntrega, "Chegou, {nome}?");
        _conversas.ListarPorClienteAsync(_empresaId, _cliente.Id, 1, Arg.Any<CancellationToken>()).Returns(new List<Conversa> { _conversa });

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PosEntrega, null, _cliente.Id, null)))
            .Should().Be(ResultadoAutomacao.Enviada);

        await _conversas.Received(1).ObterPorIdAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TimeoutDoCanalViraFalhaSemRelancar()
    {
        // #1787: relançar devolve o evento ao outbox, que tenta de novo e pode duplicar a mensagem.
        // #2004: o timeout não prova que nada saiu; o resultado é EnvioIncerto, que o aviso de reserva não trata como "não saiu".
        Regra(GatilhoAutomacao.PosEntrega, "Chegou?");
        _whats.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<string>>(_ => throw new TaskCanceledException("HttpClient.Timeout"));

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PosEntrega, _conversa.Id, null, null)))
            .Should().Be(ResultadoAutomacao.EnvioIncerto);
    }

    [Fact]
    public async Task EncerramentoSaiComAConversaJaEncerrada()
    {
        Regra(GatilhoAutomacao.Encerramento, "Obrigada, {nome}!");
        _conversa.Encerrar(Agora);

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.Encerramento, _conversa.Id, null, null)))
            .Should().Be(ResultadoAutomacao.Enviada);
    }

    [Fact]
    public async Task FalhaDoCanalNaoLanca()
    {
        Regra(GatilhoAutomacao.PosEntrega, "Chegou?");
        _whats.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<string>>(_ => throw new InvalidOperationException("caiu"));

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PosEntrega, _conversa.Id, null, null)))
            .Should().Be(ResultadoAutomacao.Falhou);
        // #2004: o único commit é o da mensagem com falha, para a atendente ver que o aviso não saiu.
        _uow.CommitCount.Should().Be(1);
        await _conversas.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Status == StatusMensagem.Falhou && m.Autor == AutorMensagem.Sistema), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EncerramentoPendenteNaoEnviaDespedidaAposReabertura(bool jaAssumida)
    {
        Regra(GatilhoAutomacao.Encerramento, "Obrigada, {nome}!");
        _conversa.Encerrar(Agora.AddSeconds(-1));
        _conversa.Reabrir(Agora);
        if (jaAssumida) _conversa.Assumir(Agora, Guid.NewGuid());

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.Encerramento, _conversa.Id, null, null)))
            .Should().Be(ResultadoAutomacao.ConversaReaberta);

        await _whats.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
        _uow.CommitCount.Should().Be(0);
    }

    private Guid PedidoAgendado()
    {
        var pedido = EasyStock.Domain.Entities.Pedido.Criar(_empresaId, _cliente);
        pedido.AgendadoParaEm = new DateTime(2026, 10, 1, 17, 0, 0, DateTimeKind.Utc); // 14:00 em São Paulo
        _pedidos.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);
        return pedido.Id;
    }

    // #1991-2 (#1765-4, decisão do Felipe de 23/10): sem regra gravada, "Pagamento confirmado" sai com o texto padrão.
    [Fact]
    public async Task SemRegraGravada_PagamentoConfirmadoSaiComOTextoPadrao()
    {
        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, _cliente.Id, PedidoAgendado())))
            .Should().Be(ResultadoAutomacao.Enviada);

        await _whats.Received(1).EnviarTextoAsync(_conversa.ContatoIdExterno,
            "Oi, Ana! Pagamento recebido. Seu pedido está confirmado para 01/10 às 14:00.",
            Arg.Any<CancellationToken>());
    }

    private Guid PedidoPagoComRecibo(bool detalhesFalham = false)
    {
        var id = PedidoAgendado();
        var pedido = _pedidos.GetByIdAsync(_empresaId, id).Result!;
        pedido.Itens.Add(new EasyStock.Domain.Entities.PedidoItem { Nome = "Pão", Quantidade = 2, PrecoUnitario = 10m, Subtotal = 20m });
        pedido.Itens.Add(new EasyStock.Domain.Entities.PedidoItem { Nome = "Bolo", Quantidade = 1, PrecoUnitario = 15.5m, Subtotal = 15.5m });
        pedido.RecalcularTotal();
        pedido.Pagamentos.Add(new EasyStock.Domain.Entities.PedidoPagamento
        {
            Metodo = "pix", Valor = 35.5m, PagoEm = new DateTime(2026, 9, 30, 12, 30, 0, DateTimeKind.Utc),
        });
        if (detalhesFalham)
            _pedidos.GetByIdWithDetailsAsync(_empresaId, id).Returns<Task<EasyStock.Domain.Entities.Pedido?>>(_ => throw new InvalidOperationException("banco fora"));
        else
            _pedidos.GetByIdWithDetailsAsync(_empresaId, id).Returns(pedido);
        return id;
    }

    // S89 (plano 24, P5): o recibo vem do pedido no banco (itens, total, forma e data do pagamento).
    [Fact]
    public async Task SemRegraGravada_PagamentoConfirmadoLevaOReciboDoPedido()
    {
        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, _cliente.Id, PedidoPagoComRecibo())))
            .Should().Be(ResultadoAutomacao.Enviada);

        await _whats.Received(1).EnviarTextoAsync(_conversa.ContatoIdExterno,
            Arg.Is<string>(t => t.StartsWith("Oi, Ana! Pagamento recebido do pedido ")
                && t.Contains(": 2x Pão, 1x Bolo, total R$ 35,50, Pix em 30/09 às 09:30. Pronto para 01/10 às 14:00.")),
            Arg.Any<CancellationToken>());
    }

    private async Task<string> ReciboEnviado(Action<EasyStock.Domain.Entities.Pedido> ajusta)
    {
        var id = PedidoPagoComRecibo();
        ajusta(_pedidos.GetByIdWithDetailsAsync(_empresaId, id).Result!);
        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, _cliente.Id, id)))
            .Should().Be(ResultadoAutomacao.Enviada);
        var chamada = _whats.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(ICanalMensageria.EnviarTextoAsync));
        return (string)chamada.GetArguments()[1]!;
    }

    // S89: "outro" é o método padrão do pedido: o recibo sai sem a forma, sem vírgula solta.
    [Fact]
    public async Task FormaOutro_ReciboSaiSemAForma()
    {
        var texto = await ReciboEnviado(p => p.Pagamentos.First().Metodo = "outro");

        texto.Should().EndWith(": 2x Pão, 1x Bolo, total R$ 35,50 em 30/09 às 09:30. Pronto para 01/10 às 14:00.");
    }

    [Fact]
    public async Task PagamentoDividido_ListaAsFormasDistintas()
    {
        var texto = await ReciboEnviado(p => p.Pagamentos.Add(new EasyStock.Domain.Entities.PedidoPagamento
        {
            Metodo = "dinheiro", Valor = 10m, PagoEm = new DateTime(2026, 9, 30, 11, 0, 0, DateTimeKind.Utc),
        }));

        texto.Should().Contain("total R$ 35,50, Pix e dinheiro em 30/09 às 09:30.");
    }

    [Fact]
    public async Task PagamentoDivididoComFormaDesconhecida_DizPagamentoMisto()
    {
        var texto = await ReciboEnviado(p => p.Pagamentos.Add(new EasyStock.Domain.Entities.PedidoPagamento
        {
            Metodo = "outro", Valor = 10m, PagoEm = new DateTime(2026, 9, 30, 11, 0, 0, DateTimeKind.Utc),
        }));

        texto.Should().Contain("total R$ 35,50, pagamento misto em 30/09 às 09:30.");
    }

    [Fact]
    public async Task ValorAcimaDeMil_UsaMilharEVirgulaDoBrasil()
    {
        var texto = await ReciboEnviado(p =>
        {
            p.Itens.Add(new EasyStock.Domain.Entities.PedidoItem { Nome = "Festa", Quantidade = 1, PrecoUnitario = 1200m, Subtotal = 1200m });
            p.RecalcularTotal();
        });

        texto.Should().Contain("total R$ 1.235,50, Pix");
    }

    [Fact]
    public async Task LinhaDeFrete_NaoEntraNosItensENemTemTravessao()
    {
        var texto = await ReciboEnviado(p =>
        {
            p.Itens.Add(new EasyStock.Domain.Entities.PedidoItem { Nome = "Entrega — Centro", Quantidade = 1, PrecoUnitario = 5m, Subtotal = 5m });
            p.RecalcularTotal();
        });

        texto.Should().Contain(": 2x Pão, 1x Bolo, total R$ 40,50").And.NotContain("Entrega").And.NotContain("—");
    }

    [Fact]
    public async Task Recibo_LeOPedidoUmaVezSoComOsDetalhes()
    {
        var id = PedidoPagoComRecibo();
        _pedidos.ClearReceivedCalls();

        var valores = await new VariaveisAtendimento(_clientes, _pedidos)
            .ResolverAsync(_empresaId, _conversa, _cliente.Id, id, recibo: true);

        valores["faixa"].Should().Be("01/10 às 14:00");
        await _pedidos.DidNotReceive().GetByIdAsync(_empresaId, Arg.Any<Guid>());
        await _pedidos.Received(1).GetByIdWithDetailsAsync(_empresaId, Arg.Any<Guid>());
    }

    // Falha ao ler o recibo nunca some com o aviso: sai o texto atual.
    [Fact]
    public async Task SemRegraGravada_FalhaAoLerOReciboAindaEnviaOTextoAtual()
    {
        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, _cliente.Id, PedidoPagoComRecibo(detalhesFalham: true))))
            .Should().Be(ResultadoAutomacao.Enviada);

        await _whats.Received(1).EnviarTextoAsync(_conversa.ContatoIdExterno,
            "Oi, Ana! Pagamento recebido. Seu pedido está confirmado para 01/10 às 14:00.",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RegraGravadaPelaLoja_PagamentoConfirmadoMantemOTextoDela()
    {
        Regra(GatilhoAutomacao.PagamentoConfirmado, "Pago, {nome}!");

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, _cliente.Id, PedidoPagoComRecibo())))
            .Should().Be(ResultadoAutomacao.Enviada);

        await _whats.Received(1).EnviarTextoAsync(_conversa.ContatoIdExterno, "Pago, Ana!", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DonaDesligou_PagamentoConfirmadoNaoSai()
    {
        Regra(GatilhoAutomacao.PagamentoConfirmado, "Pago!", ligada: false);

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, _cliente.Id, null)))
            .Should().Be(ResultadoAutomacao.Desligada);
        await _whats.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    // Pagamento que chega depois do cancelamento é devolvido: a automática não diz que o pedido está garantido.
    [Fact]
    public async Task PedidoCancelado_PagamentoConfirmadoNaoSai()
    {
        var pedido = EasyStock.Domain.Entities.Pedido.Criar(_empresaId, _cliente);
        pedido.Cancelar();
        _pedidos.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);

        (await UseCase().ExecuteAsync(new DisparoAutomacao(_empresaId, GatilhoAutomacao.PagamentoConfirmado, _conversa.Id, _cliente.Id, pedido.Id)))
            .Should().Be(ResultadoAutomacao.PedidoCancelado);
        await _whats.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }
}
