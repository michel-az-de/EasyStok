using EasyStock.Application.Ports.Output;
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

    private async Task<ReconciliarPixResult> PixDoWebhookAsync(Semente s)
    {
        var options = new DbContextOptionsBuilder<EasyStockDbContext>()
            .UseNpgsql(fixture.RlsClientConnectionString)
            .AddInterceptors(new SetTenantOnConnectionInterceptor())
            .Options;
        await using var db = new EasyStockDbContext(options, Substitute.For<ICurrentUserAccessor>());
        using var _ = db.UseRowLevelSecurityBypass();
        var uc = new ReconciliarPixParcelaReceberUseCase(new ContaReceberRepository(db), new CaixaRepository(db),
            Substitute.For<IEfiPixService>(), db, NullLogger<ReconciliarPixParcelaReceberUseCase>.Instance, new PedidoRepository(db));
        return await uc.ExecuteAsync(new ReconciliarPixParcelaReceberCommand(s.Txid, ValorPagoEfi: 100m));
    }

    private async Task<Semente> SemearAsync(decimal baixaAnterior = 0m)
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
