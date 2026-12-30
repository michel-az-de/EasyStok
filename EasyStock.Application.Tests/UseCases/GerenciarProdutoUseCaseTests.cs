using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.TestHelpers;
using EasyStock.Application.UseCases.GerenciarProduto;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Tests.UseCases;

public class GerenciarProdutoUseCaseTests
{
    private readonly IProdutoRepository _produtoRepository = Substitute.For<IProdutoRepository>();
    private readonly ICategoriaRepository _categoriaRepository = Substitute.For<ICategoriaRepository>();
    private readonly IProdutoVariacaoRepository _variacaoRepository = Substitute.For<IProdutoVariacaoRepository>();
    private readonly IProdutoCaracteristicaRepository _caracteristicaRepository = Substitute.For<IProdutoCaracteristicaRepository>();
    private readonly IProdutoEmbalagemRepository _embalagemRepository = Substitute.For<IProdutoEmbalagemRepository>();
    private readonly IItemEstoqueRepository _itemEstoqueRepository = Substitute.For<IItemEstoqueRepository>();
    private readonly IMovimentacaoEstoqueRepository _movimentacaoRepository = Substitute.For<IMovimentacaoEstoqueRepository>();
    private readonly FakeUnitOfWork _unitOfWork = new();

    private GerenciarProdutoUseCase CriarUseCase() => new(
        new EasyStock.Application.UseCases.GerenciarProduto.Comandos.AtualizarLimiaresProdutoUseCase(_produtoRepository, _unitOfWork),
        new EasyStock.Application.UseCases.GerenciarProduto.Comandos.RemoverProdutoUseCase(_produtoRepository, _itemEstoqueRepository, _unitOfWork),
        new EasyStock.Application.UseCases.GerenciarProduto.Comandos.RestaurarProdutoUseCase(_produtoRepository, _unitOfWork),
        new EasyStock.Application.UseCases.GerenciarProduto.Comandos.ReordenarFotosProdutoUseCase(_produtoRepository, _unitOfWork),
        new EasyStock.Application.UseCases.GerenciarProduto.Queries.ObterHistoricoProdutoUseCase(_produtoRepository, _movimentacaoRepository),
        new EasyStock.Application.UseCases.GerenciarProduto.Queries.ObterDetalheProdutoUseCase(_produtoRepository, _itemEstoqueRepository, _variacaoRepository),
        new EasyStock.Application.UseCases.GerenciarProduto.Comandos.AtualizarProdutoUseCase(_produtoRepository, _categoriaRepository, _variacaoRepository, _caracteristicaRepository, _embalagemRepository, _unitOfWork, _itemEstoqueRepository, Substitute.For<EasyStock.Application.Ports.Output.Persistence.Storefront.ICardapioItemRepository>()));

    [Fact]
    public async Task Deve_falhar_ao_remover_produto_com_estoque()
    {
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();

        _produtoRepository.GetByIdAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            Nome = "Produto",
            Status = StatusProduto.Ativo
        });
        _itemEstoqueRepository.ExisteEstoqueDoProdutoAsync(empresaId, produtoId).Returns(true);

        var act = () => useCase.RemoverAsync(empresaId, produtoId);

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*estoque disponivel*");
        await _produtoRepository.DidNotReceive().UpdateAsync(Arg.Any<Produto>());
    }

    [Fact]
    public async Task Atualizar_carrega_produto_rastreado_para_preservar_xmin()
    {
        // SYNC-5 (#2318): red. Carregar sem rastreio zera o xmin e o UPDATE vira 409 sempre.
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();

        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = categoriaId,
            Nome = "Produto Original",
            Status = StatusProduto.Ativo
        });
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId,
            EmpresaId = empresaId,
            Nome = "Categoria"
        });

        var command = new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Produto Atualizado",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, null, null, null, StatusProduto.Ativo,
            null, null, null);

        await useCase.AtualizarAsync(command);

        await _produtoRepository.Received(1).GetByIdParaAtualizarAsync(empresaId, produtoId);
        await _produtoRepository.DidNotReceive().GetByIdAsync(empresaId, produtoId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Atualizar_custo_nao_deixa_o_custo_de_6_casas_velho_na_ficha(bool insumo)
    {
        // #2401 A: a edição gravava só CustoReferencia; CustoDaFicha seguia no CustoUnitarioInsumo antigo.
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produto = new Produto
        {
            Id = produtoId, EmpresaId = empresaId, CategoriaId = categoriaId,
            Nome = "Farinha", Status = StatusProduto.Ativo, EhInsumo = insumo,
        };
        produto.DefinirCustoDoInsumo(0.0045m);
        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(produto);
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId, EmpresaId = empresaId, Nome = "Categoria"
        });

        var command = new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Farinha",
            null, null, TipoProduto.Fisico, null, null, false, null,
            7.5m, null, null, null, StatusProduto.Ativo,
            null, null, null);

        await useCase.AtualizarAsync(command);

        produto.CustoDaFicha.Should().Be(7.5m);
    }

    [Fact]
    public async Task Deve_atualizar_produto_com_caracteristicas_e_embalagens()
    {
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();

        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = categoriaId,
            Nome = "Produto Original",
            Status = StatusProduto.Ativo
        });
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId,
            EmpresaId = empresaId,
            Nome = "Categoria"
        });

        var command = new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Produto Atualizado",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, null, null, null, StatusProduto.Ativo,
            new[] { new ProdutoCaracteristicaInput("Material", "Algodao", null, null, 0) },
            new[] { new ProdutoEmbalagemInput("Caixa", null, null, true) },
            null);

        await useCase.AtualizarAsync(command);

        // Old ones batch-deleted by produto
        await _caracteristicaRepository.Received(1).DeleteByProdutoAsync(empresaId, produtoId);
        await _embalagemRepository.Received(1).DeleteByProdutoAsync(empresaId, produtoId);

        // New ones inserted
        await _caracteristicaRepository.Received(1).InsertAsync(Arg.Is<ProdutoCaracteristica>(c => c.Nome == "Material"));
        await _embalagemRepository.Received(1).InsertAsync(Arg.Is<ProdutoEmbalagem>(e => e.Nome == "Caixa" && e.Padrao));

        _unitOfWork.CommitCount.Should().Be(1);
    }

    [Fact]
    public async Task Deve_retornar_detalhe_com_caracteristicas_embalagens_e_dimensoes()
    {
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();

        var carac = new ProdutoCaracteristica { Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produtoId, Nome = "Material", Descricao = "Algodao", OrdemExibicao = 0 };
        var emb = new ProdutoEmbalagem
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produtoId,
            Nome = "Caixa", Padrao = true,
            Dimensoes = Dimensoes.From(0.5m, 35m, 25m, 45m)
        };

        _produtoRepository.GetDetalheAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = Guid.NewGuid(),
            Nome = "Produto Completo",
            Status = StatusProduto.Ativo,
            Dimensoes = Dimensoes.From(1.5m, 30m, 20m, 40m),
            CustoReferencia = Dinheiro.FromDecimal(50m),
            PrecoReferencia = Dinheiro.FromDecimal(100m),
            MargemEstimada = 50m,
            Caracteristicas = new[] { carac },
            Embalagens = new[] { emb }
        });
        _itemEstoqueRepository.GetByProdutoAsync(empresaId, produtoId).Returns([]);
        _variacaoRepository.GetByProdutoAsync(empresaId, produtoId).Returns([]);

        var result = await useCase.ObterDetalheAsync(empresaId, produtoId);

        result.Dimensoes.Should().NotBeNull();
        result.Dimensoes!.Peso.Should().Be(1.5m);
        result.Dimensoes.Largura.Should().Be(30m);
        result.Dimensoes.Altura.Should().Be(20m);
        result.Dimensoes.Comprimento.Should().Be(40m);

        result.Caracteristicas.Should().HaveCount(1);
        result.Caracteristicas.First().Nome.Should().Be("Material");

        result.Embalagens.Should().HaveCount(1);
        result.Embalagens.First().Nome.Should().Be("Caixa");
        result.Embalagens.First().Padrao.Should().BeTrue();
        result.Embalagens.First().Dimensoes.Should().NotBeNull();
    }

    [Fact]
    public async Task Deve_falhar_quando_mais_de_uma_embalagem_padrao_no_update()
    {
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();

        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = categoriaId,
            Nome = "Produto",
            Status = StatusProduto.Ativo
        });
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId,
            EmpresaId = empresaId,
            Nome = "Categoria"
        });

        var command = new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Produto",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, null, null, null, StatusProduto.Ativo,
            null,
            new[]
            {
                new ProdutoEmbalagemInput("Caixa 1", null, null, true),
                new ProdutoEmbalagemInput("Caixa 2", null, null, true)
            },
            null);

        var act = () => useCase.AtualizarAsync(command);

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*embalagem*padrao*");
    }

    [Fact]
    public async Task Atualizar_com_embalagem_padrao_duplicada_nao_apaga_sub_entidades()
    {
        // #927: a validacao de embalagem padrao unica (e a de formato de SKU) roda ANTES
        // de qualquer DeleteByProdutoAsync (ExecuteDelete auto-commitado). Antes, o delete das
        // caracteristicas ja tinha rodado quando o Count>1 estourava -> caracteristicas perdidas
        // e produto sem sub-entidades. Agora nada e apagado se a validacao falha.
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();

        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = categoriaId,
            Nome = "Produto",
            Status = StatusProduto.Ativo
        });
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId,
            EmpresaId = empresaId,
            Nome = "Categoria"
        });

        var command = new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Produto",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, null, null, null, StatusProduto.Ativo,
            new[] { new ProdutoCaracteristicaInput("Material", "Algodao", null, null, 0) },
            new[]
            {
                new ProdutoEmbalagemInput("Caixa 1", null, null, true),
                new ProdutoEmbalagemInput("Caixa 2", null, null, true)
            },
            null);

        var act = () => useCase.AtualizarAsync(command);

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*embalagem*padrao*");
        // Nada foi apagado nem atualizado antes da validacao falhar.
        await _caracteristicaRepository.DidNotReceive().DeleteByProdutoAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await _embalagemRepository.DidNotReceive().DeleteByProdutoAsync(Arg.Any<Guid>(), Arg.Any<Guid>());
        await _produtoRepository.DidNotReceive().UpdateAsync(Arg.Any<Produto>());
        _unitOfWork.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task Atualizar_preserva_AtributosJson_quando_command_omite_campo()
    {
        // Regressao: ProdutoFormViewModel nao carrega AtributosJson. Sem o guard em
        // GerenciarProdutoUseCase, qualquer edicao via Form zerava a ficha tecnica
        // cadastrada via PUT /api/produtos/{id}/ficha-tecnica.
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        const string fichaJsonOriginal = """{"nutricional":{"kcal":250,"porcao_g":100}}""";

        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = categoriaId,
            Nome = "Ravioli",
            Status = StatusProduto.Ativo,
            AtributosJson = fichaJsonOriginal
        });
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId,
            EmpresaId = empresaId,
            Nome = "Massas"
        });

        var command = new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Ravioli atualizado",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, null, null, AtributosJson: null, StatusProduto.Ativo,
            null, null, null);

        await useCase.AtualizarAsync(command);

        await _produtoRepository.Received(1).UpdateAsync(Arg.Is<Produto>(p =>
            p.Id == produtoId && p.AtributosJson == fichaJsonOriginal));
    }

    [Fact]
    public async Task Atualizar_rejeita_preco_acima_do_teto_quando_muda()
    {
        // PROD-02: fat-finger novo na edicao (R$142M) e barrado.
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();

        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = categoriaId,
            Nome = "Produto",
            Status = StatusProduto.Ativo,
            PrecoReferencia = Dinheiro.FromDecimal(100m)
        });
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId,
            EmpresaId = empresaId,
            Nome = "Categoria"
        });

        var command = new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Produto",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, 142_857_142.84m, null, null, StatusProduto.Ativo,
            null, null, null);

        var act = () => useCase.AtualizarAsync(command);

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*99.999.999,99*");
        await _produtoRepository.DidNotReceive().UpdateAsync(Arg.Any<Produto>());
    }

    [Fact]
    public async Task Atualizar_preserva_legado_acima_do_teto_quando_preco_nao_muda()
    {
        // PROD-02 (on-change): registro legado acima do teto pode editar outros campos
        // sem ser bloqueado — o teto so incide quando o preco muda.
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        const decimal precoLegado = 150_000_000m; // acima do teto, dado legado

        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(new Produto
        {
            Id = produtoId,
            EmpresaId = empresaId,
            CategoriaId = categoriaId,
            Nome = "Produto Legado",
            Status = StatusProduto.Ativo,
            PrecoReferencia = Dinheiro.FromDecimal(precoLegado)
        });
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId,
            EmpresaId = empresaId,
            Nome = "Categoria"
        });

        var command = new AtualizarProdutoCommand(
            empresaId, produtoId, categoriaId, null, "Produto Legado Renomeado",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, precoLegado, null, null, StatusProduto.Ativo,
            null, null, null);

        await useCase.AtualizarAsync(command); // nao lanca

        await _produtoRepository.Received(1).UpdateAsync(Arg.Any<Produto>());
    }

    private (GerenciarProdutoUseCase useCase, Guid empresaId, Guid produtoId, Guid categoriaId, Produto produto) PrepararAtualizacao(bool insumo = false)
    {
        var useCase = CriarUseCase();
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produto = new Produto
        {
            Id = produtoId, EmpresaId = empresaId, CategoriaId = categoriaId,
            Nome = "Produto", Status = StatusProduto.Ativo, EhInsumo = insumo,
        };
        _produtoRepository.GetByIdParaAtualizarAsync(empresaId, produtoId).Returns(produto);
        _categoriaRepository.GetByIdAsync(empresaId, categoriaId).Returns(new Categoria
        {
            Id = categoriaId, EmpresaId = empresaId, Nome = "Categoria"
        });
        return (useCase, empresaId, produtoId, categoriaId, produto);
    }

    private static AtualizarProdutoCommand ComandoDeAtualizacao(
        Guid empresaId, Guid produtoId, Guid categoriaId, decimal? preco, string? skuBase = null,
        params string[] skusDasVariacoes) => new(
            empresaId, produtoId, categoriaId, null, "Produto",
            null, null, TipoProduto.Fisico, skuBase, null, false, null,
            null, preco, null, null, StatusProduto.Ativo,
            null, null,
            skusDasVariacoes.Length == 0
                ? null
                : skusDasVariacoes.Select(s => new ProdutoVariacaoInput("Var " + s, null, null, null, s, null, null, null)).ToArray());

    [Theory]
    [InlineData(true, null, StatusProduto.Ativo)]
    [InlineData(true, 0, StatusProduto.Ativo)]
    [InlineData(false, null, StatusProduto.Inativo)]
    [InlineData(false, 0, StatusProduto.Inativo)]
    public async Task Atualizar_sem_preco_so_inativa_quem_nao_e_insumo(bool insumo, int? preco, StatusProduto esperado)
    {
        // #2606: insumo nao tem preco de venda; inativa-lo fazia a producao deixar de baixar o estoque dele.
        var (useCase, empresaId, produtoId, categoriaId, produto) = PrepararAtualizacao(insumo);

        await useCase.AtualizarAsync(ComandoDeAtualizacao(empresaId, produtoId, categoriaId, preco));

        produto.Status.Should().Be(esperado);
    }

    [Fact]
    public async Task Atualizar_rejeita_variacoes_com_o_mesmo_sku_no_comando()
    {
        var (useCase, empresaId, produtoId, categoriaId, _) = PrepararAtualizacao();

        var act = () => useCase.AtualizarAsync(
            ComandoDeAtualizacao(empresaId, produtoId, categoriaId, 10m, null, "ABC-1", "abc-1"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*mesmo SKU*");
        await _variacaoRepository.DidNotReceive().InsertAsync(Arg.Any<ProdutoVariacao>());
    }

    [Fact]
    public async Task Atualizar_rejeita_sku_de_variacao_igual_ao_sku_base_do_proprio_produto()
    {
        var (useCase, empresaId, produtoId, categoriaId, _) = PrepararAtualizacao();

        var act = () => useCase.AtualizarAsync(
            ComandoDeAtualizacao(empresaId, produtoId, categoriaId, 10m, "BASE-1", "base-1"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*SKU base*variacao*");
        await _variacaoRepository.DidNotReceive().InsertAsync(Arg.Any<ProdutoVariacao>());
    }

    [Fact]
    public async Task Atualizar_rejeita_sku_de_variacao_que_ja_e_sku_base_de_outro_produto()
    {
        var (useCase, empresaId, produtoId, categoriaId, _) = PrepararAtualizacao();
        _produtoRepository.ExistsSkuBaseAsync(empresaId, "VAR-1", produtoId).Returns(true);

        var act = () => useCase.AtualizarAsync(
            ComandoDeAtualizacao(empresaId, produtoId, categoriaId, 10m, null, "VAR-1"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("SKU duplicado para esta empresa.");
        await _variacaoRepository.DidNotReceive().InsertAsync(Arg.Any<ProdutoVariacao>());
    }

    [Fact]
    public async Task Atualizar_rejeita_sku_de_variacao_que_ja_e_de_variacao_de_outro_produto()
    {
        var (useCase, empresaId, produtoId, categoriaId, _) = PrepararAtualizacao();
        _variacaoRepository.ExistsSkuAsync(empresaId, "VAR-1", null, produtoId).Returns(true);

        var act = () => useCase.AtualizarAsync(
            ComandoDeAtualizacao(empresaId, produtoId, categoriaId, 10m, null, "VAR-1"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("SKU duplicado para esta empresa.");
        await _variacaoRepository.DidNotReceive().InsertAsync(Arg.Any<ProdutoVariacao>());
    }

    [Fact]
    public async Task Atualizar_nao_acusa_colisao_com_as_variacoes_do_proprio_produto_que_serao_recriadas()
    {
        var (useCase, empresaId, produtoId, categoriaId, _) = PrepararAtualizacao();
        // So existe a variacao do proprio produto: o repositorio, ao ignorar o produto, responde false.
        _variacaoRepository.ExistsSkuAsync(empresaId, "VAR-1", null, null).Returns(true);
        _variacaoRepository.ExistsSkuAsync(empresaId, "VAR-1", null, produtoId).Returns(false);

        await useCase.AtualizarAsync(
            ComandoDeAtualizacao(empresaId, produtoId, categoriaId, 10m, null, "VAR-1"));

        await _variacaoRepository.Received(1).InsertAsync(Arg.Is<ProdutoVariacao>(v => v.Sku!.Value == "VAR-1"));
    }
}
