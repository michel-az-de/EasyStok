using NSubstitute.ExceptionExtensions;
using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Storefront.Aprovacao;
using EasyStock.Application.UseCases.Storefront.Aprovacao.Exceptions;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Storefront.Aprovacao;

/// <summary>
/// Testes unitários do <see cref="RecusarPedidoStorefrontUseCase"/> (TASK-EZ-APROVAR-001, #1289).
///
/// <para>Cobertura:</para>
/// <list type="bullet">
///   <item>Happy path com cada <see cref="MotivoRecusa"/> — Cancelado.</item>
///   <item>#1289: pedido pago estorna na hora (chave idempotente), cobrança Estornada, vaga liberada,
///     <c>pedido.mudou_status</c> no outbox e aviso na conversa; nenhum evento sem handler.</item>
///   <item>Estorno recusado → <see cref="EstornoAutomaticoFalhouException"/> e o pedido não muda.</item>
///   <item>Tenant mismatch → <see cref="PedidoNaoEncontradoException"/>.</item>
///   <item>Status mismatch → <see cref="PedidoJaResolvidoException"/>.</item>
///   <item>MensagemCliente excedendo 280 chars → ArgumentException (422 no controller).</item>
///   <item>MotivoRecusa fora do enum (cast int) → ArgumentOutOfRangeException.</item>
///   <item>SELECT FOR UPDATE — uso dentro de transação.</item>
/// </list>
/// </summary>
public class RecusarPedidoStorefrontUseCaseTests
{
    private static readonly Guid EmpresaId = Guid.NewGuid();
    private static readonly Guid PedidoId = Guid.NewGuid();
    private static readonly Guid UsuarioId = Guid.NewGuid();
    private const string UsuarioNome = "Baba Maria";

    private sealed class Sut
    {
        public required RecusarPedidoStorefrontUseCase UseCase { get; init; }
        public required IPedidoStorefrontRepository PedidoRepo { get; init; }
        public required IPublicadorEventoIntegracao Publicador { get; init; }
        public required IUnitOfWork UnitOfWork { get; init; }
        public required IEstornoPedidoGateway Estorno { get; init; }
        public required IVagaOcupadaRepository VagaRepo { get; init; }
        public required IConversaRepository ConversaRepo { get; init; }
        public required List<CobrancaPedido> Cobrancas { get; init; }
        public required IOperacaoEventPublisher Operacao { get; init; }
        public required ICreditoClienteComandaRepository Creditos { get; init; }
        public required IContaReceberRepository ContaReceber { get; init; }
        public required IPedidoRepository PedidoDominioRepo { get; init; }
        public required INotificadorService Notificador { get; init; }

        /// <summary>#4106: os passos "enfileirar", "gravar" e "transacao" (o commit dela), na ordem.</summary>
        public List<string> RegistrarGravacoes(bool alertaNaoGrava = false)
        {
            var passos = new List<string>();
            var alertaPendente = false;
            UnitOfWork.ExecuteInTransactionAsync(
                    Arg.Any<Func<CancellationToken, Task<RecusarPedidoStorefrontResult>>>(), Arg.Any<CancellationToken>())
                .Returns(async c =>
                {
                    var r = await c.Arg<Func<CancellationToken, Task<RecusarPedidoStorefrontResult>>>()(c.Arg<CancellationToken>());
                    passos.Add("transacao");
                    alertaPendente = false;
                    return r;
                });
            Notificador.When(n => n.EnfileirarEventoAsync(Arg.Any<TipoEventoNotificacao>(), Arg.Any<Guid>(), Arg.Any<string>(),
                    Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()))
                .Do(_ => { passos.Add("enfileirar"); alertaPendente = true; });
            UnitOfWork.When(u => u.CommitAsync()).Do(_ =>
            {
                if (alertaNaoGrava && alertaPendente) throw new InvalidOperationException("gravação recusada pelo banco");
                passos.Add("gravar");
            });
            return passos;
        }

        public Task EquipeChamada(int vezes, string trecho = "") =>
            Notificador.Received(vezes).EnfileirarEventoAsync(TipoEventoNotificacao.AvisoEquipeProblemaPagamento, EmpresaId,
                Arg.Is<string>(p => p.Contains(trecho)), PedidoId, Arg.Any<CancellationToken>(), $"aviso-equipe-pagamento:recusa:{PedidoId:N}");

        /// <summary>Cobrança do Mercado Pago já paga (pedido RequerAprovacao pago, aguardando a dona).</summary>
        public CobrancaPedido AdicionarCobrancaPaga(string pagamentoId, decimal valor = 120m, Guid? conversaId = null)
        {
            var agora = DateTime.UtcNow;
            var c = CobrancaPedido.CriarOnline(EmpresaId, PedidoId, valor, $"pref-{pagamentoId}",
                $"https://mp.test/{pagamentoId}", agora.AddMinutes(30), 1, agora.AddMinutes(-5), conversaId);
            c.MarcarPaga(pagamentoId, valor, "pix", agora.AddMinutes(-4));
            Cobrancas.Add(c);
            return c;
        }
    }

    private static Sut BuildSut(Pedido? pedidoStub = null, IEfiPixService? pix = null, ICanalMensageria? canal = null)
    {
        var pedidoRepo = Substitute.For<IPedidoStorefrontRepository>();
        pedidoRepo.GetForUpdateAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(pedidoStub);

        var publicador = Substitute.For<IPublicadorEventoIntegracao>();
        var uow = Substitute.For<IUnitOfWork>();
        uow.ExecuteInTransactionAsync(
                Arg.Any<Func<CancellationToken, Task<RecusarPedidoStorefrontResult>>>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var action = callInfo.Arg<Func<CancellationToken, Task<RecusarPedidoStorefrontResult>>>();
                return action(callInfo.Arg<CancellationToken>());
            });

        var estorno = Substitute.For<IEstornoPedidoGateway>();
        estorno.EstornarAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(EstornoPedidoResult.Ok("estorno-1"));
        var vagaRepo = Substitute.For<IVagaOcupadaRepository>();
        var conversaRepo = Substitute.For<IConversaRepository>();
        var cobrancas = new List<CobrancaPedido>();
        var cobrancaRepo = Substitute.For<ICobrancaPedidoRepository>();
        cobrancaRepo.ListarDoPedidoAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(_ => cobrancas.ToList());

        var aviso = new AvisoCobrancaConversa(conversaRepo, new ResolvedorCanal(canal is null ? [] : [canal]), uow,
            NullLogger<AvisoCobrancaConversa>.Instance);

        var operacao = Substitute.For<IOperacaoEventPublisher>();
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        var contaReceber = Substitute.For<IContaReceberRepository>();
        var pedidoDominioRepo = Substitute.For<IPedidoRepository>();
        var saldos = new SaldoFinanceiroPedido(pedidoDominioRepo, Substitute.For<IEstornoOnlineRepository>(), creditos, Substitute.For<IContaReceberRepository>());
        var efeitos = new EfeitosCancelamentoPedido(contaReceber, vagaRepo, NullLogger<EfeitosCancelamentoPedido>.Instance, saldos, creditos);
        var notificador = Substitute.For<INotificadorService>();
        var useCase = new RecusarPedidoStorefrontUseCase(
            pedidoRepo, cobrancaRepo, estorno, efeitos, aviso, publicador, uow,
            NullLogger<RecusarPedidoStorefrontUseCase>.Instance, operacao, saldos,
            remocaoPix: pix is null ? null : new Lazy<EasyStock.Application.UseCases.Financeiro.Pagamentos.RemocaoCobrancaPix>(() => RemocaoCobrancaPixTeste.Criar(pix)),
            notificador: notificador);
        return new Sut
        {
            UseCase = useCase,
            Notificador = notificador,
            PedidoRepo = pedidoRepo,
            Publicador = publicador,
            UnitOfWork = uow,
            Estorno = estorno,
            VagaRepo = vagaRepo,
            ConversaRepo = conversaRepo,
            Cobrancas = cobrancas,
            Operacao = operacao,
            Creditos = creditos,
            ContaReceber = contaReceber,
            PedidoDominioRepo = pedidoDominioRepo,
        };
    }

    private static Pedido PedidoAguardandoAprovacaoBaba(Guid? empresaId = null) => new()
    {
        Id = PedidoId,
        EmpresaId = empresaId ?? EmpresaId,
        ClienteId = Guid.NewGuid(),
        ClienteNome = "Cliente Teste",
        ClienteTelefone = "11999990000",
        Status = StatusPedidoMapper.AguardandoAprovacaoBaba,
        Total = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(120m),
        Origem = "storefront",
        CriadoEm = DateTime.UtcNow,
        AlteradoEm = DateTime.UtcNow,
    };

    private static RecusarPedidoStorefrontInput InputValido(
        Guid? empresaId = null,
        MotivoRecusa motivo = MotivoRecusa.EstoqueInsuficiente,
        string? mensagem = "Item esgotou. Posso te oferecer outra opção?",
        NivelAcesso nivel = NivelAcesso.Operador) =>
        new(
            PedidoId: PedidoId,
            EmpresaId: empresaId ?? EmpresaId,
            UsuarioId: UsuarioId,
            Motivo: motivo,
            MensagemCliente: mensagem,
            UsuarioNome: UsuarioNome,
            NivelSolicitante: nivel);

    // ── Happy path ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(MotivoRecusa.EstoqueInsuficiente, "estoque_insuficiente")]
    [InlineData(MotivoRecusa.Operacional, "operacional")]
    [InlineData(MotivoRecusa.Outro, "outro")]
    public async Task Recusar_pedido_AguardandoAprovacaoBaba_com_motivo_valido_retorna_Cancelado(
        MotivoRecusa motivo, string motivoCanonical)
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);

        var result = await sut.UseCase.ExecuteAsync(InputValido(motivo: motivo));

        result.Status.Should().Be(StatusPedidoMapper.Cancelado);
        result.Motivo.Should().Be(motivoCanonical);
        result.VagaLiberada.Should().BeTrue();

        pedido.Status.Should().Be(StatusPedidoMapper.Cancelado);
        pedido.CanceladoEm.Should().NotBeNull();
        pedido.RecusadoEm.Should().NotBeNull();
        pedido.RecusadoPorUsuarioId.Should().Be(UsuarioId);
        pedido.MotivoRecusa.Should().Be(motivoCanonical);
    }

    // ── #4031: conta a receber recebida em parte ────────────────────────────

    [Fact]
    public async Task Recusar_com_conta_recebida_em_parte_fecha_no_recebido_e_remove_o_pix_na_efi_depois_do_commit()
    {
        const string txid = "txid-do-resto";
        var pedido = PedidoAguardandoAprovacaoBaba();
        var pix = Substitute.For<IEfiPixService>();
        var sut = BuildSut(pedido, pix);
        var conta = ContaReceber.Criar(EmpresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: PedidoId);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(5));
        conta.Emitir();
        parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(EmpresaId, TipoLadoFinanceiro.Receber, 40m, "pix", DateTime.UtcNow), DateTime.UtcNow);
        parcela.AssociarPix(txid, "copia", "qr", DateTime.UtcNow.AddHours(1));
        sut.ContaReceber.GetByOrigemAsync(EmpresaId, OrigemContaFinanceira.Pedido, PedidoId, Arg.Any<CancellationToken>()).Returns(conta);
        List<string> ordem = [];
        var executar = sut.UnitOfWork;
        executar.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task<RecusarPedidoStorefrontResult>>>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                var r = await ci.Arg<Func<CancellationToken, Task<RecusarPedidoStorefrontResult>>>()(ci.Arg<CancellationToken>());
                ordem.Add("tx");
                return r;
            });
        pix.ConsultarCobrancaAsync(txid, Arg.Any<CancellationToken>())
            .Returns(_ => { ordem.Add("efi"); return Task.FromResult(new EfiCobrancaStatusResult(txid, EfiCobrancaStatus.Ativa)); });

        var result = await sut.UseCase.ExecuteAsync(InputValido());

        result.Avisos.Should().NotBeNull();
        parcela.Status.Should().Be(StatusParcela.Paga);
        parcela.Valor.Should().Be(40m);
        conta.Status.Should().Be(StatusContaFinanceira.Paga);
        parcela.EfiTxid.Should().BeNull();
        await pix.Received(1).CancelarCobrancaAsync(txid, Arg.Any<CancellationToken>());
        ordem.Should().Equal("tx", "efi");
        // #4032 (F): a cozinha é avisada antes de a Efí ser chamada; Efí lenta não atrasa o card.
        Received.InOrder(() =>
        {
            sut.Operacao.PublicarAsync(EventosOperacao.PedidoMudouStatus, EmpresaId, Arg.Any<PedidoMudouStatusOperacao>(), Arg.Any<CancellationToken>());
            pix.ConsultarCobrancaAsync(txid, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Falha_da_efi_ao_remover_o_pix_nao_derruba_a_recusa()
    {
        const string txid = "txid-efi-fora";
        var pix = Substitute.For<IEfiPixService>();
        pix.ConsultarCobrancaAsync(txid, Arg.Any<CancellationToken>())
            .Returns<Task<EfiCobrancaStatusResult>>(_ => throw new HttpRequestException("Efí fora"));
        var sut = BuildSut(PedidoAguardandoAprovacaoBaba(), pix);
        var conta = ContaReceber.Criar(EmpresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: PedidoId);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(5));
        conta.Emitir();
        parcela.AssociarPix(txid, "copia", "qr", DateTime.UtcNow.AddHours(1));
        sut.ContaReceber.GetByOrigemAsync(EmpresaId, OrigemContaFinanceira.Pedido, PedidoId, Arg.Any<CancellationToken>()).Returns(conta);

        var result = await sut.UseCase.ExecuteAsync(InputValido());

        result.Status.Should().Be(StatusPedidoMapper.Cancelado);
        await sut.Operacao.Received(1).PublicarAsync(EventosOperacao.PedidoMudouStatus, EmpresaId,
            Arg.Any<PedidoMudouStatusOperacao>(), Arg.Any<CancellationToken>());
        await pix.Received(1).ConsultarCobrancaAsync(txid, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Aviso_cancelado_nao_impede_a_remocao_do_pix_na_efi()
    {
        const string txid = "txid-aba-fechada";
        var pix = Substitute.For<IEfiPixService>();
        pix.ConsultarCobrancaAsync(txid, Arg.Any<CancellationToken>())
            .Returns(new EfiCobrancaStatusResult(txid, EfiCobrancaStatus.Ativa));
        var sut = BuildSut(PedidoAguardandoAprovacaoBaba(), pix);
        var conta = ContaReceber.Criar(EmpresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: PedidoId);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(5));
        conta.Emitir();
        parcela.AssociarPix(txid, "copia", "qr", DateTime.UtcNow.AddHours(1));
        sut.ContaReceber.GetByOrigemAsync(EmpresaId, OrigemContaFinanceira.Pedido, PedidoId, Arg.Any<CancellationToken>()).Returns(conta);
        sut.AdicionarCobrancaPaga("pay-1", conversaId: Guid.NewGuid());
        sut.ConversaRepo.ObterPorIdAsync(EmpresaId, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        await FluentActions.Invoking(() => sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente)))
            .Should().ThrowAsync<OperationCanceledException>();

        await pix.Received(1).CancelarCobrancaAsync(txid, Arg.Any<CancellationToken>());
    }

    // ── #1289: recusa de pedido já pago ────────────────────────────────────

    [Fact]
    public async Task Recusar_pedido_pago_estorna_o_pagamento_com_chave_idempotente()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        var cobranca = sut.AdicionarCobrancaPaga("pay-1");

        var result = await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.Estorno.Received(1).EstornarAsync("pay-1", 120m, $"recusa-{PedidoId}-pay-1", Arg.Any<CancellationToken>());
        cobranca.Status.Should().Be(StatusCobrancaPedido.Estornada);
        cobranca.Motivo.Should().Contain("recusa").And.Contain("pay-1").And.Contain("estorno-1");
        result.Refund.Enfileirado.Should().BeTrue("o estorno foi aceito pelo gateway");
    }

    [Fact]
    public async Task Recusar_pedido_sem_pagamento_nao_estorna()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);

        var result = await sut.UseCase.ExecuteAsync(InputValido());

        await sut.Estorno.DidNotReceive().EstornarAsync(
            Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        result.Refund.Enfileirado.Should().BeFalse("não havia pagamento a devolver");
    }

    [Fact]
    public async Task Recusar_estorno_recusado_lanca_e_nao_cancela_o_pedido()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        var cobranca = sut.AdicionarCobrancaPaga("pay-1");
        sut.Estorno.EstornarAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(EstornoPedidoResult.Falha("estorno_recusado"));

        var act = async () => await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await act.Should().ThrowAsync<EstornoAutomaticoFalhouException>();
        pedido.Status.Should().Be(StatusPedidoMapper.AguardandoAprovacaoBaba, "sem estorno a dona decide de novo");
        cobranca.Status.Should().Be(StatusCobrancaPedido.Paga);
        await sut.PedidoRepo.DidNotReceive().UpdateAsync(Arg.Any<Pedido>(), Arg.Any<CancellationToken>());
        await sut.VagaRepo.DidNotReceive().LiberarPorPedidoAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Recusar_libera_a_vaga_na_mesma_transacao()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);

        await sut.UseCase.ExecuteAsync(InputValido(motivo: MotivoRecusa.Operacional));

        await sut.VagaRepo.Received(1).LiberarPorPedidoAsync(Arg.Any<Guid>(), 
            PedidoId, Arg.Is<string>(m => m.Contains("recusado_baba") && m.Contains("operacional")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Recusar_publica_mudou_status_e_nenhum_evento_sem_handler()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);

        await sut.UseCase.ExecuteAsync(InputValido());

        await sut.Publicador.Received(1).PublicarAsync(
            EmpresaId, "pedido.mudou_status", "pedido", PedidoId,
            Arg.Is<PedidoMudouStatusEvent>(e =>
                e.StatusAntigo == StatusPedidoMapper.AguardandoAprovacaoBaba
                && e.StatusNovo == StatusPedidoMapper.Cancelado
                && e.UsuarioId == UsuarioId),
            Arg.Any<int>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
        sut.Publicador.ReceivedCalls()
            .Select(c => c.GetArguments()[1] as string)
            .Should().OnlyContain(tipo => tipo == "pedido.mudou_status",
                "storefront.pedido.cancelado, storefront.pagamento.estorno_solicitado e " +
                "storefront.pedido.recusado_notificar_cliente não têm handler e ficariam no outbox para sempre");
    }

    [Fact]
    public async Task Recusar_pedido_pago_avisa_o_cliente_na_conversa_da_cobranca()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        var conversaId = Guid.NewGuid();
        sut.AdicionarCobrancaPaga("pay-1", conversaId: conversaId);

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.ConversaRepo.Received(1).ObterPorIdAsync(EmpresaId, conversaId, Arg.Any<CancellationToken>());
    }

    /// <summary>#4072: dinheiro devolvido sempre é avisado, mesmo com a conversa já encerrada.</summary>
    [Fact]
    public async Task Recusar_pedido_pago_avisa_o_cliente_com_a_conversa_encerrada()
    {
        var conversa = EasyStock.Domain.Entities.Atendimento.Conversa.Abrir(EmpresaId, "5511999990001", DateTime.UtcNow.AddHours(-2));
        conversa.RegistrarEntrada(DateTime.UtcNow.AddHours(-2));
        conversa.Encerrar(DateTime.UtcNow.AddHours(-1));
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(conversa.Canal);
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.recusa");
        var sut = BuildSut(PedidoAguardandoAprovacaoBaba(), canal: canal);
        sut.ConversaRepo.ObterPorIdAsync(EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        sut.AdicionarCobrancaPaga("pay-1", conversaId: conversa.Id);

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await canal.Received(1).EnviarTextoAsync(conversa.ContatoIdExterno, Arg.Is<string>(t => t.Contains("devolvemos")), Arg.Any<CancellationToken>());
    }

    /// <summary>#4072: a dona recusa e fecha a aba; o dinheiro já voltou, então o cliente também é avisado.</summary>
    [Fact]
    public async Task Recusar_pedido_pago_avisa_o_cliente_mesmo_com_a_aba_fechada_depois_do_commit()
    {
        using var aba = new CancellationTokenSource();
        var conversa = EasyStock.Domain.Entities.Atendimento.Conversa.Abrir(EmpresaId, "5511999990001", DateTime.UtcNow.AddHours(-2));
        conversa.RegistrarEntrada(DateTime.UtcNow.AddHours(-2));
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(conversa.Canal);
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<CancellationToken>().IsCancellationRequested ? Task.FromCanceled<string>(c.Arg<CancellationToken>()) : Task.FromResult("wamid.recusa"));
        var sut = BuildSut(PedidoAguardandoAprovacaoBaba(), canal: canal);
        sut.ConversaRepo.ObterPorIdAsync(EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        sut.AdicionarCobrancaPaga("pay-1", conversaId: conversa.Id);
        sut.Operacao.PublicarAsync(default!, default, default!, default).ReturnsForAnyArgs(c =>
        {
            aba.Cancel();
            return c.Arg<CancellationToken>().IsCancellationRequested ? Task.FromCanceled(c.Arg<CancellationToken>()) : Task.CompletedTask;
        });

        var resultado = await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente), aba.Token);

        resultado.NotificacaoCliente.Enfileirada.Should().BeTrue();
    }

    // ── #4106: valor devolvido sem aviso confirmado ao cliente chama a equipe ──

    private static EasyStock.Domain.Entities.Atendimento.Conversa ConversaAberta(Sut sut, EasyStock.Domain.Entities.Atendimento.Conversa? conversa = null)
    {
        conversa ??= ConversaRecente();
        sut.ConversaRepo.ObterPorIdAsync(EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        return conversa;
    }

    private static EasyStock.Domain.Entities.Atendimento.Conversa ConversaRecente()
    {
        var conversa = EasyStock.Domain.Entities.Atendimento.Conversa.Abrir(EmpresaId, "5511999990001", DateTime.UtcNow.AddHours(-2));
        conversa.RegistrarEntrada(DateTime.UtcNow.AddHours(-2));
        return conversa;
    }

    private static Sut RecusaPagaDaMarina(ICanalMensageria? canal = null)
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        pedido.ClienteNome = "Marina Souza";
        return BuildSut(pedido, canal: canal);
    }

    [Fact]
    public async Task Recusar_pedido_pago_com_o_aviso_que_nao_sai_chama_a_equipe_depois_do_commit()
    {
        var sut = RecusaPagaDaMarina(); // sem canal: o aviso não sai
        sut.AdicionarCobrancaPaga("pay-1", conversaId: ConversaAberta(sut).Id);
        var passos = sut.RegistrarGravacoes();

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.EquipeChamada(1, "\"cliente\":\"Marina\"");
        passos.First().Should().Be("transacao");
        passos.TakeLast(2).Should().Equal("enfileirar", "gravar");
    }

    [Fact]
    public async Task Recusar_pedido_pago_sem_conversa_chama_a_equipe_dentro_da_transacao()
    {
        var sut = RecusaPagaDaMarina();
        sut.AdicionarCobrancaPaga("pay-1");
        var passos = sut.RegistrarGravacoes();

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.EquipeChamada(1, "o pedido foi recusado");
        passos.Should().ContainInOrder("enfileirar", "transacao").And.NotContain("gravar");
    }

    [Fact]
    public async Task Recusar_pedido_pago_com_o_alerta_que_nao_grava_ainda_recusa()
    {
        var sut = RecusaPagaDaMarina();
        sut.AdicionarCobrancaPaga("pay-1", conversaId: ConversaAberta(sut).Id);
        sut.RegistrarGravacoes(alertaNaoGrava: true);

        var resultado = await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        resultado.Status.Should().Be(StatusPedidoMapper.Cancelado);
    }

    [Theory]
    [InlineData(true)]  // o aviso saiu
    [InlineData(false)] // não há valor devolvido
    public async Task Recusar_sem_aviso_pendente_nao_chama_a_equipe(bool pago)
    {
        var conversa = ConversaRecente();
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(conversa.Canal);
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.recusa");
        var sut = RecusaPagaDaMarina(canal);
        if (pago) sut.AdicionarCobrancaPaga("pay-1", conversaId: ConversaAberta(sut, conversa).Id);

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.Notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default, default);
    }

    [Fact]
    public async Task Recusar_chama_GetForUpdateAsync_dentro_de_transacao()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);

        await sut.UseCase.ExecuteAsync(InputValido());

        await sut.PedidoRepo.Received(1).GetForUpdateAsync(EmpresaId, PedidoId, Arg.Any<CancellationToken>());
    }

    // #1265-8: a recusa cancela o pedido; a operação move o card sem recarregar, depois do commit.
    [Fact]
    public async Task Recusar_publica_pedido_mudou_status_na_operacao_depois_do_commit()
    {
        var sut = BuildSut(PedidoAguardandoAprovacaoBaba());

        await sut.UseCase.ExecuteAsync(InputValido());

        await sut.Operacao.Received(1).PublicarAsync(EventosOperacao.PedidoMudouStatus, EmpresaId,
            Arg.Is<PedidoMudouStatusOperacao>(e => e.PedidoId == PedidoId
                && e.StatusAntigo == StatusPedidoMapper.AguardandoAprovacaoBaba && e.StatusNovo == StatusPedidoMapper.Cancelado),
            Arg.Any<CancellationToken>());
        Received.InOrder(() =>
        {
            sut.UnitOfWork.ExecuteInTransactionAsync(
                Arg.Any<Func<CancellationToken, Task<RecusarPedidoStorefrontResult>>>(), Arg.Any<CancellationToken>());
            sut.Operacao.PublicarAsync(EventosOperacao.PedidoMudouStatus, EmpresaId, Arg.Any<object>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Recusar_salva_PedidoEvento_audit_trail_com_motivo_e_mensagem()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);

        await sut.UseCase.ExecuteAsync(InputValido(mensagem: "Esgotou"));

        await sut.PedidoRepo.Received(1).AddEventoAsync(
            Arg.Is<PedidoEvento>(e =>
                e.PedidoId == PedidoId
                && e.Tipo == "recusado_storefront"
                && e.StatusAntigo == StatusPedidoMapper.AguardandoAprovacaoBaba
                && e.StatusNovo == StatusPedidoMapper.Cancelado
                && e.UsuarioId == UsuarioId
                && e.Detalhes!.Contains("Esgotou")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Recusar_mensagem_cliente_nula_omite_mensagem_no_audit_trail()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);

        await sut.UseCase.ExecuteAsync(InputValido(mensagem: null));

        await sut.PedidoRepo.Received(1).AddEventoAsync(
            Arg.Is<PedidoEvento>(e => e.Detalhes == "estoque_insuficiente"),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Operador_nao_recusa_com_pagamento_online_ou_manual_parcial(bool online)
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        if (online) sut.AdicionarCobrancaPaga("pay-parcial", 10m);
        else pedido.Pagamentos.Add(new PedidoPagamento { Valor = 10m, Metodo = "dinheiro" });

        await FluentActions.Invoking(() => sut.UseCase.ExecuteAsync(InputValido()))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        pedido.Status.Should().Be(StatusPedidoMapper.AguardandoAprovacaoBaba);
        await sut.Estorno.DidNotReceiveWithAnyArgs().EstornarAsync(default!, default, default!, default);
        await sut.PedidoRepo.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
        await sut.Publicador.DidNotReceiveWithAnyArgs().PublicarAsync(default, default!, default!, default, default(object)!, default, default, default, default);
    }

    [Fact]
    public async Task Operador_nao_recusa_pedido_pago_so_com_cupom()
    {
        // #3611: a recusa segue a regra do cancelamento; o cupom aplicado conta como pagamento (está no alocado).
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        sut.Creditos.TotaisDoPedidoAsync(EmpresaId, PedidoId, Arg.Any<CancellationToken>()).Returns((0m, 20m));

        await FluentActions.Invoking(() => sut.UseCase.ExecuteAsync(InputValido()))
            .Should().ThrowAsync<UnauthorizedAccessException>();

        pedido.Status.Should().Be(StatusPedidoMapper.AguardandoAprovacaoBaba);
    }

    // ── PEDIDO-02 (banca 23/10): a recusa aplica os mesmos efeitos do cancelamento ──────

    [Fact]
    public async Task Recusar_devolve_o_cupom_usado_e_cancela_a_conta_a_receber()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        pedido.Pagamentos.Add(new PedidoPagamento { Valor = 80m, Metodo = "dinheiro" });
        var sut = BuildSut(pedido);
        sut.Creditos.TotaisDoPedidoAsync(EmpresaId, PedidoId, Arg.Any<CancellationToken>()).Returns((0m, 20m));

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.Creditos.Received(1).AddAsync(
            Arg.Is<CreditoClienteComanda>(c => c.Valor == 20m && c.ClienteId == pedido.ClienteId && c.OperacaoId == PedidoId),
            Arg.Any<CancellationToken>());
        await sut.ContaReceber.Received(1).GetByOrigemAsync(EmpresaId, OrigemContaFinanceira.Pedido, PedidoId);
    }

    [Fact]
    public async Task Recusar_com_conta_paga_devolve_e_grava_o_aviso_do_valor_recebido()
    {
        // #3800: a recusa em Entregas mostra o mesmo aviso do cancelamento e o grava na trilha.
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        var conta = ContaReceber.Criar(EmpresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: PedidoId);
        var parcela = conta.AdicionarParcela(1, 45m, DateTime.UtcNow.AddDays(5));
        conta.Emitir();
        parcela.RegistrarPagamento(
            PagamentoParcela.CriarConfirmado(EmpresaId, TipoLadoFinanceiro.Receber, 45m, "pix", DateTime.UtcNow), DateTime.UtcNow);
        conta.AtualizarStatusPorParcelas();
        sut.ContaReceber.GetByOrigemAsync(EmpresaId, OrigemContaFinanceira.Pedido, PedidoId).Returns(conta);

        var r = await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        var valor = 45m.ToString("C", Cultura.PtBr);
        r.Avisos.Should().ContainSingle().Which.Should().Contain(valor).And.Contain("Financeiro");
        await sut.PedidoRepo.Received(1).AddEventoAsync(
            Arg.Is<PedidoEvento>(e => e.Tipo == EfeitosCancelamentoPedido.EventoAvisoCancelamento && e.Detalhes!.Contains(valor)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Recusar_sem_recebimento_na_conta_nao_avisa()
    {
        var sut = BuildSut(PedidoAguardandoAprovacaoBaba());

        var r = await sut.UseCase.ExecuteAsync(InputValido());

        r.Avisos.Should().BeNull();
        await sut.PedidoRepo.DidNotReceive().AddEventoAsync(
            Arg.Is<PedidoEvento>(e => e.Tipo == EfeitosCancelamentoPedido.EventoAvisoCancelamento), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Recusar_cancela_a_cobranca_pendente_na_entrega()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        var naEntrega = CobrancaPedido.CriarNaEntrega(EmpresaId, PedidoId, 100m, DateTime.UtcNow.AddMinutes(-3));
        sut.Cobrancas.Add(naEntrega);

        await sut.UseCase.ExecuteAsync(InputValido());

        naEntrega.Status.Should().Be(StatusCobrancaPedido.Cancelada, "pedido recusado nao tem mais nada a cobrar na porta");
    }

    [Fact]
    public async Task Recusar_registra_a_devolucao_a_fazer_do_dinheiro_recebido_por_fora_do_estorno_online()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        pedido.Pagamentos.Add(new PedidoPagamento { Valor = 30m, Metodo = "dinheiro" });
        var sut = BuildSut(pedido);

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.PedidoRepo.Received(1).AddEventoAsync(
            Arg.Is<PedidoEvento>(e => e.Tipo == "devolucao_a_fazer" && e.Detalhes!.Contains(30m.ToString("C", Cultura.PtBr))),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Recusar_desconta_da_devolucao_a_fazer_o_que_ja_foi_devolvido_antes()
    {
        // Revisao da PR: R$ 30 em dinheiro (R$ 20 ja devolvidos antes) + R$ 120 online estornados agora: sobram R$ 10.
        var pedido = PedidoAguardandoAprovacaoBaba();
        pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), Valor = 30m, Metodo = "dinheiro" });
        pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), Valor = 120m, Metodo = "pix" });
        var sut = BuildSut(pedido);
        sut.AdicionarCobrancaPaga("pay-1");
        sut.PedidoDominioRepo.ListarEstornosManuaisAsync(EmpresaId, PedidoId, Arg.Any<CancellationToken>())
            .Returns([new PedidoEstornoManual { Id = Guid.NewGuid(), EmpresaId = EmpresaId, PedidoId = PedidoId,
                PagamentoId = pedido.Pagamentos.First().Id, Valor = 20m, Metodo = "dinheiro", Motivo = "parcial" }]);

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.PedidoRepo.Received(1).AddEventoAsync(
            Arg.Is<PedidoEvento>(e => e.Tipo == "devolucao_a_fazer" && e.Detalhes!.Contains(10m.ToString("C", Cultura.PtBr))),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Recusar_pago_so_online_e_estornado_nao_registra_devolucao_a_fazer()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        pedido.Pagamentos.Add(new PedidoPagamento { Valor = 120m, Metodo = "pix" });
        var sut = BuildSut(pedido);
        sut.AdicionarCobrancaPaga("pay-1");

        await sut.UseCase.ExecuteAsync(InputValido(nivel: NivelAcesso.Gerente));

        await sut.PedidoRepo.DidNotReceive().AddEventoAsync(
            Arg.Is<PedidoEvento>(e => e.Tipo == "devolucao_a_fazer"), Arg.Any<CancellationToken>());
    }

    // ── Falhas ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Recusar_pedido_inexistente_lanca_PedidoNaoEncontrado()
    {
        var sut = BuildSut(pedidoStub: null);

        var act = async () => await sut.UseCase.ExecuteAsync(InputValido());

        await act.Should().ThrowAsync<PedidoNaoEncontradoException>();
    }

    [Fact]
    public async Task Recusar_pedido_de_outro_tenant_lanca_PedidoNaoEncontrado()
    {
        var pedido = PedidoAguardandoAprovacaoBaba(empresaId: Guid.NewGuid());
        var sut = BuildSut(pedido);

        var act = async () => await sut.UseCase.ExecuteAsync(InputValido(empresaId: EmpresaId));

        await act.Should().ThrowAsync<PedidoNaoEncontradoException>();
    }

    [Theory]
    [InlineData("cancelado")]
    [InlineData("aprovado_baba")]
    [InlineData("aguardando_pagamento")]
    [InlineData("preparando")]
    public async Task Recusar_pedido_em_outro_status_lanca_PedidoJaResolvido(string statusAtual)
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        pedido.Status = statusAtual;
        var sut = BuildSut(pedido);

        var act = async () => await sut.UseCase.ExecuteAsync(InputValido());

        await act.Should().ThrowAsync<PedidoJaResolvidoException>();
    }

    [Fact]
    public async Task Recusar_mensagem_acima_280_chars_lanca_ArgumentException()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        var mensagemGigante = new string('a', 281);

        var act = async () => await sut.UseCase.ExecuteAsync(InputValido(mensagem: mensagemGigante));

        await act.Should().ThrowAsync<ArgumentException>()
            .Where(ex => ex.Message.Contains("280"));
    }

    [Fact]
    public async Task Recusar_motivo_int_invalido_lanca_ArgumentOutOfRange()
    {
        var pedido = PedidoAguardandoAprovacaoBaba();
        var sut = BuildSut(pedido);
        var motivoInvalido = (MotivoRecusa)999;

        var act = async () => await sut.UseCase.ExecuteAsync(InputValido(motivo: motivoInvalido));

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Recusar_input_null_lanca_ArgumentNullException()
    {
        var sut = BuildSut();
        var act = async () => await sut.UseCase.ExecuteAsync(null!);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Recusar_input_com_Guid_Empty_lanca_ArgumentException(
        bool pedidoEmpty, bool empresaEmpty, bool usuarioEmpty)
    {
        var sut = BuildSut();
        var input = new RecusarPedidoStorefrontInput(
            PedidoId: pedidoEmpty ? Guid.Empty : Guid.NewGuid(),
            EmpresaId: empresaEmpty ? Guid.Empty : Guid.NewGuid(),
            UsuarioId: usuarioEmpty ? Guid.Empty : Guid.NewGuid(),
            Motivo: MotivoRecusa.Outro);

        var act = async () => await sut.UseCase.ExecuteAsync(input);

        await act.Should().ThrowAsync<ArgumentException>();
    }
}
