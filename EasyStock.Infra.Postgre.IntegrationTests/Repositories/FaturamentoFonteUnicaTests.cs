using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Analytics.DashboardFull;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3792: resumo do dia, KPIs e resumo do período devolvem o mesmo faturamento: pedido entregue, pelo instante da entrega,
/// mais venda avulsa, pelo instante da venda. A venda que nasceu de um pedido não conta de novo.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class FaturamentoFonteUnicaTests(PostgreSqlDatabaseFixture fixture)
{
    private sealed record Leitura(ResumoDia Dia, DashboardKpis Kpis, DashboardKpisDelta Delta, DashboardResumo Resumo, decimal? Loja, decimal Serie);

    private sealed class Cenario(Guid empresaId)
    {
        public List<object> Registros { get; } = [];

        public Pedido Pedido(decimal total, DateTime entregueEm, string status = "entregue", Guid? lojaId = null, Guid? vendaId = null)
        {
            var p = Domain.Entities.Pedido.Criar(empresaId);
            (p.Status, p.Total, p.EntreguEm, p.LojaId, p.VendaId) = (status, Dinheiro.FromDecimal(total), entregueEm, lojaId, vendaId);
            Registros.Add(p);
            return p;
        }

        public Guid Venda(decimal total, DateTime em, NaturezaMovimentacaoEstoque natureza = NaturezaMovimentacaoEstoque.Venda,
            bool cancelada = false, Guid? lojaId = null)
        {
            var v = new Venda
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, LojaId = lojaId, Canal = CanalVenda.LojaPropria, Natureza = natureza,
                DataVenda = em, ValorTotal = Dinheiro.FromDecimal(total), CriadoEm = em
            };
            if (cancelada) v.Cancelar(em);
            Registros.Add(v);
            return v.Id;
        }

        public void PedidoDoAparelho(Guid erpPedidoId, Guid vendaId) => Registros.Add(new Order
        {
            Id = Guid.NewGuid().ToString("N"), EmpresaId = empresaId, ClientSnapshotName = "Cliente", Status = "entregue",
            ErpPedidoId = erpPedidoId, ErpVendaId = vendaId
        });
    }

    private async Task<Leitura> LerAsync(Action<Cenario> montar, int dias = 1, Guid? lojaId = null)
    {
        await using var db = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Faturamento", Documento = empresaId.ToString("N")[..14] });
        if (lojaId is { } id) db.Lojas.Add(new Loja { Id = id, EmpresaId = empresaId, Nome = "Loja", Ativa = true });
        await db.SaveChangesAsync();
        var cenario = new Cenario(empresaId);
        montar(cenario);
        db.AddRange(cenario.Registros);
        await db.SaveChangesAsync();

        var repo = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));
        var hoje = HorarioBrasil.Hoje();
        var (de, ate) = HorarioBrasil.JanelaPeriodoUtc(hoje.AddDays(1 - dias), hoje);
        var painel = await new GetDashboardFullUseCase(repo, NullLogger<GetDashboardFullUseCase>.Instance)
            .ExecuteAsync(new GetDashboardFullCommand(empresaId, dias, lojaId, 180));
        return new Leitura(
            await repo.GetResumoDiaAsync(empresaId, lojaId),
            painel.Kpis, painel.Delta,
            await repo.GetDashboardResumoAsync(empresaId, dias, lojaId),
            (await repo.GetComparacaoLojasAsync(empresaId, dias)).SingleOrDefault(l => l.LojaId == lojaId)?.ReceitaPeriodo,
            (await repo.GetReceitaCustoSerieAsync(empresaId, de, ate, lojaId, 180)).Sum(d => d.Receita));
    }

    private static DateTime Hoje => HorarioBrasil.JanelaDiaUtc().IniUtc.AddMinutes(1);
    private static DateTime FimDeOntem => HorarioBrasil.JanelaDiaUtc().IniUtc.AddMinutes(-30); // 23h30 de Brasilia, ja "hoje" em UTC

    [SkippableFact]
    public async Task As_tres_consultas_somam_pedido_entregue_e_venda_avulsa_sem_contar_duas_vezes()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);

        var r = await LerAsync(c =>
        {
            c.Pedido(50m, Hoje);                                                     // entregue sem venda
            c.Venda(30m, Hoje);                                                      // avulsa
            c.Pedido(70m, Hoje, vendaId: c.Venda(70m, Hoje));                        // venda ligada pelo pedido
            c.PedidoDoAparelho(c.Pedido(20m, Hoje).Id, c.Venda(20m, Hoje));          // venda ligada pelo pedido do aparelho
            c.Pedido(60m, Hoje, "cancelado");
            c.Venda(40m, Hoje, cancelada: true);
            c.Venda(100m, Hoje, NaturezaMovimentacaoEstoque.Doacao);
            c.Pedido(15m, FimDeOntem);
            c.Venda(25m, FimDeOntem);
        });

        using var _ = new AssertionScope();
        r.Dia.FaturamentoHoje.Should().Be(170m);
        r.Kpis.Receita.Should().Be(170m);
        r.Resumo.ReceitaEstimadaPeriodo.Should().Be(170m);
        r.Serie.Should().Be(170m);
        r.Dia.PedidosEntreguesHoje.Should().Be(3);
        r.Dia.TicketMedioHoje.Should().Be(42.5m); // 170 por 3 pedidos e 1 venda avulsa
        r.Kpis.TicketMedio.Should().Be(42.5m);
    }

    [SkippableFact]
    public async Task Periodo_de_dois_dias_comeca_na_meia_noite_de_brasilia_de_ontem()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        var inicioDeOntem = HorarioBrasil.JanelaDiaUtc(HorarioBrasil.Hoje().AddDays(-1)).IniUtc;

        var r = await LerAsync(c =>
        {
            c.Pedido(15m, FimDeOntem);
            c.Venda(25m, inicioDeOntem);
            c.Pedido(900m, inicioDeOntem.AddMinutes(-1)); // anteontem
        }, dias: 2);

        using var _ = new AssertionScope();
        r.Dia.FaturamentoHoje.Should().Be(0m);
        r.Kpis.Receita.Should().Be(40m);
        r.Delta.Receita.Should().Be(-95.6m); // 40 contra os 900 dos dois dias anteriores
        r.Resumo.ReceitaEstimadaPeriodo.Should().Be(40m);
    }

    [SkippableFact]
    public async Task Filtro_de_loja_vale_para_pedido_e_para_venda()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        var lojaId = Guid.NewGuid();

        var r = await LerAsync(c =>
        {
            c.Pedido(50m, Hoje, lojaId: lojaId);
            c.Venda(30m, Hoje, lojaId: lojaId);
            c.Pedido(500m, Hoje);
            c.Venda(300m, Hoje);
        }, lojaId: lojaId);

        using var _ = new AssertionScope();
        r.Dia.FaturamentoHoje.Should().Be(80m);
        r.Kpis.Receita.Should().Be(80m);
        r.Loja.Should().Be(80m); // a comparacao de lojas
        r.Resumo.ReceitaEstimadaPeriodo.Should().Be(80m);
    }
}
