using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Common;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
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

    /// <summary>Cancelado no console (#3836) ou no aparelho enquanto a entrega espera o Caixa: vale o cancelamento.</summary>
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CanceladoDuranteAEspera_AEntregaNaoRecebeNaoVendeENaoBaixa(bool peloConsole)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await LigarLasanhaAoErpAsync(null);
        await AparelhoManda(provider, s, "entregue", comVinculo: false, metodo: "dinheiro");
        await LigarLasanhaAoErpAsync(s.Produtos[Lasanha]);

        var espera = await TravaDoCaixaTeste.SegurarDuranteAsync(fixture, s.EmpresaId, () => VincularAsync(provider, s), db =>
        {
            if (peloConsole) db.Set<Pedido>().Where(p => p.MobileOrderId == PedidoNoAparelho).ExecuteUpdate(u => u.SetProperty(p => p.Status, "cancelado"));
            else db.Set<Order>().Where(o => o.Id == PedidoNoAparelho).ExecuteUpdate(u => u.SetProperty(o => o.Status, "cancelado"));
        });
        await espera.Operacao;

        var (pedido, vendas) = await EntregaNoErp(s);
        if (peloConsole) pedido.Status.Should().Be("cancelado", "o vínculo não desfaz o cancelamento");
        pedido.Pagamentos.Should().BeEmpty("o pedido foi cancelado antes de o recebimento entrar");
        vendas.Should().BeEmpty();
        (await Saldo(s)).Should().Be(10m, "o cancelamento já passou: ninguém devolveria esta baixa");
        espera.Esperou.Should().BeTrue();
    }

    /// <summary>Outro envio troca os itens enquanto a entrega espera: a Venda e a baixa saem só pelos itens que ficaram.</summary>
    [SkippableFact]
    public async Task ItensTrocadosDuranteAEspera_VendaEBaixaSaemPelosQueFicaram()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await LigarLasanhaAoErpAsync(null);
        await AparelhoManda(provider, s, "entregue", comVinculo: false, metodo: "dinheiro");
        await LigarLasanhaAoErpAsync(s.Produtos[Lasanha]);

        var espera = await TravaDoCaixaTeste.SegurarDuranteAsync(fixture, s.EmpresaId, () => VincularAsync(provider, s), db =>
        {
            var pedido = db.Set<Order>().Include(o => o.Items).Single(o => o.Id == PedidoNoAparelho);
            db.RemoveRange(pedido.Items.ToList());
            pedido.Items.Add(new OrderItem { OrderId = pedido.Id, ProductId = NoAparelho(Lasanha), Name = Lasanha, Unit = "un", Qty = 1, UnitPrice = 30m });
        });
        await espera.Operacao;

        var (_, vendas) = await EntregaNoErp(s);
        vendas.Should().ContainSingle().Which.ValorTotal.Valor.Should().Be(30m, "ficou uma lasanha no pedido");
        (await Saldo(s)).Should().Be(9m);
        await using var leitura = fixture.CreateDbContext();
        (await leitura.Set<OrderItem>().IgnoreQueryFilters().CountAsync(i => i.OrderId == PedidoNoAparelho)).Should().Be(1, "o item trocado não volta ao pedido");
        espera.Esperou.Should().BeTrue();
    }

    /// <summary>
    /// A espera que passa do limite do comando não grava no Caixa, e só o próximo envio refaz. A baixa segue, como sempre foi
    /// quando o Caixa falha, menos a do pedido cancelado durante a espera: o cancelamento já passou e ninguém a devolveria.
    /// </summary>
    [SkippableTheory]
    [InlineData(false, 8, 1)]
    [InlineData(true, 10, 0)]
    public async Task EsperaEstourada_BaixaSoOPedidoQueSegueEntregue(bool cancelado, int saldo, int registrosNoProximoEnvio)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await LigarLasanhaAoErpAsync(null);
        await AparelhoManda(provider, s, "entregue", comVinculo: false, metodo: "dinheiro");
        await LigarLasanhaAoErpAsync(s.Produtos[Lasanha]);

        await using (var segura = fixture.CreateDbContext())
        await using (await segura.Database.BeginTransactionAsync())
        {
            await TravaDoCaixaTeste.TomarComoOFechamentoAsync(segura, s.EmpresaId, null);
            var vinculo = VincularAsync(provider, s, limiteEmSegundos: 5);
            (await TravaDoCaixaTeste.EsperamATravaAsync(fixture, s.EmpresaId, 1, vinculo)).Should().BeTrue();
            await using var console = fixture.CreateDbContext();
            if (cancelado) await console.Set<Pedido>().IgnoreQueryFilters().Where(p => p.MobileOrderId == PedidoNoAparelho)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, "cancelado"));
            await vinculo;
        }

        var (pedido, vendas) = await EntregaNoErp(s);
        (pedido.Pagamentos.Count, vendas.Count, await Saldo(s)).Should().Be((0, 0, saldo));

        await VincularAsync(provider, s);

        (pedido, vendas) = await EntregaNoErp(s);
        (pedido.Pagamentos.Count, vendas.Count, await Saldo(s)).Should().Be((registrosNoProximoEnvio, registrosNoProximoEnvio, saldo));
    }

    /// <summary>
    /// Quem segura a trava dos pedidos da empresa pode esperar o Caixa até o limite do comando. O envio que vem atrás não
    /// pode desistir antes: a entrega dele ficaria sem recebimento e sem baixa.
    /// </summary>
    [SkippableFact]
    public async Task EsperaDaTravaDePedidos_PassaDoLimiteDoComando()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var provider = BuildProductionProvider();
        await using var escopo = provider.CreateAsyncScope();
        var limite = escopo.ServiceProvider.GetRequiredService<EasyStockDbContext>().Database.GetCommandTimeout();

        SyncAutoLinker.EsperaDaTravaDePedidos.Should().BeGreaterThan(TimeSpan.FromSeconds(limite!.Value));
    }

    /// <summary>
    /// O pedido recebido ontem muda de prato no mesmo envio da entrega. A Venda não herda o dia do recebimento: ontem, que
    /// já pode estar fechado, fica com o que entrou ontem, e hoje entra só o que faltava receber.
    /// </summary>
    [SkippableTheory]
    [InlineData(2, 3, 30)] // quitado, ganhou um prato
    [InlineData(3, 1, 0)] // recebido em parte, perdeu dois pratos: o que entrou já passa do total
    public async Task PratoMudadoNaEntregaDoPedidoRecebidoOntem_OntemFicaComoEstava(int pratos, int pratosNaEntrega, int recebidoHoje)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(pratos), metodo: "dinheiro");
        var ontem = DateTime.UtcNow.AddDays(-1);
        await ReceberEmDinheiroAsync(s, ontem);

        await AparelhoManda(provider, s, "entregue", Lasanhas(pratosNaEntrega), metodo: "dinheiro");

        var deOntem = await FotografarAsync(provider, s, HorarioBrasil.DataOperacional(ontem));
        var deHoje = await FotografarAsync(provider, s, Hoje);
        (deOntem.Vendas + deOntem.Pagamentos, deHoje.Vendas + deHoje.Pagamentos).Should().Be((60m, recebidoHoje));
    }

    /// <summary>
    /// O envio que esperou a trava dos pedidos ainda tem em memória o que mandou, e outro envio já cancelou o pedido. Sem
    /// reler, o vínculo punha o status velho no ERP e baixava de novo o estoque que o cancelamento devolveu.
    /// </summary>
    [SkippableTheory]
    [InlineData("pronto")]
    [InlineData("entregue")]
    public async Task CanceladoPorOutroEnvioAntesDoVinculo_FicaCanceladoESemBaixa(string mandado)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "preparando", metodo: "dinheiro");
        await ReceberEmDinheiroAsync(s, DateTime.UtcNow);
        await AparelhoManda(provider, s, mandado, comVinculo: false, metodo: "dinheiro");

        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var db = sp.GetRequiredService<EasyStockDbContext>();
            await OrderLinker.LigarPedidoDoErpAVendaAsync(db, await db.Set<Order>().Include(o => o.Items).SingleAsync(o => o.Id == PedidoNoAparelho));
            await AparelhoManda(provider, s, "cancelado", comVinculo: false);
            await sp.GetRequiredService<OrderLinker>().ExecuteAsync([PedidoNoAparelho], s.EmpresaId);
        });

        (await StatusNoErp(s), await Saldo(s)).Should().Be(("cancelado", 10m), "o vínculo usa o pedido do banco, não a cópia que esperou");
    }

    /// <summary>O reenvio de uma entrega que já tem Venda e recebimento nada grava no Caixa.</summary>
    [SkippableFact]
    public async Task ReenvioDeEntregaRegistrada_DuranteOFechamento_NaoEspera()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var espera = await TravaDoCaixaTeste.SegurarDuranteAsync(fixture, s.EmpresaId, () => VincularAsync(provider, s), db => { });
        await espera.Operacao;

        espera.Esperou.Should().BeFalse();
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

        Guid? vendaNaLeituraSeguinte = null;
        await using (await RecusarLigacaoDaVendaAsync(s, PedidoNoAparelho))
            await Escopo(provider, s.EmpresaId, async sp =>
            {
                await sp.GetRequiredService<OrderLinker>().ExecuteAsync([PedidoNoAparelho, "o-2"], s.EmpresaId);
                // O pull lê os pedidos no mesmo contexto em que a repescagem acabou de vincular.
                vendaNaLeituraSeguinte = (await sp.GetRequiredService<EasyStockDbContext>().Set<Order>().SingleAsync(o => o.Id == PedidoNoAparelho)).ErpVendaId;
            });

        var (pedido, vendas) = await EntregaNoErp(s);
        vendaNaLeituraSeguinte.HasValue.Should().Be(vendaNasceNoEnvio, "a Venda desfeita não fica anotada no pedido em memória");
        pedido.VendaId.Should().BeNull("o banco recusou a ligação");
        pedido.Pagamentos.Should().ContainSingle("a recusa da ligação não apaga o que foi recebido").Which.Valor.Should().Be(60m);
        vendas.Should().HaveCount(vendaNasceNoEnvio ? 2 : 1, "a Venda que nasce no vínculo volta com a ligação");
        var (seguinte, _) = await EntregaNoErp(s, "o-2");
        seguinte.VendaId.Should().NotBeNull("a falha de um pedido não para o seguinte");
        seguinte.Pagamentos.Should().ContainSingle();
    }

    private async Task ReceberEmDinheiroAsync(Semente s, DateTime pagoEm)
    {
        var pedidoId = await PedidoDoErp(s);
        await using var db = fixture.CreateDbContext();
        db.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedidoId, Metodo = "dinheiro", Valor = 60m, PagoEm = pagoEm });
        await db.SaveChangesAsync();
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

    private Task VincularAsync(ServiceProvider provider, Semente s, int limiteEmSegundos = 30) =>
        Escopo(provider, s.EmpresaId, sp =>
        {
            sp.GetRequiredService<EasyStockDbContext>().Database.SetCommandTimeout(limiteEmSegundos);
            return sp.GetRequiredService<OrderLinker>().ExecuteAsync([PedidoNoAparelho], s.EmpresaId);
        });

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
