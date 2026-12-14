using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3758 relatorios-4: a margem por produto so considera saida de Venda e e margem bruta sobre o preco (a do dashboard).
/// #3758 relatorios-9: o KPI de estoque critico e o donut usam a mesma regra e a mesma base de lotes.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class MargemEEstoqueCriticoTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Margem_e_bruta_sobre_o_preco_e_ignora_saida_que_nao_e_venda_e_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var outra = Guid.NewGuid();
        var (produto, lote) = await SemearAsync(empresa, "Bolo", 10m, 100, StatusItemEstoque.Ok, 0);
        var (_, loteZero) = await SemearAsync(empresa, "Brinde", 10m, 100, StatusItemEstoque.Ok, 0);
        var (produtoOutra, loteOutra) = await SemearAsync(outra, "Bolo de outra", 1m, 100, StatusItemEstoque.Ok, 0);
        await GravarSaidasAsync(
            Saida(lote, 2, 20m, NaturezaMovimentacaoEstoque.Venda),
            Saida(lote, 5, 1m, NaturezaMovimentacaoEstoque.Perda),
            Saida(lote, 3, 1m, NaturezaMovimentacaoEstoque.Doacao),
            Saida(lote, 1, 1m, NaturezaMovimentacaoEstoque.Vencimento),
            Saida(loteZero, 1, 0m, NaturezaMovimentacaoEstoque.Venda),
            Saida(loteOutra, 4, 8m, NaturezaMovimentacaoEstoque.Venda));

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));
        var (itens, _) = await repo.GetMargemPorProdutoAsync(empresa, 30, 1, 20);

        itens.Should().NotContain(i => i.ProdutoId == produtoOutra, "o numero de uma empresa nao entra na outra");
        var bolo = itens.Single(i => i.ProdutoId == produto);
        bolo.PrecoMedioVenda.Should().Be(20m, "perda, doacao e vencimento nao entram na media de preco");
        bolo.QuantidadeVendida.Should().Be(2m);
        bolo.MargemPercentual.Should().Be(50m, "(20 - 10) / 20 e margem bruta; sobre o custo seria 100");
        itens.Single(i => i.ProdutoId != produto).MargemPercentual.Should().Be(0m, "preco zero nao divide por zero");
    }

    [SkippableFact]
    public async Task Card_conta_esgotado_e_kpi_e_donut_medem_so_o_estoque_vivo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var outra = Guid.NewGuid();
        await SemearAsync(empresa, "Ok", 5m, 10, StatusItemEstoque.Ok, 1);
        await SemearAsync(empresa, "Esgotado", 5m, 0, StatusItemEstoque.Esgotado, 1);
        await SemearAsync(empresa, "Critico", 5m, 1, StatusItemEstoque.Critical, 0);
        await SemearAsync(empresa, "Descartado", 5m, 4, StatusItemEstoque.Descartado, 0);
        await SemearAsync(outra, "Esgotado de outra", 5m, 0, StatusItemEstoque.Esgotado, 1);
        await SemearAsync(outra, "Esgotado de outra 2", 5m, 0, StatusItemEstoque.Esgotado, 1);

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));
        var card = await repo.GetDashboardResumoAsync(empresa, 30);
        var kpis = await repo.GetDashboardKpisAsync(empresa, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        var donut = await repo.GetEstoqueStatusDistribuicaoAsync(empresa);

        card.AlertasEstoqueBaixo.Should().Be(2, "card = Critical + Esgotado (BUG-05); a outra empresa fica fora");
        donut.Critico.Should().Be(1, "o esgotado nao entra: so o Critical com saldo");
        donut.Total.Should().Be(2, "estoque vivo: sem esgotado (sem saldo) nem descartado");
        kpis.PercentualCritico.Should().Be(50m, "1 de 2 lotes vivos");
        kpis.LotesAtivos.Should().Be(2, "so os lotes com saldo");
        (kpis.PercentualCritico * donut.Total / 100m).Should().Be(donut.Critico, "KPI e donut dao o mesmo numero de critico");
    }

    [SkippableFact]
    public async Task Estoque_critico_do_kpi_e_do_donut_usam_a_mesma_regra_e_a_mesma_base()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        await SemearAsync(empresa, "Ok", 5m, 10, StatusItemEstoque.Ok, 1);
        await SemearAsync(empresa, "Abaixo da minima", 5m, 3, StatusItemEstoque.Warn, 5);
        await SemearAsync(empresa, "Critico", 5m, 1, StatusItemEstoque.Critical, 0);
        await SemearAsync(empresa, "Descartado", 5m, 4, StatusItemEstoque.Descartado, 0);

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));
        var kpis = await repo.GetDashboardKpisAsync(empresa, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        var donut = await repo.GetEstoqueStatusDistribuicaoAsync(empresa);

        kpis.PercentualCritico.Should().Be(33.3m, "1 de 3 lotes ativos: o abaixo da minima e atencao, nao critico");
        donut.Critico.Should().Be(1, "mesma regra do KPI: so Critical e Esgotado");
        donut.Total.Should().Be(3, "o descartado fica fora do donut como fica fora do KPI");
        donut.Atencao.Should().Be(1);
    }

    private async Task<(Guid ProdutoId, ItemEstoque Lote)> SemearAsync(Guid empresa, string nome, decimal custo, int qtd, StatusItemEstoque status, int minima)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        var agora = DateTime.UtcNow;
        if (!db.Empresas.Any(e => e.Id == empresa))
            db.Empresas.Add(new Empresa { Id = empresa, Nome = "Empresa Margem", Documento = empresa.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        var loja = db.Lojas.FirstOrDefault(l => l.EmpresaId == empresa) ?? Loja.Criar(empresa, "Loja");
        if (db.Entry(loja).State == Microsoft.EntityFrameworkCore.EntityState.Detached) db.Lojas.Add(loja);
        var categoria = db.Categorias.FirstOrDefault(c => c.EmpresaId == empresa)
            ?? new Categoria { Id = Guid.NewGuid(), EmpresaId = empresa, Nome = "Categoria", CriadoEm = agora, AlteradoEm = agora };
        if (db.Entry(categoria).State == Microsoft.EntityFrameworkCore.EntityState.Detached) db.Categorias.Add(categoria);
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresa, CategoriaId = categoria.Id, Nome = nome,
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora
        };
        db.Produtos.Add(produto);
        var lote = new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = empresa, ProdutoId = produto.Id, LojaId = loja.Id,
            QuantidadeInicial = Quantidade.From(100), QuantidadeAtual = Quantidade.From(qtd), QuantidadeMinima = minima,
            CustoUnitario = Dinheiro.FromDecimal(custo), EntradaEm = agora, Status = status, CriadoEm = agora, AlteradoEm = agora
        };
        db.ItensEstoque.Add(lote);
        await db.SaveChangesAsync();
        return (produto.Id, lote);
    }

    private async Task GravarSaidasAsync(params MovimentacaoEstoque[] saidas)
    {
        await using var db = fixture.CreateDbContext();
        db.MovimentacoesEstoque.AddRange(saidas);
        await db.SaveChangesAsync();
    }

    private static MovimentacaoEstoque Saida(ItemEstoque lote, int qtd, decimal unitario, NaturezaMovimentacaoEstoque natureza) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = lote.EmpresaId, ProdutoId = lote.ProdutoId, ItemEstoqueId = lote.Id,
        Tipo = TipoMovimentacaoEstoque.Saida, Natureza = natureza, Quantidade = Quantidade.From(qtd),
        ValorUnitario = Dinheiro.FromDecimal(unitario), ValorTotal = Dinheiro.FromDecimal(unitario * qtd),
        DataMovimentacao = DateTime.UtcNow.AddHours(-1), CriadoEm = DateTime.UtcNow
    };
}
