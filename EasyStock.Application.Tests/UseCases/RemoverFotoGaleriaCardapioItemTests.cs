using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.UseCases.GerenciarUploads;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Exceptions.Storefront;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// #3648: a galeria do prato só crescia. Remover tira a foto da galeria e mantém o arquivo: upload e Banco de
/// imagens gravam na mesma pasta do prato, e a publicação do acervo guarda a URL da capa anterior.
/// </summary>
public class RemoverFotoGaleriaCardapioItemTests
{
    private readonly Guid _empresa = Guid.NewGuid();
    private readonly IFileStorage _storage = Substitute.For<IFileStorage>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly ICardapioItemRepository _itens = Substitute.For<ICardapioItemRepository>();
    private readonly ICardapioPublicoCache _cardapioPublico = Substitute.For<ICardapioPublicoCache>();
    private readonly IStorefrontRepository _lojas = Substitute.For<IStorefrontRepository>();
    private readonly StorefrontEntity _loja;
    private readonly CardapioItem _item;
    private readonly List<string> _fotos;
    private readonly GerenciarUploadsUseCase _useCase;

    public RemoverFotoGaleriaCardapioItemTests()
    {
        _loja = StorefrontEntity.Criar(_empresa, "galeria-remover", "Loja", 0);
        _item = CardapioItem.CriarAvulso(_loja.Id, "Lasanha", 50m);
        _fotos = Enumerable.Range(1, 3)
            .Select(n => $"/files/cardapios/{_empresa}/{_loja.Id}/{_item.Id}/{n}.webp").ToList();
        foreach (var foto in _fotos) _item.AdicionarFotoGaleria(foto);
        _lojas.GetByEmpresaAsync(_empresa, Arg.Any<CancellationToken>()).Returns(_loja);
        _itens.GetByIdAndScopeAsync(_loja.Id, _item.Id, _empresa, Arg.Any<CancellationToken>()).Returns(_item);
        _useCase = new GerenciarUploadsUseCase(
            _storage, Substitute.For<IImageProcessor>(), Substitute.For<IProdutoRepository>(),
            Substitute.For<IUsuarioRepository>(), Substitute.For<ILojaRepository>(), _lojas, _itens, _uow,
            cardapioPublico: _cardapioPublico);
    }

    [Fact]
    public async Task RemoveOAngulo_GravaEAtualizaOCardapioPublico()
    {
        await _useCase.RemoverFotoGaleriaCardapioItemAsync(_empresa, _item.Id, _fotos[1]);

        _item.ObterFotosGaleria().Should().Equal(_fotos[0], _fotos[2]);
        _item.FotoUrl.Should().Be(_fotos[0]);
        await _itens.Received(1).UpdateAsync(_item, Arg.Any<CancellationToken>());
        await _uow.Received(1).CommitAsync();
        _cardapioPublico.Received(1).Invalidar(_loja.Slug);
    }

    [Fact]
    public async Task ArquivoDoProprioPrato_FicaNoStorage()
    {
        await _useCase.RemoverFotoGaleriaCardapioItemAsync(_empresa, _item.Id, _fotos[0]);

        _item.FotoUrl.Should().Be(_fotos[1]);
        await _storage.DidNotReceiveWithAnyArgs().DeleteAsync(default!, default);
    }

    [Fact]
    public async Task UrlForaDaGaleria_NaoGravaNemInvalida()
    {
        await _useCase.RemoverFotoGaleriaCardapioItemAsync(_empresa, _item.Id, "https://cdn.exemplo/outra.webp");

        _item.ObterFotosGaleria().Should().Equal(_fotos);
        await _itens.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
        await _uow.DidNotReceive().CommitAsync();
        _cardapioPublico.DidNotReceiveWithAnyArgs().Invalidar(default!);
    }

    [Fact]
    public async Task ItemDeOutraVitrine_NaoEEncontrado()
    {
        var remover = () => _useCase.RemoverFotoGaleriaCardapioItemAsync(_empresa, Guid.NewGuid(), _fotos[0]);

        await remover.Should().ThrowAsync<CardapioItemNaoEncontradoException>();
        await _uow.DidNotReceive().CommitAsync();
    }

    // O tenant fecha pela vitrine da empresa do token: o item de outra empresa não é achado nem alterado.
    [Fact]
    public async Task ItemDeOutraEmpresa_NaoEEncontradoNemAlterado()
    {
        var outraEmpresa = Guid.NewGuid();
        var outraLoja = StorefrontEntity.Criar(outraEmpresa, "galeria-outra", "Outra", 0);
        _lojas.GetByEmpresaAsync(outraEmpresa, Arg.Any<CancellationToken>()).Returns(outraLoja);

        var remover = () => _useCase.RemoverFotoGaleriaCardapioItemAsync(outraEmpresa, _item.Id, _fotos[0]);

        await remover.Should().ThrowAsync<CardapioItemNaoEncontradoException>();
        await _itens.Received(1).GetByIdAndScopeAsync(outraLoja.Id, _item.Id, outraEmpresa, Arg.Any<CancellationToken>());
        _item.ObterFotosGaleria().Should().Equal(_fotos);
        await _uow.DidNotReceive().CommitAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task UrlVazia_ERecusada(string? url)
    {
        var remover = () => _useCase.RemoverFotoGaleriaCardapioItemAsync(_empresa, _item.Id, url!);

        await remover.Should().ThrowAsync<UseCaseValidationException>();
        await _uow.DidNotReceive().CommitAsync();
    }
}
