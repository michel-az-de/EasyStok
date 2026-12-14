using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3758: o KPI "Pedidos" do dashboard conta só pedido que vale (sem cancelado e sem rascunho de checkout abandonado,
/// de qualquer empresa), e "a receber" acha o pendente mais antigo mesmo com mais de 200 pedidos quitados mais novos.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class DashboardPedidosKpiETetoTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Kpi_de_pedidos_nao_conta_cancelado_nem_rascunho_nem_pedido_de_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        await GravarAsync(empresa, Novo(empresa, 80m, "entregue"), Novo(empresa, 30m, "novo"), Novo(empresa, 20m, "cancelado"), Novo(empresa, 10m, "rascunho"));
        var outra = Guid.NewGuid();
        await GravarAsync(outra, Novo(outra, 99m, "entregue"));

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));
        var kpis = await repo.GetDashboardKpisAsync(empresa, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));

        kpis.Pedidos.Should().Be(2, "cancelado e rascunho não são pedido que vale");
        kpis.PedidosEntregues.Should().Be(1);
        kpis.PedidosPendentes.Should().Be(1, "o rascunho não é pendente");
    }

    [SkippableFact]
    public async Task A_receber_acha_o_pendente_antigo_mesmo_com_mais_de_200_quitados_mais_novos()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var antigos = Enumerable.Range(0, 3).Select(i => Novo(empresa, 40m, "entregue", DateTime.UtcNow.AddDays(-5).AddMinutes(i))).ToArray();
        var quitados = Enumerable.Range(0, 205).Select(i => Quitado(Novo(empresa, 10m, "entregue", DateTime.UtcNow.AddMinutes(-i - 1)))).ToArray();
        await GravarAsync(empresa, [.. antigos, .. quitados]);

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));
        var pendentes = await repo.GetPedidosPendentesAsync(empresa, 30);

        pendentes.Select(p => p.Id).Should().BeEquivalentTo(antigos.Select(p => p.Id),
            "o corte de 200 vinha antes de tirar o quitado e escondia o pendente mais antigo");
    }

    [SkippableFact]
    public async Task A_receber_vem_vazio_quando_nao_ha_pendente()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        await GravarAsync(empresa, Quitado(Novo(empresa, 10m, "entregue")), Quitado(Novo(empresa, 20m, "entregue")));

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));

        (await repo.GetPedidosPendentesAsync(empresa, 30)).Should().BeEmpty();
    }

    private async Task GravarAsync(Guid empresa, params Pedido[] pedidos)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.Empresas.Add(new Empresa { Id = empresa, Nome = "Empresa Kpi", Documento = empresa.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        db.Pedidos.AddRange(pedidos);
        await db.SaveChangesAsync();
    }

    private static Pedido Novo(Guid empresa, decimal total, string status, DateTime? criadoEm = null)
    {
        var pedido = Pedido.Criar(empresa);
        pedido.Status = status;
        pedido.Total = Dinheiro.FromDecimal(total);
        if (criadoEm is { } c) pedido.CriadoEm = c;
        return pedido;
    }

    private static Pedido Quitado(Pedido p)
    {
        p.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = p.Id, Metodo = "pix", Valor = (decimal)p.Total, PagoEm = p.CriadoEm });
        return p;
    }
}
