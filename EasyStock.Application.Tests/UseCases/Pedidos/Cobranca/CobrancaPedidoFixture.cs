using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.Storefront.Frete;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Operacao.Atraso;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>Relógio fixo para os testes da cobrança.</summary>
internal sealed class RelogioFixo(DateTime utc) : TimeProvider
{
    public DateTime Agora { get; set; } = utc;
    public override DateTimeOffset GetUtcNow() => new(Agora, TimeSpan.Zero);
}

/// <summary>
/// Fakes compartilhados pelos testes da S11: um pedido com dois itens e frete, a lista de cobranças
/// do pedido em memória e os use cases montados sobre eles.
/// </summary>
internal sealed class CobrancaPedidoFixture
{
    public static readonly DateTime Agora = new(2026, 9, 29, 15, 0, 0, DateTimeKind.Utc);

    public Guid EmpresaId { get; }
    public Pedido Pedido { get; }
    public List<CobrancaPedido> Cobrancas { get; } = new();
    public List<PedidoEvento> Eventos { get; } = new();
    public RelogioFixo Relogio { get; } = new(Agora);

    public IPedidoRepository PedidoRepo { get; } = Substitute.For<IPedidoRepository>();
    public IPedidoStorefrontRepository PedidoStorefrontRepo { get; } = Substitute.For<IPedidoStorefrontRepository>();
    public ICobrancaPedidoRepository CobrancaRepo { get; } = Substitute.For<ICobrancaPedidoRepository>();
    public IStorefrontRepository StorefrontRepo { get; } = Substitute.For<IStorefrontRepository>();
    public IMercadoPagoClient MpClient { get; } = Substitute.For<IMercadoPagoClient>();
    public IPublicadorEventoIntegracao Publicador { get; } = Substitute.For<IPublicadorEventoIntegracao>();
    public IOperacaoEventPublisher OperacaoEventos { get; } = Substitute.For<IOperacaoEventPublisher>();
    public ITenantContextAccessor Tenant { get; } = Substitute.For<ITenantContextAccessor>();
    public IConversaRepository ConversaRepo { get; } = Substitute.For<IConversaRepository>();
    public IVagaOcupadaRepository VagaRepo { get; } = Substitute.For<IVagaOcupadaRepository>();
    public IUnitOfWork Uow { get; } = Substitute.For<IUnitOfWork>();
    public ICaixaRepository CaixaRepo { get; } = Substitute.For<ICaixaRepository>();
    public INotificadorService Notificador { get; } = Substitute.For<INotificadorService>();
    public EasyStock.Application.Services.Notifications.PrazosOptions Prazos { get; } = new();
    public IImpressaoPendenteRepository ImpressaoRepo { get; } = Substitute.For<IImpressaoPendenteRepository>();
    public IPrazoPreparoPedidoQueries PrazoQueries { get; } = Substitute.For<IPrazoPreparoPedidoQueries>();
    public List<CriarPreferenceCommand> Preferencias { get; } = new();

    /// <summary>Cupons do pedido, para a cobrança complementar (saldo depois do cupom).</summary>
    public ICreditoClienteComandaRepository Creditos { get; } = Substitute.For<ICreditoClienteComandaRepository>();

    /// <summary>Devoluções online do pedido (#2056); sem configuração, nenhuma.</summary>
    public IEstornoOnlineRepository Estornos { get; } = Substitute.For<IEstornoOnlineRepository>();

    /// <summary>Saldo do pedido como na produção: pagamentos menos devoluções, com os cupons.</summary>
    /// <summary>#3802: a conta a receber do pedido que o saldo lê (quanto entrou pela baixa dela); por padrão, nada.</summary>
    public EasyStock.Application.Ports.Output.Persistence.IContaReceberRepository ContasDoSaldo { get; } =
        Substitute.For<EasyStock.Application.Ports.Output.Persistence.IContaReceberRepository>();

    public SaldoFinanceiroPedido Saldos() => new(PedidoRepo, Estornos, Creditos, ContasDoSaldo);

    /// <summary>Estorno do pagamento que chega depois do cancelamento; aceita por padrão.</summary>
    public IEstornoPedidoGateway Estorno { get; } = Substitute.For<IEstornoPedidoGateway>();

    /// <summary>O que <c>payments/search?external_reference=</c> devolve (S32).</summary>
    public List<PagamentoMercadoPago> PagamentosNoMercadoPago { get; } = new();

    /// <param name="pedido">Pedido já criado por outro use case (caminho completo); sem ele, um pedido de R$ 25.</param>
    public CobrancaPedidoFixture(string status = StatusPedidoMapper.AguardandoPagamento, Pedido? pedido = null)
    {
        if (pedido is not null)
        {
            EmpresaId = pedido.EmpresaId;
            Pedido = pedido;
        }
        else
        {
            EmpresaId = Guid.NewGuid();
            Pedido = Pedido.Criar(EmpresaId, origem: "whatsapp");
            Pedido.Status = status;
            Pedido.Itens.Add(Item("Brigadeiro", 2, 10m));
            Pedido.Itens.Add(Item("Frete SP Centro", 1, 5m));
            Pedido.RecalcularTotal();
        }

        PedidoRepo.GetByIdWithDetailsAsync(EmpresaId, Pedido.Id).Returns(Pedido);
        PedidoRepo.GetByIdAsync(EmpresaId, Pedido.Id).Returns(Pedido);
        PedidoRepo.When(r => r.AddPagamentoAsync(Arg.Any<PedidoPagamento>()))
            .Do(ci => Pedido.Pagamentos.Add(ci.Arg<PedidoPagamento>()));
        PedidoRepo.When(r => r.AddEventoAsync(Arg.Any<PedidoEvento>()))
            .Do(ci => Eventos.Add(ci.Arg<PedidoEvento>()));
        PedidoStorefrontRepo.GetForUpdateAsync(EmpresaId, Pedido.Id, Arg.Any<CancellationToken>()).Returns(Pedido);
        PedidoStorefrontRepo.When(r => r.AddEventoAsync(Arg.Any<PedidoEvento>(), Arg.Any<CancellationToken>()))
            .Do(ci => Eventos.Add(ci.Arg<PedidoEvento>()));

        CobrancaRepo.ListarDoPedidoAsync(EmpresaId, Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(_ => Cobrancas.ToList());
        CobrancaRepo.When(r => r.AddAsync(Arg.Any<CobrancaPedido>(), Arg.Any<CancellationToken>()))
            .Do(ci => Cobrancas.Add(ci.Arg<CobrancaPedido>()));
        CobrancaRepo.ObterEmpresaIdDoPedidoAsync(Pedido.Id, Arg.Any<CancellationToken>()).Returns(EmpresaId);

        var storefront = StorefrontEntity.Criar(EmpresaId, "casa-da-baba", "Casa da Baba", 0m);
        StorefrontRepo.GetByEmpresaAsync(EmpresaId, Arg.Any<CancellationToken>()).Returns(storefront);

        var sequencia = 0;
        MpClient.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                Preferencias.Add(ci.Arg<CriarPreferenceCommand>());
                sequencia++;
                return new PreferenceCriadaResult($"pref-{sequencia}", $"https://mp.test/pref-{sequencia}");
            });

        MpClient.BuscarPagamentosPorReferenciaAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => PagamentosNoMercadoPago.ToList());

        Estorno.EstornarAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(EstornoPedidoResult.Ok("estorno-1"));

        Uow.SetupExecuteInTransactionSemRetry<(ConfirmarPagamentoPedidoResult, PedidoPagoOperacao?, ImpressaoPendenteOperacao?, (Guid, string?)?)>();
        Uow.SetupExecuteInTransactionSemRetry<(SituacaoAtualizacaoCobranca, Guid?, string?)>();
        Uow.SetupExecuteInTransactionSemRetry<CobrancaPedidoResult>();
        Uow.SetupExecuteInTransactionSemRetry<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>();
        Uow.SetupExecuteInTransactionSemRetry<DesfazerPagamentoManualResult>();
        Uow.SetupExecuteInTransactionSemRetry<(ResultadoExpiracaoCobranca, Guid?, string?, DateTime)>();
        Uow.SetupExecuteInTransactionSemRetry<bool>();
        Uow.SetupExecuteInTransactionSemRetry<PedidoResult?>();
        Uow.SetupExecuteInTransactionSemRetry<PedidoAtrasadoOperacao?>();
    }

    private PedidoItem Item(string nome, decimal qtd, decimal preco)
    {
        var item = new PedidoItem
        {
            Id = Guid.NewGuid(),
            PedidoId = Pedido.Id,
            Nome = nome,
            Quantidade = qtd,
            PrecoUnitario = preco,
        };
        item.RecalcularSubtotal();
        return item;
    }

    public CobrancaPedido AdicionarOnline(int tentativa = 1, DateTime? expiraEm = null, Guid? conversaId = null, string referencia = "pref-antiga", decimal? valor = null, string? conta = null)
    {
        var c = CobrancaPedido.CriarOnline(EmpresaId, Pedido.Id, valor ?? Pedido.Total.Valor, referencia,
            $"https://mp.test/{referencia}", expiraEm ?? Agora.AddMinutes(30), tentativa, Agora.AddMinutes(-1), conversaId,
            contaRecebedoraId: conta);
        Cobrancas.Add(c);
        return c;
    }

    public CobrancaPedido AdicionarNaEntrega()
    {
        var c = CobrancaPedido.CriarNaEntrega(EmpresaId, Pedido.Id, Pedido.Total.Valor, Agora.AddMinutes(-1));
        Cobrancas.Add(c);
        return c;
    }

    /// <summary>Sem canal, o aviso falha e fica gravado como não entregue; com ele, o aviso sai (#4072).</summary>
    public ICanalMensageria? Canal { get; set; }

    /// <summary>
    /// #4106: os passos "enfileirar" e "gravar", na ordem. Como no EF, o commit falha enquanto a entidade recusada
    /// segue pendente, e só descartar a tira do caminho.
    /// </summary>
    public List<string> RegistrarGravacoes(bool mensagemNaoGrava = false, bool alertaNaoGrava = false)
    {
        var passos = new List<string>();
        var mensagemPendente = false;
        var alertaPendente = false;
        ConversaRepo.When(r => r.AddMensagemAsync(Arg.Any<EasyStock.Domain.Entities.Atendimento.Mensagem>(), Arg.Any<CancellationToken>()))
            .Do(_ => mensagemPendente = true);
        Notificador.When(n => n.EnfileirarEventoAsync(Arg.Any<EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao>(), Arg.Any<Guid>(),
                Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()))
            .Do(_ => { passos.Add("enfileirar"); alertaPendente = true; });
        Uow.When(u => u.DescartarAlteracoesPendentes()).Do(_ => mensagemPendente = alertaPendente = false);
        Uow.When(u => u.CommitAsync()).Do(_ =>
        {
            if ((mensagemNaoGrava && mensagemPendente) || (alertaNaoGrava && alertaPendente))
                throw new InvalidOperationException("gravação recusada pelo banco");
            mensagemPendente = alertaPendente = false;
            passos.Add("gravar");
        });
        return passos;
    }

    public AvisoCobrancaConversa Aviso() =>
        new(ConversaRepo, new ResolvedorCanal(Canal is null ? [] : [Canal]), Uow,
            NullLogger<AvisoCobrancaConversa>.Instance);

    public GerarCobrancaPedidoUseCase Gerar() =>
        new(PedidoRepo, StorefrontRepo, CobrancaRepo, MpClient, CheckoutCore(), Uow, Relogio,
            NullLogger<GerarCobrancaPedidoUseCase>.Instance, Saldos(), ConversaRepo, LojaRepo);

    /// <summary>Núcleo do checkout sobre a vaga e o pedido da fixture: só a reserva desfeita (#1301) passa por ele aqui.</summary>
    public CheckoutCoreService CheckoutCore() =>
        new(StorefrontRepo, Substitute.For<ICardapioItemRepository>(), Substitute.For<IJanelaEntregaRepository>(),
            Substitute.For<IBloqueioEntregaRepository>(),
            new CalcularFreteUseCase(StorefrontRepo, Substitute.For<IFreteZonaRepository>(), Substitute.For<ICepLookupClient>(),
                Substitute.For<IGeocodingClient>(), Substitute.For<IRotaClient>(), NullLogger<CalcularFreteUseCase>.Instance),
            VagaRepo, PedidoStorefrontRepo, Substitute.For<IExpedienteLojaRepository>(),
            NullLogger<CheckoutCoreService>.Instance, Relogio, EnderecoEntregaPedidoTeste.Criar());

    /// <summary>Expiração da preferência substituída sobre o Mercado Pago falso da fixture (#1717-8).</summary>
    public ExpiracaoPreferenciaMercadoPago Expiracao() =>
        new(new Lazy<IMercadoPagoClient>(() => MpClient), Relogio, NullLogger<ExpiracaoPreferenciaMercadoPago>.Instance);

    private QuitacaoPedido Quitacao() => QuitacaoPedidoTeste.Criar(PedidoRepo, CobrancaRepo, ConversaRepo, ImpressaoRepo, Publicador,
        OperacaoEventos, PrazoQueries, Expiracao(), Saldos(), Notificador);

    /// <summary>Baixa manual pelo console (Pix, dinheiro, maquininha) sobre o mesmo pedido.</summary>
    public RegistrarPagamentoPedidoUseCase RegistrarManual() =>
        new(PedidoRepo, Uow, NullLogger<RegistrarPagamentoPedidoUseCase>.Instance, new CalculadoraInicioPrevistoPedido(PrazoQueries),
            Quitacao(), SaldoComBaixaDaConta.SemEstorno(PedidoRepo), CaixaRepo);

    /// <summary>Clientes do aviso de status; o pedido da fixture tem telefone e não tem cliente cadastrado.</summary>
    public IClienteRepository ClienteRepo { get; } = Substitute.For<IClienteRepository>();

    /// <param name="calculadora">Início previsto e número do dia; sem ela, a calculadora sem numerador.</param>
    /// <remarks>Com o <see cref="Saldos"/>, como a DI da produção monta o use case.</remarks>
    public ConfirmarPagamentoPedidoUseCase Confirmar(CalculadoraInicioPrevistoPedido? calculadora = null) =>
        new(CobrancaRepo, PedidoStorefrontRepo,
            new RegistrarPagamentoPedidoUseCase(PedidoRepo, Uow, NullLogger<RegistrarPagamentoPedidoUseCase>.Instance,
                new CalculadoraInicioPrevistoPedido(PrazoQueries), Quitacao(), SaldoComBaixaDaConta.SemEstorno(PedidoRepo), CaixaRepo),
            Publicador, OperacaoEventos, Quitacao(), Tenant, Uow, Relogio, NullLogger<ConfirmarPagamentoPedidoUseCase>.Instance,
            calculadora ?? new CalculadoraInicioPrevistoPedido(PrazoQueries), Estorno, Aviso(), PedidoRepo, Saldos(), CaixaRepo, Notificador);

    public NotificarAtrasoPedidoUseCase NotificarAtraso() =>
        new(PedidoStorefrontRepo, OperacaoEventos, Tenant, Uow, Notificador, Options.Create(Prazos), Relogio,
            NullLogger<NotificarAtrasoPedidoUseCase>.Instance);

    /// <summary>Lojas da empresa; a chave Pix direto (#2233) mora na loja do pedido.</summary>
    public ILojaRepository LojaRepo { get; } = Substitute.For<ILojaRepository>();

    /// <summary>Flags ativas do tenant; sem configuração, nenhuma (o Pix direto nasce desligado).</summary>
    public ITenantFeatureFlagRepository Flags { get; } = SemFlags();

    private static ITenantFeatureFlagRepository SemFlags()
    {
        var flags = Substitute.For<ITenantFeatureFlagRepository>();
        flags.ListarAtivasAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<string>());
        return flags;
    }

    public TrocarFormaPagamentoPedidoUseCase Trocar(IConferenciaPagamentoPedido? conferencia = null, SaldoFinanceiroPedido? saldos = null) =>
        new(PedidoStorefrontRepo, CobrancaRepo, Gerar(), Aviso(), Publicador, MpClient, Uow, Relogio,
            NullLogger<TrocarFormaPagamentoPedidoUseCase>.Instance, new CalculadoraInicioPrevistoPedido(PrazoQueries), OperacaoEventos, Quitacao(),
            conferencia ?? Conferir(), saldos ?? SaldoComBaixaDaConta.SemEstorno(PedidoRepo), LojaRepo, Flags);

    public ConferirPagamentoPedidoUseCase Conferir() => new(PedidoRepo, CobrancaRepo, MpClient, Confirmar());

    public AtualizarCobrancaPorPagamentoUseCase AtualizarPorPagamento() =>
        new(CobrancaRepo, PedidoStorefrontRepo, Aviso(), Tenant, Uow, Relogio,
            NullLogger<AtualizarCobrancaPorPagamentoUseCase>.Instance, Notificador);

    public DesfazerPagamentoManualUseCase Desfazer() =>
        new(PedidoStorefrontRepo, PedidoRepo, CobrancaRepo, Publicador, Uow, Relogio, Quitacao(), CaixaRepo);

    public ProcessarCobrancaVencidaUseCase ProcessarVencida(
        ExpiracaoPreferenciaMercadoPago? expiracao = null,
        EasyStock.Application.UseCases.Atendimento.Entregas.CancelarCorridaDoPedidoUseCase? corridaDoPedido = null)
    {
        var estoque = new PedidoEstoqueIntegrationService(
            Substitute.For<IItemEstoqueRepository>(),
            Substitute.For<IMovimentacaoEstoqueRepository>(),
            Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(),
            Options.Create(new PedidoEstoqueOptions()),
            NullLogger<PedidoEstoqueIntegrationService>.Instance);
        Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<EasyStock.Application.UseCases.Pedidos.PedidoResult?>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<EasyStock.Application.UseCases.Pedidos.PedidoResult?>>>()(ci.Arg<CancellationToken>()));
        var cancelar = new CancelarPedidoUseCase(PedidoRepo, estoque,
            new EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido(Substitute.For<IContaReceberRepository>(), VagaRepo, NullLogger<EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido>.Instance, SaldoComBaixaDaConta.SemEstorno()), Uow,
            NullLogger<CancelarPedidoUseCase>.Instance, CobrancaRepo, Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(), Substitute.For<EasyStock.Application.Ports.Output.Atendimento.IOperacaoEventPublisher>(),
            SaldoComBaixaDaConta.SemEstorno(PedidoRepo), expiracao: expiracao, corridaDoPedido: corridaDoPedido);
        return new ProcessarCobrancaVencidaUseCase(PedidoStorefrontRepo, CobrancaRepo, ConversaRepo, Gerar(), cancelar,
            Aviso(), MpClient, Confirmar(), Tenant, Uow, Relogio, NullLogger<ProcessarCobrancaVencidaUseCase>.Instance, OperacaoEventos,
            Notificador, new EasyStock.Application.UseCases.Atendimento.Inbox.EncerrarConversasVencidasUseCase(ConversaRepo, Uow, Relogio),
            PedidoRepo, Saldos());
    }

    public void AdicionarPagamento(string? referencia, decimal valor = 25m, string metodo = "pix")
    {
        Pedido.Pagamentos.Add(new PedidoPagamento
        {
            Id = Guid.NewGuid(),
            PedidoId = Pedido.Id,
            Metodo = metodo,
            Valor = valor,
            Referencia = referencia,
            PagoEm = Agora.AddMinutes(-5),
        });
    }

    public static Dinheiro Reais(decimal v) => Dinheiro.FromDecimal(v);
}
