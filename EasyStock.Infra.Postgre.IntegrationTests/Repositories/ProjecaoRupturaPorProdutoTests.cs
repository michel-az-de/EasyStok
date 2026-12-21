using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Analytics.Reposicao;
using EasyStock.Application.UseCases.Inteligencia.ProjecaoRuptura;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Application.UseCases.Caixa;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3931: dois lotes do mesmo produto viram uma linha só, com o saldo somado, lida da empresa inteira (sem loja).</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ProjecaoRupturaPorProdutoTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Produto_com_dois_lotes_aparece_uma_vez_com_o_saldo_somado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        await using var db = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options);
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Ruptura", Documento = empresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Categoria", CriadoEm = agora, AlteradoEm = agora };
        db.Categorias.Add(categoria);
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoria.Id, Nome = "Queijo 3931",
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, QuantidadeMinima = 20, QuantidadeCritica = 5,
            CriadoEm = agora, AlteradoEm = agora
        };
        db.Produtos.Add(produto);
        foreach (var saldo in new[] { 3m, 4m })
            db.ItensEstoque.Add(new ItemEstoque
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produto.Id,
                QuantidadeInicial = Quantidade.From(9m), QuantidadeAtual = Quantidade.From(saldo),
                CustoUnitario = Dinheiro.FromDecimal(10m), Status = StatusItemEstoque.Ok, EntradaEm = agora.AddDays(-5),
                CriadoEm = agora, AlteradoEm = agora
            });
        await db.SaveChangesAsync();

        var analytics = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));
        var reposicao = new ObterReposicaoUseCase(analytics, Substitute.For<IConfiguracaoLojaRepository>(), NullLogger<ObterReposicaoUseCase>.Instance);

        var (itens, total) = await new CalcularProjecaoRupturaUseCase(reposicao, NullLogger<CalcularProjecaoRupturaUseCase>.Instance)
            .ExecuteAsync(new CalcularProjecaoRupturaCommand(empresaId));

        total.Should().Be(1);
        var item = itens.Should().ContainSingle().Subject;
        item.ProdutoId.Should().Be(produto.Id);
        item.QuantidadeAtual.Should().Be(7m);
    }
}
