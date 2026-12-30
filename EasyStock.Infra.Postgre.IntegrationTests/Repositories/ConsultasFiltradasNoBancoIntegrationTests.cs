using EasyStock.Application.UseCases.Atendimento.Producao;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #1575: filtros que saíram da memória para o SQL devolvem o mesmo que o caminho antigo (a lista inteira
/// filtrada depois), em Postgres real. Cada prova refaz o caminho antigo ao lado do novo e compara.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ConsultasFiltradasNoBancoIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime Agora = new(2026, 10, 11, 15, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task ArquivadosDoCardapio_MesmoResultadoDeTodosFiltradosEmMemoria()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Cardápio arquivados", null);
        var vitrine = Domain.Entities.Storefront.Storefront.Criar(empresa.Id, $"sf-{Guid.NewGuid():N}", "Loja", 0m);
        var outra = Domain.Entities.Storefront.Storefront.Criar(empresa.Id, $"sf-{Guid.NewGuid():N}", "Outra", 0m);
        var massas = CardapioSecao.CriarRaiz(vitrine.Id, "Massas", 1);

        CardapioItem Prato(Guid sf, string nome, bool arquivado, Guid? secao = null)
        {
            var i = CardapioItem.CriarAvulso(sf, nome, 30m);
            i.TornarVisivel();
            i.DefinirSecao(secao);
            if (arquivado) i.Arquivar(Agora);
            return i;
        }
        var nhoque = Prato(vitrine.Id, "Nhoque", arquivado: true, massas.Id);
        nhoque.AdicionarVariacao(CardapioItemVariacao.Criar(nhoque.Id, "300 g", 28m));
        var torta = Prato(vitrine.Id, "Torta", arquivado: true);
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa.Id);
            seed.Empresas.Add(empresa);
            seed.Storefronts.AddRange(vitrine, outra);
            seed.CardapioSecoes.Add(massas);
            seed.CardapioItens.AddRange(
                nhoque, torta, Prato(vitrine.Id, "Lasanha", arquivado: false, massas.Id),
                Prato(outra.Id, "Pizza", arquivado: true));
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var repo = new CardapioItemRepository(db);

        var novo = await repo.GetArquivadosDoStorefrontAsync(vitrine.Id);
        var antigo = (await repo.GetTodosDoStorefrontAsync(vitrine.Id)).Where(i => i.EstaArquivado).ToList();

        static object Linha(CardapioItem i) => new
        {
            i.Id, Nome = i.NomeEfetivo(), Preco = i.PrecoEfetivo(), i.PesoExibicao, Categoria = i.CategoriaEfetiva(), i.FotoUrl,
            Porcoes = i.Variacoes.Count,
        };
        novo.Select(Linha).Should().BeEquivalentTo(antigo.Select(Linha));
        novo.Select(i => i.Id).Should().BeEquivalentTo([nhoque.Id, torta.Id], "só os tirados desta vitrine");
        novo.Single(i => i.Id == nhoque.Id).CategoriaEfetiva().Should().Be("Massas");
    }

    [SkippableFact]
    public async Task LotesComSaldoOuDescoberto_MesmoSaldoEDescobertoDeTodosOsLotes()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Lotes zerados", null);
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresa.Id, Nome = "Massas", CriadoEm = Agora, AlteradoEm = Agora };
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresa.Id, CategoriaId = categoria.Id, Nome = "Lasanha",
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = Agora, AlteradoEm = Agora,
        };
        var soZerados = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresa.Id, CategoriaId = categoria.Id, Nome = "Nhoque",
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = Agora, AlteradoEm = Agora,
        };

        ItemEstoque Lote(Guid produtoId, decimal atual, decimal descoberta) => new()
        {
            Id = Guid.NewGuid(), EmpresaId = empresa.Id, ProdutoId = produtoId,
            QuantidadeInicial = Quantidade.From(10), QuantidadeAtual = Quantidade.From(atual),
            QuantidadeDescoberta = Quantidade.From(descoberta),
            CustoUnitario = Dinheiro.FromDecimal(10m), EntradaEm = Agora.AddDays(-1),
            Status = StatusItemEstoque.Ok, CriadoEm = Agora, AlteradoEm = Agora,
        };
        var comSaldo = Lote(produto.Id, 4, 0);
        var zeradoComDescoberto = Lote(produto.Id, 0, 3);
        var zerado = Lote(produto.Id, 0, 0);
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa.Id);
            seed.Empresas.Add(empresa);
            seed.Categorias.Add(categoria);
            seed.Produtos.AddRange(produto, soZerados);
            seed.ItensEstoque.AddRange(comSaldo, zeradoComDescoberto, zerado, Lote(soZerados.Id, 0, 0), Lote(soZerados.Id, 0, 0));
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var repo = new ItemEstoqueRepository(db);
        Guid[] ids = [produto.Id, soZerados.Id];

        var todos = await repo.GetByProdutosAsync(empresa.Id, ids, null);
        var filtrados = await repo.GetByProdutosAsync(empresa.Id, ids, null, apenasComSaldoOuDescoberto: true);

        todos[produto.Id].Should().HaveCount(3, "o padrão segue trazendo o lote zerado");
        todos[soZerados.Id].Should().HaveCount(2);
        filtrados[produto.Id].Select(l => l.Id).Should().BeEquivalentTo([comSaldo.Id, zeradoComDescoberto.Id]);
        filtrados.Should().NotContainKey(soZerados.Id, "produto só com lote zerado não aparece; quem consome trata como vazio");

        var hoje = DateOnly.FromDateTime(Agora);
        foreach (var id in ids)
        {
            var antigo = EstoqueDoDiaUseCase.SaldoEDescoberto(todos[id], hoje);
            var novo = EstoqueDoDiaUseCase.SaldoEDescoberto(filtrados.TryGetValue(id, out var l) ? l : [], hoje);
            novo.Should().Be(antigo);
        }
        EstoqueDoDiaUseCase.SaldoEDescoberto(filtrados[produto.Id], hoje).Should().Be((4m, 3m));
    }

    // #1776 (revisão da #2638): prato é o produto ligado a item do cardápio de uma vitrine da empresa, mesmo
    // arquivado. Revenda fora do cardápio e outra empresa não contam.
    [SkippableFact]
    public async Task ProdutoEstaNoCardapio_SoParaProdutoLigadoAItemDeVitrineDaEmpresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Prato no cardápio", null);
        var outraEmpresa = Empresa.Criar("Outra casa", null);
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresa.Id, Nome = "Cardápio", CriadoEm = Agora, AlteradoEm = Agora };
        Produto Novo(string nome) => new()
        {
            Id = Guid.NewGuid(), EmpresaId = empresa.Id, CategoriaId = categoria.Id, Nome = nome,
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = Agora, AlteradoEm = Agora,
        };
        var lasanha = Novo("Lasanha");
        var torta = Novo("Torta");
        var refrigerante = Novo("Refrigerante lata");
        var vitrine = Domain.Entities.Storefront.Storefront.Criar(empresa.Id, $"sf-{Guid.NewGuid():N}", "Loja", 0m);
        CardapioItem Ligado(Produto produto, bool arquivado)
        {
            var item = CardapioItem.CriarAvulso(vitrine.Id, produto.Nome, 30m);
            item.VincularProduto(produto.Id);
            if (arquivado) item.Arquivar(Agora);
            return item;
        }
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa.Id);
            seed.Empresas.AddRange(empresa, outraEmpresa);
            seed.Categorias.Add(categoria);
            seed.Produtos.AddRange(lasanha, torta, refrigerante);
            seed.Storefronts.Add(vitrine);
            seed.CardapioItens.AddRange(Ligado(lasanha, arquivado: false), Ligado(torta, arquivado: true));
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var repo = new CardapioItemRepository(db);

        (await repo.ProdutoEstaNoCardapioAsync(empresa.Id, lasanha.Id)).Should().BeTrue();
        (await repo.ProdutoEstaNoCardapioAsync(empresa.Id, torta.Id)).Should().BeTrue("arquivado segue sendo prato");
        (await repo.ProdutoEstaNoCardapioAsync(empresa.Id, refrigerante.Id)).Should().BeFalse("revenda fora do cardápio");
        (await repo.ProdutoEstaNoCardapioAsync(outraEmpresa.Id, lasanha.Id)).Should().BeFalse("vitrine de outra empresa");
    }

    [SkippableFact]
    public async Task VariacaoEstaNoCardapio_olha_as_porcoes_so_da_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = new Empresa { Id = Guid.NewGuid(), Nome = "Porções", Documento = Guid.NewGuid().ToString("N")[..14],
            CriadoEm = Agora, AlteradoEm = Agora };
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresa.Id, Nome = "Massas", CriadoEm = Agora, AlteradoEm = Agora };
        var produto = new Produto { Id = Guid.NewGuid(), EmpresaId = empresa.Id, CategoriaId = categoria.Id, Nome = "Lasanha",
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = Agora, AlteradoEm = Agora };
        ProdutoVariacao Variacao(string nome) => new()
        {
            Id = Guid.NewGuid(), EmpresaId = empresa.Id, ProdutoId = produto.Id, Nome = nome, Ativa = true,
            CriadoEm = Agora, AlteradoEm = Agora,
        };
        var meia = Variacao("Meia");
        var inteira = Variacao("Inteira");
        var vitrine = Domain.Entities.Storefront.Storefront.Criar(empresa.Id, $"sf-{Guid.NewGuid():N}", "Loja", 0m);
        var item = CardapioItem.CriarAvulso(vitrine.Id, produto.Nome, 30m);
        var porcao = CardapioItemVariacao.Criar(item.Id, "Meia", 20m);
        porcao.VincularProdutoVariacao(meia.Id);
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa.Id);
            seed.Empresas.Add(empresa);
            seed.Categorias.Add(categoria);
            seed.Produtos.Add(produto);
            seed.ProdutosVariacao.AddRange(meia, inteira);
            seed.Storefronts.Add(vitrine);
            seed.CardapioItens.Add(item);
            seed.CardapioItemVariacoes.Add(porcao);
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var repo = new CardapioItemRepository(db);

        (await repo.VariacaoEstaNoCardapioAsync(empresa.Id, meia.Id)).Should().BeTrue();
        (await repo.VariacaoEstaNoCardapioAsync(empresa.Id, inteira.Id)).Should().BeFalse("sem porção");
        (await repo.VariacaoEstaNoCardapioAsync(Guid.NewGuid(), meia.Id)).Should().BeFalse("vitrine de outra empresa");
    }
}
