using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Analytics.DashboardFull;
using EasyStock.Application.UseCases.Analytics.ReceitaCusto;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3792: resumo do dia, KPIs, resumo do período, gráfico e receita por mês devolvem o mesmo faturamento: pedido entregue, pelo
/// instante da entrega, mais venda avulsa, pelo instante da venda. A venda que nasceu de um pedido não conta de novo.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class FaturamentoFonteUnicaTests(PostgreSqlDatabaseFixture fixture)
{
    private sealed record Leitura(ResumoDia Dia, DashboardKpis Kpis, DashboardKpisDelta Delta, DashboardResumo Resumo, decimal? Loja, decimal Serie,
        IReadOnlyList<ReceitaPorPeriodo> Meses);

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

        public void PedidoDoAparelho(Guid? erpPedidoId, Guid vendaId) => Registros.Add(new Order
        {
            Id = Guid.NewGuid().ToString("N"), EmpresaId = empresaId, ClientSnapshotName = "Cliente", Status = "entregue",
            ErpPedidoId = erpPedidoId, ErpVendaId = vendaId
        });
    }

    /// <summary>O SuperAdmin desliga o filtro global de empresa e o papel dos testes não aplica RLS: sobra a empresa que cada consulta passa.</summary>
    private EasyStockDbContext ContextoSemFiltroDeEmpresa()
    {
        var admin = Substitute.For<ICurrentUserAccessor>();
        admin.IsAuthenticated.Returns(true);
        admin.Nivel.Returns(NivelAcesso.SuperAdmin);
        return new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options, admin);
    }

    private async Task<Leitura> LerAsync(Action<Cenario> montar, int dias = 1, Guid? lojaId = null, bool? outraLojaAtiva = null)
    {
        await using var db = ContextoSemFiltroDeEmpresa();
        var empresaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Faturamento", Documento = empresaId.ToString("N")[..14] });
        if (outraLojaAtiva is { } ativa) db.Lojas.Add(new Loja { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Outra", Ativa = ativa });
        if (lojaId is { } id) db.Lojas.Add(new Loja { Id = id, EmpresaId = empresaId, Nome = "Loja", Ativa = true });
        await db.SaveChangesAsync();
        var cenario = new Cenario(empresaId);
        montar(cenario);
        db.AddRange(cenario.Registros);
        await db.SaveChangesAsync();

        var repo = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));
        var painel = await new GetDashboardFullUseCase(repo, NullLogger<GetDashboardFullUseCase>.Instance)
            .ExecuteAsync(new GetDashboardFullCommand(empresaId, dias, lojaId, 180));
        return new Leitura(
            await repo.GetResumoDiaAsync(empresaId, lojaId),
            painel.Kpis, painel.Delta,
            await repo.GetDashboardResumoAsync(empresaId, dias, lojaId),
            (await repo.GetComparacaoLojasAsync(empresaId, dias)).SingleOrDefault(l => l.LojaId == lojaId)?.ReceitaPeriodo,
            (await new GetReceitaCustoUseCase(repo).ExecuteAsync(new GetReceitaCustoCommand(empresaId, dias, lojaId, 180))).Sum(d => d.Receita),
            await repo.GetReceitaPorPeriodoAsync(empresaId, 12, lojaId));
    }

    private static DateTime Hoje => HorarioBrasil.JanelaDiaUtc().IniUtc;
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
            c.PedidoDoAparelho(null, c.Venda(5m, Hoje));                             // o aparelho vendeu sem pedido no ERP: avulsa
            c.Pedido(60m, Hoje, "cancelado", vendaId: c.Venda(60m, Hoje));
            c.Pedido(80m, Hoje, "pronto", vendaId: c.Venda(80m, Hoje));              // so conta quando entregar
            c.Venda(40m, Hoje, cancelada: true);
            c.Venda(100m, Hoje, NaturezaMovimentacaoEstoque.Doacao);
            c.Pedido(15m, FimDeOntem);
            c.Venda(25m, FimDeOntem);
        });

        using var _ = new AssertionScope();
        r.Dia.FaturamentoHoje.Should().Be(175m);
        r.Kpis.Receita.Should().Be(175m);
        r.Resumo.ReceitaEstimadaPeriodo.Should().Be(175m);
        r.Serie.Should().Be(175m);
        r.Dia.PedidosEntreguesHoje.Should().Be(3);
        r.Dia.TicketMedioHoje.Should().Be(35m); // 175 por 3 pedidos e 2 vendas avulsas
        r.Kpis.TicketMedio.Should().Be(35m);
        r.Meses.Sum(m => m.ReceitaBruta).Should().Be(215m); // com os 40 de ontem
        r.Meses.Sum(m => m.TotalVendas).Should().Be(7);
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
            c.Pedido(900m, inicioDeOntem.AddDays(-2).AddMinutes(1)); // o primeiro dos dois dias anteriores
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
            c.Pedido(15m, Hoje, "pronto");
        }, lojaId: lojaId, outraLojaAtiva: true);

        using var _ = new AssertionScope();
        r.Dia.FaturamentoHoje.Should().Be(80m);
        r.Dia.PedidosPendentes.Should().Be(0);
        r.Kpis.Pedidos.Should().Be(1);
        r.Kpis.Receita.Should().Be(80m);
        r.Loja.Should().Be(80m); // a comparacao de lojas
        r.Resumo.ReceitaEstimadaPeriodo.Should().Be(80m);
        r.Meses.Sum(m => m.ReceitaBruta).Should().Be(80m);
    }

    // Pedido do site e do aparelho nasce sem loja: em 14/12/2026 eram 71 dos 71 entregues em producao, numa empresa de uma loja.
    [SkippableFact]
    public async Task Com_uma_loja_so_o_que_nao_tem_loja_conta_nela()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        var lojaId = Guid.NewGuid();

        var r = await LerAsync(c =>
        {
            c.Pedido(50m, Hoje).Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), Metodo = "pix", Valor = 50m, PagoEm = Hoje });
            c.Venda(30m, Hoje);
            c.Pedido(20m, Hoje, lojaId: lojaId);
            c.Pedido(15m, Hoje, "pronto");
        }, lojaId: lojaId, outraLojaAtiva: false); // a loja desativada nao conta como segunda loja

        using var _ = new AssertionScope();
        r.Dia.FaturamentoHoje.Should().Be(100m);
        (r.Dia.PedidosEntreguesHoje, r.Dia.PedidosPendentes, r.Dia.ValorPedidosPendentes, r.Dia.ValorPixHoje).Should().Be((2, 1, 15m, 50m));
        r.Kpis.Receita.Should().Be(100m);
        (r.Kpis.Pedidos, r.Kpis.PedidosEntregues, r.Kpis.PedidosPendentes).Should().Be((3, 2, 1));
        r.Loja.Should().Be(100m);
        r.Resumo.ReceitaEstimadaPeriodo.Should().Be(100m);
        r.Serie.Should().Be(100m);
    }

    // 23h30 do ultimo dia do mes em Brasilia ja e o mes seguinte em UTC.
    [SkippableFact]
    public async Task Receita_por_mes_usa_o_mes_de_Brasilia()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        var hoje = HorarioBrasil.Hoje();
        var viradaDoMes = HorarioBrasil.JanelaMesUtc(hoje).IniUtc;

        var r = await LerAsync(c => c.Pedido(50m, viradaDoMes.AddMinutes(-30)));

        var anterior = hoje.AddMonths(-1);
        r.Meses.Should().ContainSingle().Which.Should().Match<ReceitaPorPeriodo>(m => m.Ano == anterior.Year && m.Mes == anterior.Month);
    }

    [SkippableFact]
    public async Task Itens_do_mes_vem_do_pedido_entregue_sem_a_linha_de_frete()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);

        var r = await LerAsync(c =>
        {
            var pedido = c.Pedido(50m, Hoje);
            pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), Nome = "Lasanha", Quantidade = 1.5m, PrecoUnitario = 20m, Subtotal = 30m, CriadoEm = Hoje });
            pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), Nome = PedidoItem.PrefixoDoFrete + "Centro", Quantidade = 1m, PrecoUnitario = 20m, Subtotal = 20m, CriadoEm = Hoje });
        });

        r.Meses.Should().ContainSingle().Which.Should().Match<ReceitaPorPeriodo>(m =>
            m.ReceitaBruta == 50m && m.TotalVendas == 1 && m.TotalItensVendidos == 1.5m && m.TicketMedio == 50m);
    }
}
