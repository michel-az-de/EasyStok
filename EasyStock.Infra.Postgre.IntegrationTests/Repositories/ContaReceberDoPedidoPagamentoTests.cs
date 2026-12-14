using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Integracao;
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
    private sealed class UowDoBanco(EasyStockDbContext db) : IUnitOfWork
    {
        public Task<int> CommitAsync() => db.SaveChangesAsync();
        public void DescartarAlteracoesPendentes() => db.ChangeTracker.Clear();
        public bool EhViolacaoDeUnicidade(Exception ex) => false;
        public Task<IDbTransactionScope> BeginTransactionAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default) => action(ct);
        public Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default) => action(ct);
        public Task<T> ExecuteInTransactionSemRetryAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default) => action(ct);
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

    private static async Task PagarAsync(EasyStockDbContext db, Guid empresaId, Pedido pedido, decimal valor)
    {
        var repo = Substitute.For<IPedidoRepository>();
        repo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        repo.When(r => r.AddPagamentoAsync(Arg.Any<PedidoPagamento>())).Do(ci => pedido.Pagamentos.Add(ci.Arg<PedidoPagamento>()));
        var quitacao = new QuitacaoPedido(repo, Substitute.For<ICobrancaPedidoRepository>(), Substitute.For<IConversaRepository>(),
            Substitute.For<IImpressaoPendenteRepository>(), Substitute.For<IPublicadorEventoIntegracao>(),
            Substitute.For<IOperacaoEventPublisher>(), new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()));
        var uc = new RegistrarPagamentoPedidoUseCase(repo, new UowDoBanco(db), NullLogger<RegistrarPagamentoPedidoUseCase>.Instance,
            new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()), quitacao,
            contaReceberRepo: new ContaReceberRepository(db));
        await uc.ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "dinheiro", valor));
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
                NullLogger<GerarContaReceberDePedidoUseCase>.Instance, uow: new UowDoBanco(db));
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
            contasReceber: new ContaReceberRepository(db));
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
}
