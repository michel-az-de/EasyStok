using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>#3776 (pwa-mobile-3, mobile-sync-6, mobile-sync-7, mobile-sync-11): frestas do sincronismo do aparelho.</summary>
public sealed class SincronismoAparelhoFrestasTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly Guid _empresaId = Guid.NewGuid();

    public SincronismoAparelhoFrestasTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"frestas-{Guid.NewGuid()}").Options,
            currentUser);
    }

    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData("entregue", "pronto", false)]
    [InlineData("cancelado", "pronto", false)]
    [InlineData("cancelado", "aguardando", false)]
    [InlineData("pronto", "aguardando", false)]
    [InlineData("cancelado", "entregue", true)]
    [InlineData("aguardando", "pronto", true)]
    [InlineData("pronto", "entregue", true)]
    [InlineData("entregue", "cancelado", true)]
    public void Status_velho_do_aparelho_nao_reescreve_o_pedido_para_tras(string atual, string alvo, bool vale) =>
        OrderLinker.StatusDoAparelhoValeParaOPedido(atual, alvo).Should().Be(vale);

    [Fact]
    public void Cliente_so_casa_com_telefone_igual_em_digitos_e_unico()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        OrderLinker.ClienteQueCasa([(a, "(11) 98888-7777")], "11988887777").Should().Be(a);
        OrderLinker.ClienteQueCasa([(a, "11 98888-7777")], null).Should().BeNull();
        OrderLinker.ClienteQueCasa([(a, "11977776666")], "11988887777").Should().BeNull();
        OrderLinker.ClienteQueCasa([(a, "11988887777"), (b, "(11)98888-7777")], "11988887777").Should().BeNull();
    }

    private (Order Order, Produto Produto, OrderItemDto Item) Pedido(DateTime atualizadoEm, Guid? lojaId = null)
    {
        var produto = new Produto { Id = Guid.NewGuid(), EmpresaId = _empresaId, Nome = "Lasanha", Tipo = TipoProduto.Fisico,
            Status = StatusProduto.Ativo, CategoriaId = Guid.NewGuid() };
        _db.Add(produto);
        _db.Add(new Product { Id = "p-1", Name = "Lasanha", Category = "massa", Stock = 5, LastDeviceId = "dev-a",
            EmpresaId = _empresaId, ErpProductId = produto.Id });
        var order = new Order { Id = "o-1", ClientSnapshotName = "Ana", Total = 30m, Status = "entregue", UpdatedAt = atualizadoEm,
            EmpresaId = _empresaId, LastDeviceId = "dev-a", LojaId = lojaId };
        _db.Add(order);
        return (order, produto, new OrderItemDto("p-1", "Lasanha", null, null, 1, 30m));
    }

    private async Task<bool> Entregar(Order order, OrderItemDto item)
    {
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var criou = await new MobileSaleSyncService(_db, NullLogger<MobileSaleSyncService>.Instance)
            .CreateVendaForDeliveredOrderAsync(order, [item]);
        await _db.SaveChangesAsync();
        return criou;
    }

    [Fact]
    public async Task Venda_nunca_entra_no_caixa_em_instante_futuro_do_relogio_do_aparelho()
    {
        var (order, _, item) = Pedido(DateTime.UtcNow.AddDays(3));

        (await Entregar(order, item)).Should().BeTrue();

        var venda = await _db.Set<Venda>().IgnoreQueryFilters().SingleAsync();
        venda.DataVenda.Should().BeBefore(DateTime.UtcNow.AddMinutes(5));
    }

    [Fact]
    public async Task Venda_de_envio_atrasado_guarda_a_hora_do_aparelho()
    {
        var feito = DateTime.UtcNow.AddHours(-30);
        var (order, _, item) = Pedido(feito);

        (await Entregar(order, item)).Should().BeTrue();

        (await _db.Set<Venda>().IgnoreQueryFilters().SingleAsync()).DataVenda.Should().BeCloseTo(feito, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Item_da_venda_escolhe_o_lote_da_loja_de_menor_id()
    {
        var loja = Guid.NewGuid();
        var (order, produto, item) = Pedido(DateTime.UtcNow, loja);
        var segundo = new Guid("00000000-0000-0000-0000-000000000002");
        var primeiro = new Guid("00000000-0000-0000-0000-000000000001");
        var semLoja = new Guid("00000000-0000-0000-0000-000000000000");
        foreach (var (id, lojaDoLote) in new (Guid, Guid?)[] { (segundo, loja), (semLoja, null), (primeiro, loja) })
        {
            var lote = ItemEstoque.CriarParaEntrada(id, _empresaId, produto, null, Quantidade.Zero, Dinheiro.Zero, null,
                DateTime.UtcNow, $"L-{id}", null, null, null, null, null, null, null, null, null, null, DateTime.UtcNow);
            lote.LojaId = lojaDoLote;
            _db.Add(lote);
        }

        (await Entregar(order, item)).Should().BeTrue();

        (await _db.Set<ItemVenda>().IgnoreQueryFilters().SingleAsync()).ItemEstoqueId.Should().Be(primeiro);
    }
}
