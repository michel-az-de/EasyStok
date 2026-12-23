using EasyStock.Api.Mobile.Controllers;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Application.Common;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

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

    /// <summary>
    /// #3824, caminho real: pedido entregue e recebido com um item sem vínculo (sem Venda); com o vínculo feito, o
    /// <c>backfill-vendas</c> cria a Venda e liga o pedido do ERP. O caixa conta o valor uma vez, também depois do
    /// envio "entregue" seguinte do aparelho.
    /// </summary>
    [SkippableFact]
    public async Task BackfillDeVendas_LigaOPedidoDoErp_ECaixaContaUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var torta = Guid.NewGuid();
        await using (var seed = fixture.CreateDbContext())
        {
            var agora = DateTime.UtcNow;
            seed.Set<Produto>().Add(new Produto
            {
                Id = torta, EmpresaId = s.EmpresaId, CategoriaId = s.CategoriaId, Nome = "Torta", Status = StatusProduto.Ativo,
                CriadoEm = agora, AlteradoEm = agora
            });
            seed.Set<Product>().Add(new Product { Id = "p-torta", Name = "Torta", Category = "doce", EmpresaId = s.EmpresaId });
            await seed.SaveChangesAsync();
        }
        List<OrderItemDto> itens =
        [
            new(NoAparelho(Lasanha), Lasanha, null, "un", 1, 30m),
            new("p-torta", "Torta", null, "un", 1, 20m),
        ];
        await AparelhoManda(provider, s, "entregue", itens, metodo: "dinheiro");
        await using (var vinculo = fixture.CreateDbContext())
        {
            vinculo.SetMobileTenantContext(s.EmpresaId);
            (await vinculo.Set<Venda>().IgnoreQueryFilters().AnyAsync()).Should().BeFalse("a torta ainda não tem vínculo");
            (await vinculo.Set<Product>().IgnoreQueryFilters().SingleAsync(p => p.Id == "p-torta")).ErpProductId = torta;
            await vinculo.SaveChangesAsync();
        }

        BackfillVendasResponse? relatorio = null;
        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var usuario = Substitute.For<ICurrentUserAccessor>();
            usuario.EmpresaId.Returns(s.EmpresaId);
            usuario.Nivel.Returns(NivelAcesso.Gerente);
            var controller = new MobileOrdersController(
                sp.GetRequiredService<EasyStockDbContext>(), Substitute.For<IPedidoRepository>(), null!,
                sp.GetRequiredService<MobileSaleSyncService>(), usuario, NullLogger<MobileOrdersController>.Instance);
            var resposta = await controller.BackfillVendas(null, null, CancellationToken.None);
            relatorio = (resposta as Microsoft.AspNetCore.Mvc.OkObjectResult)?.Value as BackfillVendasResponse;
        });
        relatorio.Should().NotBeNull();
        relatorio!.Criados.Should().Be(1);
        relatorio.Falhas.Should().Be(0);

        var pedidoId = await PedidoDoErp(s);
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var pedido = await leitura.Set<Pedido>().Include(p => p.Pagamentos).SingleAsync(p => p.Id == pedidoId);
        pedido.VendaId.Should().NotBeNull("o backfill liga o pedido do ERP à Venda que criou");
        var dia = HorarioBrasil.DataOperacional(pedido.Pagamentos.Single().PagoEm);

        async Task ConfereCaixaUmaVez() => await Escopo(provider, s.EmpresaId, async sp =>
        {
            var caixa = await sp.GetRequiredService<ObterCaixaDiaUseCase>().ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, dia));
            caixa.TotalVendas.Should().Be(50m);
            caixa.TotalPagamentosPedidos.Should().Be(0m, "a Venda substitui o recebimento do pedido");
            caixa.SaldoEsperado.Should().Be(50m);
        });
        await ConfereCaixaUmaVez();

        await AparelhoManda(provider, s, "entregue", itens, metodo: "dinheiro");
        await ConfereCaixaUmaVez();
        (await leitura.Set<Venda>().IgnoreQueryFilters().CountAsync()).Should().Be(1);
    }
}
