using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Common;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>#4149: a entrega no aparelho espera o fechamento do Caixa e entra no dia uma vez só.</summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    /// <summary>
    /// A Venda nasce no envio e o recebimento, no vínculo que vem depois. O fechamento de ontem somou a Venda; com a hora
    /// do registro, o recebimento deixaria de ser o daquela Venda e o mesmo dinheiro entraria de novo no Caixa de hoje.
    /// </summary>
    [SkippableFact]
    public async Task EntregaDeOntem_DuranteOFechamentoDeOntem_RecebimentoFicaNoDiaDaVenda()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var ontem = DateTime.UtcNow.AddDays(-1);
        _relogioDoAparelho = new DateTimeOffset(ontem).ToUnixTimeMilliseconds();
        await AparelhoManda(provider, s, "pronto");
        await AparelhoManda(provider, s, "entregue", comVinculo: false, metodo: "dinheiro");

        var espera = await TravaDoCaixaTeste.SegurarDuranteAsync(fixture, s.EmpresaId, () => VincularAsync(provider, s),
            db => db.Add(FechamentoCaixa.Criar(s.EmpresaId, HorarioBrasil.DataOperacional(ontem), 0m, 60m, 0m, 0m, 0m)));
        await espera.Operacao;

        await RecebimentoNoDiaDaVendaAsync(provider, s);
        espera.Esperou.Should().BeTrue("a entrega espera quem segura o Caixa do dia");
        espera.SeguravaLinha.Should().BeFalse("a trava do Caixa vem antes da linha do pedido (#4032)");
    }

    /// <summary>
    /// O vínculo parou no meio ontem, depois de regravar a hora do pedido, e só volta hoje, com o dia já fechado: o
    /// recebimento segue a Venda, e não a hora do pedido.
    /// </summary>
    [SkippableFact]
    public async Task VinculoRetomadoDepoisDoFechamento_RecebimentoFicaNoDiaDaVenda()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var ontem = DateTime.UtcNow.AddDays(-1);
        _relogioDoAparelho = new DateTimeOffset(ontem).ToUnixTimeMilliseconds();
        await AparelhoManda(provider, s, "entregue", comVinculo: false, metodo: "dinheiro");
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            db.Add(FechamentoCaixa.Criar(s.EmpresaId, HorarioBrasil.DataOperacional(ontem), 0m, 60m, 0m, 0m, 0m));
            await db.SaveChangesAsync();
            await db.Set<Order>().IgnoreQueryFilters().Where(o => o.Id == PedidoNoAparelho)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.UpdatedAt, DateTime.UtcNow));
        }

        await VincularAsync(provider, s);

        await RecebimentoNoDiaDaVendaAsync(provider, s);
    }

    /// <summary>O console cancela o pedido enquanto a entrega espera o Caixa: vale o console, como no #3836.</summary>
    [SkippableFact]
    public async Task ConsoleCancelaDuranteAEspera_AEntregaNaoRecebeNaoVendeENaoBaixa()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await LigarLasanhaAoErpAsync(null);
        await AparelhoManda(provider, s, "entregue", comVinculo: false, metodo: "dinheiro");
        await LigarLasanhaAoErpAsync(s.Produtos[Lasanha]);

        var espera = await TravaDoCaixaTeste.SegurarDuranteAsync(fixture, s.EmpresaId, () => VincularAsync(provider, s),
            db => db.Set<Pedido>().Where(p => p.MobileOrderId == PedidoNoAparelho).ExecuteUpdate(u => u.SetProperty(p => p.Status, "cancelado")));
        await espera.Operacao;

        var (pedido, vendas) = await EntregaNoErp(s);
        pedido.Status.Should().Be("cancelado");
        pedido.Pagamentos.Should().BeEmpty("o pedido foi cancelado antes de o recebimento entrar");
        vendas.Should().BeEmpty();
        (await Saldo(s)).Should().Be(10m, "o cancelamento já passou: ninguém devolveria esta baixa");
        espera.Esperou.Should().BeTrue();
    }

    /// <summary>
    /// Recebimento, Venda e ligação gravam na mesma transação. A ligação que o banco recusa não pode levar junto o
    /// dinheiro recebido, nem deixar a Venda solta, que somaria no Caixa ao lado do recebimento, nem parar o pedido seguinte.
    /// </summary>
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)] // produto ligado ao ERP só depois do envio: a Venda nasce no vínculo
    public async Task LigacaoDaVendaRecusada_RecebimentoFicaGravado(bool vendaNasceNoEnvio)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        if (!vendaNasceNoEnvio) await LigarLasanhaAoErpAsync(null);
        await AparelhoManda(provider, s, "entregue", comVinculo: false, metodo: "dinheiro");
        await AparelhoManda(provider, s, "entregue", comVinculo: false, metodo: "dinheiro", id: "o-2");
        await LigarLasanhaAoErpAsync(s.Produtos[Lasanha]);

        await using (await RecusarLigacaoDaVendaAsync(s, PedidoNoAparelho))
            await VincularAsync(provider, s, PedidoNoAparelho, "o-2");

        var (pedido, vendas) = await EntregaNoErp(s);
        pedido.VendaId.Should().BeNull("o banco recusou a ligação");
        pedido.Pagamentos.Should().ContainSingle("a recusa da ligação não apaga o que foi recebido").Which.Valor.Should().Be(60m);
        vendas.Should().HaveCount(vendaNasceNoEnvio ? 2 : 1, "a Venda que nasce no vínculo volta com a ligação");
        var (seguinte, _) = await EntregaNoErp(s, "o-2");
        seguinte.VendaId.Should().NotBeNull("a falha de um pedido não para o seguinte");
        seguinte.Pagamentos.Should().ContainSingle();
    }

    private async Task RecebimentoNoDiaDaVendaAsync(ServiceProvider provider, Semente s)
    {
        var (pedido, vendas) = await EntregaNoErp(s);
        var venda = vendas.Should().ContainSingle().Subject;
        pedido.VendaId.Should().Be(venda.Id);
        HorarioBrasil.DataOperacional(pedido.Pagamentos.Should().ContainSingle().Subject.PagoEm)
            .Should().Be(HorarioBrasil.DataOperacional(venda.DataVenda), "o retrato de ontem já somou a Venda desta entrega");
        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var hoje = await sp.GetRequiredService<ObterCaixaDiaUseCase>().ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, HorarioBrasil.Hoje()));
            (hoje.TotalVendas, hoje.TotalPagamentosPedidos).Should().Be((0m, 0m), "a entrega de ontem não entra de novo hoje");
        });
    }

    private Task VincularAsync(ServiceProvider provider, Semente s, params string[] pedidos) =>
        Escopo(provider, s.EmpresaId, sp => sp.GetRequiredService<OrderLinker>()
            .ExecuteAsync(pedidos.Length == 0 ? [PedidoNoAparelho] : pedidos, s.EmpresaId));

    private async Task LigarLasanhaAoErpAsync(Guid? produtoId)
    {
        await using var db = fixture.CreateDbContext();
        await db.Set<Product>().IgnoreQueryFilters().Where(p => p.Id == NoAparelho(Lasanha))
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.ErpProductId, produtoId));
    }

    private async Task<(Pedido Pedido, List<Venda> Vendas)> EntregaNoErp(Semente s, string id = PedidoNoAparelho)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return (await db.Set<Pedido>().AsNoTracking().Include(p => p.Pagamentos).SingleAsync(p => p.MobileOrderId == id),
            await db.Set<Venda>().AsNoTracking().Where(v => v.EmpresaId == s.EmpresaId).ToListAsync());
    }
}
