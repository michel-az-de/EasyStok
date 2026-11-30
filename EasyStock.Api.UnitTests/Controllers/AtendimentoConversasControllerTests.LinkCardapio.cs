using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Domain.Enums;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>#3509: GET do link vigente (no-store, só quem atende) e POST recusado em conversa encerrada.</summary>
public partial class AtendimentoConversasControllerTests
{
    // Sem link vigente o use case responde antes de ler o estado da comanda.
    private ObterLinkCardapioConversaUseCase ObterLink() =>
        new(_repositorio, LinkCardapio(_links), null!, TimeProvider.System);

    [Fact]
    public async Task ConsultaDoLinkCardapioNaoVaiParaCacheENaoCriaLink()
    {
        LogadoComo("Dona");
        var conversa = ConversaComClienteAgora();

        var resultado = Dados<LinkCardapioVigenteResult>(await _controller.LinkCardapioVigente(conversa.Id, ObterLink(), default));

        resultado.Motivo.Should().Be("sem_link");
        _controller.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        await _links.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task ConsultaDoLinkCardapioExigeAtenderConversas()
    {
        LogadoComo("Dona");
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(false);

        (await _controller.LinkCardapioVigente(Guid.NewGuid(), ObterLink(), default)).Should().BeOfType<ForbidResult>();
    }

    [Fact]
    public async Task LinkCardapioDeConversaEncerradaDevolve409()
    {
        var conversa = ConversaComClienteAgora();
        conversa.Encerrar(DateTime.UtcNow);

        var resultado = await _controller.LinkCardapio(conversa.Id);

        resultado.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(409);
        await _links.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }
}
