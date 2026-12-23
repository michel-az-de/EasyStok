using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3759: a devolucao (manual, online confirmada ou importada do provedor) devolve saldo ao pedido; a conta a receber
/// dele, cancelada pela quitacao, volta a Aberta com a parcela no valor devido. Tudo lido de volta do banco.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ContaReceberDoPedidoEstornoTests(PostgreSqlDatabaseFixture fixture)
{
    private const string PagamentoExterno = "5550001";

    // Pedido de 100 quitado por um recebimento de 100; a conta a receber ja foi cancelada pela quitacao.
    private async Task<(Guid EmpresaId, Guid PedidoId, Guid PagamentoId, Guid ContaId)> SemearQuitadoAsync(bool online)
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
        var pagamento = new PedidoPagamento
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Valor = 100m, PagoEm = DateTime.UtcNow,
            Metodo = online ? "pix" : "dinheiro", Referencia = online ? PagamentoExterno : null,
            RegistradoPorNome = online ? "Mercado Pago" : "Caixa"
        };
        pedido.Pagamentos.Add(pagamento);
        db.Pedidos.Add(pedido);
        if (online)
        {
            var cobranca = CobrancaPedido.CriarOnline(empresaId, pedido.Id, 100m, $"ref-{Guid.NewGuid():N}", "https://mp/pagar",
                DateTime.UtcNow.AddHours(1), 1, DateTime.UtcNow);
            cobranca.MarcarPaga(PagamentoExterno, 100m, "pix", DateTime.UtcNow);
            db.CobrancasPedido.Add(cobranca);
        }
        var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Pedido", DateTime.UtcNow.Date,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        conta.AdicionarParcela(1, 100m, DateTime.UtcNow.Date.AddDays(7));
        conta.Emitir();
        conta.AjustarAoSaldoDoPedido(0m, GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido, null, DateTime.UtcNow.Date.AddDays(7));
        db.ContasReceber.Add(conta);
        await db.SaveChangesAsync();
        return (empresaId, pedido.Id, pagamento.Id, conta.Id);
    }

    private async Task<ContaReceber> LerAsync(Guid empresaId, Guid contaId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return await db.ContasReceber.AsNoTracking().Include(c => c.Parcelas).SingleAsync(c => c.Id == contaId);
    }

    private static void DeveEstarAbertaComSaldoDe(ContaReceber conta, decimal saldo)
    {
        conta.Status.Should().Be(StatusContaFinanceira.Aberta);
        conta.ValorTotal.Should().Be(saldo);
        conta.Parcelas.Single(p => p.Status == StatusParcela.Pendente).Valor.Should().Be(saldo);
    }

    private static SaldoFinanceiroPedido Saldos(EasyStockDbContext db) =>
        new(new PedidoRepository(db), new EstornoOnlineRepository(db), new CreditoClienteComandaRepository(db), new ContaReceberRepository(db));

    private static EstornosOnlineService Servico(EasyStockDbContext db, IMercadoPagoClient mp)
    {
        var tenant = Substitute.For<ITenantContextAccessor>();
        return new EstornosOnlineService(new PedidoRepository(db), new EstornoOnlineRepository(db), new CobrancaPedidoRepository(db),
            mp, new CaixaRepository(db), db, tenant, TimeProvider.System, Saldos(db), null, new ContaReceberRepository(db));
    }

    private static IMercadoPagoClient ProvedorCom(Guid pedidoId, params EstornoMercadoPagoResult[] estornos)
    {
        var mp = Substitute.For<IMercadoPagoClient>();
        mp.ConsultarPagamentoAsync(PagamentoExterno, Arg.Any<CancellationToken>()).Returns(new PagamentoMercadoPago(
            PagamentoExterno, "approved", null, pedidoId.ToString(), 100m, DateTime.UtcNow, "pix", "bank_transfer"));
        mp.ListarEstornosAsync(PagamentoExterno, Arg.Any<CancellationToken>()).Returns(estornos);
        return mp;
    }

    [SkippableFact]
    public async Task Estorno_importado_do_provedor_reabre_a_conta_com_parcela_no_valor_devido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedidoId, _, contaId) = await SemearQuitadoAsync(online: true);
        var mp = ProvedorCom(pedidoId, new EstornoMercadoPagoResult("777", 40m, "approved", PagamentoExterno));
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var pagamento = (await mp.ConsultarPagamentoAsync(PagamentoExterno))!;
            await Servico(db, mp).SincronizarPagamentoAsync(pagamento);
        }

        // Parcial de propósito: o estorno total marcaria a cobrança como estornada e o saldo leria o recebimento como legado.
        DeveEstarAbertaComSaldoDe(await LerAsync(empresaId, contaId), 40m);
    }

    [SkippableFact]
    public async Task Estorno_online_confirmado_reabre_a_conta_com_parcela_no_valor_devido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedidoId, pagamentoId, contaId) = await SemearQuitadoAsync(online: true);
        var mp = ProvedorCom(pedidoId);
        mp.EstornarAsync(Arg.Any<string>(), Arg.Any<decimal?>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            new EstornoMercadoPagoResult("888", 100m, "approved", PagamentoExterno));
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var estorno = await Servico(db, mp).SolicitarAsync(new SolicitarEstornoOnlineInput(empresaId, pedidoId, Guid.NewGuid(),
                pagamentoId, 100m, "Cliente desistiu", Guid.NewGuid(), "Gerente", NivelAcesso.Gerente));
            estorno.Situacao.Should().Be(PedidoEstornoOnline.Confirmado, estorno.Detalhe);
        }

        DeveEstarAbertaComSaldoDe(await LerAsync(empresaId, contaId), 100m);
    }

    [SkippableFact]
    public async Task Devolucao_manual_reabre_a_conta_com_parcela_no_valor_devido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, pedidoId, pagamentoId, contaId) = await SemearQuitadoAsync(online: false);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var uc = new RegistrarEstornoManualUseCase(new PedidoRepository(db), new CobrancaPedidoRepository(db),
                new CaixaRepository(db), db, TimeProvider.System, Saldos(db), new ContaReceberRepository(db));
            await uc.ExecuteAsync(new RegistrarEstornoManualInput(empresaId, pedidoId, Guid.NewGuid(), pagamentoId, 40m,
                "dinheiro", "Item devolvido", null, true, Guid.NewGuid(), "Gerente", NivelAcesso.Gerente));
        }

        DeveEstarAbertaComSaldoDe(await LerAsync(empresaId, contaId), 40m);
    }
}
