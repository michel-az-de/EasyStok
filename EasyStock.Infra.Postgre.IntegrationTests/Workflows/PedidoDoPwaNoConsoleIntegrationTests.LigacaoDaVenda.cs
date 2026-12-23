using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>#3824: a Venda do backfill liga o Pedido do ERP a ela (senão o caixa conta a Venda e os recebimentos).</summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    [SkippableFact]
    public async Task LigacaoDaVenda_PreencheOPedidoSemVenda_ENaoMudaOJaLigado()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "entregue", Lasanhas(2), metodo: "dinheiro");
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var order = await db.Set<Order>().AsNoTracking().SingleAsync(o => o.Id == PedidoNoAparelho);
        var vendaId = order.ErpVendaId!.Value;
        var pedidoId = order.ErpPedidoId!.Value;
        Task<Guid?> VendaDoPedido() => db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == pedidoId).Select(p => p.VendaId).SingleAsync();
        await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.Id == pedidoId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.VendaId, (Guid?)null));

        await OrderLinker.LigarPedidoDoErpAVendaAsync(db, order);
        (await VendaDoPedido()).Should().Be(vendaId);

        order.ErpVendaId = Guid.NewGuid();
        await OrderLinker.LigarPedidoDoErpAVendaAsync(db, order);
        (await VendaDoPedido()).Should().Be(vendaId, "pedido já ligado não muda");

        order.ErpVendaId = vendaId;
        order.EmpresaId = Guid.NewGuid();
        await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.Id == pedidoId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.VendaId, (Guid?)null));
        await OrderLinker.LigarPedidoDoErpAVendaAsync(db, order);
        (await VendaDoPedido()).Should().BeNull("outra empresa não liga o pedido");
    }
}
