using EasyStock.Api.Mobile.Controllers;
using EasyStock.Api.Mobile.Security;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.ImpressaoAparelho;
using EasyStock.Domain.Entities.Mobile;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3638: <c>GET api/mobile/impressoras/copias</c>. Com <c>Mobile:RequireApiKey=false</c> o filtro deixa passar a
/// requisição sem chave e sem aparelho: a guarda é do controller, e ela responde 401 antes de qualquer consulta.
/// A empresa e a loja lidas são sempre as do pareamento, nunca as da URL.
/// </summary>
public sealed class MobileCopiaImpressorasControllerTests
{
    private readonly ICopiaImpressorasRepository _repo = Substitute.For<ICopiaImpressorasRepository>();

    private MobileCopiaImpressorasController Controller(MobileDevice? device)
    {
        var c = new MobileCopiaImpressorasController(
            new ListarCopiasDeImpressorasUseCase(_repo),
            new ObterCopiaDeImpressorasUseCase(_repo))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        if (device is not null) c.HttpContext.Items[MobileAuth.HttpContextItemDevice] = device;
        return c;
    }

    private static MobileDevice Aparelho() => new()
    {
        Id = "dev-novo", ApiKeyHash = "h", EmpresaId = Guid.NewGuid(), LojaId = Guid.NewGuid()
    };

    [Fact]
    public async Task ListarSemAparelho_401_SemConsultarNada()
    {
        var result = await Controller(null).Listar(CancellationToken.None);

        result.Should().BeOfType<UnauthorizedObjectResult>();
        await _repo.DidNotReceiveWithAnyArgs().ListarAparelhosAsync(default, default, default!, default);
        await _repo.DidNotReceiveWithAnyArgs().ListarUltimosPerfisAsync(default, default, default!);
    }

    [Fact]
    public async Task ObterSemAparelho_401_SemConsultarNada()
    {
        var result = await Controller(null).Obter("dev-velho", CancellationToken.None);

        result.Should().BeOfType<UnauthorizedObjectResult>();
        await _repo.DidNotReceiveWithAnyArgs().ObterAparelhoAsync(default, default, default!);
        await _repo.DidNotReceiveWithAnyArgs().ObterUltimoPerfilAsync(default, default, default!);
    }

    [Fact]
    public async Task Listar_UsaEmpresaELojaDoPareamento_ForaODoProprioAparelho()
    {
        var device = Aparelho();
        _repo.ListarAparelhosAsync(device.EmpresaId, device.LojaId, device.Id,
                ListarCopiasDeImpressorasUseCase.MaximoDeAparelhos, Arg.Any<CancellationToken>())
            .Returns([]);

        var result = await Controller(device).Listar(CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>();
        await _repo.Received(1).ListarAparelhosAsync(device.EmpresaId, device.LojaId, device.Id,
            ListarCopiasDeImpressorasUseCase.MaximoDeAparelhos, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Obter_AparelhoQueNaoEDestaLoja_404_SemLerPerfil()
    {
        var device = Aparelho();
        _repo.ObterAparelhoAsync(device.EmpresaId, device.LojaId, "dev-de-outra-loja", Arg.Any<CancellationToken>())
            .Returns((AparelhoDaLoja?)null);

        var result = await Controller(device).Obter("dev-de-outra-loja", CancellationToken.None);

        result.Should().BeOfType<NotFoundObjectResult>();
        await _repo.DidNotReceiveWithAnyArgs().ObterUltimoPerfilAsync(default, default, default!);
    }
}
