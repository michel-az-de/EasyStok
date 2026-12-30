using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.GerenciarProduto;
using EasyStock.Application.UseCases.GerenciarProduto.Comandos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #4143 contra Postgres real e o DI de produção: variação com lote tem chave estrangeira; apagar e recriar
/// derrubava a edição inteira do produto.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class EditarProdutoVariacoesIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Trocar_so_o_nome_do_produto_com_variacao_em_estoque_grava_e_mantem_o_id()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var variacaoId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Variações", Documento = empresaId.ToString("N")[..14],
                CriadoEm = agora, AlteradoEm = agora });
            var loja = Loja.Criar(empresaId, "Loja");
            db.Lojas.Add(loja);
            db.Categorias.Add(new Categoria { Id = categoriaId, EmpresaId = empresaId, Nome = "Massas", CriadoEm = agora, AlteradoEm = agora });
            db.Produtos.Add(new Produto { Id = produtoId, EmpresaId = empresaId, CategoriaId = categoriaId, Nome = "Lasanha",
                Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora });
            db.ProdutosVariacao.Add(new ProdutoVariacao { Id = variacaoId, EmpresaId = empresaId, ProdutoId = produtoId,
                Nome = "Meia", Sku = CodigoSku.From("LAS-M"), Ativa = true, CriadoEm = agora, AlteradoEm = agora });
            db.ItensEstoque.Add(new ItemEstoque
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produtoId, ProdutoVariacaoId = variacaoId, LojaId = loja.Id,
                QuantidadeInicial = Quantidade.From(5), QuantidadeAtual = Quantidade.From(5),
                CustoUnitario = Dinheiro.FromDecimal(10m), EntradaEm = agora, Status = StatusItemEstoque.Ok,
                CriadoEm = agora, AlteradoEm = agora
            });
            await db.SaveChangesAsync();
        }
        await using var provider = BuildProductionProvider();
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresaId);

        await scope.ServiceProvider.GetRequiredService<AtualizarProdutoUseCase>().ExecuteAsync(new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Lasanha da casa",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, 40m, null, null, StatusProduto.Ativo,
            null, null, [new ProdutoVariacaoInput("Meia", null, null, null, "LAS-M", null, null, null)]));

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresaId);
        (await leitura.Produtos.SingleAsync(p => p.Id == produtoId)).Nome.Should().Be("Lasanha da casa");
        var variacoes = await leitura.ProdutosVariacao.Where(v => v.ProdutoId == produtoId).ToListAsync();
        variacoes.Should().ContainSingle().Which.Id.Should().Be(variacaoId);
    }

    [SkippableFact]
    public async Task Sku_de_variacao_inativa_fica_livre()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        ProdutoVariacao Variacao(string sku, bool ativa) => new()
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produtoId, Nome = sku, Sku = CodigoSku.From(sku),
            Ativa = ativa, CriadoEm = agora, AlteradoEm = agora,
        };
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Sku", Documento = empresaId.ToString("N")[..14],
                CriadoEm = agora, AlteradoEm = agora });
            db.Categorias.Add(new Categoria { Id = categoriaId, EmpresaId = empresaId, Nome = "Massas", CriadoEm = agora, AlteradoEm = agora });
            db.Produtos.Add(new Produto { Id = produtoId, EmpresaId = empresaId, CategoriaId = categoriaId, Nome = "Lasanha",
                Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora });
            db.ProdutosVariacao.AddRange(Variacao("ANTIGO", ativa: false), Variacao("EM-USO", ativa: true));
            await db.SaveChangesAsync();
        }
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresaId);
        var repo = new ProdutoVariacaoRepository(leitura);

        (await repo.ExistsSkuAsync(empresaId, "ANTIGO")).Should().BeFalse("inativa não prende o código");
        (await repo.ExistsSkuAsync(empresaId, "EM-USO")).Should().BeTrue();
    }

    private ServiceProvider BuildProductionProvider()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddEasyStockPostgreInfrastructure(fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        return services.BuildServiceProvider();
    }
}
