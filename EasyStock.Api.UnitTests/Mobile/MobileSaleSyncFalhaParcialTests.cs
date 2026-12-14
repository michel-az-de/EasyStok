using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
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

/// <summary>#3776 (pwa-mobile-7): falha no meio da Venda nao pode deixar Venda sem itens rastreada para o SaveChanges do lote.</summary>
public sealed class MobileSaleSyncFalhaParcialTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly Guid _empresaId = Guid.NewGuid();

    public MobileSaleSyncFalhaParcialTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"venda-falha-{Guid.NewGuid()}").Options,
            currentUser);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Falha_no_segundo_item_nao_grava_venda_nem_estoque_auto_criado()
    {
        var erp1 = Guid.NewGuid();
        var erp2 = Guid.NewGuid();
        foreach (var (erp, nome) in new[] { (erp1, "Lasanha"), (erp2, "Nhoque") })
        {
            _db.Add(new Produto { Id = erp, EmpresaId = _empresaId, Nome = nome, Tipo = TipoProduto.Fisico,
                Status = StatusProduto.Ativo, CategoriaId = Guid.NewGuid() });
            _db.Add(new Product { Id = $"p-{nome}", Name = nome, Category = "massa", Stock = 5, LastDeviceId = "dev-a",
                EmpresaId = _empresaId, ErpProductId = erp });
        }
        var order = new Order { Id = "o-falha", ClientSnapshotName = "Ana", Total = 30m, Status = "entregue",
            EmpresaId = _empresaId, LastDeviceId = "dev-a" };
        _db.Add(order);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var criou = await new MobileSaleSyncService(_db, NullLogger<MobileSaleSyncService>.Instance)
            .CreateVendaForDeliveredOrderAsync(order,
            [
                new OrderItemDto("p-Lasanha", "Lasanha", null, null, 1, 30m),
                new OrderItemDto("p-Nhoque", "Nhoque", null, null, -1, 10m), // Quantidade negativa: a Venda lanca no 2o item.
            ]);
        await _db.SaveChangesAsync();

        criou.Should().BeFalse();
        (await _db.Set<Venda>().IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await _db.Set<ItemEstoque>().IgnoreQueryFilters().CountAsync()).Should().Be(0);
        order.ErpVendaId.Should().BeNull();
    }
}
