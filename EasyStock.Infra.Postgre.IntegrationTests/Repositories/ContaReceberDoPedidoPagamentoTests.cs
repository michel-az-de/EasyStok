using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3759 (checkout-pedido-3): o pagamento do pedido mexe na conta a receber gerada dele. A conta era lida sem as
/// parcelas: ficava Cancelada com total zero e a parcela seguia aberta no banco. Aqui tudo e lido de volta do banco.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ContaReceberDoPedidoPagamentoTests(PostgreSqlDatabaseFixture fixture)
{
    internal sealed class UowDoBanco(EasyStockDbContext db) : IUnitOfWork
    {
        public Task<int> CommitAsync() => db.SaveChangesAsync();
        public void DescartarAlteracoesPendentes() => db.ChangeTracker.Clear();
        public bool EhViolacaoDeUnicidade(Exception ex) => false;
        public bool EhViolacaoDeUnicidade(Exception ex, string nomeDaConstraint) => false;
        public bool EhConflitoDeConcorrencia(Exception ex) => false;
        public Task<T> ExecutarComPontoDeSalvamentoAsync<T>(string nome, Func<Task<T>> acao, CancellationToken ct = default) => acao();
        public Task<IDbTransactionScope> BeginTransactionAsync(CancellationToken ct = default) => throw new NotSupportedException();
        // A trava do Caixa exige transação aberta no banco (#4149).
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default) =>
            db.ExecuteInTransactionSemRetryAsync(async c => { await action(c); return true; }, ct);
        public Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default) =>
            db.ExecuteInTransactionSemRetryAsync(action, ct);
        public Task<T> ExecuteInTransactionSemRetryAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default) =>
            db.ExecuteInTransactionSemRetryAsync(action, ct);
    }

    private async Task<(Guid EmpresaId, Pedido Pedido, Guid ContaId)> SemearAsync(decimal valorConta)
    {
        await using var db = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Emp", Documento = empresaId.ToString("N")[..14],
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
        });
        var categoria = CategoriaFinanceira.Criar(empresaId, "Rec", TipoCategoriaFinanceira.Receita);
        db.CategoriasFinanceiras.Add(categoria);
        var pedido = Pedido.Criar(empresaId);
        pedido.Itens.Add(new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Item", Quantidade = 1,
            PrecoUnitario = 100m, Subtotal = 100m, CriadoEm = DateTime.UtcNow
        });
        pedido.RecalcularTotal();
        var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Pedido", DateTime.UtcNow.Date,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        conta.AdicionarParcela(1, valorConta, DateTime.UtcNow.Date.AddDays(7));
        conta.Emitir();
        db.ContasReceber.Add(conta);
        await db.SaveChangesAsync();
        return (empresaId, pedido, conta.Id);
    }

    private static async Task PagarAsync(EasyStockDbContext db, Guid empresaId, Pedido pedido, decimal valor, bool permitirExcedente = false)
    {
        var repo = Substitute.For<IPedidoRepository>();
        repo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        repo.When(r => r.AddPagamentoAsync(Arg.Any<PedidoPagamento>())).Do(ci => pedido.Pagamentos.Add(ci.Arg<PedidoPagamento>()));
        var quitacao = new QuitacaoPedido(repo, Substitute.For<ICobrancaPedidoRepository>(), Substitute.For<IConversaRepository>(),
            Substitute.For<IImpressaoPendenteRepository>(), Substitute.For<IPublicadorEventoIntegracao>(),
            Substitute.For<IOperacaoEventPublisher>(), new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()), SaldoDeTeste.Real(db));
        var uc = new RegistrarPagamentoPedidoUseCase(repo, new UowDoBanco(db), NullLogger<RegistrarPagamentoPedidoUseCase>.Instance,
            new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()), quitacao,
            SaldoDeTeste.Real(db), new CaixaRepository(db), contaReceberRepo: new ContaReceberRepository(db));
        await uc.ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "dinheiro", valor, PermitirExcedente: permitirExcedente));
    }

    private async Task<ContaReceber> LerAsync(Guid empresaId, Guid contaId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return await db.ContasReceber.AsNoTracking().Include(c => c.Parcelas).SingleAsync(c => c.Id == contaId);
    }

    [SkippableFact]
    public async Task Quitacao_total_cancela_a_conta_e_a_parcela_no_banco()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarAsync(db, empresaId, pedido, 100m);
        }

        var conta = await LerAsync(empresaId, contaId);
        conta.Status.Should().Be(StatusContaFinanceira.Cancelada);
        conta.MotivoCancelamento.Should().Be(GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido);
        var parcela = conta.Parcelas.Should().ContainSingle().Subject;
        parcela.Status.Should().Be(StatusParcela.Cancelada);
        parcela.Valor.Should().Be(100m, "a parcela cancelada guarda o valor que cobrava");
    }

    [SkippableFact]
    public async Task Pagamento_parcial_deixa_a_parcela_aberta_com_o_saldo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarAsync(db, empresaId, pedido, 30m);
        }

        var conta = await LerAsync(empresaId, contaId);
        conta.Status.Should().Be(StatusContaFinanceira.Aberta);
        conta.ValorTotal.Should().Be(70m);
        var parcela = conta.Parcelas.Should().ContainSingle().Subject;
        parcela.Status.Should().Be(StatusParcela.Pendente);
        parcela.Valor.Should().Be(70m);
    }

    [SkippableFact]
    public async Task Estorno_depois_da_quitacao_reabre_a_conta_com_o_saldo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarAsync(db, empresaId, pedido, 100m);
        }
        pedido.Pagamentos.Clear(); // o estorno do pagamento devolve o saldo ao pedido

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var gerar = new GerarContaReceberDePedidoUseCase(new ContaReceberRepository(db), null!, null!, null!,
                NullLogger<GerarContaReceberDePedidoUseCase>.Instance, SaldoDeTeste.Real(db), uow: new UowDoBanco(db));
            await gerar.ExecuteAsync(new GerarContaReceberDePedidoCommand(empresaId, pedido));
        }

        var conta = await LerAsync(empresaId, contaId);
        conta.Status.Should().Be(StatusContaFinanceira.Aberta);
        conta.ValorTotal.Should().Be(100m);
        conta.Parcelas.Should().HaveCount(2);
        conta.Parcelas.Single(p => p.Status == StatusParcela.Pendente).Valor.Should().Be(100m);
        conta.Parcelas.Single(p => p.Status == StatusParcela.Cancelada).Numero.Should().Be(1);
    }

    // Caminho comum do DesfazerPagamentoManual e do RemoverPagamento: tira o pagamento do pedido e chama ReabrirManualAsync.
    private static async Task EstornarPagamentosAsync(EasyStockDbContext db, Guid empresaId, Pedido pedido)
    {
        pedido.Pagamentos.Clear();
        var quitacao = new QuitacaoPedido(Substitute.For<IPedidoRepository>(), Substitute.For<ICobrancaPedidoRepository>(),
            Substitute.For<IConversaRepository>(), Substitute.For<IImpressaoPendenteRepository>(),
            Substitute.For<IPublicadorEventoIntegracao>(), Substitute.For<IOperacaoEventPublisher>(),
            new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()),
            SaldoDeTeste.Real(db), contasReceber: new ContaReceberRepository(db));
        await quitacao.ReabrirManualAsync(pedido, DateTime.UtcNow, null, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    [SkippableFact]
    public async Task Estornar_o_pagamento_que_quitou_reabre_a_conta_com_parcela_no_valor_devido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarAsync(db, empresaId, pedido, 100m);
        }
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await EstornarPagamentosAsync(db, empresaId, pedido);
        }

        var conta = await LerAsync(empresaId, contaId);
        conta.Status.Should().Be(StatusContaFinanceira.Aberta);
        conta.ValorTotal.Should().Be(100m);
        conta.Parcelas.Should().ContainSingle(p => p.Status == StatusParcela.Pendente && p.Valor == 100m);
    }

    [SkippableFact]
    public async Task Estornar_o_pagamento_parcial_devolve_a_parcela_ao_valor_cheio()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarAsync(db, empresaId, pedido, 30m);
        }
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await EstornarPagamentosAsync(db, empresaId, pedido);
        }

        var conta = await LerAsync(empresaId, contaId);
        conta.Status.Should().Be(StatusContaFinanceira.Aberta);
        conta.ValorTotal.Should().Be(100m);
        conta.Parcelas.Should().ContainSingle().Which.Valor.Should().Be(100m);
    }

    // #3783: a equipe da baixa pela tela da conta, sem passar pelo pedido.
    private async Task<Guid> BaixarNaContaAsync(Guid empresaId, Guid contaId, decimal valor)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        var conta = await db.ContasReceber.Include(c => c.Parcelas).ThenInclude(p => p.Pagamentos).SingleAsync(c => c.Id == contaId);
        var baixa = PagamentoParcela.CriarConfirmado(empresaId, TipoLadoFinanceiro.Receber, valor, "pix", DateTime.UtcNow);
        conta.Parcelas.Single().RegistrarPagamento(baixa, DateTime.UtcNow);
        conta.AtualizarStatusPorParcelas();
        db.Add(baixa);
        await db.SaveChangesAsync();
        return baixa.Id;
    }

    [SkippableFact]
    public async Task Baixa_parcial_na_conta_e_pedido_pago_fecham_a_conta_no_recebido_e_o_estorno_do_pedido_reabre_o_resto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        await BaixarNaContaAsync(empresaId, contaId, 40m);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarAsync(db, empresaId, pedido, 100m, permitirExcedente: true); // a baixa parcial da conta já conta no saldo
        }

        var fechada = await LerAsync(empresaId, contaId);
        (fechada.Status, fechada.ValorTotal, fechada.TotalRecebido, fechada.Pendente).Should().Be((StatusContaFinanceira.Paga, 40m, 40m, 0m));
        var parcela = fechada.Parcelas.Should().ContainSingle().Subject;
        (parcela.Status, parcela.Valor, parcela.ValorPago).Should().Be((StatusParcela.Paga, 40m, 40m));

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await EstornarPagamentosAsync(db, empresaId, pedido);
        }

        var reaberta = await LerAsync(empresaId, contaId);
        (reaberta.Status, reaberta.TotalRecebido, reaberta.Pendente).Should().Be((StatusContaFinanceira.ParcialmentePaga, 40m, 60m));
        var cobra = reaberta.Parcelas.Should().ContainSingle().Subject;
        (cobra.Id, cobra.Status, cobra.Valor).Should().Be((parcela.Id, StatusParcela.ParcialmentePaga, 100m));
    }

    [SkippableFact]
    public async Task Estorno_da_baixa_da_conta_de_pedido_pago_encerra_a_conta_sem_cobrar_de_novo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        var baixaId = await BaixarNaContaAsync(empresaId, contaId, 40m);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarAsync(db, empresaId, pedido, 100m, permitirExcedente: true); // a baixa parcial da conta já conta no saldo
        }
        var parcelaId = (await LerAsync(empresaId, contaId)).Parcelas.Single().Id;

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var pedidos = Substitute.For<IPedidoRepository>();
            pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
            var estorno = new EstornarPagamentoParcelaReceberUseCase(new ContaReceberRepository(db), Substitute.For<ICaixaRepository>(),
                new UowDoBanco(db), NullLogger<EstornarPagamentoParcelaReceberUseCase>.Instance, SaldoDeTeste.Real(db), pedidos);
            (await estorno.ExecuteAsync(new EstornarPagamentoParcelaReceberCommand(empresaId, parcelaId, baixaId, "Baixa em dobro"))).Should().BeTrue();
        }

        var conta = await LerAsync(empresaId, contaId);
        (conta.Status, conta.TotalRecebido, conta.Pendente).Should().Be((StatusContaFinanceira.Cancelada, 0m, 0m));
        conta.Parcelas.Should().ContainSingle().Which.Status.Should().Be(StatusParcela.Cancelada);
    }

    // O pagamento do pedido vê a conta paga e não a ajusta; sem esperar a trava dele, o estorno lia o saldo velho e a conta
    // voltava a cobrar um pedido quitado.
    [SkippableFact]
    public async Task Estorno_da_baixa_espera_o_pagamento_do_pedido_em_curso_e_nao_volta_a_cobrar()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        var baixaId = await BaixarNaContaAsync(empresaId, contaId, 100m);
        var parcelaId = (await LerAsync(empresaId, contaId)).Parcelas.Single().Id;
        await using var caixaDoPedido = fixture.CreateDbContext();
        caixaDoPedido.SetMobileTenantContext(empresaId);
        caixaDoPedido.Pedidos.Add(pedido);
        await caixaDoPedido.SaveChangesAsync();

        Task<bool> estorno = null!;
        await caixaDoPedido.ExecuteInTransactionSemRetryAsync(async ct =>
        {
            await new PedidoRepository(caixaDoPedido).TravarAsync(empresaId, pedido.Id, ct);
            estorno = Task.Run(async () =>
            {
                await using var db = fixture.CreateDbContext();
                db.SetMobileTenantContext(empresaId);
                return await new EstornarPagamentoParcelaReceberUseCase(new ContaReceberRepository(db), Substitute.For<ICaixaRepository>(), db,
                        NullLogger<EstornarPagamentoParcelaReceberUseCase>.Instance, SaldoDeTeste.Real(db), new PedidoRepository(db))
                    .ExecuteAsync(new EstornarPagamentoParcelaReceberCommand(empresaId, parcelaId, baixaId, "Baixa em dobro"), ct);
            }, ct);
            (await Task.WhenAny(estorno, Task.Delay(1500, ct))).Should().NotBeSameAs(estorno, "o estorno espera a trava do pedido");
            caixaDoPedido.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "dinheiro", Valor = 100m, PagoEm = DateTime.UtcNow });
            return await caixaDoPedido.SaveChangesAsync(ct);
        });
        (await estorno).Should().BeTrue();

        var conta = await LerAsync(empresaId, contaId);
        (conta.Status, conta.TotalRecebido, conta.Pendente).Should().Be((StatusContaFinanceira.Cancelada, 0m, 0m));
    }

    // #3802: o saldo de verdade (conta a receber lida do banco); o pedido só existe em memória neste cenário.
    private static SaldoFinanceiroPedido SaldosReais(EasyStockDbContext db)
    {
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListarEstornosManuaisAsync(default, default, default).ReturnsForAnyArgs([]);
        var online = Substitute.For<IEstornoOnlineRepository>();
        online.ListarAsync(default, default, default).ReturnsForAnyArgs([]);
        online.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(default, default, default).ReturnsForAnyArgs((0m, 0m));
        return new SaldoFinanceiroPedido(pedidos, online, creditos, new ContaReceberRepository(db));
    }

    private static async Task PagarComSaldosAsync(EasyStockDbContext db, Guid empresaId, Pedido pedido, decimal valor)
    {
        var repo = Substitute.For<IPedidoRepository>();
        repo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        repo.When(r => r.AddPagamentoAsync(Arg.Any<PedidoPagamento>())).Do(ci => pedido.Pagamentos.Add(ci.Arg<PedidoPagamento>()));
        var saldos = SaldosReais(db);
        var calculadora = new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>());
        var quitacao = new QuitacaoPedido(repo, Substitute.For<ICobrancaPedidoRepository>(), Substitute.For<IConversaRepository>(),
            Substitute.For<IImpressaoPendenteRepository>(), Substitute.For<IPublicadorEventoIntegracao>(),
            Substitute.For<IOperacaoEventPublisher>(), calculadora, saldos, contasReceber: new ContaReceberRepository(db));
        await new RegistrarPagamentoPedidoUseCase(repo, new UowDoBanco(db), NullLogger<RegistrarPagamentoPedidoUseCase>.Instance,
                calculadora, quitacao, saldos, new CaixaRepository(db), contaReceberRepo: new ContaReceberRepository(db))
            .ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "dinheiro", valor));
    }

    // Pelo caso de uso da tela da conta: grava o recebimento e o movimento do caixa dele.
    private async Task<Guid> BaixarPeloCasoDeUsoAsync(Guid empresaId, Guid contaId, decimal valor)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        var parcelaId = await db.ParcelasReceber.Where(p => p.ContaReceberId == contaId).Select(p => p.Id).SingleAsync();
        var resultado = await new RegistrarPagamentoParcelaReceberUseCase(new ContaReceberRepository(db), new CaixaRepository(db), db,
                NullLogger<RegistrarPagamentoParcelaReceberUseCase>.Instance)
            .ExecuteAsync(new RegistrarPagamentoParcelaReceberCommand(empresaId, parcelaId, valor, "pix"));
        return resultado!.PagamentoId;
    }

    private async Task<int> MovimentosDoCaixaAsync(Guid empresaId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return await db.MovimentosCaixa.AsNoTracking().CountAsync(m => m.EmpresaId == empresaId);
    }

    [SkippableFact]
    public async Task Baixa_de_40_pela_conta_e_60_pelo_pedido_quitam_sem_cobrar_nem_lancar_de_novo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        await BaixarPeloCasoDeUsoAsync(empresaId, contaId, 40m);

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarComSaldosAsync(db, empresaId, pedido, 60m);
        }

        var conta = await LerAsync(empresaId, contaId);
        (conta.Status, conta.ValorTotal, conta.TotalRecebido, conta.Pendente).Should().Be((StatusContaFinanceira.Paga, 40m, 40m, 0m));
        var parcela = conta.Parcelas.Should().ContainSingle().Subject;
        (parcela.Status, parcela.ValorPago).Should().Be((StatusParcela.Paga, 40m));
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresaId);
        var saldo = await SaldosReais(leitura).ConsultarAsync(pedido.EmpresaId, pedido.Id, pedido.TotalPago, CancellationToken.None);
        (saldo.RecebidoPelaConta, saldo.AReceber(100m)).Should().Be((40m, 0m), "o pedido de 100 está quitado: 40 pela conta e 60 pelo pedido");
        (await MovimentosDoCaixaAsync(empresaId)).Should().Be(2, "a baixa lança o dela; a quitação do pedido não lança o recebimento da conta de novo");
    }

    [SkippableFact]
    public async Task Estorno_da_baixa_pela_conta_devolve_40_ao_pedido_e_a_conta_volta_a_cobrar_40()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        var baixaId = await BaixarPeloCasoDeUsoAsync(empresaId, contaId, 40m);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarComSaldosAsync(db, empresaId, pedido, 60m);
        }
        var parcelaId = (await LerAsync(empresaId, contaId)).Parcelas.Single().Id;

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var pedidos = Substitute.For<IPedidoRepository>();
            pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
            var estorno = new EstornarPagamentoParcelaReceberUseCase(new ContaReceberRepository(db), new CaixaRepository(db),
                db, NullLogger<EstornarPagamentoParcelaReceberUseCase>.Instance, SaldosReais(db), pedidos);
            (await estorno.ExecuteAsync(new EstornarPagamentoParcelaReceberCommand(empresaId, parcelaId, baixaId, "Baixa em dobro"))).Should().BeTrue();
        }

        var conta = await LerAsync(empresaId, contaId);
        (conta.Status, conta.TotalRecebido, conta.Pendente).Should().Be((StatusContaFinanceira.Aberta, 0m, 40m));
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresaId);
        var saldo = await SaldosReais(leitura).ConsultarAsync(pedido.EmpresaId, pedido.Id, pedido.TotalPago, CancellationToken.None);
        (saldo.RecebidoPelaConta, saldo.AReceber(100m)).Should().Be((0m, 40m), "sem a baixa, o pedido volta a dever os 40");
    }

    [SkippableFact]
    public async Task Pedido_que_paga_30_com_baixa_de_40_na_conta_segue_cobrando_30_no_banco()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedido, contaId) = await SemearAsync(100m);
        await BaixarPeloCasoDeUsoAsync(empresaId, contaId, 40m);

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            await PagarComSaldosAsync(db, empresaId, pedido, 30m);
        }

        var conta = await LerAsync(empresaId, contaId);
        conta.Status.Should().NotBe(StatusContaFinanceira.Paga);
        (conta.TotalRecebido, conta.Pendente).Should().Be((40m, 30m));
    }

    [SkippableFact]
    public async Task Conta_de_outra_empresa_com_o_mesmo_OrigemRefId_nao_conta_no_individual_nem_no_lote()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaA, pedido, contaA) = await SemearAsync(100m);
        var (empresaB, _, contaB) = await SemearAsync(100m);
        await BaixarNaContaAsync(empresaA, contaA, 40m);
        await using (var db = fixture.CreateDbContext()) // a conta da empresa B aponta para o mesmo pedido, com outra baixa
        {
            db.SetMobileTenantContext(empresaB);
            var alheia = await db.ContasReceber.SingleAsync(c => c.Id == contaB);
            alheia.OrigemRefId = pedido.Id;
            await db.SaveChangesAsync();
        }
        await BaixarNaContaAsync(empresaB, contaB, 25m);

        await using var leituraA = fixture.CreateDbContext();
        leituraA.SetMobileTenantContext(empresaA);
        var repoA = new ContaReceberRepository(leituraA);
        await using var leituraB = fixture.CreateDbContext(); // a RLS prende cada leitura na própria empresa
        leituraB.SetMobileTenantContext(empresaB);
        var repoB = new ContaReceberRepository(leituraB);
        (await repoA.RecebidoDaContaDoPedidoAsync(empresaA, pedido.Id)).Should().Be(40m);
        (await repoB.RecebidoDaContaDoPedidoAsync(empresaB, pedido.Id)).Should().Be(25m, "cada empresa lê só a própria conta");
        (await repoA.RecebidoDasContasDosPedidosAsync(empresaA, [pedido.Id]))[pedido.Id].Should().Be(40m);
        (await repoB.RecebidoDasContasDosPedidosAsync(empresaB, [pedido.Id]))[pedido.Id].Should().Be(25m);
        (await repoA.RecebidoDaContaDoPedidoAsync(Guid.NewGuid(), pedido.Id)).Should().Be(0m);
    }
}
