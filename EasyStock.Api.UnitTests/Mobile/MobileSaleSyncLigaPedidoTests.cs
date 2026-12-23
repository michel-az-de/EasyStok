using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3824: a Venda do backfill liga o Pedido do ERP a ela. Sem o <c>Pedido.VendaId</c> o caixa contava a Venda
/// inteira e os recebimentos do pedido: dinheiro em dobro.
/// </summary>
public sealed class MobileSaleSyncLigaPedidoTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly Guid _empresaId = Guid.NewGuid();

    public MobileSaleSyncLigaPedidoTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"venda-liga-{Guid.NewGuid()}").Options,
            currentUser);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Venda_criada_liga_o_pedido_do_erp_sem_venda()
    {
        var (order, pedidoId) = await SemearAsync(vendaJaLigada: null);

        var criou = await CriarVendaAsync(order);
        await _db.SaveChangesAsync();
        await OrderLinker.LigarPedidoDoErpAVendaAsync(_db, order);

        criou.Should().BeTrue();
        (await VendaDoPedidoAsync(pedidoId)).Should().Be(order.ErpVendaId).And.NotBeNull();
    }

    [Fact]
    public async Task Pedido_ja_ligado_nao_muda()
    {
        var existente = Guid.NewGuid();
        var (order, pedidoId) = await SemearAsync(vendaJaLigada: existente);

        (await CriarVendaAsync(order)).Should().BeTrue();
        await _db.SaveChangesAsync();
        await OrderLinker.LigarPedidoDoErpAVendaAsync(_db, order);

        (await VendaDoPedidoAsync(pedidoId)).Should().Be(existente);
    }

    private Task<bool> CriarVendaAsync(Order order) =>
        new MobileSaleSyncService(_db, NullLogger<MobileSaleSyncService>.Instance)
            .CreateVendaForDeliveredOrderAsync(order, [new OrderItemDto("p-1", "Lasanha", null, null, 1, 30m)]);

    private Task<Guid?> VendaDoPedidoAsync(Guid pedidoId) =>
        _db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == pedidoId)
            .Select(p => p.VendaId).SingleAsync();

    private async Task<(Order, Guid)> SemearAsync(Guid? vendaJaLigada)
    {
        var erp = Guid.NewGuid();
        _db.Add(new Produto { Id = erp, EmpresaId = _empresaId, Nome = "Lasanha", Tipo = TipoProduto.Fisico,
            Status = StatusProduto.Ativo, CategoriaId = Guid.NewGuid() });
        _db.Add(new Product { Id = "p-1", Name = "Lasanha", Category = "massa", Stock = 5, LastDeviceId = "dev-a",
            EmpresaId = _empresaId, ErpProductId = erp });
        var pedidoId = Guid.NewGuid();
        _db.Add(new Pedido { Id = pedidoId, EmpresaId = _empresaId, VendaId = vendaJaLigada });
        var order = new Order { Id = "o-liga", ClientSnapshotName = "Ana", Total = 30m, Status = "entregue",
            EmpresaId = _empresaId, LastDeviceId = "dev-a", ErpPedidoId = pedidoId };
        _db.Add(order);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return (order, pedidoId);
    }
}
