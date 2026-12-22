using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    // pwa-mobile-1 (#3754): cancelar o pedido entregue só carimbava texto na Venda e a receita seguia no caixa. A Venda
    // guarda o cancelamento (CanceladaEm) e o caixa abate o valor dela no dia do cancelamento, com ou sem saída de estoque.
    // As saídas do estoque não mudam: nem VendaId, nem ValorTotal.
    private static DateOnly Hoje => HorarioBrasil.DataOperacional(DateTime.UtcNow);
    private static DateOnly Ontem => HorarioBrasil.DataOperacional(DateTime.UtcNow.AddDays(-1));

    [SkippableFact]
    public async Task PedidoDoAparelhoEntregueECancelado_ProdutoComLote_OCaixaDeHojeZeraESaidasFicamComoEstavam()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(60m, "a entrega põe a Venda no caixa");
        var antes = await SaidasDeVenda(s);
        antes.Should().NotBeEmpty();

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(0m, "o valor sai do caixa de hoje");
        (await SaidasDeVenda(s)).Should().BeEquivalentTo(antes, "o cancelamento não vincula nem reescreve saída");
        (await CanceladaEm(s)).Should().NotBeNull();
        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task PedidoDoAparelhoEntregueECancelado_ProdutoSemLote_OCaixaDeHojeZera()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await SemearProdutoAsync(provider, s, Pizza, estoque: 0m);
        List<OrderItemDto> itens = [new(NoAparelho(Pizza), Pizza, null, "un", 2, 30m)];
        await AparelhoManda(provider, s, "pronto", itens, comVinculo: false, metodo: "dinheiro");
        await AparelhoManda(provider, s, "entregue", itens, comVinculo: false, metodo: "dinheiro");
        (await SaidasDeVenda(s)).Should().BeEmpty("sem lote não há saída de estoque");
        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(60m);

        await AparelhoManda(provider, s, "cancelado", itens, comVinculo: false, metodo: "dinheiro");

        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(0m, "sem saída, quem abate é a Venda");
    }

    // O aparelho repete o cancelamento até confirmar: nem o reenvio nem a segunda chamada ao serviço abatem de novo.
    [SkippableFact]
    public async Task CancelamentoReenviado_NaoAbateOCaixaDuasVezes()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        var primeiro = await CanceladaEm(s);
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var db = sp.GetRequiredService<EasyStockDbContext>();
            var pedido = await db.Set<Order>().IgnoreQueryFilters().SingleAsync(o => o.Id == PedidoNoAparelho);
            var servico = new MobileSaleSyncService(db, NullLogger<MobileSaleSyncService>.Instance);
            (await servico.CancelVendaForOrderAsync(pedido)).Should().BeFalse("a guarda do serviço reconhece a Venda já cancelada");
            await db.SaveChangesAsync();
        });

        (await CanceladaEm(s)).Should().Be(primeiro);
        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(0m, "o segundo envio não abate de novo");
    }

    // Parte do valor entrou fora da Venda (recebimento de ontem): a Venda só põe o resto no caixa, e só o resto sai.
    [SkippableFact]
    public async Task VendaComParteRecebidaFora_CanceladaAbateSoOValorNoCaixa()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var pagamento = await db.Set<PedidoPagamento>().IgnoreQueryFilters().SingleAsync();
            pagamento.Valor = 20m;
            pagamento.PagoEm = DateTime.UtcNow.AddDays(-1);
            await db.SaveChangesAsync();
        }
        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(40m, "R$ 20 já entraram ontem fora da Venda");

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(0m, "abate só os R$ 40 que a Venda pôs no caixa");
    }

    // Saída estornada à mão ontem (já abateu ontem) e Venda cancelada hoje: ontem não muda, hoje abate só o resto.
    [SkippableFact]
    public async Task SaidaEstornadaAMaoOntem_VendaCanceladaHoje_OntemNaoMudaEHojeAbateSoOResto()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var vendaId = (await db.Set<Venda>().SingleAsync()).Id;
            var saida = (await db.Set<MovimentacaoEstoque>().Where(m => m.Tipo == TipoMovimentacaoEstoque.Saida
                && m.Natureza == NaturezaMovimentacaoEstoque.Venda).ToListAsync()).First();
            saida.VendaId = vendaId;
            saida.ValorTotal = Dinheiro.FromDecimal(20m);
            saida.EstornadaEm = DateTime.UtcNow.AddDays(-1);
            await db.SaveChangesAsync();
        }
        var ontemAntes = await TotalVendasDoDia(provider, s, Ontem);

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        using (new AssertionScope())
        {
            (await TotalVendasDoDia(provider, s, Ontem)).Should().Be(ontemAntes, "nenhum dia anterior ao cancelamento muda");
            (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(20m, "hoje fica a Venda de 60 menos o resto de 40 que o cancelamento abate");
        }
    }

    [SkippableFact]
    public async Task VendaCanceladaOntem_NaoMudaOTotalDeHoje()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        await MoverVendaAsync(s, vendaEm: null, canceladaEm: DateTime.UtcNow.AddDays(-1));

        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(60m, "o cancelamento de ontem não abate hoje");
        (await TotalVendasDoDia(provider, s, Ontem)).Should().Be(-60m, "o abatimento cai no dia do cancelamento");
    }

    [SkippableFact]
    public async Task VendaDeOntemCanceladaHoje_AbateHoje()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        await MoverVendaAsync(s, vendaEm: DateTime.UtcNow.AddDays(-1), canceladaEm: null);
        (await TotalVendasDoDia(provider, s, Ontem)).Should().Be(60m);

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        using (new AssertionScope())
        {
            (await TotalVendasDoDia(provider, s, Ontem)).Should().Be(60m, "o dia da venda não muda");
            (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(-60m, "hoje abate o que ontem entrou");
        }
    }

    // Pedido cancelado que volta a entregue: a Venda cancelada fica de trilha (abatida no dia do cancelamento) e a nova
    // entrega cria outra Venda, que volta a contar no caixa. Nada de reativar a antiga.
    [SkippableFact]
    public async Task PedidoCanceladoEntregueDeNovo_CriaNovaVendaEOCaixaContaUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(0m);

        var saidasAntes = (await SaidasDeVenda(s)).Count;
        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var vendas = await VendasDoPedido(s);
        using (new AssertionScope())
        {
            vendas.Should().HaveCount(2);
            vendas.Count(v => v.CanceladaEm != null).Should().Be(1, "a antiga segue cancelada, como trilha");
            vendas.Count(v => v.CanceladaEm == null).Should().Be(1);
            (await PedidoApontaPara(s)).Should().Be(vendas.Single(v => v.CanceladaEm == null).Id);
            (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(60m, "a venda reentregue conta uma vez");
            (await SaidasDeVenda(s)).Count.Should().Be(saidasAntes + 1, "só o ApplyStockRule baixa de novo; a Venda nova não gera saída");
        }

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");
        (await VendasDoPedido(s)).Should().HaveCount(2, "reenviar o entregue não cria terceira Venda");
        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(60m);

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        (await VendasDoPedido(s)).Should().OnlyContain(v => v.CanceladaEm != null);
        (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(0m, "cada venda abate uma vez só");
    }

    private const string MarcaLegada = "[CANCELADO no mobile em 01/01 10:00] ";

    private async Task MarcarComoLegadoAsync(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        await db.Set<Venda>().IgnoreQueryFilters().ExecuteUpdateAsync(x => x.SetProperty(v => v.Observacoes, v => MarcaLegada + v.Observacoes));
    }

    // Venda cancelada antes do CanceladaEm existir: só a marca em Observacoes. O reenvio do cancelamento não a abate hoje.
    [SkippableFact]
    public async Task VendaCanceladaNoLegado_ReenvioDoCancelamentoNaoMudaNada()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        await MarcarComoLegadoAsync(s);
        var obsAntes = await ObservacoesDaVenda(s);

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        using (new AssertionScope())
        {
            (await CanceladaEm(s)).Should().BeNull("sem backfill");
            (await ObservacoesDaVenda(s)).Should().Be(obsAntes, "não ganha segundo prefixo");
            (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(60m);
        }
    }

    // O caixa nunca abateu a venda do legado: reentregar reaproveita a mesma Venda (Venda nova contaria 60 + 60) e
    // neutraliza a marca, para o próximo cancelamento abater uma vez, no dia dele.
    [SkippableFact]
    public async Task VendaDoLegadoDeOntemReentregueHoje_ContinuaUmaVendaSoEUmCancelamentoFuturoAbateUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        await MoverVendaAsync(s, vendaEm: DateTime.UtcNow.AddDays(-1), canceladaEm: null);
        await MarcarComoLegadoAsync(s);
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        using (new AssertionScope())
        {
            (await VendasDoPedido(s)).Should().HaveCount(1, "a venda legada não foi abatida: reaproveita, não cria outra");
            (await TotalVendasDoDia(provider, s, Ontem)).Should().Be(60m);
            (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(0m, "sem contagem dupla");
            (await ObservacoesDaVenda(s)).Should().NotStartWith("[CANCELADO no mobile", "a marca deixa de casar com a guarda");
            (await ObservacoesDaVenda(s)).Should().Contain("[REENTREGUE no mobile").And.Contain("[CANCELADO no mobile", "o texto antigo fica de trilha");
        }

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        using (new AssertionScope())
        {
            (await CanceladaEm(s)).Should().NotBeNull();
            (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(-60m);
            (await TotalVendasDoDia(provider, s, Ontem)).Should().Be(60m);
        }

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        using (new AssertionScope())
        {
            (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(-60m, "reenviar o cancelamento não abate de novo");
            (await TotalVendasDoDia(provider, s, Ontem)).Should().Be(60m);
        }
    }

    // Entregue no dia 1, cancelado no dia 2, entregue de novo no dia 3: a Venda nova entra no dia 3, não no PagoEm antigo.
    [SkippableFact]
    public async Task PedidoEntregueDia1CanceladoDia2EntregueDia3_OCaixaContaCadaDiaUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var dia1 = HorarioBrasil.DataOperacional(DateTime.UtcNow.AddDays(-2));
        var dia2 = HorarioBrasil.DataOperacional(DateTime.UtcNow.AddDays(-1));
        await EntregarAsync(provider, s);
        await MoverVendaAsync(s, vendaEm: DateTime.UtcNow.AddDays(-2), canceladaEm: null);
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        await MoverVendaAsync(s, vendaEm: null, canceladaEm: DateTime.UtcNow.AddDays(-1));

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var vendas = await VendasDoPedido(s);
        var nova = vendas.Single(v => v.CanceladaEm == null);
        using (new AssertionScope())
        {
            vendas.Should().HaveCount(2);
            (await TotalVendasDoDia(provider, s, dia1)).Should().Be(60m);
            (await TotalVendasDoDia(provider, s, dia2)).Should().Be(-60m);
            (await TotalVendasDoDia(provider, s, Hoje)).Should().Be(60m, "a venda nova cai no dia da reentrega");
            (await TotalComRecebimentosDoDia(provider, s, dia1)).Should().Be(60m, "o recebimento não conta de novo no dia 1");
            (await TotalComRecebimentosDoDia(provider, s, dia2)).Should().Be(-60m);
            (await TotalComRecebimentosDoDia(provider, s, Hoje)).Should().Be(60m);
            HorarioBrasil.DataOperacional(await DataDaVenda(s, nova.Id)).Should().Be(Hoje);
        }
    }

    // Sinal Pix no dia 0, entrega em dinheiro no dia 1 (R$ 40), cancelamento no dia 2, reentrega no dia 3: a reentrega
    // não toca no dinheiro que já entrou. Os dias 0, 1 e 2 ficam idênticos, o PedidoPagamento não muda e o pedido segue na Venda antiga.
    [SkippableFact]
    public async Task ReentregaComSinal_NaoMudaDiaPassadoNemReescrevePagamento()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var dia0 = HorarioBrasil.DataOperacional(DateTime.UtcNow.AddDays(-3));
        var dia1 = HorarioBrasil.DataOperacional(DateTime.UtcNow.AddDays(-2));
        var dia2 = HorarioBrasil.DataOperacional(DateTime.UtcNow.AddDays(-1));
        await EntregarAsync(provider, s);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var entrega = await db.Set<PedidoPagamento>().IgnoreQueryFilters().SingleAsync();
            entrega.Valor = 40m;
            entrega.PagoEm = DateTime.UtcNow.AddDays(-2);
            db.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = entrega.PedidoId, Metodo = "pix",
                Valor = 20m, PagoEm = DateTime.UtcNow.AddDays(-3) });
            await db.SaveChangesAsync();
        }
        await MoverVendaAsync(s, vendaEm: null, canceladaEm: null);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var em = DateTime.UtcNow.AddDays(-2);
            await db.Set<Venda>().IgnoreQueryFilters().ExecuteUpdateAsync(x => x.SetProperty(v => v.DataVenda, em));
        }
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        await MoverVendaAsync(s, vendaEm: null, canceladaEm: DateTime.UtcNow.AddDays(-1));
        var diasAntes = new[] { await CaixaDoDia(provider, s, dia0), await CaixaDoDia(provider, s, dia1), await CaixaDoDia(provider, s, dia2) };
        var pagamentosAntes = await PagamentosDoPedido(s);
        var vendaAntiga = (await VendasDoPedido(s)).Single().Id;
        diasAntes.Should().Equal([(0m, 20m), (40m, 0m), (-40m, 0m)], "sinal no dia 0, Venda de R$ 40 no dia 1 e abatimento no dia 2");

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var diasDepois = new[] { await CaixaDoDia(provider, s, dia0), await CaixaDoDia(provider, s, dia1), await CaixaDoDia(provider, s, dia2) };
        var nova = (await VendasDoPedido(s)).Single(v => v.CanceladaEm == null);
        var dia3 = await CaixaDoDia(provider, s, Hoje);
        using (new AssertionScope())
        {
            diasDepois.Should().Equal(diasAntes);
            (await PagamentosDoPedido(s)).Should().Equal(pagamentosAntes);
            (await VendaDoPedidoErp(s)).Should().Be(vendaAntiga, "o pedido do ERP segue na Venda cancelada");
            HorarioBrasil.DataOperacional(await DataDaVenda(s, nova.Id)).Should().Be(Hoje);
            (dia3.Vendas + dia3.Pagamentos).Should().Be(40m, "a reentrega herda o sinal de R$ 20 que a venda cancelada já contou");
            (diasDepois.Sum(d => d.Vendas + d.Pagamentos) + dia3.Vendas + dia3.Pagamentos).Should().Be(60m, "soma = o que foi recebido");
        }

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        var dia4 = Hoje.AddDays(1);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var quando = DateTime.UtcNow.AddDays(1);
            await db.Set<Venda>().IgnoreQueryFilters().Where(v => v.Id == nova.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(v => v.CanceladaEm, quando));
        }
        var abate = await CaixaDoDia(provider, s, dia4);
        var dia3Depois = await CaixaDoDia(provider, s, Hoje);
        var soma = (await CaixaDoDia(provider, s, dia0)).Vendas + (await CaixaDoDia(provider, s, dia0)).Pagamentos
            + diasDepois.Skip(1).Sum(d => d.Vendas + d.Pagamentos) + dia3.Vendas + dia3.Pagamentos
            + abate.Vendas + abate.Pagamentos;
        using (new AssertionScope())
        {
            (abate.Vendas + abate.Pagamentos).Should().Be(-40m, "cancelar a reentrega abate só o que ela pôs no caixa");
            soma.Should().Be(20m, "sobra só o sinal, que nenhuma venda devolve");
            (dia3Depois.Vendas + dia3Depois.Pagamentos).Should().Be(40m, "o segundo cancelamento não muda o dia 3");
        }
    }

    // #3794: original W (sinal Pix R$ 20 no dia 0, R$ 40 em dinheiro no dia 1, cancelada no dia 2), primeira reentrega V1
    // (dia 3, cancelada hoje) e segunda reentrega V2 (hoje). O pedido do ERP segue em W e Order.ErpVendaId passa para V2:
    // a segunda reentrega não pode soltar V1 de W, senão V1 entraria cheia no dia 3 e o abatimento de hoje também.
    [SkippableFact]
    public async Task SegundaReentrega_NaoMudaOsDiasAnteriores()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var dias = Enumerable.Range(0, 4).Select(i => HorarioBrasil.DataOperacional(DateTime.UtcNow.AddDays(i - 4))).ToArray();
        await EntregarAsync(provider, s);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var entrega = await db.Set<PedidoPagamento>().IgnoreQueryFilters().SingleAsync();
            entrega.Valor = 40m;
            entrega.PagoEm = DateTime.UtcNow.AddDays(-3);
            db.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = entrega.PedidoId, Metodo = "pix",
                Valor = 20m, PagoEm = DateTime.UtcNow.AddDays(-4) });
            await db.SaveChangesAsync();
            var em = DateTime.UtcNow.AddDays(-3);
            await db.Set<Venda>().IgnoreQueryFilters().ExecuteUpdateAsync(x => x.SetProperty(v => v.DataVenda, em));
        }
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        await MoverVendaAsync(s, vendaEm: null, canceladaEm: DateTime.UtcNow.AddDays(-2));
        var original = (await VendasDoPedido(s)).Single().Id;
        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");
        var primeira = (await VendasDoPedido(s)).Single(v => v.CanceladaEm == null).Id;
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var dia3 = DateTime.UtcNow.AddDays(-1);
            await db.Set<Venda>().IgnoreQueryFilters().Where(v => v.Id == primeira)
                .ExecuteUpdateAsync(x => x.SetProperty(v => v.DataVenda, dia3));
        }
        var diasAntes = new List<(decimal Vendas, decimal Pagamentos)>();
        foreach (var d in dias) diasAntes.Add(await CaixaDoDia(provider, s, d));
        var hojeAntes = await CaixaDoDia(provider, s, Hoje);
        diasAntes.Should().Equal([(0m, 20m), (40m, 0m), (-40m, 0m), (40m, 0m)],
            "V1 entra no dia 3 só com o que faltava, pois W já contou o sinal de R$ 20");
        (hojeAntes.Vendas + hojeAntes.Pagamentos).Should().Be(-40m, "o cancelamento de V1 abate só o que ela pôs");

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var diasDepois = new List<(decimal Vendas, decimal Pagamentos)>();
        foreach (var d in dias) diasDepois.Add(await CaixaDoDia(provider, s, d));
        var hojeDepois = await CaixaDoDia(provider, s, Hoje);
        using (new AssertionScope())
        {
            (await VendasDoPedido(s)).Should().HaveCount(3);
            (await VendaDoPedidoErp(s)).Should().Be(original, "o pedido do ERP segue em W");
            diasDepois.Should().Equal(diasAntes, "a segunda reentrega não mexe nos dias anteriores");
            (hojeDepois.Vendas + hojeDepois.Pagamentos).Should().Be(0m, "-40 do abatimento de V1 e +40 de V2, que herda o sinal de W");
        }
    }

    // #3794: a Venda criada pelo backfill não fica ligada ao pedido do ERP (Pedido.VendaId nulo), então nenhum recebimento
    // está nela e a reentrega não tem origem: o pedido se liga à Venda nova. Apontá-la para a cancelada contaria de novo os R$ 60.
    [SkippableFact]
    public async Task ReentregaDePedidoSemVendaLigada_NaoContaORecebimentoDeNovo()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        await MoverVendaAsync(s, vendaEm: DateTime.UtcNow.AddDays(-2), canceladaEm: null);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await db.Set<Pedido>().IgnoreQueryFilters().ExecuteUpdateAsync(x => x.SetProperty(p => p.VendaId, (Guid?)null));
        }
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        await MoverVendaAsync(s, vendaEm: null, canceladaEm: DateTime.UtcNow.AddDays(-1));

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var nova = (await VendasDoPedido(s)).Single(v => v.CanceladaEm == null).Id;
        var hoje = await CaixaDoDia(provider, s, Hoje);
        using (new AssertionScope())
        {
            (await VendaDoPedidoErp(s)).Should().Be(nova, "o pedido estava sem venda e se liga à nova");
            (hoje.Vendas + hoje.Pagamentos).Should().Be(0m, "os R$ 60 já entraram no dia em que foram recebidos");
        }
    }

    // Painel (#3754): pelo fluxo real do aparelho, a venda cancelada sai da receita E do custo (margem e série), sem
    // custo novo no dia do cancelamento, e a reentrega conta receita e custo UMA vez. Lasanha: 2 x R$ 30, lote a R$ 4.
    [SkippableFact]
    public async Task PainelDoPedidoDoAparelho_EntregueCanceladoReentregue_ReceitaECustoContamUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var margemCustoUmaVez = 86.7m; // (60 - 8) / 60
        await EntregarAsync(provider, s);

        var entregue = await PainelAsync(provider, s);
        (entregue.Receita, entregue.Margem, entregue.ReceitaSerie, entregue.CustoSerie).Should().Be((60m, margemCustoUmaVez, 60m, 0m));

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        var fatos = await MovimentosDeLasanha(s);
        var cancelado = await PainelAsync(provider, s);
        using (new AssertionScope())
        {
            fatos.Should().ContainSingle(m => m.Tipo == TipoMovimentacaoEstoque.Saida && m.EstornadaEm && m.VendaId == null,
                "o cancelamento do aparelho carimba EstornadaEm na saída original, que nasceu sem VendaId");
            fatos.Should().ContainSingle(m => m.Tipo == TipoMovimentacaoEstoque.Entrada && m.Natureza == NaturezaMovimentacaoEstoque.Estorno
                && m.VendaId == null, "o estorno nasce Entrada, Natureza Estorno, sem VendaId");
            (cancelado.Receita, cancelado.Margem, cancelado.ReceitaSerie).Should().Be((0m, null, 0m));
            cancelado.CustoSerie.Should().Be(0m, "estorno não é compra: sem custo novo no dia do cancelamento");
        }

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var reentregue = await PainelAsync(provider, s);
        (reentregue.Receita, reentregue.Margem, reentregue.ReceitaSerie, reentregue.CustoSerie)
            .Should().Be((60m, margemCustoUmaVez, 60m, 0m), "receita e custo da reentrega contam uma vez, sem somar a saída cancelada");
    }

    // Rankings (#3758, da revisao da #3771): top produtos e margem por produto leem a saida de estoque, que o cancelamento
    // do aparelho so carimba com EstornadaEm (sem VendaId). Entregue, cancelado e reentregue: a quantidade conta uma vez.
    [SkippableFact]
    public async Task RankingsDoPedidoDoAparelho_EntregueCanceladoReentregue_QuantidadeContaUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await EntregarAsync(provider, s);
        var entregue = await RankingsAsync(provider, s);
        entregue.TopQuantidade.Should().Be(2, "a lasanha entregue sai 2 vezes do lote");

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        var cancelado = await RankingsAsync(provider, s);
        using (new AssertionScope())
        {
            cancelado.TopQuantidade.Should().Be(0, "saida estornada nao entra no top produtos");
            cancelado.MargemQuantidade.Should().Be(0, "saida estornada nao entra na margem por produto");
        }

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");
        var reentregue = await RankingsAsync(provider, s);
        reentregue.Should().Be(entregue, "a reentrega conta uma vez, sem somar a saida estornada");
    }

    private async Task<(decimal TopQuantidade, decimal MargemQuantidade)> RankingsAsync(ServiceProvider provider, Semente s)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
        var repo = scope.ServiceProvider.GetRequiredService<IAnalyticsRepository>();
        var top = await repo.GetTopProdutosAsync(s.EmpresaId, DateTime.UtcNow.AddHours(-12), DateTime.UtcNow.AddHours(12));
        var (margem, _) = await repo.GetMargemPorProdutoAsync(s.EmpresaId, 1);
        return (top.Sum(t => t.Quantidade), margem.Sum(m => m.QuantidadeVendida));
    }

    private int _passoDoPainel;

    // O deslocamento de fuso entra na chave do cache da série: um valor por chamada evita ler a série anterior do cache.
    private async Task<(decimal Receita, decimal? Margem, decimal ReceitaSerie, decimal CustoSerie)> PainelAsync(ServiceProvider provider, Semente s)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
        var repo = scope.ServiceProvider.GetRequiredService<IAnalyticsRepository>();
        var (de, ate) = (DateTime.UtcNow.AddHours(-12), DateTime.UtcNow.AddHours(12));
        var kpis = await repo.GetDashboardKpisAsync(s.EmpresaId, de, ate);
        var serie = await repo.GetReceitaCustoSerieAsync(s.EmpresaId, de, ate, null, ++_passoDoPainel);
        return (kpis.Receita, kpis.MargemBruta, serie.Sum(d => d.Receita), serie.Sum(d => d.Custo));
    }

    private async Task<List<(TipoMovimentacaoEstoque Tipo, NaturezaMovimentacaoEstoque Natureza, Guid? VendaId, bool EstornadaEm)>> MovimentosDeLasanha(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var produtoId = s.Produtos[Lasanha];
        var todos = await db.Set<MovimentacaoEstoque>().IgnoreQueryFilters().Where(m => m.ProdutoId == produtoId).ToListAsync();
        return todos.Select(m => (m.Tipo, m.Natureza, m.VendaId, m.EstornadaEm != null)).ToList();
    }

    private async Task<(decimal Vendas, decimal Pagamentos)> CaixaDoDia(ServiceProvider provider, Semente s, DateOnly dia)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
        var caixa = await scope.ServiceProvider.GetRequiredService<ObterCaixaDiaUseCase>()
            .ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, dia));
        return (caixa.TotalVendas, caixa.TotalPagamentosPedidos);
    }

    private async Task<List<(string Metodo, decimal Valor, DateTime PagoEm)>> PagamentosDoPedido(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var todos = await db.Set<PedidoPagamento>().IgnoreQueryFilters().ToListAsync();
        return todos.OrderBy(p => p.PagoEm).Select(p => (p.Metodo, p.Valor, p.PagoEm)).ToList();
    }

    private async Task<Guid?> VendaDoPedidoErp(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return (await db.Set<Pedido>().IgnoreQueryFilters().SingleAsync(p => p.EmpresaId == s.EmpresaId)).VendaId;
    }

    private async Task<DateTime> DataDaVenda(Semente s, Guid vendaId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return (await db.Set<Venda>().IgnoreQueryFilters().SingleAsync(v => v.Id == vendaId)).DataVenda;
    }

    private async Task<string?> ObservacoesDaVenda(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return (await db.Set<Venda>().IgnoreQueryFilters().SingleAsync()).Observacoes;
    }

    private async Task<List<(Guid Id, DateTime? CanceladaEm)>> VendasDoPedido(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var vendas = await db.Set<Venda>().IgnoreQueryFilters().Where(v => v.EmpresaId == s.EmpresaId).ToListAsync();
        return vendas.Select(v => (v.Id, v.CanceladaEm)).ToList();
    }

    private async Task<Guid?> PedidoApontaPara(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return (await db.Set<Order>().IgnoreQueryFilters().SingleAsync(o => o.Id == PedidoNoAparelho)).ErpVendaId;
    }

    private async Task EntregarAsync(ServiceProvider provider, Semente s)
    {
        await AparelhoManda(provider, s, "pronto", metodo: "dinheiro");
        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");
    }

    /// <summary>Recua a Venda (e o recebimento dela, para seguir representado por ela) e/ou grava o cancelamento.</summary>
    private async Task MoverVendaAsync(Semente s, DateTime? vendaEm, DateTime? canceladaEm)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        if (vendaEm is { } dia)
        {
            await db.Set<Venda>().IgnoreQueryFilters().ExecuteUpdateAsync(x => x.SetProperty(v => v.DataVenda, dia));
            await db.Set<PedidoPagamento>().IgnoreQueryFilters().ExecuteUpdateAsync(x => x.SetProperty(p => p.PagoEm, dia));
        }
        if (canceladaEm is { } quando)
            await db.Set<Venda>().IgnoreQueryFilters().ExecuteUpdateAsync(x => x.SetProperty(v => v.CanceladaEm, quando));
    }

    private async Task<DateTime?> CanceladaEm(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return (await db.Set<Venda>().IgnoreQueryFilters().SingleAsync()).CanceladaEm;
    }

    private async Task<List<(Guid Id, Guid? VendaId, decimal Valor)>> SaidasDeVenda(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var saidas = await db.Set<MovimentacaoEstoque>().IgnoreQueryFilters().Where(m => m.EmpresaId == s.EmpresaId
            && m.Tipo == TipoMovimentacaoEstoque.Saida && m.Natureza == NaturezaMovimentacaoEstoque.Venda).ToListAsync();
        return saidas.Select(m => (m.Id, m.VendaId, m.ValorTotal?.Valor ?? 0m)).OrderBy(m => m.Id).ToList();
    }

    private async Task<decimal> TotalComRecebimentosDoDia(ServiceProvider provider, Semente s, DateOnly dia)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
        var caixa = await scope.ServiceProvider.GetRequiredService<ObterCaixaDiaUseCase>()
            .ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, dia));
        return caixa.TotalVendas + caixa.TotalPagamentosPedidos;
    }

    private async Task<decimal> TotalVendasDoDia(ServiceProvider provider, Semente s, DateOnly dia)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
        var caixa = await scope.ServiceProvider.GetRequiredService<ObterCaixaDiaUseCase>()
            .ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, dia));
        return caixa.TotalVendas;
    }
}
