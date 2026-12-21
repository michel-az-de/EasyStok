using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3905: lote vendido por peso (0,4 kg + 0,4 kg) soma 0,8 no painel e nos alertas, sem arredondar por linha.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class AnalyticsFracionadaDashboardTests(PostgreSqlDatabaseFixture fixture)
{
    private EasyStockDbContext CriarContexto() =>
        new(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    private static AnalyticsRepository CriarRepo(EasyStockDbContext db) =>
        new(db, new CaixaSaldoCalculator(new CaixaRepository(db)));

    private async Task<(Guid EmpresaId, Guid LojaId)> PrepararDoisLotesAsync()
    {
        await using var db = CriarContexto();
        var empresaId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Fracionada", Documento = empresaId.ToString("N")[..14],
            CriadoEm = agora, AlteradoEm = agora
        });
        var loja = Loja.Criar(empresaId, "Loja");
        db.Lojas.Add(loja);
        var categoria = new Categoria
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Categoria", CriadoEm = agora, AlteradoEm = agora
        };
        db.Categorias.Add(categoria);
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoria.Id,
            Nome = "Queijo a peso", Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo,
            CriadoEm = agora, AlteradoEm = agora
        };
        db.Produtos.Add(produto);
        for (var n = 0; n < 2; n++)
            db.ItensEstoque.Add(new ItemEstoque
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produto.Id, LojaId = loja.Id,
                QuantidadeInicial = Quantidade.From(0.4m), QuantidadeAtual = Quantidade.From(0.4m),
                CustoUnitario = Dinheiro.FromDecimal(10m), PrecoVendaSugerido = Dinheiro.FromDecimal(15m),
                EntradaEm = agora, UltimaMovimentacaoEm = agora.AddDays(-1), Status = StatusItemEstoque.Ok,
                ValidadeEm = Validade.From(agora.Date.AddDays(3)),
                CriadoEm = agora, AlteradoEm = agora
            });
        await db.SaveChangesAsync();
        return (empresaId, loja.Id);
    }

    [SkippableFact]
    public async Task Dashboard_soma_lotes_fracionados_sem_arredondar_por_linha()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");
        var (empresaId, lojaId) = await PrepararDoisLotesAsync();
        await using var db = CriarContexto();
        db.SetMobileTenantContext(empresaId);

        var resumo = await CriarRepo(db).GetDashboardResumoAsync(empresaId, lojaId: lojaId);

        Convert.ToDecimal(resumo.QuantidadeTotalEmEstoque).Should().Be(0.8m);
    }

    [SkippableFact]
    public async Task Kpis_somam_lotes_fracionados_sem_arredondar_por_linha()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");
        var (empresaId, lojaId) = await PrepararDoisLotesAsync();
        await using var db = CriarContexto();
        db.SetMobileTenantContext(empresaId);

        var kpis = await CriarRepo(db).GetDashboardKpisAsync(empresaId, DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, lojaId);

        Convert.ToDecimal(kpis.ItensEmEstoque).Should().Be(0.8m);
    }

    [SkippableFact]
    public async Task Alertas_de_validade_preservam_a_quantidade_fracionada_do_lote()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");
        var (empresaId, lojaId) = await PrepararDoisLotesAsync();
        await using var db = CriarContexto();
        db.SetMobileTenantContext(empresaId);

        var (items, _) = await CriarRepo(db).GetAlertasValidadeAsync(empresaId, 30, 1, 20, lojaId);

        items.Should().HaveCount(2);
        items.Select(i => Convert.ToDecimal(i.QuantidadeAtual)).Should().AllBeEquivalentTo(0.4m);
    }
}
