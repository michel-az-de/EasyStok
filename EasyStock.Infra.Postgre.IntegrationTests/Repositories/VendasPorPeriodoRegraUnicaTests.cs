using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Reporting.Definitions.VendasPorPeriodo;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Reporting;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Async.Reporting;
using EasyStock.Infra.Async.Reporting.Handlers;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Reporting;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3809: o relatório exportado "Vendas por período" lista pedido entregue e venda avulsa, pela regra única do faturamento.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class VendasPorPeriodoRegraUnicaTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Lista_pedido_entregue_e_venda_avulsa_e_a_soma_fecha_com_o_faturamento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        var admin = Substitute.For<ICurrentUserAccessor>();
        admin.IsAuthenticated.Returns(true);
        admin.Nivel.Returns(NivelAcesso.SuperAdmin);
        await using var db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options, admin);
        var empresaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Exportado", Documento = empresaId.ToString("N")[..14] });
        await db.SaveChangesAsync();

        var hoje = HorarioBrasil.Hoje();
        var (ini, fim) = HorarioBrasil.JanelaDiaUtc();
        var pedido = Domain.Entities.Pedido.Criar(empresaId);
        (pedido.Status, pedido.Total, pedido.EntreguEm) = ("entregue", Dinheiro.FromDecimal(57m), ini.AddMinutes(1));
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Prato", Quantidade = 2m, Subtotal = 50m });
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = PedidoItem.PrefixoDoFrete + "Centro", Quantidade = 1m, Subtotal = 7m });
        pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "dinheiro", Valor = 7m, PagoEm = ini });
        pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = 50m, PagoEm = ini });
        db.Add(pedido);
        db.Add(new Venda
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, Canal = CanalVenda.LojaPropria, Natureza = NaturezaMovimentacaoEstoque.Venda,
            DataVenda = ini.AddMinutes(2), ValorTotal = Dinheiro.FromDecimal(30m), CriadoEm = ini, FormaPagamentoPrincipal = "dinheiro"
        });
        var outraEmpresaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = outraEmpresaId, Nome = "Outra", Documento = outraEmpresaId.ToString("N")[..14] });
        db.Add(new Venda
        {
            Id = Guid.NewGuid(), EmpresaId = outraEmpresaId, Canal = CanalVenda.LojaPropria, Natureza = NaturezaMovimentacaoEstoque.Venda,
            DataVenda = ini.AddMinutes(3), ValorTotal = Dinheiro.FromDecimal(99m), CriadoEm = ini
        });
        await db.SaveChangesAsync();

        var scope = new ReportExecutionContext();
        using var _ = scope.Begin(empresaId, Guid.NewGuid(), ReportContexto.Tenant);
        var consultaDaEmpresa = new TenantScopedQueryBuilder(db, scope);
        var handler = new VendasPorPeriodoHandler(db, consultaDaEmpresa, scope);
        (await consultaDaEmpresa.Query<Venda>().Select(v => v.EmpresaId).ToListAsync()).Should().Equal(empresaId);

        async Task<List<VendasPorPeriodoRow>> Listar(string? forma = null, Guid? vendedor = null)
        {
            var linhas = new List<VendasPorPeriodoRow>();
            await foreach (var l in handler.StreamAsync(new VendasPorPeriodoParams(hoje, hoje, FormaPagamento: forma, VendedorId: vendedor), default))
                linhas.Add(l);
            return linhas;
        }

        var todas = await Listar();
        var faturado = (await db.FaturamentoAsync(empresaId, ini, fim)).Total();

        using var escopo = new AssertionScope();
        todas.Select(l => (l.ValorTotal, l.FormaPagamentoPrincipal, l.QtdItens)).Should().Equal((57m, "pix", 1), (30m, "dinheiro", 0));
        todas.Sum(l => l.ValorTotal).Should().Be(faturado).And.Be(87m);
        (await Listar(forma: "pix")).Select(l => l.ValorTotal).Should().Equal(57m);
        (await Listar(forma: "dinheiro")).Select(l => l.ValorTotal).Should().Equal(30m);
        (await Listar(vendedor: Guid.NewGuid())).Should().BeEmpty();
    }
}
