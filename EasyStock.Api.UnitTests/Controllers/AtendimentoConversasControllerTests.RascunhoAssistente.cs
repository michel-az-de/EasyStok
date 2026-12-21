using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Assistente;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>#3900: GET e DELETE do rascunho da assistente. Quem atende; a conversa tem de ser da loja.</summary>
public partial class AtendimentoConversasControllerTests
{
    private readonly IEstadoAssistenteConversaRepository _estadosAssistente = Substitute.For<IEstadoAssistenteConversaRepository>();

    private ObterRascunhoAssistenteUseCase ObterRascunho()
    {
        var config = Substitute.For<IConfiguracaoAtendimentoRepository>();
        config.GetOrDefaultAsync(_empresaId).Returns(ConfiguracaoAtendimento.CriarPadrao(_empresaId));
        return new(_repositorio, _estadosAssistente, config);
    }

    private DescartarRascunhoAssistenteUseCase DescartarRascunho() =>
        new(_repositorio, _estadosAssistente, _unitOfWork, TimeProvider.System);

    private EstadoAssistenteConversa EstadoComRascunho(Conversa conversa, DateTime em)
    {
        var estado = EstadoAssistenteConversa.Criar(_empresaId, conversa.Id, em.AddMinutes(-1));
        estado.GuardarRascunho("Oi, Maria! Temos lasanha.", em);
        _estadosAssistente.ObterAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(estado);
        return estado;
    }

    [Fact]
    public async Task RascunhoAssistenteDevolveTextoEmEPersona()
    {
        LogadoComo("Dona");
        var conversa = ConversaComClienteAgora(DateTime.UtcNow.AddMinutes(-5));
        var em = DateTime.UtcNow.AddMinutes(-1);
        EstadoComRascunho(conversa, em);

        var r = Dados<RascunhoAssistenteResult>(await _controller.RascunhoAssistente(conversa.Id, ObterRascunho(), default));

        r.Should().Be(new RascunhoAssistenteResult("Oi, Maria! Temos lasanha.", em, "Baba"));
    }

    [Fact]
    public async Task RascunhoAssistenteSemEstadoDevolve200VazioComPersona()
    {
        LogadoComo("Dona");
        var conversa = ConversaComClienteAgora();

        var r = Dados<RascunhoAssistenteResult>(await _controller.RascunhoAssistente(conversa.Id, ObterRascunho(), default));

        r.Should().Be(new RascunhoAssistenteResult(null, null, "Baba"));
    }

    [Fact]
    public async Task RascunhoAssistenteDeOutraLojaDevolve404()
    {
        LogadoComo("Dona");
        var conversa = ConversaComClienteAgora();
        _currentUser.EmpresaId.Returns(Guid.NewGuid());

        (await _controller.RascunhoAssistente(conversa.Id, ObterRascunho(), default)).Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(404);
    }

    [Fact]
    public async Task RascunhoAssistenteExigeAtenderConversas()
    {
        LogadoComo("Dona");
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(false);

        (await _controller.RascunhoAssistente(Guid.NewGuid(), ObterRascunho(), default)).Should().BeOfType<ForbidResult>();
        (await _controller.DescartarRascunhoAssistente(Guid.NewGuid(), DescartarRascunho(), null, default)).Should().BeOfType<ForbidResult>();
    }

    [Fact]
    public async Task DescartarRascunhoAssistenteDevolve204ELimpaOEstado()
    {
        LogadoComo("Dona");
        var conversa = ConversaComClienteAgora();
        var estado = EstadoComRascunho(conversa, DateTime.UtcNow.AddMinutes(-1));

        (await _controller.DescartarRascunhoAssistente(conversa.Id, DescartarRascunho(), null, default)).Should().BeOfType<NoContentResult>();

        estado.RascunhoTexto.Should().BeNull();
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task DescartarRascunhoAssistenteSemEstadoDevolve204()
    {
        LogadoComo("Dona");
        var conversa = ConversaComClienteAgora();

        (await _controller.DescartarRascunhoAssistente(conversa.Id, DescartarRascunho(), null, default)).Should().BeOfType<NoContentResult>();
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task DescartarRascunhoAssistenteDeOutraLojaDevolve404ESemMexerNoEstado()
    {
        LogadoComo("Dona");
        var conversa = ConversaComClienteAgora();
        var estado = EstadoComRascunho(conversa, DateTime.UtcNow.AddMinutes(-1));
        _currentUser.EmpresaId.Returns(Guid.NewGuid());

        (await _controller.DescartarRascunhoAssistente(conversa.Id, DescartarRascunho(), null, default)).Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(404);
        estado.RascunhoTexto.Should().NotBeNull();
    }

    [Fact]
    public async Task DescartarRascunhoAssistenteRepassaOEmDaQueryEPreservaOutroRascunho()
    {
        LogadoComo("Dona");
        var conversa = ConversaComClienteAgora();
        var estado = EstadoComRascunho(conversa, DateTime.UtcNow.AddMinutes(-1));

        (await _controller.DescartarRascunhoAssistente(conversa.Id, DescartarRascunho(), DateTime.UtcNow.AddMinutes(-5), default)).Should().BeOfType<NoContentResult>();

        estado.RascunhoTexto.Should().NotBeNull();
        await _unitOfWork.DidNotReceive().CommitAsync();
    }
}
