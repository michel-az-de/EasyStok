using EasyStock.Application.Common;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using Microsoft.Extensions.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    // pwa-mobile-1 (#3754): cancelar o pedido entregue só carimbava texto na Venda e a receita seguia no caixa. As
    // saídas do pedido do aparelho levam a Venda e o valor dela, e o estorno que já existe abate no dia do cancelamento.
    [SkippableFact]
    public async Task PedidoDoAparelhoEntregueECancelado_OValorDaVendaSaiDoCaixaDeHoje()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", metodo: "dinheiro");
        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");
        var hoje = HorarioBrasil.DataOperacional(DateTime.UtcNow);
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(60m, "a entrega põe a Venda no caixa");

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var venda = await leitura.Set<Venda>().SingleAsync();
        var estornadas = await leitura.Set<MovimentacaoEstoque>()
            .Where(m => m.VendaId == venda.Id && m.Tipo == TipoMovimentacaoEstoque.Saida && m.EstornadaEm != null).ToListAsync();
        estornadas.Should().NotBeEmpty();
        estornadas.Sum(m => m.ValorTotal!.Valor).Should().Be(venda.ValorTotal.Valor, "o estorno abate exatamente o valor da Venda");
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(0m, "o valor sai do caixa de hoje");
        (await Saldo(s)).Should().Be(10m);
    }

    // Reenvio do mesmo cancelamento (o aparelho repete até confirmar): o abatimento entra uma vez só.
    [SkippableFact]
    public async Task CancelamentoReenviado_NaoAbateOCaixaDuasVezes()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", metodo: "dinheiro");
        await AparelhoManda(provider, s, "entregue", metodo: "dinheiro");
        var hoje = HorarioBrasil.DataOperacional(DateTime.UtcNow);

        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");
        await AparelhoManda(provider, s, "cancelado", metodo: "dinheiro");

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var venda = await leitura.Set<Venda>().SingleAsync();
        var estornadas = await leitura.Set<MovimentacaoEstoque>()
            .Where(m => m.VendaId == venda.Id && m.Tipo == TipoMovimentacaoEstoque.Saida && m.EstornadaEm != null).ToListAsync();
        estornadas.Sum(m => m.ValorTotal!.Valor).Should().Be(venda.ValorTotal.Valor);
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(0m, "o segundo envio não abate de novo");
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
