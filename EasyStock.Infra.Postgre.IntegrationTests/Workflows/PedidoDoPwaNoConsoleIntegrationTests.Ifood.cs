using EasyStock.Application.Common;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.FecharCaixa;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Entities;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    // F1.6 (#3862): o dinheiro do iFood é repassado à loja e nunca passa pela gaveta. O pedido entregue vira Venda
    // (Pedido.VendaId) com o total cheio; o pagamento "ifood" fica fora da gaveta e a Venda o desconta. Nenhum caminho
    // (dia aberto, dia fechado, resto na entrega) pode mexer no saldo esperado, na gaveta nem na soma das linhas.
    // Total do pedido do aparelho: 2 lasanhas de R$ 30.
    private const decimal TotalDoPedidoIfood = 60m;

    private sealed record FotoDoCaixa(decimal SaldoEsperado, decimal Gaveta, decimal SomaDasLinhas, decimal Vendas,
        decimal Pagamentos, decimal AReceberIfood, decimal PosFechamento, bool Fechado);

    private async Task<FotoDoCaixa> FotografarAsync(ServiceProvider provider, Semente s, DateOnly dia)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
        var c = await scope.ServiceProvider.GetRequiredService<ObterCaixaDiaUseCase>()
            .ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, dia));
        return new(c.SaldoEsperado, GavetaCaixa.DinheiroNaGaveta(c), (c.LinhasExtras ?? []).Sum(l => l.Valor),
            c.TotalVendas, c.TotalPagamentosPedidos, c.AReceberIfood, c.PosFechamento, c.Fechado);
    }

    private async Task AbrirCaixaAsync(Semente s, DateTime em, decimal troco)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        db.MovimentosCaixa.Add(MovimentoCaixa.Criar(s.EmpresaId, "abertura", troco, em, null));
        await db.SaveChangesAsync();
    }

    private async Task PagarPeloIfoodAsync(Semente s, decimal valor, DateTime pagoEm)
    {
        var pedidoId = await PedidoDoErp(s);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        db.Set<PedidoPagamento>().Add(new PedidoPagamento
        {
            Id = Guid.NewGuid(), PedidoId = pedidoId, Metodo = "ifood", Valor = valor, PagoEm = pagoEm,
            Referencia = $"ifood-{Guid.NewGuid():N}"[..20], RegistradoPorNome = "iFood"
        });
        await db.SaveChangesAsync();
    }

    private async Task<List<Venda>> VendasDaEmpresaAsync(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<Venda>().IgnoreQueryFilters().Where(v => v.EmpresaId == s.EmpresaId).ToListAsync();
    }

    [SkippableFact]
    public async Task Pedido_entregue_com_VendaId_nao_soma_ifood_duas_vezes_no_dia_aberto()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AbrirCaixaAsync(s, DateTime.UtcNow.AddMinutes(-5), 100m);
        await AparelhoManda(provider, s, "pronto", metodo: "dinheiro");
        var antes = await FotografarAsync(provider, s, Hoje);
        await PagarPeloIfoodAsync(s, TotalDoPedidoIfood, DateTime.UtcNow);
        var comIfood = await FotografarAsync(provider, s, Hoje);

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var depois = await FotografarAsync(provider, s, Hoje);
        var venda = (await VendasDaEmpresaAsync(s)).Should().ContainSingle("o pedido entregue virou Venda").Subject;
        using (new AssertionScope())
        {
            venda.ValorTotal!.Valor.Should().Be(TotalDoPedidoIfood, "a Venda carrega o total cheio; o caixa é que a desconta");
            (await PagamentosDoPedido(s)).Should().ContainSingle(p => p.Metodo == "ifood", "o pagamento já cobria o total: nada de resto");
            comIfood.Should().Be(antes with { AReceberIfood = TotalDoPedidoIfood }, "o iFood só aparece em 'a receber'");
            depois.Should().Be(comIfood, "entregar não mexe em saldo, gaveta, linhas nem totais");
            depois.SaldoEsperado.Should().Be(100m);
            depois.Gaveta.Should().Be(antes.Gaveta);
            (depois.Vendas + depois.Pagamentos).Should().Be(0m);
            depois.SomaDasLinhas.Should().Be(0m);
        }
    }

    [SkippableFact]
    public async Task Pedido_entregue_com_VendaId_nao_soma_ifood_duas_vezes_no_dia_fechado()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var ontem = DateTime.UtcNow.AddDays(-1);
        await AbrirCaixaAsync(s, ontem, 100m);
        await AparelhoManda(provider, s, "pronto", metodo: "dinheiro");
        // Pedido agendado, pago pelo iFood em D (ontem); D fecha; a loja entrega em D+1 (hoje).
        await PagarPeloIfoodAsync(s, TotalDoPedidoIfood, ontem.AddSeconds(1));
        await using (var escopo = provider.CreateAsyncScope())
        {
            escopo.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
            var fechamento = await escopo.ServiceProvider.GetRequiredService<FecharCaixaUseCase>()
                .ExecuteAsync(new FecharCaixaCommand(s.EmpresaId, ValorContado: 100m));
            fechamento.Data.Should().Be(Ontem, "o caixa esquecido fecha no dia da abertura");
        }
        var fechadoAntes = await FotografarAsync(provider, s, Ontem);
        var hojeAntes = await FotografarAsync(provider, s, Hoje);

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var fechadoDepois = await FotografarAsync(provider, s, Ontem);
        var hojeDepois = await FotografarAsync(provider, s, Hoje);
        var venda = (await VendasDaEmpresaAsync(s)).Should().ContainSingle().Subject;
        using (new AssertionScope())
        {
            HorarioBrasil.DataOperacional(venda.DataVenda).Should().Be(Ontem, "a Venda herda o instante do recebimento integral (D), não o da entrega");
            fechadoAntes.Fechado.Should().BeTrue();
            fechadoAntes.AReceberIfood.Should().Be(TotalDoPedidoIfood);
            fechadoDepois.Should().Be(fechadoAntes, "D fechado não muda com a Venda que chega em D+1");
            fechadoDepois.PosFechamento.Should().Be(0m, "nada entra em D depois de fechar");
            fechadoDepois.SaldoEsperado.Should().Be(100m);
            hojeDepois.Should().Be(hojeAntes);
            (hojeDepois.Vendas + hojeDepois.Pagamentos).Should().Be(0m);
        }
    }

    [SkippableFact]
    public async Task Resto_do_pedido_entregue_no_metodo_do_aparelho_soma_uma_vez_e_o_ifood_fica_de_fora()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AbrirCaixaAsync(s, DateTime.UtcNow.AddMinutes(-5), 100m);
        await AparelhoManda(provider, s, "pronto", metodo: "dinheiro");
        await PagarPeloIfoodAsync(s, 40m, DateTime.UtcNow);

        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");

        var pagamentos = await PagamentosDoPedido(s);
        var depois = await FotografarAsync(provider, s, Hoje);
        using (new AssertionScope())
        {
            // OrderLinker (EnsurePagamentoEntregueAsync): o resto (total menos o já recebido) entra no método do aparelho.
            pagamentos.Select(p => (p.Metodo, p.Valor)).Should().BeEquivalentTo(new[] { ("ifood", 40m), ("dinheiro", 20m) });
            (depois.Vendas + depois.Pagamentos).Should().Be(20m, "só os R$ 20 cobrados na entrega entram, uma vez");
            depois.SaldoEsperado.Should().Be(120m);
            depois.Gaveta.Should().Be(120m);
            depois.SomaDasLinhas.Should().Be(20m);
            depois.AReceberIfood.Should().Be(40m);
        }
    }
}
