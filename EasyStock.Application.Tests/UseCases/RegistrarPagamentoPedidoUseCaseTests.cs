using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// issue 951 (correlacionado ao QA rodada 2, BUG-006): TentarAbrirCaixaAsync tinha um
/// try/catch que nunca capturava nada — AddMovimentoAsync so fazia db.Add (sem persistir),
/// e a unique_violation da abertura estourava no CommitAsync final, FORA do try/catch,
/// derrubando a transacao inteira e descartando o PedidoPagamento junto. Agravado por
/// DateOnly.FromDateTime(pagoEm) usar dia UTC enquanto o indice unico agrupa por dia BRT
/// (caixa_abertura_utc_day), tornando a colisao rotineira entre 21h-24h BRT.
///
/// O fix: (1) HorarioBrasil.DataOperacional alinha o dia ao indice; (2) o pagamento e
/// commitado num flush ISOLADO antes da tentativa de abertura, que por sua vez usa
/// TryAddMovimentoAsync (retorna false em vez de lancar na colisao esperada). Estes testes
/// travam o invariante central: o pagamento SEMPRE persiste, care a abertura colida (corrida
/// perdida) ou falhe de qualquer outra forma inesperada.
/// </summary>
public class RegistrarPagamentoPedidoUseCaseTests
{
    [Fact]
    public async Task MetodoInativo_ImpedeNovoRecebimentoManual_MasPreservaConfirmacaoDoProvedor()
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresa);
        var cadastros = Substitute.For<ICadastrosFinanceirosRepository>();
        var metodo = EasyStock.Domain.Entities.Financeiro.MetodoPagamentoEmpresa.Criar(empresa, "pix");
        metodo.Configurar(0, Guid.NewGuid(), false, Guid.NewGuid());
        cadastros.ObterMetodoAsync(empresa, "pix", Arg.Any<CancellationToken>()).Returns(metodo);
        var caso = new RegistrarPagamentoPedidoUseCase(_repo, _uow, Substitute.For<ILogger<RegistrarPagamentoPedidoUseCase>>(),
            new CalculadoraInicioPrevistoPedido(_prazoQueries), QuitacaoPedidoTeste.Criar(_repo), SaldoComBaixaDaConta.SemEstorno(_repo), cadastrosFinanceiros: cadastros);
        var manual = () => caso.ExecuteAsync(new(empresa, pedido.Id, "pix", 10));
        await manual.Should().ThrowAsync<EasyStock.Application.UseCases.Common.UseCaseValidationException>();
        pedido.TotalPago.Should().Be(0);
        await caso.ExecuteAsync(new(empresa, pedido.Id, "pix", 10, ConfirmadoPeloProvedor: true));
        pedido.TotalPago.Should().Be(10);
    }

    private readonly IPedidoRepository _repo = Substitute.For<IPedidoRepository>();
    private readonly ICaixaRepository _caixaRepo = Substitute.For<ICaixaRepository>();
    private readonly FakeUnitOfWork _uow = new();
    private readonly IPrazoPreparoPedidoQueries _prazoQueries = Substitute.For<IPrazoPreparoPedidoQueries>();

    private RegistrarPagamentoPedidoUseCase UC(bool comCaixa = true) =>
        new(_repo, _uow, Substitute.For<ILogger<RegistrarPagamentoPedidoUseCase>>(),
            new CalculadoraInicioPrevistoPedido(_prazoQueries), QuitacaoPedidoTeste.Criar(_repo),
            SaldoComBaixaDaConta.SemEstorno(_repo), comCaixa ? _caixaRepo : null);

    private Pedido NovoPedidoOperacional(Guid empresaId, Guid? lojaId = null)
    {
        var pedido = Pedido.Criar(empresaId, lojaId: lojaId); // Status = "aguardando" => AceitaPagamento = true
        var item = new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Item",
            Quantidade = 1, PrecoUnitario = 100m, Subtotal = 100m, CriadoEm = DateTime.UtcNow
        };
        pedido.Itens.Add(item);
        pedido.RecalcularTotal();
        _repo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        // issue 1029: modela o RELATIONSHIP FIXUP do EF Core. Em producao o agregado vem
        // rastreado (GetByIdWithDetailsAsync nao usa AsNoTracking) e, quando AddPagamentoAsync
        // faz db.Set<PedidoPagamento>().Add(pag), o EF sozinho encaixa pag em pedido.Pagamentos
        // pela FK PedidoId. O substitute nao fazia isso: a colecao ficava vazia, e os testes
        // so passavam porque o use case tinha um pedido.Pagamentos.Add(pag) explicito -- que em
        // producao dobrava o TotalPago (a List<> nao deduplica por referencia). O 4abb7bb5
        // removeu a linha de producao, corretamente, mas deixou este fake mentindo. Sem esta
        // linha aqui, o teste mede um mundo que nao existe.
        _repo.When(r => r.AddPagamentoAsync(Arg.Any<PedidoPagamento>()))
             .Do(ci => pedido.Pagamentos.Add(ci.Arg<PedidoPagamento>()));

        return pedido;
    }

    [Theory]
    [InlineData("balcao", "web")]
    [InlineData("whatsapp", "balcao")]
    public async Task PagamentoDoBalcao_NaoEmiteQuitacaoAutomatica(string origemPedido, string origemComando)
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        pedido.Origem = origemPedido;
        var eventos = Substitute.For<EasyStock.Application.Ports.Output.Atendimento.IOperacaoEventPublisher>();
        var publicador = Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>();
        var uc = new RegistrarPagamentoPedidoUseCase(_repo, _uow,
            Substitute.For<ILogger<RegistrarPagamentoPedidoUseCase>>(), new CalculadoraInicioPrevistoPedido(_prazoQueries),
            QuitacaoPedidoTeste.Criar(_repo, publicador: publicador, eventos: eventos), SaldoComBaixaDaConta.SemEstorno(_repo));
        await uc.ExecuteAsync(new(empresaId, pedido.Id, "dinheiro", 100m, Origem: origemComando));
        pedido.TotalPago.Should().Be(100m);
        publicador.ReceivedCalls().Should().BeEmpty();
        eventos.ReceivedCalls().Should().BeEmpty();
    }

    // #3759 (checkout-pedido-3): a CR gerada do pedido nao tinha ligacao com o PedidoPagamento; baixar as duas
    // lancava a entrada duas vezes no caixa. O pagamento do pedido agora cancela a CR ainda sem baixa.
    [Theory]
    [InlineData(100, 100)]
    public async Task Pagamento_CancelaContaReceberAbertaGeradaDoPedido(decimal totalCr, decimal pago)
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        var cr = EasyStock.Domain.Entities.Financeiro.ContaReceber.Criar(empresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow);
        cr.AdicionarParcela(1, totalCr, DateTime.UtcNow.AddDays(7));
        cr.Emitir();
        var contas = Substitute.For<IContaReceberRepository>();
        contas.GetByOrigemAsync(empresaId, EasyStock.Domain.Enums.Financeiro.OrigemContaFinanceira.Pedido, pedido.Id, Arg.Any<CancellationToken>())
            .Returns(cr);
        var uc = new RegistrarPagamentoPedidoUseCase(_repo, _uow, Substitute.For<ILogger<RegistrarPagamentoPedidoUseCase>>(),
            new CalculadoraInicioPrevistoPedido(_prazoQueries), QuitacaoPedidoTeste.Criar(_repo), SaldoComBaixaDaConta.SemEstorno(_repo, contas: contas), contaReceberRepo: contas);

        await uc.ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "dinheiro", pago));

        cr.Status.Should().Be(EasyStock.Domain.Enums.Financeiro.StatusContaFinanceira.Cancelada);
        await contas.Received(1).UpdateAsync(cr, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PagamentoParcial_MantemContaReceberAbertaComOSaldoDoPedido()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        var cr = EasyStock.Domain.Entities.Financeiro.ContaReceber.Criar(empresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow);
        cr.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(7));
        cr.Emitir();
        var contas = Substitute.For<IContaReceberRepository>();
        contas.GetByOrigemAsync(empresaId, EasyStock.Domain.Enums.Financeiro.OrigemContaFinanceira.Pedido, pedido.Id, Arg.Any<CancellationToken>())
            .Returns(cr);
        var uc = new RegistrarPagamentoPedidoUseCase(_repo, _uow, Substitute.For<ILogger<RegistrarPagamentoPedidoUseCase>>(),
            new CalculadoraInicioPrevistoPedido(_prazoQueries), QuitacaoPedidoTeste.Criar(_repo), SaldoComBaixaDaConta.SemEstorno(_repo, contas: contas), contaReceberRepo: contas);

        await uc.ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "dinheiro", 30m));

        cr.Status.Should().Be(EasyStock.Domain.Enums.Financeiro.StatusContaFinanceira.Aberta);
        cr.ValorTotal.Should().Be(70m);
        cr.Parcelas.Single().Valor.Should().Be(70m);
    }

    [Fact]
    public async Task PedidoDeOutraEmpresa_NaoRecebePagamentoMesmoSeRepositorioDevolver()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        pedido.EmpresaId = Guid.NewGuid();
        (await UC().ExecuteAsync(new(empresaId, pedido.Id, "dinheiro", 100m))).Should().BeNull();
        await _repo.DidNotReceive().AddPagamentoAsync(Arg.Any<PedidoPagamento>());
    }

    [Fact]
    public async Task PagamentoManual_EmPedidoNaFila_GravaInicioPrevisto()
    {
        // #1230: a dona registra o Pix na mão num pedido da fila que ainda não tinha início previsto;
        // o pagamento vira compromisso como no Mercado Pago e o aviso de atraso passa a valer.
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        var entrega = new DateTime(2026, 10, 2, 15, 0, 0, DateTimeKind.Utc);
        pedido.AgendadoParaEm = entrega;
        _prazoQueries.ObterAsync(empresaId, pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new PrazoPreparoPedidoLeitura(null, null, [null], TempoPreparoPadraoMinutos: 60, RespiroMinutos: 40));

        await UC(comCaixa: false).ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        pedido.InicioPrevistoEm.Should().Be(entrega.AddMinutes(-100));
    }

    [Fact]
    public async Task PagamentoConfirmadoPeloProvedor_NaoRecalcula()
    {
        // #1230: o ConfirmarPagamentoPedidoUseCase já gravou o início previsto antes de chamar este use case.
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);

        await UC(comCaixa: false).ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m,
            ConfirmadoPeloProvedor: true));

        await _prazoQueries.DidNotReceiveWithAnyArgs().ObterAsync(default, default, default);
    }

    /// <summary>
    /// #1889: Pix do Mercado Pago confirmado de madrugada abria o caixa do dia com R$ 0. Às 8h o console
    /// via o caixa "aberto" e a dona não conferia o troco inicial; no dia sem expediente, o caixa ficava
    /// esquecido aberto. Dinheiro online não entra na gaveta: só a baixa manual abre o caixa.
    /// </summary>
    [Fact]
    public async Task PagamentoConfirmadoPeloProvedor_NaoAbreCaixaComSaldoZero()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());
        _caixaRepo.TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>()).Returns(true);

        await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m,
            RegistradoPorNome: "Mercado Pago", Origem: "mercadopago", PermitirExcedente: true, ConfirmadoPeloProvedor: true));

        pedido.Pagamentos.Should().ContainSingle(p => p.Valor == 100m);
        await _caixaRepo.DidNotReceiveWithAnyArgs().TryAddMovimentoAsync(default!, default);
    }

    [Fact]
    public async Task Pagamento_persiste_quando_abertura_colide_com_a_unica_ja_existente()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        _caixaRepo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId).Returns((FechamentoCaixa?)null);
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());
        // Simula a corrida perdida: outra transacao ja commitou a abertura primeiro.
        _caixaRepo.TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>()).Returns(false);

        var result = await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        result.Should().NotBeNull();
        pedido.Pagamentos.Should().ContainSingle(p => p.Valor == 100m);
        pedido.TotalPago.Should().Be(100m);
        _uow.CommitCount.Should().BeGreaterThanOrEqualTo(1, "o flush do pagamento tem que ter acontecido antes da tentativa de abertura");
    }

    [Fact]
    public async Task Pagamento_persiste_quando_abertura_falha_de_forma_inesperada()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        _caixaRepo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId).Returns((FechamentoCaixa?)null);
        // Falha inesperada ANTES mesmo de chegar no TryAddMovimentoAsync (ex.: timeout de rede).
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns<Task<IEnumerable<MovimentoCaixa>>>(_ => throw new TimeoutException("conexao instavel"));

        var result = await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "dinheiro", 100m));

        result.Should().NotBeNull();
        pedido.Pagamentos.Should().ContainSingle(p => p.Valor == 100m);
    }

    [Fact]
    public async Task Dia_da_abertura_usa_fuso_operacional_de_Brasilia_nao_dia_civil_UTC()
    {
        // Antes do fix, TentarAbrirCaixaAsync computava o dia com
        // DateOnly.FromDateTime(pagoEm) — dia civil UTC. O indice unico
        // (ix_movimentos_caixa_abertura_unica) agrupa por caixa_abertura_utc_day, que e o
        // dia OPERACIONAL de Brasilia; os dois discordam exatamente na janela 21h-24h BRT
        // (issue 951). O use case usa DateTime.UtcNow diretamente (nao ha clock injetavel),
        // entao este teste nao consegue fixar o horario do pagamento — mas verifica
        // deterministicamente que o dia passado pro repositorio e HorarioBrasil.Hoje()
        // (o dia operacional), nao um DateOnly cru derivado de UtcNow. A reproducao exata
        // da janela 21h-24h BRT com Postgres real vive no teste de integracao (fora do CI).
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        var diaOperacionalEsperado = EasyStock.Application.Common.HorarioBrasil.Hoje();

        _caixaRepo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId).Returns((FechamentoCaixa?)null);
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());
        _caixaRepo.TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>()).Returns(true);

        await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        await _caixaRepo.Received(1).GetMovimentosDoDiaAsync(empresaId, diaOperacionalEsperado, pedido.LojaId);
    }

    [Fact]
    public async Task Abertura_bem_sucedida_ainda_funciona_no_caminho_feliz()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        _caixaRepo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId).Returns((FechamentoCaixa?)null);
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());

        MovimentoCaixa? aberturaCriada = null;
        _caixaRepo.TryAddMovimentoAsync(Arg.Do<MovimentoCaixa>(m => aberturaCriada = m), Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        result.Should().NotBeNull();
        aberturaCriada.Should().NotBeNull();
        aberturaCriada!.Tipo.Should().Be("abertura");
        pedido.Pagamentos.Should().ContainSingle();
    }

    [Fact]
    public async Task Caixa_de_ontem_esquecido_aberto_impede_abertura_automatica_de_hoje()
    {
        // #1506: abrir o dia por cima deixava a sessao de ontem orfa (nunca mais fechava).
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        _caixaRepo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId).Returns((FechamentoCaixa?)null);
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());
        _caixaRepo.GetAberturaPendenteAsync(empresaId, pedido.LojaId)
            .Returns(MovimentoCaixa.Criar(empresaId, "abertura", 50m, DateTime.UtcNow.AddDays(-1), pedido.LojaId));

        var result = await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        result.Should().NotBeNull();
        pedido.Pagamentos.Should().ContainSingle();
        await _caixaRepo.DidNotReceiveWithAnyArgs().TryAddMovimentoAsync(default!, default);
    }

    // #1709-2: o caixa da empresa (sem loja) ficou aberto desde ontem; o pix de hoje de um pedido da loja não pode abrir
    // uma sessão nova da loja por cima, senão o /caixa/dia sem loja começa nela e perde o saldo e os pagamentos de ontem.
    [Fact]
    public async Task Caixa_da_empresa_aberto_desde_ontem_impede_abertura_automatica_para_pedido_com_loja()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId, Guid.NewGuid());
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), Arg.Any<Guid?>())
            .Returns(Array.Empty<MovimentoCaixa>());
        _caixaRepo.GetAberturaPendenteAsync(empresaId, null)
            .Returns(MovimentoCaixa.Criar(empresaId, "abertura", 100m, DateTime.UtcNow.AddDays(-1)));
        _caixaRepo.TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>()).Returns(true);

        await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 29.80m));

        await _caixaRepo.DidNotReceive().TryAddMovimentoAsync(
            Arg.Is<MovimentoCaixa>(m => m.Tipo == "abertura"), Arg.Any<CancellationToken>());
    }

    // #2341 (R2-API-1): o console abriu o Caixa da empresa sem loja (R$20) e o pix de um pedido da loja criou uma
    // segunda abertura "auto-pagamento" da loja com a gaveta herdada; o saldo inicial do dia somou as duas.
    [Fact]
    public async Task Caixa_da_empresa_aberto_hoje_impede_abertura_automatica_para_pedido_com_loja()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId, Guid.NewGuid());
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 20m, DateTime.UtcNow) });
        _caixaRepo.TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>()).Returns(true);

        await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 29.80m));

        pedido.Pagamentos.Should().ContainSingle();
        await _caixaRepo.DidNotReceiveWithAnyArgs().TryAddMovimentoAsync(default!, default);
    }

    // #2341, limite: a abertura de OUTRA loja não abre o Caixa desta; o pedido da loja ainda abre o seu.
    [Fact]
    public async Task Caixa_de_outra_loja_aberto_hoje_nao_impede_abertura_automatica_da_loja_do_pedido()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId, Guid.NewGuid());
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 1m, DateTime.UtcNow, Guid.NewGuid()) });
        _caixaRepo.TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>()).Returns(true);

        await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 29.80m));

        await _caixaRepo.Received(1).TryAddMovimentoAsync(
            Arg.Is<MovimentoCaixa>(m => m.Tipo == "abertura" && m.LojaId == pedido.LojaId), Arg.Any<CancellationToken>());
    }

    // #1598: o Caixa da empresa (sem loja) fechado vale para o pedido que tem loja. O pagamento
    // continua sendo gravado; só não reabre o dia com uma abertura da loja.
    [Fact]
    public async Task Dia_fechado_pela_empresa_impede_abertura_automatica_para_pedido_com_loja()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId, Guid.NewGuid());
        _caixaRepo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(FechamentoCaixa.Criar(empresaId, EasyStock.Application.Common.HorarioBrasil.Hoje(), 0, 0, 0, 0, 0));
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());
        _caixaRepo.TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>()).Returns(true);

        var result = await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        result.Should().NotBeNull();
        pedido.Pagamentos.Should().ContainSingle(p => p.Valor == 100m);
        await _caixaRepo.DidNotReceiveWithAnyArgs().TryAddMovimentoAsync(default!, default);
    }

    // #1598, direção inversa: o fechamento de uma loja não fecha o Caixa do pedido sem loja.
    [Fact]
    public async Task Dia_fechado_so_por_uma_loja_nao_impede_abertura_automatica_para_pedido_sem_loja()
    {
        var empresaId = Guid.NewGuid();
        var outraLoja = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        _caixaRepo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), outraLoja)
            .Returns(FechamentoCaixa.Criar(empresaId, EasyStock.Application.Common.HorarioBrasil.Hoje(), 0, 0, 0, 0, 0, outraLoja));
        _caixaRepo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), pedido.LojaId)
            .Returns(Array.Empty<MovimentoCaixa>());
        _caixaRepo.TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>()).Returns(true);

        await UC().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        await _caixaRepo.Received(1).TryAddMovimentoAsync(Arg.Any<MovimentoCaixa>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Sem_caixaRepo_injetado_pagamento_persiste_normalmente()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);

        var result = await UC(comCaixa: false).ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        result.Should().NotBeNull();
        pedido.Pagamentos.Should().ContainSingle();
    }

    // issue 962 (BUG-002 do QA): o guard client-side do cockpit e' sobre dado carregado --
    // uma aba stale repete o superpagamento acidental. O servidor agora rejeita overpay
    // salvo quando o CALLER sinaliza PermitirExcedente=true (Detail.cshtml, onde o aviso
    // de gorjeta/arredondamento ja existe). Preserva #607 sem reverter a permissividade.

    [Fact]
    public async Task Pagamento_acima_do_pendente_e_rejeitado_sem_a_flag()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId); // Total = 100m

        var act = () => UC(comCaixa: false).ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 150m));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        pedido.Pagamentos.Should().BeEmpty();
    }

    [Fact]
    public async Task Pagamento_acima_do_pendente_e_aceito_com_a_flag()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId); // Total = 100m

        var result = await UC(comCaixa: false).ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 150m, PermitirExcedente: true));

        result.Should().NotBeNull();
        pedido.TotalPago.Should().Be(150m);
    }

    [Fact]
    public async Task Pagamento_exatamente_igual_ao_pendente_nao_e_bloqueado_mesmo_sem_a_flag()
    {
        // Fronteira: valor == pendente nao e excedente, entao nao deveria exigir a flag.
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId); // Total = 100m

        var result = await UC(comCaixa: false).ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        result.Should().NotBeNull();
        pedido.TotalPago.Should().Be(100m);
    }

    [Fact]
    public async Task Segundo_pagamento_em_pedido_ja_quitado_e_rejeitado_sem_a_flag()
    {
        // Reproduz o cenario exato do QA: pedido "Thatiane" (R$299,40) ja quitado recebe
        // uma segunda tentativa de pagamento pelo cockpit (sem a flag) -- deve ser
        // rejeitada, fechando o vetor de aba stale que o Include (#959) sozinho nao cobre.
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);
        pedido.Itens.Clear();
        pedido.Itens.Add(new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Item",
            Quantidade = 1, PrecoUnitario = 299.40m, Subtotal = 299.40m, CriadoEm = DateTime.UtcNow
        });
        pedido.RecalcularTotal();
        pedido.Pagamentos.Add(new PedidoPagamento
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = 299.40m, PagoEm = DateTime.UtcNow
        });

        var act = () => UC(comCaixa: false).ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 299.40m));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        pedido.Pagamentos.Should().ContainSingle("o segundo pagamento nao pode ter sido persistido");
    }

    // #4169: o cliente paga pelo link, ou um colega registra, com o formulário aberto. O valor digitado era da conta
    // antiga: a tela manda quanto faltava quando abriu, e o servidor só grava se ainda falta o mesmo.
    private Pedido PedidoDe100Com(Guid empresaId, decimal jaPago)
    {
        var pedido = NovoPedidoOperacional(empresaId);
        pedido.Pagamentos.Add(new PedidoPagamento
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = jaPago, PagoEm = DateTime.UtcNow
        });
        return pedido;
    }

    [Theory]
    [InlineData(40, CobrancaPedidoConflitoException.PendenteMudou, 60)]
    [InlineData(100, CobrancaPedidoConflitoException.PedidoJaPago, 0)]
    [InlineData(120, CobrancaPedidoConflitoException.PedidoJaPago, 0)] // pago a mais: falta zero, nunca menos.
    public async Task Saldo_visto_diferente_do_atual_nao_grava_e_devolve_quanto_falta(decimal jaPago, string codigo, decimal falta)
    {
        var empresaId = Guid.NewGuid();
        var pedido = PedidoDe100Com(empresaId, jaPago);

        var act = () => UC(comCaixa: false).ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 40m, AReceberVisto: 100m));

        var recusa = (await act.Should().ThrowAsync<CobrancaPedidoConflitoException>()).Which;
        recusa.Codigo.Should().Be(codigo);
        recusa.AReceber.Should().Be(falta);
        pedido.Pagamentos.Should().ContainSingle("o registro que viu a conta antiga nao entra");
    }

    [Theory]
    [InlineData(null)] // Pedidos, Entregas e o app nao mandam: o parcial segue entrando como antes.
    [InlineData("60")]
    [InlineData("60.000000000000007")] // numero do navegador: a comparacao e em centavos.
    public async Task Saldo_visto_ausente_ou_igual_ao_atual_grava(string? visto)
    {
        var empresaId = Guid.NewGuid();
        var pedido = PedidoDe100Com(empresaId, 40m);

        await UC(comCaixa: false).ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 40m,
            AReceberVisto: visto is null ? null : decimal.Parse(visto, System.Globalization.CultureInfo.InvariantCulture)));

        pedido.TotalPago.Should().Be(80m);
    }

    [Fact]
    public async Task Saldo_visto_nao_barra_o_dinheiro_que_o_provedor_ja_recebeu()
    {
        var empresaId = Guid.NewGuid();
        var pedido = PedidoDe100Com(empresaId, 40m);

        await UC(comCaixa: false).ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 60m,
            Referencia: "mp:1", ConfirmadoPeloProvedor: true, AReceberVisto: 100m));

        pedido.TotalPago.Should().Be(100m);
    }

    [Fact]
    public async Task Repeticao_do_registro_que_entrou_devolve_o_recibo_mesmo_com_o_saldo_visto_antigo()
    {
        // #4136: o reenvio leva o mesmo corpo, e o saldo que ele viu ja mudou por causa dele mesmo.
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId); // Total = 100m
        var envio = new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 40m, AReceberVisto: 100m);
        var entrou = await UC(comCaixa: false).ExecuteAsync(envio);

        var repetido = await UC(comCaixa: false).ExecuteAsync(envio, recuperarRecibo: _ => Task.FromResult(entrou));

        repetido.Should().BeSameAs(entrou);
        pedido.Pagamentos.Should().ContainSingle();
    }

    [Fact]
    public async Task Nao_reexecuta_o_retry_padrao_com_guid_novo_por_tentativa()
    {
        // #952: use cases com Guid.NewGuid() fresco nao podem usar ExecuteInTransactionAsync
        // COM retry (reexecutar duplicaria). Este teste documenta que o use case usa
        // ExecuteInTransactionSemRetryAsync — FakeUnitOfWork invoca o lambda exatamente uma
        // vez para ambos os metodos, entao o teste real de nao-duplicacao sob retry vive na
        // integracao (fora do CI); aqui travamos que o pagamento so e adicionado 1x por chamada.
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId);

        await UC(comCaixa: false).ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 100m));

        pedido.Pagamentos.Should().HaveCount(1);
    }

    // issue 1029: o PedidoResult devolvido por ExecuteAsync E o corpo da resposta HTTP —
    // Api/PedidosController.AddPagamento faz DataOk(result), e o cockpit chega ate ele via
    // Web/PedidosService.PagarAsync, devolvendo PedidoRowDto (que carrega TotalPago e deriva
    // Excedente) direto pra UI. Todo teste deste arquivo afirmava sobre o AGREGADO
    // (pedido.Pagamentos / pedido.TotalPago); nenhum sobre o TotalPago da RESPOSTA.
    //
    // Isso importa porque o modo de falhar mais provavel aqui e o DUPLO: reintroduzir um
    // pedido.Pagamentos.Add(pag) no use case "para a resposta refletir o pagamento" parece
    // inofensivo, mas soma em cima do fixup do EF e dobra o TotalPago. Foi exatamente o que
    // aconteceu ao tentar consertar esta issue: o CI mediu 160 para um pagamento de 80
    // (PedidoVendaCaixaIntegrationTests, linha 154). Essa guarda de integracao existe, mas
    // exige Postgres e so roda no CI. Os dois testes abaixo a trazem pro nivel unitario.

    [Fact]
    public async Task Resposta_devolve_TotalPago_ja_incluindo_o_pagamento_recem_registrado()
    {
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId); // Total = 100m

        var result = await UC(comCaixa: false).ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 40m));

        result.Should().NotBeNull();
        result!.TotalPago.Should().Be(40m,
            "a resposta tem que refletir o pagamento recem-registrado, nao o estado anterior a ele");
    }

    [Fact]
    public async Task Resposta_acumula_o_novo_pagamento_sobre_os_ja_existentes()
    {
        // Complementa o teste acima: garante que a resposta SOMA ao que ja havia, em vez de
        // devolver apenas o valor recem-pago (que passaria no teste anterior por coincidencia).
        var empresaId = Guid.NewGuid();
        var pedido = NovoPedidoOperacional(empresaId); // Total = 100m
        pedido.Pagamentos.Add(new PedidoPagamento
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "dinheiro", Valor = 60m, PagoEm = DateTime.UtcNow
        });

        var result = await UC(comCaixa: false).ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 40m));

        result.Should().NotBeNull();
        result!.TotalPago.Should().Be(100m,
            "60 ja pagos + 40 recem-pagos: a resposta acumula, nao substitui");
    }
}
