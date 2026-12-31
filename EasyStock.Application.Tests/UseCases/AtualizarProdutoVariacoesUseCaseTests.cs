using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.GerenciarProduto;
using EasyStock.Application.UseCases.GerenciarProduto.Comandos;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.GerenciarVariacaoProduto;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.ValueObjects;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>#4143: editar o produto reconcilia as variações em vez de apagar e recriar.</summary>
public class AtualizarProdutoVariacoesUseCaseTests
{
    private readonly IProdutoRepository _produtos = Substitute.For<IProdutoRepository>();
    private readonly ICategoriaRepository _categorias = Substitute.For<ICategoriaRepository>();
    private readonly IProdutoVariacaoRepository _variacoes = Substitute.For<IProdutoVariacaoRepository>();
    private readonly IItemEstoqueRepository _itens = Substitute.For<IItemEstoqueRepository>();
    private readonly ICardapioItemRepository _cardapio = Substitute.For<ICardapioItemRepository>();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly List<ProdutoVariacao> _atualizadas = [];
    private readonly List<ProdutoVariacao> _inseridas = [];
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly Guid _produtoId = Guid.NewGuid();
    private readonly Guid _categoriaId = Guid.NewGuid();

    public AtualizarProdutoVariacoesUseCaseTests()
    {
        _produtos.GetByIdParaAtualizarAsync(_empresaId, _produtoId).Returns(new Produto
        {
            Id = _produtoId, EmpresaId = _empresaId, CategoriaId = _categoriaId,
            Nome = "Lasanha", Status = StatusProduto.Ativo,
        });
        _categorias.GetByIdAsync(_empresaId, _categoriaId).Returns(new Categoria
        {
            Id = _categoriaId, EmpresaId = _empresaId, Nome = "Categoria",
        });
        _variacoes.When(r => r.UpdateAsync(Arg.Any<ProdutoVariacao>())).Do(c => _atualizadas.Add(c.Arg<ProdutoVariacao>()));
        _variacoes.When(r => r.InsertAsync(Arg.Any<ProdutoVariacao>())).Do(c => _inseridas.Add(c.Arg<ProdutoVariacao>()));
    }

    private ProdutoVariacao Atual(string nome, string? sku = null, string? cor = null, string? tamanho = null, bool ativa = true) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = _empresaId, ProdutoId = _produtoId, Nome = nome, Cor = cor, Tamanho = tamanho,
        Sku = sku is null ? null : CodigoSku.From(sku), Ativa = ativa,
        CriadoEm = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        AlteradoEm = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    private static ProdutoVariacaoInput Enviada(string nome, string? sku = null, string? cor = null, string? tamanho = null) =>
        new(nome, cor, tamanho, null, sku, null, null, null);

    private void Gravadas(params ProdutoVariacao[] atuais) =>
        _variacoes.GetByProdutoAsync(_empresaId, _produtoId).Returns(atuais);

    private Task Atualizar(params ProdutoVariacaoInput[] enviadas) => Atualizar(_unitOfWork, enviadas);

    private Task Atualizar(IUnitOfWork unitOfWork, params ProdutoVariacaoInput[] enviadas) =>
        new AtualizarProdutoUseCase(
                _produtos, _categorias, _variacoes,
                Substitute.For<IProdutoCaracteristicaRepository>(), Substitute.For<IProdutoEmbalagemRepository>(),
                unitOfWork, itemEstoqueRepository: _itens, cardapioItemRepository: _cardapio)
            .ExecuteAsync(Comando(enviadas));

    private AtualizarProdutoCommand Comando(ProdutoVariacaoInput[] enviadas) =>
        new(_empresaId, _produtoId, _categoriaId, null, "Lasanha",
            null, null, TipoProduto.Fisico, null, null, false, null,
            null, 10m, null, null, StatusProduto.Ativo,
            null, null, enviadas);

    private GerenciarVariacaoProdutoUseCase Avulso() =>
        new(_produtos, _variacoes, _itens, _cardapio, _unitOfWork,
            Substitute.For<ILogger<GerenciarVariacaoProdutoUseCase>>());

    [Fact]
    public async Task Inativa_e_ativa_com_o_mesmo_sku_no_mesmo_envio_grava()
    {
        var antiga = Atual("Meia", "LAS-M", ativa: false);
        Gravadas(antiga);

        await Atualizar(Enviada("Meia", "LAS-M") with { Id = antiga.Id, Ativa = false }, Enviada("Meia", "LAS-M"));

        _unitOfWork.CommitCount.Should().Be(1);
    }

    [Fact]
    public async Task Sku_base_igual_ao_de_uma_inativa_grava()
    {
        Gravadas(Atual("Meia", "LAS-M", ativa: false));
        var comando = Comando([Enviada("Meia", "LAS-M") with { Ativa = false }]) with { SkuBase = "LAS-M" };

        await Editor().ExecuteAsync(comando);

        _unitOfWork.CommitCount.Should().Be(1);
    }

    [Fact]
    public async Task Duas_ativas_com_o_mesmo_sku_continuam_recusadas()
    {
        Gravadas();

        var act = () => Atualizar(Enviada("Meia", "LAS-M"), Enviada("Inteira", "las-m"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*mesmo SKU*");
        NadaGravado();
    }

    /// <summary>#4146: inativa não prende o código, e restaurar confere.</summary>
    [Theory]
    [InlineData("alterar", true)]
    [InlineData("alterar", false)]
    [InlineData("criar", true)]
    [InlineData("criar", false)]
    public async Task Avulsa_so_confere_o_sku_de_quem_fica_ativa(string operacao, bool ativa)
    {
        var atual = Atual("Meia", "LAS-A", ativa: false);
        _produtos.GetByIdAsync(_empresaId, _produtoId).Returns(new Produto { Id = _produtoId, Status = StatusProduto.Ativo });
        _variacoes.GetByIdAsync(_empresaId, _produtoId, atual.Id).Returns(atual);
        _variacoes.ExistsSkuAsync(_empresaId, "LAS-M", Arg.Any<Guid?>(), Arg.Any<Guid?>()).Returns(true);

        var act = () => operacao == "criar"
            ? Avulso().CriarAsync(new(_empresaId, _produtoId, "Inteira", null, null, null, "LAS-M", null, null, null, ativa))
            : Avulso().AtualizarAsync(Alteracao(atual, ativa) with { Sku = "LAS-M" });

        if (ativa)
        {
            await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("SKU duplicado*");
            NadaGravado();
        }
        else
            (await act()).Sku.Should().Be("LAS-M");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Alterar_para_inativa_segue_a_regra_da_exclusao(bool comEstoque)
    {
        var atual = Atual("Inteira");
        _produtos.GetByIdAsync(_empresaId, _produtoId).Returns(new Produto { Id = _produtoId, Status = StatusProduto.Ativo });
        _variacoes.GetByIdAsync(_empresaId, _produtoId, atual.Id).Returns(atual);
        _itens.ExisteEstoqueDaVariacaoAsync(_empresaId, _produtoId, atual.Id).Returns(comEstoque);
        _cardapio.VariacaoEstaNoCardapioAsync(_empresaId, atual.Id).Returns(!comEstoque);

        var act = () => Avulso().AtualizarAsync(Alteracao(atual, ativa: false));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage(comEstoque ? "*com estoque disponivel*" : "*prato do cardápio, ativo ou arquivado*");
        atual.Ativa.Should().BeTrue();
        NadaGravado();
    }

    [Fact]
    public async Task Porcao_nao_se_liga_a_variacao_inativa()
    {
        var inativa = Atual("Meia", ativa: false);
        Gravadas(inativa);
        var prato = CardapioItem.CriarAvulso(Guid.NewGuid(), "Lasanha", 30m);
        prato.VincularProduto(_produtoId);
        var porcao = CardapioItemVariacao.Criar(prato.Id, "Meia", 20m, produtoVariacaoId: inativa.Id);
        prato.AdicionarVariacao(porcao);

        await new VincularPorcoesAoEstoqueUseCase(_variacoes).ExecuteAsync(_empresaId, prato);

        var criada = _inseridas.Should().ContainSingle().Subject;
        porcao.ProdutoVariacaoId.Should().Be(criada.Id);
    }

    private AtualizarVariacaoProdutoCommand Alteracao(ProdutoVariacao atual, bool ativa) =>
        new(_empresaId, _produtoId, atual.Id, atual.Nome, null, null, null, null, null, null, null, ativa);

    private AtualizarProdutoUseCase Editor() => new(
        _produtos, _categorias, _variacoes,
        Substitute.For<IProdutoCaracteristicaRepository>(), Substitute.For<IProdutoEmbalagemRepository>(),
        _unitOfWork, _itens, _cardapio);

    private void NadaGravado()
    {
        _atualizadas.Should().BeEmpty();
        _inseridas.Should().BeEmpty();
        _unitOfWork.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task Renomear_variacao_sem_sku_com_id_mantem_o_id()
    {
        var atual = Atual("Meia");
        Gravadas(atual);

        await Atualizar(Enviada("Meia porção") with { Id = atual.Id });

        _inseridas.Should().BeEmpty();
        var gravada = _atualizadas.Should().ContainSingle().Subject;
        (gravada.Id, gravada.Nome, gravada.Ativa).Should().Be((atual.Id, "Meia porção", true));
    }

    [Fact]
    public async Task Trocar_os_skus_entre_duas_variacoes_mantem_cada_id_com_o_sku_novo()
    {
        var meia = Atual("Meia", "LAS-A");
        var inteira = Atual("Inteira", "LAS-B");
        Gravadas(meia, inteira);

        await Atualizar(Enviada("Meia", "LAS-B") with { Id = meia.Id }, Enviada("Inteira", "LAS-A") with { Id = inteira.Id });

        _atualizadas.Select(v => (v.Id, v.Sku!.Value)).Should()
            .BeEquivalentTo(new[] { (meia.Id, "LAS-B"), (inteira.Id, "LAS-A") });
    }

    [Fact]
    public async Task Id_de_variacao_de_outro_produto_recusa_sem_gravar()
    {
        Gravadas(Atual("Meia"));

        var act = () => Atualizar(Enviada("Meia") with { Id = Guid.NewGuid() });

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("Variação não encontrada neste produto.");
        NadaGravado();
    }

    [Fact]
    public async Task Id_repetido_no_mesmo_envio_recusa_sem_gravar()
    {
        var atual = Atual("Meia");
        Gravadas(atual);

        var act = () => Atualizar(Enviada("Meia") with { Id = atual.Id }, Enviada("Inteira") with { Id = atual.Id });

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("Variação não encontrada neste produto.");
        NadaGravado();
    }

    [Fact]
    public async Task Tirar_da_edicao_variacao_que_esta_no_cardapio_recusa()
    {
        var sai = Atual("Inteira");
        Gravadas(sai);
        _cardapio.VariacaoEstaNoCardapioAsync(_empresaId, sai.Id).Returns(true);

        var act = () => Atualizar(Enviada("Meia"));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("Não é permitido inativar a variação \"Inteira\": ela está em um prato do cardápio, ativo ou arquivado.");
        NadaGravado();
    }

    [Fact]
    public async Task Excluir_variacao_que_esta_no_cardapio_recusa()
    {
        var atual = Atual("Inteira");
        _produtos.GetByIdAsync(_empresaId, _produtoId).Returns(new Produto { Id = _produtoId, Status = StatusProduto.Ativo });
        _variacoes.GetByIdAsync(_empresaId, _produtoId, atual.Id).Returns(atual);
        _cardapio.VariacaoEstaNoCardapioAsync(_empresaId, atual.Id).Returns(true);

        var act = () => Avulso().RemoverAsync(_empresaId, _produtoId, atual.Id);

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("Não é permitido inativar a variação \"Inteira\": ela está em um prato do cardápio, ativo ou arquivado.");
        NadaGravado();
    }

    [Fact]
    public async Task Restaurar_variacao_com_sku_tomado_recusa()
    {
        var atual = Atual("Meia", "LAS-M", ativa: false);
        _variacoes.GetByIdAsync(_empresaId, _produtoId, atual.Id).Returns(atual);
        _variacoes.ExistsSkuAsync(_empresaId, "LAS-M", atual.Id).Returns(true);

        var act = () => Avulso().RestaurarVariacaoAsync(_empresaId, _produtoId, atual.Id);

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("SKU duplicado*");
        NadaGravado();
    }

    [Fact]
    public async Task Inativa_com_sku_tomado_por_outro_produto_nao_trava_a_edicao()
    {
        var antiga = Atual("Meia", "LAS-M", ativa: false);
        Gravadas(antiga);
        _variacoes.ExistsSkuAsync(_empresaId, "LAS-M", null, _produtoId).Returns(true);

        await Atualizar(Enviada("Meia", "LAS-M") with { Ativa = false });

        _unitOfWork.CommitCount.Should().Be(1);
    }

    [Theory]
    [InlineData("Nome", 121, 120)]
    [InlineData("Cor", 61, 60)]
    [InlineData("Tamanho", 61, 60)]
    [InlineData("SKU", 101, 100)]
    [InlineData("Código de barras", 101, 100)]
    public async Task Texto_maior_que_a_coluna_recusa_antes_de_gravar(string campo, int tamanho, int limite)
    {
        Gravadas();
        var texto = new string('A', tamanho);
        var enviada = campo switch
        {
            "Nome" => Enviada(texto),
            "Cor" => Enviada("Meia", cor: texto),
            "Tamanho" => Enviada("Meia", tamanho: texto),
            "SKU" => Enviada("Meia", texto),
            _ => Enviada("Meia") with { CodigoBarras = texto },
        };

        var act = () => Atualizar(enviada);

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage($"{campo} da variação deve ter no máximo {limite} caracteres.");
        NadaGravado();
    }

    /// <summary>#4146: o Web devolve a variação de cada característica, e salvar mantém o vínculo.</summary>
    [Fact]
    public async Task Caracteristica_mantem_a_variacao_do_produto()
    {
        var meia = Atual("Meia");
        Gravadas(meia);
        var caracteristicas = Substitute.For<IProdutoCaracteristicaRepository>();

        await new AtualizarProdutoUseCase(
                _produtos, _categorias, _variacoes, caracteristicas, Substitute.For<IProdutoEmbalagemRepository>(),
                _unitOfWork, _itens, _cardapio)
            .ExecuteAsync(Comando([Enviada("Meia")]) with
            {
                Caracteristicas = [new ProdutoCaracteristicaInput("Molho", null, null, null, 0, meia.Id)],
            });

        await caracteristicas.Received(1).InsertAsync(Arg.Is<ProdutoCaracteristica>(c => c.VariacaoId == meia.Id));
    }

    [Fact]
    public async Task Caracteristica_apontando_variacao_de_fora_do_produto_recusa()
    {
        Gravadas(Atual("Meia"));
        var comando = Comando([Enviada("Meia")]) with
        {
            Caracteristicas = [new ProdutoCaracteristicaInput("Molho", null, null, null, 0, Guid.NewGuid())],
        };

        var act = () => new AtualizarProdutoUseCase(
                _produtos, _categorias, _variacoes,
                Substitute.For<IProdutoCaracteristicaRepository>(), Substitute.For<IProdutoEmbalagemRepository>(),
                _unitOfWork, _itens, _cardapio)
            .ExecuteAsync(comando);

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("Variação não encontrada neste produto.");
        NadaGravado();
    }

    [Fact]
    public async Task Sku_vence_o_nome_quando_casam_com_variacoes_diferentes()
    {
        var doSku = Atual("Inteira", "LAS-I");
        var doNome = Atual("Meia");
        Gravadas(doNome, doSku);

        await Atualizar(Enviada("Meia", "LAS-I"));

        _atualizadas.Single(v => v.Ativa).Id.Should().Be(doSku.Id);
        doNome.Ativa.Should().BeFalse();
    }

    [Fact]
    public async Task Entre_ativa_e_inativa_de_mesma_descricao_casa_a_ativa()
    {
        var inativa = Atual("Meia", ativa: false);
        var ativa = Atual("Meia");
        Gravadas(inativa, ativa);

        await Atualizar(Enviada("Meia"));

        _atualizadas.Should().ContainSingle().Which.Id.Should().Be(ativa.Id);
    }

    [Fact]
    public async Task Enviar_de_novo_uma_inativa_como_ativa_reativa_a_mesma_linha()
    {
        var antiga = Atual("Meia", "LAS-M", ativa: false);
        Gravadas(antiga);

        await Atualizar(Enviada("Meia", "LAS-M"));

        _inseridas.Should().BeEmpty();
        var gravada = _atualizadas.Should().ContainSingle().Subject;
        (gravada.Id, gravada.Ativa).Should().Be((antiga.Id, true));
    }

    [Fact]
    public async Task Variacao_com_o_mesmo_sku_e_atualizada_no_lugar()
    {
        var atual = Atual("Meia", "LAS-M");
        var criadoEm = atual.CriadoEm;
        Gravadas(atual);

        await Atualizar(Enviada("Meia porção", "las-m"));

        _inseridas.Should().BeEmpty();
        var gravada = _atualizadas.Should().ContainSingle().Subject;
        (gravada.Id, gravada.Nome, gravada.CriadoEm, gravada.Ativa).Should().Be((atual.Id, "Meia porção", criadoEm, true));
        gravada.AlteradoEm.Should().BeAfter(criadoEm);
    }

    [Fact]
    public async Task Variacao_sem_sku_casa_por_nome_cor_e_tamanho()
    {
        var grande = Atual("Lasanha", cor: "Verde", tamanho: "G");
        var pequena = Atual("Lasanha", cor: "Verde", tamanho: "P");
        Gravadas(grande, pequena);

        await Atualizar(Enviada(" lasanha ", cor: "VERDE", tamanho: "p "), Enviada("Lasanha", cor: "Verde", tamanho: "G"));

        _inseridas.Should().BeEmpty();
        _atualizadas.Select(v => (v.Id, v.Tamanho)).Should().BeEquivalentTo(new[] { (pequena.Id, "p"), (grande.Id, "G") });
    }

    [Fact]
    public async Task Troca_de_sku_com_mesmo_nome_cor_e_tamanho_mantem_o_id()
    {
        var atual = Atual("Meia", "LAS-M", "Verde", "P");
        Gravadas(atual);

        await Atualizar(Enviada("Meia", "LAS-NOVO", "Verde", "P"));

        _inseridas.Should().BeEmpty();
        var gravada = _atualizadas.Should().ContainSingle().Subject;
        (gravada.Id, gravada.Sku!.Value).Should().Be((atual.Id, "LAS-NOVO"));
    }

    [Fact]
    public async Task Cada_variacao_atual_casa_com_no_maximo_uma_enviada()
    {
        var atual = Atual("Meia");
        Gravadas(atual);

        await Atualizar(Enviada("Meia"), Enviada("Meia"));

        _atualizadas.Should().ContainSingle().Which.Id.Should().Be(atual.Id);
        _inseridas.Should().ContainSingle().Which.Id.Should().NotBe(atual.Id);
    }

    [Fact]
    public async Task Atributos_e_dimensoes_que_nao_vieram_ficam_como_estavam()
    {
        var atual = Atual("Meia");
        atual.AtributosJson = "{\"molho\":\"branco\"}";
        atual.DimensoesPadrao = Dimensoes.From(1m, 2m, 3m, 4m);
        Gravadas(atual);

        await Atualizar(Enviada("Meia"));

        var gravada = _atualizadas.Should().ContainSingle().Subject;
        gravada.AtributosJson.Should().Be("{\"molho\":\"branco\"}");
        gravada.DimensoesPadrao.Should().Be(Dimensoes.From(1m, 2m, 3m, 4m));
    }

    [Fact]
    public async Task Variacao_que_saiu_da_lista_fica_inativa_e_a_ja_inativa_nao_e_tocada()
    {
        var fica = Atual("Meia");
        var sai = Atual("Inteira");
        var antiga = Atual("Família", ativa: false);
        Gravadas(fica, sai, antiga);
        _itens.ExisteEstoqueDaVariacaoAsync(_empresaId, _produtoId, antiga.Id).Returns(true);

        await Atualizar(Enviada("Meia"));

        _atualizadas.Select(v => (v.Id, v.Ativa)).Should().BeEquivalentTo(new[] { (fica.Id, true), (sai.Id, false) });
        _inseridas.Should().BeEmpty();
    }

    [Fact]
    public async Task Tirar_variacao_com_estoque_recusa_dizendo_o_nome_e_nao_grava_nada()
    {
        var sai = Atual("Inteira");
        Gravadas(sai);
        _itens.ExisteEstoqueDaVariacaoAsync(_empresaId, _produtoId, sai.Id).Returns(true);

        var act = () => Atualizar(Enviada("Meia"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*Inteira*estoque disponível*");
        await _produtos.DidNotReceive().UpdateAsync(Arg.Any<Produto>());
        _atualizadas.Should().BeEmpty();
        _inseridas.Should().BeEmpty();
        _unitOfWork.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task Desmarcar_ativa_de_variacao_com_estoque_segue_a_mesma_recusa()
    {
        var atual = Atual("Inteira");
        Gravadas(atual);
        _itens.ExisteEstoqueDaVariacaoAsync(_empresaId, _produtoId, atual.Id).Returns(true);

        var act = () => Atualizar(Enviada("Inteira") with { Ativa = false });

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*Inteira*estoque disponível*");
        _unitOfWork.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task Variacao_que_ja_estava_inativa_continua_inativa_mesmo_com_estoque()
    {
        var atual = Atual("Inteira", ativa: false);
        Gravadas(atual);
        _itens.ExisteEstoqueDaVariacaoAsync(_empresaId, _produtoId, atual.Id).Returns(true);

        await Atualizar(Enviada("Inteira") with { Ativa = false });

        _atualizadas.Should().ContainSingle().Which.Ativa.Should().BeFalse();
    }

    [Fact]
    public async Task Falha_passageira_do_banco_nao_grava_a_variacao_nova_em_dobro()
    {
        Gravadas();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        // Como a estratégia do Npgsql: a falha passageira roda o bloco de novo, no mesmo contexto.
        unitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .Returns(async chamada =>
            {
                var bloco = chamada.Arg<Func<CancellationToken, Task>>();
                await bloco(CancellationToken.None);
                await bloco(CancellationToken.None);
            });
        unitOfWork.SetupExecuteInTransactionSemRetry<int>();

        await Atualizar(unitOfWork, Enviada("Meia"));

        _inseridas.Should().ContainSingle();
    }

    [Fact]
    public async Task Erro_inesperado_ao_gravar_sobe_como_e()
    {
        Gravadas();
        _produtos.UpdateAsync(Arg.Any<Produto>()).Returns(Task.FromException(new TimeoutException("banco lento")));

        var act = () => Atualizar(Enviada("Meia"));

        await act.Should().ThrowAsync<TimeoutException>();
    }
}
