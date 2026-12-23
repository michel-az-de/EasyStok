using System.Reflection;
using EasyStock.Api.Controllers.Storefront;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Domain.Entities.Atendimento;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>
/// Cardápio da conversa (S48) na borda HTTP: link vencido ou já usado é 410 com a orientação de pedir
/// um link novo na conversa; o endpoint é anônimo e usa o rate limit <c>public-post</c>.
/// </summary>
public class CardapioConversaControllerTests
{
    private static readonly DateTime Agora = DateTime.UtcNow;
    private readonly ILinkCardapioConversaRepository _links = Substitute.For<ILinkCardapioConversaRepository>();
    private readonly CardapioConversaController _controller;

    public CardapioConversaControllerTests()
    {
        var linkService = new LinkCardapioConversaService(_links,
            Substitute.For<IStorefrontRepository>(), new ConfigurationBuilder().Build());
        // Criar pedido e cobrar não são alcançados: o token é recusado antes.
        var useCase = new CriarPedidoPeloCardapioConversaUseCase(
            linkService, Substitute.For<ITenantContextAccessor>(), Substitute.For<IConversaRepository>(),
            Substitute.For<IClienteRepository>(), null!, null!, null!, Substitute.For<IOperacaoEventPublisher>(),
            Substitute.For<IUnitOfWork>(), TimeProvider.System,
            NullLogger<CriarPedidoPeloCardapioConversaUseCase>.Instance, null!);
        _controller = new CardapioConversaController(useCase)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private static PedidoCardapioConversaRequestBody Corpo() =>
        new([new ItemCardapioConversaRequest(Guid.NewGuid(), 1)], Guid.NewGuid(), DateOnly.FromDateTime(Agora.AddDays(1)));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TokenVencidoOuUsado_410ComOrientacao(bool usado, bool vencido)
    {
        const string token = "token-do-link";
        var link = LinkCardapioConversa.Gerar(Guid.NewGuid(), Guid.NewGuid(), AcessoChatSite.HashDoToken(token),
            vencido ? Agora.AddDays(-2) : Agora);
        if (usado) link.Consumir(Agora);
        _links.ObterPorTokenHashAsync(AcessoChatSite.HashDoToken(token), Arg.Any<CancellationToken>()).Returns(link);

        var result = await _controller.EnviarPedido(token, Corpo(), default);

        var objeto = result.Should().BeOfType<ObjectResult>().Subject;
        objeto.StatusCode.Should().Be(StatusCodes.Status410Gone);
        objeto.Value.Should().BeOfType<ProblemDetails>().Which.Detail
            .Should().Be(LinkCardapioConversaIndisponivelException.Orientacao).And.Contain("link novo na conversa");
    }

    [Fact]
    public async Task JanelaRecusada_Segue422ComOMotivo()
    {
        // #3476: o tipo próprio da janela continua tratado como regra de domínio nesta página.
        _links.ObterPorTokenHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<LinkCardapioConversa?>(_ => throw new EasyStock.Domain.Exceptions.Storefront.JanelaIndisponivelException("janela recusada"));

        var result = await _controller.EnviarPedido("token-do-link", Corpo(), default);

        var objeto = result.Should().BeOfType<ObjectResult>().Subject;
        objeto.StatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        objeto.Value.Should().BeOfType<ProblemDetails>().Which.Detail.Should().Be("janela recusada");
    }

    [Fact]
    public async Task FreteAlterado_409ComCodigoEValorNovo()
    {
        // #3812: mesma recusa do checkout da loja (#3759), com o frete novo para o site mostrar.
        _links.ObterPorTokenHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<LinkCardapioConversa?>(_ => throw new EasyStock.Application.Services.Storefront.FreteAlteradoCheckoutException(7.5m));

        var result = await _controller.EnviarPedido("token-do-link", Corpo() with { FreteVisto = 5m }, default);

        var objeto = result.Should().BeOfType<ObjectResult>().Subject;
        objeto.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        var erro = objeto.Value.Should().BeOfType<ProblemDetails>().Which.Extensions["error"]!;
        erro.GetType().GetProperty("code")!.GetValue(erro).Should().Be("FRETE_ALTERADO");
        erro.GetType().GetProperty("frete")!.GetValue(erro).Should().Be(7.5m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(5.0)]
    public void CorpoParaInput_LevaOFreteVistoAteOUseCase(double? visto)
    {
        // #3812: o elo do corpo ao use case; sem ele o parâmetro opcional some calado.
        var freteVisto = (decimal?)visto;
        var corpo = Corpo() with { FreteVisto = freteVisto, SubtotalItensVisto = 12m };

        var input = CardapioConversaController.ParaInput("token-do-link", corpo);

        input.FreteVisto.Should().Be(freteVisto);
        input.SubtotalItensVisto.Should().Be(12m);
        input.Token.Should().Be("token-do-link");
    }

    [Fact]
    public async Task CarrinhoVazio_400()
    {
        var result = await _controller.EnviarPedido("qualquer", Corpo() with { Itens = [] }, default);

        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public void Anonimo_ComRateLimitPublicPost()
    {
        typeof(CardapioConversaController).GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
        typeof(CardapioConversaController).GetCustomAttribute<RouteAttribute>()!.Template
            .Should().Be("api/storefront/cardapio-conversa/{token}");
        var metodo = typeof(CardapioConversaController).GetMethod(nameof(CardapioConversaController.EnviarPedido))!;
        metodo.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("public-post");
        metodo.GetCustomAttribute<HttpPostAttribute>()!.Template.Should().Be("pedido");
    }
}
