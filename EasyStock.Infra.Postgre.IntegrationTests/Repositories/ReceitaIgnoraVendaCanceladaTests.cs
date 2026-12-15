using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3754: a reentrega de um pedido cancelado deixa DUAS vendas (a cancelada e a nova), de R$ 60 cada. Relatório de receita
/// só conta a que vale. Cenário: cancelada 60 (fora), reentrega 60 (conta) e uma venda legada de R$ 10 marcada só em
/// Observacoes, sem CanceladaEm (conta, sem backfill). Esperado: receita 70, 2 vendas.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ReceitaIgnoraVendaCanceladaTests(PostgreSqlDatabaseFixture fixture)
{
    private async Task<(EasyStockDbContext Db, AnalyticsRepository Repo, Guid EmpresaId)> PrepararAsync(bool loteSemLoja = false)
    {
        var db = fixture.CreateDbContext();
        var repo = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));
        var empresaId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        db.SetMobileTenantContext(empresaId);
        var categoriaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Empresa Cancelada", Documento = empresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        db.Categorias.Add(new Categoria { Id = categoriaId, EmpresaId = empresaId, Nome = "Cat", CriadoEm = agora, AlteradoEm = agora });
        db.Lojas.Add(new Loja { Id = lojaId, EmpresaId = empresaId, Nome = "Loja", Ativa = true, CriadoEm = agora, AlteradoEm = agora });
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoriaId, Nome = "Prod", Tipo = TipoProduto.Fisico,
            SkuBase = CodigoSku.From("SKU3754"), Status = StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora
        };
        db.Produtos.Add(produto);
        var item = new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produto.Id, LojaId = loteSemLoja ? null : lojaId,
            QuantidadeAtual = Quantidade.From(10), QuantidadeInicial = Quantidade.From(10),
            CustoUnitario = Dinheiro.FromDecimal(5m), PrecoVendaSugerido = Dinheiro.FromDecimal(10m),
            EntradaEm = agora, Status = StatusItemEstoque.Ok, CriadoEm = agora, AlteradoEm = agora
        };
        db.ItensEstoque.Add(item);
        foreach (var (valor, cancelada, obs) in new[] { (60m, true, (string?)null), (60m, false, null), (10m, false, "Venda cancelada (legado)") })
        {
            var venda = new Venda
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, LojaId = lojaId, Canal = CanalVenda.LojaPropria,
                Natureza = NaturezaMovimentacaoEstoque.Venda, DataVenda = agora,
                ValorTotal = Dinheiro.FromDecimal(valor), Observacoes = obs, CriadoEm = agora
            };
            if (cancelada) venda.Cancelar(agora);
            db.Vendas.Add(venda);
            // Como o aparelho grava: a saida nasce sem VendaId; o cancelamento a carimba e gera o estorno (Entrada, Natureza Estorno).
            var saida = new MovimentacaoEstoque
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, VendaId = cancelada ? null : venda.Id, ItemEstoqueId = item.Id, ProdutoId = produto.Id,
                Tipo = TipoMovimentacaoEstoque.Saida, Natureza = NaturezaMovimentacaoEstoque.Venda,
                Quantidade = Quantidade.From(1), ValorUnitario = Dinheiro.FromDecimal(valor),
                ValorTotal = Dinheiro.FromDecimal(valor), DataMovimentacao = agora, CriadoEm = agora
            };
            db.MovimentacoesEstoque.Add(saida);
            if (!cancelada) continue;
            saida.EstornadaEm = agora;
            db.MovimentacoesEstoque.Add(MovimentacaoEstoque.CriarEstorno(Guid.NewGuid(), saida, agora, null, agora));
        }
        db.MovimentacoesEstoque.Add(Movimento(empresaId, item.Id, produto.Id, null, TipoMovimentacaoEstoque.Entrada, 7m, agora)); // compra
        await db.SaveChangesAsync();
        return (db, repo, empresaId);
    }

    private static MovimentacaoEstoque Movimento(Guid empresaId, Guid itemId, Guid produtoId, Guid? vendaId, TipoMovimentacaoEstoque tipo, decimal valor, DateTime agora) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, VendaId = vendaId, ItemEstoqueId = itemId, ProdutoId = produtoId,
        Tipo = tipo, Natureza = NaturezaMovimentacaoEstoque.Venda, Quantidade = Quantidade.From(1),
        ValorUnitario = Dinheiro.FromDecimal(valor), ValorTotal = Dinheiro.FromDecimal(valor), DataMovimentacao = agora, CriadoEm = agora
    };

    [SkippableFact]
    public async Task ReceitaPorPeriodo_naoContaVendaCancelada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (_, repo, empresaId) = await PrepararAsync();
        var mes = (await repo.GetReceitaPorPeriodoAsync(empresaId, 12)).Single();
        mes.ReceitaBruta.Should().Be(70m);
        mes.TotalVendas.Should().Be(2);
    }

    [SkippableFact]
    public async Task VendasPorCanal_naoContaVendaCancelada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (_, repo, empresaId) = await PrepararAsync();
        var canal = (await repo.GetVendasPorCanalAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1))).Single();
        canal.ReceitaTotal.Should().Be(70m);
        canal.TotalVendas.Should().Be(2);
    }

    [SkippableFact]
    public async Task DashboardKpis_naoContaVendaCancelada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (_, repo, empresaId) = await PrepararAsync();
        var kpis = await repo.GetDashboardKpisAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        kpis.Receita.Should().Be(70m);
        kpis.TicketMedio.Should().Be(35m);
    }

    [SkippableFact]
    public async Task DashboardKpis_custoEMargem_naoContamVendaCancelada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (_, repo, empresaId) = await PrepararAsync();
        var kpis = await repo.GetDashboardKpisAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        // custo unitario 5: reentrega conta UMA vez (5) + legado (5) = 10; a cancelada (5) fica fora. Margem (70-10)/70.
        kpis.MargemBruta.Should().Be(85.7m);
    }

    // #3792: em 14/12/2026 os 127 lotes de produção estavam sem loja. Com uma loja só, o custo deles entra na margem dela.
    [SkippableFact]
    public async Task DashboardKpis_daLojaUnica_contaOCustoDoLoteSemLoja()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (db, repo, empresaId) = await PrepararAsync(loteSemLoja: true);
        var lojaId = await db.Lojas.Where(l => l.EmpresaId == empresaId).Select(l => l.Id).SingleAsync();
        var kpis = await repo.GetDashboardKpisAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), lojaId);
        kpis.MargemBruta.Should().Be(85.7m);
    }

    [SkippableFact]
    public async Task ReceitaCustoSerie_naoContaVendaCancelada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (_, repo, empresaId) = await PrepararAsync();
        var serie = await repo.GetReceitaCustoSerieAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        serie.Sum(d => d.Receita).Should().Be(70m);
    }

    // #3792: o grafico receita x custo segue a regra do KPI de margem; com uma loja so, o lote sem loja conta nela.
    [SkippableFact]
    public async Task ReceitaCustoSerie_daLojaUnica_contaOCustoDoLoteSemLoja()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (db, repo, empresaId) = await PrepararAsync(loteSemLoja: true);
        var lojaId = await db.Lojas.Where(l => l.EmpresaId == empresaId).Select(l => l.Id).SingleAsync();
        var serie = await repo.GetReceitaCustoSerieAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), lojaId);
        serie.Sum(d => d.Receita).Should().Be(70m);
        serie.Sum(d => d.Custo).Should().Be(7m);
    }

    [SkippableFact]
    public async Task ReceitaCustoSerie_custo_naoContaEstornoDeVenda()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (_, repo, empresaId) = await PrepararAsync();
        var serie = await repo.GetReceitaCustoSerieAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        serie.Sum(d => d.Custo).Should().Be(7m); // so a compra; o estorno da venda cancelada (5) nao e compra
    }

    [SkippableFact]
    public async Task DashboardResumo_receitaEstimada_naoContaVendaCancelada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (_, repo, empresaId) = await PrepararAsync();
        (await repo.GetDashboardResumoAsync(empresaId, 30)).ReceitaEstimadaPeriodo.Should().Be(70m);
    }

    [SkippableFact]
    public async Task ComparacaoLojas_receitaDoPeriodo_naoContaVendaCancelada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (_, repo, empresaId) = await PrepararAsync();
        (await repo.GetComparacaoLojasAsync(empresaId, 30)).Single().ReceitaPeriodo.Should().Be(70m);
    }

    /// <summary>#3792: o estorno do Web marca só a saída (<c>EstornadaEm</c>); a venda segue sem <c>CanceladaEm</c>. O faturamento perde o que voltou.</summary>
    [SkippableTheory]
    [InlineData(10, 60, 1, 0)] // toda a venda de 10: ela sai da conta
    [InlineData(4, 66, 2, 1)]  // parte dela: um dos dois itens voltou
    public async Task Faturamento_abate_a_saida_estornada_da_venda_avulsa(decimal estornado, decimal esperado, int vendas, int itens)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (db, repo, empresaId) = await PrepararAsync();
        var saida = await db.MovimentacoesEstoque.SingleAsync(m => m.EmpresaId == empresaId && m.Venda!.Observacoes != null);
        (saida.ValorTotal, saida.EstornadaEm) = (Dinheiro.FromDecimal(estornado), DateTime.UtcNow);
        db.ItensVenda.Add(new ItemVenda
        {
            Id = Guid.NewGuid(), VendaId = saida.VendaId!.Value, ItemEstoqueId = saida.ItemEstoqueId, ProdutoId = saida.ProdutoId,
            Quantidade = Quantidade.From(2), PrecoUnitario = Dinheiro.FromDecimal(5m), PrecoTotal = Dinheiro.FromDecimal(10m), CriadoEm = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        using var _ = new AssertionScope();
        (await repo.GetResumoDiaAsync(empresaId)).FaturamentoHoje.Should().Be(esperado);
        (await repo.GetDashboardKpisAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow)).Receita.Should().Be(esperado);
        (await repo.GetDashboardResumoAsync(empresaId, 30)).ReceitaEstimadaPeriodo.Should().Be(esperado);
        (await repo.GetReceitaCustoSerieAsync(empresaId, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow)).Sum(d => d.Receita).Should().Be(esperado);
        var mes = (await repo.GetReceitaPorPeriodoAsync(empresaId, 12)).Single();
        (mes.ReceitaBruta, mes.TotalVendas, mes.TotalItensVendidos).Should().Be((esperado, vendas, (decimal)itens));
    }
}
