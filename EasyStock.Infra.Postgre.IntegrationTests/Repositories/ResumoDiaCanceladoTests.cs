using EasyStock.Application.Common;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using FluentAssertions.Execution;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

[Collection("PostgreSqlTestCollection")]
public sealed class ResumoDiaCanceladoTests(PostgreSqlDatabaseFixture fixture)
{
    // relatorios-1 e 7 (#3758): pedido entregue hoje e cancelado depois (EntreguEm fica) nao entra em faturamento,
    // ticket nem Pix do dia; rascunho de checkout abandonado nao e pedido pendente.
    [SkippableFact]
    public async Task ResumoDia_ignoraPedidoCanceladoERascunho()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Resumo cancelado", Documento = empresaId.ToString("N")[..14] });
        db.SetMobileTenantContext(empresaId);
        var (inicio, _) = HorarioBrasil.JanelaDiaUtc();
        Pedido Novo(string status, decimal total, DateTime? entregueEm, decimal pix)
        {
            var p = Pedido.Criar(empresaId);
            p.Status = status;
            p.Total = Dinheiro.FromDecimal(total);
            p.EntreguEm = entregueEm;
            p.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = p.Id, Metodo = "pix", Valor = pix, PagoEm = inicio.AddHours(1) });
            return p;
        }
        db.Pedidos.AddRange(
            Novo("entregue", 30m, inicio.AddHours(1), 30m),
            Novo("cancelado", 50m, inicio.AddHours(2), 50m),
            Novo("rascunho", 70m, null, 0m),
            Novo("aguardando", 10m, null, 0m),
            Novo("aguardando_aceite_canal", 25m, null, 0m)); // #3962: sem aceite nao e pendente da loja
        await db.SaveChangesAsync();

        var r = await new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db))).GetResumoDiaAsync(empresaId);

        using var _ = new AssertionScope();
        r.PedidosEntreguesHoje.Should().Be(1);
        r.FaturamentoHoje.Should().Be(30m);
        r.TicketMedioHoje.Should().Be(30m);
        r.ValorPixHoje.Should().Be(30m);
        r.PedidosPendentes.Should().Be(1);
        r.ValorPedidosPendentes.Should().Be(10m);
    }
}
