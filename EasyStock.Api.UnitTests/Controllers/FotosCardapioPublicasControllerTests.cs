using System.Reflection;
using EasyStock.Api.Controllers.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>
/// #1448: a foto do cardápio sai pela API por chave, de qualquer host gravado na URL, e só de
/// <c>cardapios/</c>. Nada de outra pasta do storage, nada de <c>..</c>.
/// </summary>
public class FotosCardapioPublicasControllerTests
{
    private const string Caminho = "empresa/vitrine/item/angulo.webp";
    private readonly IFileStorage _storage = Substitute.For<IFileStorage>();
    private readonly IImageProcessor _imagens = Substitute.For<IImageProcessor>();
    private readonly EasyStock.Api.Services.Storefront.MiniaturaFotoCache _miniaturas = new(new MemoryCache(Options.Create(new MemoryCacheOptions())));
    private readonly FotosCardapioPublicasController _controller;

    public FotosCardapioPublicasControllerTests() => _controller = NovoController();

    // Um controller e um HttpContext por requisição, como no servidor; storage, otimizador e cache são os mesmos.
    private FotosCardapioPublicasController NovoController() =>
        new(new ObterFotoCardapioUseCase(_storage, _imagens, _miniaturas))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

    [Fact]
    public async Task FotoDoCardapio_SaiDoStorageComMimeECache()
    {
        _storage.ExistsAsync("cardapios/" + Caminho, Arg.Any<CancellationToken>()).Returns(true);
        _storage.DownloadAsync("cardapios/" + Caminho, Arg.Any<CancellationToken>()).Returns([1, 2, 3]);

        var result = await _controller.Obter(Caminho);

        var arquivo = result.Should().BeOfType<FileContentResult>().Subject;
        arquivo.ContentType.Should().Be("image/webp");
        arquivo.FileContents.Should().Equal(1, 2, 3);
        _controller.Response.Headers.CacheControl.ToString().Should().Contain("public").And.Contain("max-age=604800");
    }

    private static readonly byte[] Original = [1, 2, 3];
    private static readonly byte[] Miniatura = [9, 9];

    private void FotoNoStorage(string caminho)
    {
        _storage.ExistsAsync("cardapios/" + caminho, Arg.Any<CancellationToken>()).Returns(true);
        _storage.DownloadAsync("cardapios/" + caminho, Arg.Any<CancellationToken>()).Returns(Original);
        _imagens.Optimize(Original, Arg.Any<string>(), 320, 75).Returns((Miniatura, "image/webp", ".webp"));
    }

    [Theory]
    [InlineData("empresa/vitrine/item/angulo.webp", "image/webp")]
    [InlineData("empresa/vitrine/item/angulo.png", "image/png")]
    public async Task Largura320_OtimizaEDevolveOMimeDaSaida(string caminho, string mimeOriginal)
    {
        FotoNoStorage(caminho);

        var result = await _controller.Obter(caminho, 320);

        var arquivo = result.Should().BeOfType<FileContentResult>().Subject;
        arquivo.FileContents.Should().Equal(Miniatura);
        arquivo.ContentType.Should().Be("image/webp");
        _imagens.Received(1).Optimize(Original, mimeOriginal, 320, 75);
        _controller.Response.Headers.CacheControl.ToString().Should().Contain("public").And.Contain("max-age=604800");
    }

    [Theory]
    [InlineData(999)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task LarguraForaDaLista_ServeOOriginalSemOtimizar(int largura)
    {
        FotoNoStorage(Caminho);

        var result = await _controller.Obter(Caminho, largura);

        result.Should().BeOfType<FileContentResult>().Which.FileContents.Should().Equal(Original);
        _imagens.DidNotReceiveWithAnyArgs().Optimize(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Largura320_CaminhoInvalido_404SemOtimizar()
    {
        (await _controller.Obter("../atendimento/foto.jpg", 320)).Should().BeOfType<NotFoundObjectResult>();
        _imagens.DidNotReceiveWithAnyArgs().Optimize(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Largura320_SegundaChamadaSaiDoCache()
    {
        FotoNoStorage(Caminho);

        await _controller.Obter(Caminho, 320);
        var segunda = await _controller.Obter(Caminho, 320);

        segunda.Should().BeOfType<FileContentResult>().Which.FileContents.Should().Equal(Miniatura);
        _imagens.Received(1).Optimize(Original, "image/webp", 320, 75);
        await _storage.Received(1).DownloadAsync("cardapios/" + Caminho, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Largura320_ChamadasSimultaneasOtimizamUmaVez()
    {
        FotoNoStorage(Caminho);
        // Download preso até as 8 chamadas estarem em voo, cada uma na sua thread: concorrência de verdade.
        // Cada chamada é uma requisição: o HttpContext não é thread-safe e o servidor nunca o divide (#3625).
        var liberar = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _storage.DownloadAsync("cardapios/" + Caminho, Arg.Any<CancellationToken>()).Returns(liberar.Task);
        using var largada = new Barrier(8);

        var chamadas = Enumerable.Range(0, 8).Select(_ => NovoController()).Select(controller => Task.Run(() => { largada.SignalAndWait(); return controller.Obter(Caminho, 320); })).ToArray();
        await Task.Delay(100);
        liberar.SetResult(Original);
        await Task.WhenAll(chamadas);

        _imagens.Received(1).Optimize(Original, "image/webp", 320, 75);
    }

    [Fact]
    public async Task ArquivoAusente_404()
    {
        _storage.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);

        (await _controller.Obter(Caminho)).Should().BeOfType<NotFoundObjectResult>();
        await _storage.DidNotReceiveWithAnyArgs().DownloadAsync(default!, default);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../atendimento/empresa/conversa/foto.jpg")]
    [InlineData("empresa/../../atendimento/foto.jpg")]
    [InlineData("empresa/./foto.jpg")]
    [InlineData("empresa//foto.jpg")]
    [InlineData("/empresa/foto.jpg")]
    [InlineData("empresa\\..\\foto.jpg")]
    [InlineData("empresa/relatorio.pdf")]
    [InlineData("empresa/sem-extensao")]
    [InlineData("c:/windows/foto.jpg")]
    public async Task CaminhoForaDoCardapio_404SemTocarNoStorage(string? caminho)
    {
        _storage.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);

        (await _controller.Obter(caminho)).Should().BeOfType<NotFoundObjectResult>();
        await _storage.DidNotReceiveWithAnyArgs().ExistsAsync(default!, default);
        await _storage.DidNotReceiveWithAnyArgs().DownloadAsync(default!, default);
    }

    [Theory]
    [InlineData("a/b/c/foto.JPG", "image/jpeg")]
    [InlineData("a/b/c/foto.jpeg", "image/jpeg")]
    [InlineData("a/b/c/foto.png", "image/png")]
    [InlineData("a/b/c/foto.gif", "image/gif")]
    public void ChaveDoCaminho_SoFotoSobCardapios(string caminho, string _)
    {
        ObterFotoCardapioUseCase.ChaveDoCaminho(caminho).Should().Be("cardapios/" + caminho);
    }

    [Fact]
    public void CaminhoLongoDemais_Nulo()
    {
        ObterFotoCardapioUseCase.ChaveDoCaminho(new string('a', 500) + "/foto.jpg").Should().BeNull();
    }

    [Fact]
    public void Rota_EAnonimaEPublica()
    {
        typeof(FotosCardapioPublicasController).GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
        typeof(FotosCardapioPublicasController).GetCustomAttribute<RouteAttribute>()!.Template
            .Should().Be("api/public/cardapio/fotos");
        typeof(FotosCardapioPublicasController).GetMethod(nameof(FotosCardapioPublicasController.Obter))!
            .GetCustomAttribute<HttpGetAttribute>()!.Template.Should().Be("{**caminho}");
    }
}
