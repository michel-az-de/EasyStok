using EasyStock.Application.Ports.Output;
using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Operacao;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Infra.Postgre.Integration;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Exceptions;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using EasyStock.Infra.Postgre.Repositories.Operacao;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #4032 (A): a baixa da conta de pedido espera a trava do pedido e decide com o que releu. O Pix roda como o webhook:
/// contexto sem usuário, <c>rls_test_client</c> e bypass de RLS, onde o filtro global de empresa zera as leituras.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ContaReceberDoPedidoTravaTests(PostgreSqlDatabaseFixture fixture)
{
    private sealed record Semente(Guid EmpresaId, Guid PedidoId, Guid ContaId, Guid ParcelaId, string Txid);

    [SkippableFact]
    public async Task Recebimento_manual_espera_a_trava_do_pedido_e_rele_a_conta()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync();

        var baixa = await ComOPedidoTravadoAsync(s, async () =>
        {
            await using var db = fixture.CreateDbContext();
            db.SetMobileTenantContext(s.EmpresaId);
            var uc = new RegistrarPagamentoParcelaReceberUseCase(new ContaReceberRepository(db), new CaixaRepository(db), db,
                NullLogger<RegistrarPagamentoParcelaReceberUseCase>.Instance, new PedidoRepository(db));
            return await uc.ExecuteAsync(new RegistrarPagamentoParcelaReceberCommand(s.EmpresaId, s.ParcelaId, 60m, "pix"));
        }, (db, conta) => // o pedido recebe 60 enquanto a baixa espera: a conta passa a cobrar 40
            conta.AjustarAoSaldoDoPedido(40m, "quitado pelo pedido", null, DateTime.UtcNow.AddDays(7)));

        await ((Func<Task>)(() => baixa)).Should().ThrowAsync<UseCaseValidationException>();
        (await LerAsync(s)).TotalRecebido.Should().Be(0m);
        (await EntradasAsync(s)).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Pix_do_webhook_espera_o_pedido_e_ve_a_baixa_feita_na_espera()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync();

        var r = await await ComOPedidoTravadoAsync(s, () => PixDoWebhookAsync(s), (db, conta) => Baixar(db, conta, 40m));

        r.Reconciliado.Should().BeTrue(r.Motivo);
        (await EntradasAsync(s)).Should().Equal(60m);
        var conta = await LerAsync(s);
        (conta.Status, conta.TotalRecebido).Should().Be((StatusContaFinanceira.Paga, 100m));
        conta.Parcelas.Single().ValorPago.Should().Be(100m);
        await using var leitura = fixture.CreateDbContext();
        (await leitura.Set<ContaFinanceiraEvento>().IgnoreQueryFilters().AsNoTracking()
            .CountAsync(e => e.ContaReceberId == s.ContaId && e.Descricao!.Contains("excedente"))).Should().Be(1);
    }

    [SkippableFact]
    public async Task Pix_do_webhook_ve_o_estorno_feito_na_espera()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync(baixaAnterior: 40m);

        var r = await await ComOPedidoTravadoAsync(s, () => PixDoWebhookAsync(s), (db, conta) =>
        {
            var parcela = conta.Parcelas.Single();
            parcela.Pagamentos.Single().Estornar(null, "baixa em dobro");
            conta.ReavaliarParcelaAposEstorno(parcela, DateTime.UtcNow);
        });

        r.Reconciliado.Should().BeTrue(r.Motivo);
        (await EntradasAsync(s)).Should().Equal(100m);
        (await LerAsync(s)).Parcelas.Single().ValorPago.Should().Be(100m);
    }

    [SkippableFact]
    public async Task Pix_do_webhook_para_pedido_cancelado_na_espera_nao_entra()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync();

        var r = await await ComOPedidoTravadoAsync(s, () => PixDoWebhookAsync(s),
            (db, conta) => conta.Cancelar("Pedido cancelado", null));

        r.Reconciliado.Should().BeFalse();
        r.Motivo.Should().Contain("cancelada");
        (await EntradasAsync(s)).Should().BeEmpty();
        (await LerAsync(s)).TotalRecebido.Should().Be(0m);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Baixa_que_zera_o_saldo_quita_o_pedido_uma_vez_e_so_o_da_empresa_certa(bool pix)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var outra = await SemearAsync(totalDoPedido: 100m);
        var s = await SemearAsync(totalDoPedido: 100m);

        if (pix) (await PixDoWebhookAsync(s)).Reconciliado.Should().BeTrue();
        else await ReceberAsync(s, 100m);
        await PixDoWebhookAsync(s); // reenvio (ou Pix depois da baixa manual): nada se repete

        (await QuitacaoLidaAsync(s)).Should().Be((1, 1, 1));
        (await QuitacaoLidaAsync(outra)).Should().Be((0, 0, 0));
        await using var db = fixture.CreateDbContext();
        var cobranca = await db.CobrancasPedido.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.PedidoId == s.PedidoId);
        (cobranca.EmpresaId, cobranca.Status, cobranca.ValorPago).Should().Be((s.EmpresaId, StatusCobrancaPedido.Paga, (decimal?)0m));
    }

    [SkippableFact]
    public async Task Baixa_parcial_nao_quita_o_pedido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync(totalDoPedido: 100m);

        await ReceberAsync(s, 40m);

        (await QuitacaoLidaAsync(s)).Should().Be((0, 0, 0));
    }

    // O webhook trata os txids do POST no mesmo escopo: um DbContext, uma empresa por txid.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dois_txids_de_empresas_diferentes_no_mesmo_escopo(bool primeiroFalha)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var a = await SemearAsync(totalDoPedido: 100m);
        var b = await SemearAsync(totalDoPedido: 100m);
        await using var db = ContextoDoWebhook();
        using var _ = db.UseRowLevelSecurityBypass();
        var uc = PixNoContexto(db, primeiroFalha ? a.PedidoId : Guid.Empty);

        // A quitação que falha não recusa o Pix: a baixa fica e nada do que A rastreou sai no commit de B.
        (await uc.ExecuteAsync(new ReconciliarPixParcelaReceberCommand(a.Txid, ValorPagoEfi: 100m))).Reconciliado.Should().BeTrue();
        (await uc.ExecuteAsync(new ReconciliarPixParcelaReceberCommand(b.Txid, ValorPagoEfi: 100m))).Reconciliado.Should().BeTrue();

        (await QuitacaoLidaAsync(a)).Should().Be(primeiroFalha ? (0, 0, 0) : (1, 1, 1));
        (await QuitacaoLidaAsync(b)).Should().Be((1, 1, 1));
        foreach (var s in new[] { a, b }) // cada txid grava na sua empresa
        {
            (await LerAsync(s)).TotalRecebido.Should().Be(100m);
            (await EntradasAsync(s)).Should().Equal(100m);
        }
    }

    // Revisão da PR 4088: a consulta que falha aborta a transação no Postgres; sem savepoint o COMMIT vira ROLLBACK calado.
    [SkippableTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Falha_na_quitacao_nao_desfaz_a_baixa_nem_o_caixa(bool pix, bool noSaveChanges)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync(totalDoPedido: 100m);
        Func<EasyStockDbContext, Task> falha = noSaveChanges
            ? db => // chave repetida: só estoura no SaveChanges da quitação
            {
                db.Empresas.Add(new Empresa { Id = s.EmpresaId, Nome = "repetida", Documento = "0",
                    CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
                return Task.CompletedTask;
            }
            : db => db.Database.ExecuteSqlRawAsync("SELECT 1/0");

        if (pix) (await PixDoWebhookAsync(s, s.PedidoId, falha)).Reconciliado.Should().BeTrue();
        else await ReceberAsync(s, 100m, s.PedidoId, falha);

        var conta = await LerAsync(s);
        (conta.Status, conta.TotalRecebido).Should().Be((StatusContaFinanceira.Paga, 100m));
        (await EntradasAsync(s)).Should().Equal(100m);
        (await QuitacaoLidaAsync(s)).Should().Be((0, 0, 0));
    }

    private sealed class PublicadorQueRecusa(IPublicadorEventoIntegracao real, Guid pedidoRecusado, Func<Task>? falha = null)
        : IPublicadorEventoIntegracao
    {
        public async Task PublicarAsync<T>(Guid empresaId, string tipoEvento, string aggregateType, Guid aggregateId, T payload,
            int payloadSchemaVersion = 1, string? correlationId = null, Guid? causationEventId = null,
            CancellationToken ct = default) where T : class
        {
            await real.PublicarAsync(empresaId, tipoEvento, aggregateType, aggregateId, payload, payloadSchemaVersion,
                correlationId, causationEventId, ct);
            if (aggregateId != pedidoRecusado) return;
            if (falha is null) throw new RegraDeDominioVioladaException("recusa de teste");
            await falha();
        }
    }

    // Marco, evento pedido.pago no outbox e canhoto, relidos com contexto novo.
    private async Task<(int Marcos, int Pagos, int Canhotos)> QuitacaoLidaAsync(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        return (
            await db.Set<PedidoEvento>().IgnoreQueryFilters().CountAsync(e => e.PedidoId == s.PedidoId && e.Tipo == QuitacaoPedido.Marco),
            await db.OutboxEventosIntegracao.IgnoreQueryFilters()
                .CountAsync(e => e.AggregateId == s.PedidoId && e.TipoEvento == PedidoPagoEvent.TipoEvento),
            await db.Set<ImpressaoPendente>().IgnoreQueryFilters().CountAsync(i => i.PedidoId == s.PedidoId));
    }

    private async Task ReceberAsync(Semente s, decimal valor, Guid recusar = default,
        Func<EasyStockDbContext, Task>? falha = null)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var uc = new RegistrarPagamentoParcelaReceberUseCase(new ContaReceberRepository(db), new CaixaRepository(db), db,
            NullLogger<RegistrarPagamentoParcelaReceberUseCase>.Instance, new PedidoRepository(db), Quitacao(db, recusar, falha));
        await uc.ExecuteAsync(new RegistrarPagamentoParcelaReceberCommand(s.EmpresaId, s.ParcelaId, valor, "pix"));
    }

    private static Lazy<QuitacaoPedido> Quitacao(EasyStockDbContext db, Guid recusar = default,
        Func<EasyStockDbContext, Task>? falha = null) => new(() =>
    {
        var pedidos = new PedidoRepository(db);
        return new QuitacaoPedido(pedidos, new CobrancaPedidoRepository(db), new ConversaRepository(db),
            new ImpressaoPendenteRepository(db),
            new PublicadorQueRecusa(
                new PublicadorEventoIntegracao(new OutboxEventoIntegracaoRepository(db), NullLogger<PublicadorEventoIntegracao>.Instance), recusar,
                falha is null ? null : () => falha(db)),
            Substitute.For<IOperacaoEventPublisher>(),
            new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()),
            new SaldoFinanceiroPedido(pedidos, new EstornoOnlineRepository(db), new CreditoClienteComandaRepository(db),
                new ContaReceberRepository(db)));
    });

    // Outra transação segura o pedido, como o pagamento, o cancelamento e o estorno: a baixa tem de ficar bloqueada por ela.
    private async Task<Task<T>> ComOPedidoTravadoAsync<T>(Semente s, Func<Task<T>> baixa, Action<EasyStockDbContext, ContaReceber> mudanca)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        await using var tx = await db.Database.BeginTransactionAsync();
        await new PedidoRepository(db).TravarAsync(s.EmpresaId, s.PedidoId);
        var pid = await db.Database.SqlQuery<int>($@"SELECT pg_backend_pid() AS ""Value""").SingleAsync();

        var emEspera = Task.Run(baixa);
        (await BloqueouAlguemAsync(pid, emEspera)).Should().BeTrue("a baixa só decide depois de quem segura o pedido");

        var conta = await db.ContasReceber.Include(c => c.Parcelas).ThenInclude(p => p.Pagamentos).SingleAsync(c => c.Id == s.ContaId);
        mudanca(db, conta);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return emEspera;
    }

    private async Task<bool> BloqueouAlguemAsync(int pid, Task vigiada)
    {
        await using var db = fixture.CreateDbContext();
        var limite = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < limite)
        {
            var bloqueados = await db.Database.SqlQuery<int>(
                $@"SELECT count(*)::int AS ""Value"" FROM pg_stat_activity WHERE {pid} = ANY(pg_blocking_pids(pid))").SingleAsync();
            if (bloqueados > 0) return true;
            if (vigiada.IsCompleted) return false;
            await Task.Delay(50); // respiro da sonda, não é a sincronização
        }
        return false;
    }

    private static void Baixar(EasyStockDbContext db, ContaReceber conta, decimal valor)
    {
        var baixa = PagamentoParcela.CriarConfirmado(conta.EmpresaId, TipoLadoFinanceiro.Receber, valor, "pix", DateTime.UtcNow);
        conta.Parcelas.Single().RegistrarPagamento(baixa, DateTime.UtcNow);
        conta.AtualizarStatusPorParcelas();
        db.Add(baixa);
    }

    private async Task<ReconciliarPixResult> PixDoWebhookAsync(Semente s, Guid recusar = default,
        Func<EasyStockDbContext, Task>? falha = null)
    {
        await using var db = ContextoDoWebhook();
        using var _ = db.UseRowLevelSecurityBypass();
        return await PixNoContexto(db, recusar, falha).ExecuteAsync(new ReconciliarPixParcelaReceberCommand(s.Txid, ValorPagoEfi: 100m));
    }

    private EasyStockDbContext ContextoDoWebhook() => new(new DbContextOptionsBuilder<EasyStockDbContext>()
        .UseNpgsql(fixture.RlsClientConnectionString)
        .AddInterceptors(new SetTenantOnConnectionInterceptor())
        .Options, Substitute.For<ICurrentUserAccessor>());

    private static ReconciliarPixParcelaReceberUseCase PixNoContexto(EasyStockDbContext db, Guid recusar = default,
        Func<EasyStockDbContext, Task>? falha = null) =>
        new(new ContaReceberRepository(db), new CaixaRepository(db), Substitute.For<IEfiPixService>(), db,
            NullLogger<ReconciliarPixParcelaReceberUseCase>.Instance, new PedidoRepository(db), Quitacao(db, recusar, falha),
            new TenantContextAccessor(db));

    private async Task<Semente> SemearAsync(decimal baixaAnterior = 0m, decimal totalDoPedido = 0m)
    {
        await using var db = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Emp trava do pedido", Documento = empresaId.ToString("N")[..14],
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow,
        });
        var categoria = CategoriaFinanceira.Criar(empresaId, "Rec", TipoCategoriaFinanceira.Receita);
        db.CategoriasFinanceiras.Add(categoria);
        var pedido = Pedido.Criar(empresaId);
        if (totalDoPedido > 0m)
        {
            pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Massa",
                Quantidade = 1, PrecoUnitario = totalDoPedido, Subtotal = totalDoPedido });
            pedido.RecalcularTotal();
        }
        db.Pedidos.Add(pedido);
        var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Pedido", DateTime.UtcNow.Date,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.Date.AddDays(7));
        conta.Emitir();
        var txid = $"cr{Guid.NewGuid():N}";
        parcela.AssociarPix(txid, "copia-cola", "qr", DateTime.UtcNow.AddDays(1));
        if (baixaAnterior > 0m) Baixar(db, conta, baixaAnterior);
        db.ContasReceber.Add(conta);
        await db.SaveChangesAsync();
        return new Semente(empresaId, pedido.Id, conta.Id, parcela.Id, txid);
    }

    private async Task<ContaReceber> LerAsync(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.ContasReceber.AsNoTracking().Include(c => c.Parcelas).SingleAsync(c => c.Id == s.ContaId);
    }

    private async Task<List<decimal>> EntradasAsync(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        return await db.MovimentosCaixa.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.EmpresaId == s.EmpresaId && m.Tipo == "entrada").Select(m => m.Valor).ToListAsync();
    }
}
