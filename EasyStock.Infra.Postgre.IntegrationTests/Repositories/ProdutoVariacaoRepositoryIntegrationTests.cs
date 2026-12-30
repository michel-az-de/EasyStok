using EasyStock.Domain.Entities;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

public class ProdutoVariacaoRepositoryIntegrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task SearchAsync_deve_buscar_variacao_por_sku_cor_tamanho_e_descricao()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();

        await using var context = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        context.SetMobileTenantContext(empresaId);

        context.Empresas.Add(new Empresa { Id = empresaId, Nome = "Empresa A", Documento = "444", CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        context.Categorias.Add(new Categoria { Id = categoriaId, EmpresaId = empresaId, Nome = "Audio", CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        context.Produtos.Add(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = categoriaId,
            Nome = "Galaxy Buds FE",
            Tipo = Domain.Enums.TipoProduto.Fisico,
            Status = Domain.Enums.StatusProduto.Ativo,
            CriadoEm = DateTime.UtcNow,
            AlteradoEm = DateTime.UtcNow
        });
        context.ProdutosVariacao.Add(new ProdutoVariacao
        {
            Id = Guid.NewGuid(),
            EmpresaId = empresaId,
            ProdutoId = produtoId,
            Nome = "Grafite",
            Cor = "Grafite",
            Tamanho = "Unico",
            DescricaoComercial = "Buds FE grafite premium",
            Sku = CodigoSku.From("CAP3426"),
            Ativa = true,
            CriadoEm = DateTime.UtcNow,
            AlteradoEm = DateTime.UtcNow
        });

        await context.SaveChangesAsync();

        var repository = new ProdutoVariacaoRepository(context);

        (await repository.SearchAsync(empresaId, "CAP3426")).Should().ContainSingle();
        (await repository.SearchAsync(empresaId, "grafite")).Should().ContainSingle();
        (await repository.SearchAsync(empresaId, "premium")).Should().ContainSingle();
    }

    [SkippableFact]
    public async Task SearchAsync_traz_a_ativa_antes_da_inativa_de_mesmo_sku()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        ProdutoVariacao Variacao(string nome, bool ativa) => new()
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produtoId, Nome = nome, Sku = CodigoSku.From("DUP-1"),
            Ativa = ativa, CriadoEm = agora, AlteradoEm = agora,
        };
        await using var context = fixture.CreateDbContext();
        context.SetMobileTenantContext(empresaId);
        context.Empresas.Add(new Empresa { Id = empresaId, Nome = "Busca", Documento = empresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        context.Categorias.Add(new Categoria { Id = categoriaId, EmpresaId = empresaId, Nome = "Massas", CriadoEm = agora, AlteradoEm = agora });
        context.Produtos.Add(new Produto { Id = produtoId, EmpresaId = empresaId, CategoriaId = categoriaId, Nome = "Lasanha",
            Tipo = Domain.Enums.TipoProduto.Fisico, Status = Domain.Enums.StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora });
        context.ProdutosVariacao.AddRange(Variacao("Antiga", ativa: false), Variacao("Nova", ativa: true));
        await context.SaveChangesAsync();

        var achadas = await new ProdutoVariacaoRepository(context).SearchAsync(empresaId, "DUP-1");

        achadas.Select(v => v.Nome).Should().Equal("Nova", "Antiga");
    }

    [SkippableFact]
    public async Task SearchAsync_mantem_o_sku_exato_quando_os_acertos_por_nome_passam_do_limite()
    {
        // #3635: com o OrderBy por Nome, a variação do SKU digitado não pode sair do recorte.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();

        await using var context = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        context.SetMobileTenantContext(empresaId);
        var agora = DateTime.UtcNow;

        context.Empresas.Add(new Empresa { Id = empresaId, Nome = "Empresa B", Documento = "555", CriadoEm = agora, AlteradoEm = agora });
        context.Categorias.Add(new Categoria { Id = categoriaId, EmpresaId = empresaId, Nome = "Roupa", CriadoEm = agora, AlteradoEm = agora });
        context.Produtos.Add(new Produto
        {
            Id = produtoId, EmpresaId = empresaId, CategoriaId = categoriaId, Nome = "Camiseta",
            Tipo = Domain.Enums.TipoProduto.Fisico, Status = Domain.Enums.StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora
        });
        ProdutoVariacao Variacao(string nome, string? sku) => new()
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produtoId, Nome = nome,
            Sku = sku is null ? null : CodigoSku.From(sku), Ativa = true, CriadoEm = agora, AlteradoEm = agora
        };
        context.ProdutosVariacao.AddRange(
            Variacao("Alfa ZZ01", null), Variacao("Beta ZZ01", null), Variacao("Gama ZZ01", null), Variacao("Zeta", "ZZ01"));
        await context.SaveChangesAsync();

        var resultado = await new ProdutoVariacaoRepository(context).SearchAsync(empresaId, "ZZ01", maxResults: 2);

        resultado.Should().HaveCount(2);
        resultado.First().Nome.Should().Be("Zeta");
    }
}
