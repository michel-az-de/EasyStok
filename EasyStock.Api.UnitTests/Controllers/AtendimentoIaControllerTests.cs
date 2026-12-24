using System.Text.Json;
using System.Reflection;
using EasyStock.Api.Controllers;
using EasyStock.Api.Http;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Application.Services.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Enums.Atendimento;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

public class AtendimentoIaControllerTests
{
    [Fact]
    public void ChamadasAoModeloExigemAPoliticaExistenteDeIa()
    {
        var tipo = typeof(AtendimentoIaController);
        tipo.GetMethod(nameof(AtendimentoIaController.MontarFicha))!
            .GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("ai");
        tipo.GetMethod(nameof(AtendimentoIaController.SugerirCadastro))!
            .GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("ai");
        tipo.GetMethod(nameof(AtendimentoIaController.SugerirResposta))!
            .GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("ai");
    }

    private readonly Guid _empresa = Guid.NewGuid();
    private readonly ICurrentUserAccessor _ator = Substitute.For<ICurrentUserAccessor>();
    private readonly IMontagemFichaLlmClient _llm = Substitute.For<IMontagemFichaLlmClient>();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();

    private AtendimentoIaController Controller() => new(
        _ator);
    private MontagemFichaUseCase Caso() => new(_llm, _conversas,
        new ObterDossieClienteUseCase(Substitute.For<IClienteRepository>(), Substitute.For<IClienteCrmRepository>(),
            Substitute.For<IHistoricoPedidosClienteQueries>(), Substitute.For<IDomicilioQueries>(), _conversas),
        NullLogger<MontagemFichaUseCase>.Instance);
    private Conversa ConversaPropria()
    {
        _ator.EmpresaId.Returns(_empresa);
        var c = Conversa.Abrir(_empresa, "5511999998888", DateTime.UtcNow);
        _conversas.ObterPorIdAsync(_empresa, c.Id, Arg.Any<CancellationToken>()).Returns(c);
        _conversas.ObterComMensagensAsync(_empresa, c.Id, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new ConversaComMensagens(c, []));
        return c;
    }

    private Task<IActionResult> Sugerir(Guid conversaId, string? texto, string para = "resposta")
    {
        var llm = Substitute.For<ISugestaoAtendimentoLlmClient>();
        llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(texto is not null);
        llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(new RespostaLlm("end_turn", [new BlocoTextoLlm(texto ?? "")], 1, 1));
        _conversas.ListarMensagensAsync(_empresa, conversaId, null, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([Mensagem.Entrada(_empresa, conversaId, DateTime.UtcNow, TipoConteudoMensagem.Texto, "oi")]);
        var consultas = Substitute.For<IConsultasAssistente>();
        consultas.CardapioAsync(_empresa, Arg.Any<CancellationToken>()).Returns(new CardapioDaComandaResult(
            [], "Casa", "casa", new Dictionary<Guid, IReadOnlyList<PorcaoDaComanda>>()));
        return Controller().SugerirResposta(new(conversaId, para), new SugerirTextoAtendimentoUseCase(llm, _conversas,
            new ObterDossieClienteUseCase(Substitute.For<IClienteRepository>(), Substitute.For<IClienteCrmRepository>(),
                Substitute.For<IHistoricoPedidosClienteQueries>(), Substitute.For<IDomicilioQueries>(), _conversas),
            consultas, TimeProvider.System, NullLogger<SugerirTextoAtendimentoUseCase>.Instance));
    }

    [Fact]
    public async Task SugestaoDevolve200ComTextoE204QuandoNaoHaOQueSugerir()
    {
        var conversa = ConversaPropria();

        var ok = (await Sugerir(conversa.Id, "Olá!")).Should().BeAssignableTo<ObjectResult>().Subject;
        ok.StatusCode.Should().Be(200);
        JsonSerializer.Serialize(ok.Value).Should().Contain("\"Texto\":\"Ol\\u00E1!\"", "o texto do modelo chega inteiro");
        (await Sugerir(conversa.Id, "")).Should().BeOfType<NoContentResult>();
    }

    [Fact]
    public async Task SugestaoDevolve404ParaConversaAlheia503SemIaE400ParaTipoDesconhecido()
    {
        var conversa = ConversaPropria();

        (await Sugerir(Guid.NewGuid(), "x")).Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(404);
        (await Sugerir(conversa.Id, null)).Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(503);
        (await Sugerir(conversa.Id, "x", "outra")).Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task ActionUsaEmpresaDoJwtEEntregaAComposicaoTipada()
    {
        var conversa = ConversaPropria();
        _llm.Disponivel.Returns(true); _llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
            [new BlocoUsoFerramentaLlm("tool1", BlocosMontagemFicha.NomeFerramenta,
                JsonDocument.Parse("""{"blocos":[{"tipo":"resumo","texto":"Confira o pedido com a cliente."}]}""").RootElement.Clone())], 30, 10));
        var resultado = await Controller().MontarFicha(new(conversa.Id), Caso());
        var dados = resultado.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<ApiResponse<MontagemFichaResult>>().Subject.Data;
        dados.ConversaId.Should().Be(conversa.Id);
        dados.Blocos.Should().ContainSingle().Which.Tipo.Should().Be(TipoBlocoMontagemFicha.Resumo);
        await _conversas.Received(1).ObterComMensagensAsync(_empresa, conversa.Id, Arg.Any<int>(), Arg.Any<CancellationToken>());
        await _conversas.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
    }

    [Fact]
    public async Task DesligadoDevolve503SemInventarBlocos()
    {
        var conversa = ConversaPropria();
        _llm.Disponivel.Returns(false); _llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        var resultado = await Controller().MontarFicha(new(conversa.Id), Caso());
        var resposta = resultado.Should().BeOfType<ObjectResult>().Subject;
        resposta.StatusCode.Should().Be(503);
        resposta.Value.Should().BeOfType<ApiErrorResponse>().Which.Error.Code.Should().Be("FICHA_IA_INDISPONIVEL");
    }

    [Fact]
    public async Task ConversaDeOutraEmpresaRetorna404SemChamarModelo()
    {
        _ator.EmpresaId.Returns(_empresa);
        var resultado = await Controller().MontarFicha(new(Guid.NewGuid()), Caso());
        resultado.Should().BeOfType<NotFoundObjectResult>();
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
    }

    [Fact]
    public async Task JwtSemEmpresaRetorna400SemConsultarDados()
    {
        _ator.EmpresaId.Returns(Guid.Empty);
        var resultado = await Controller().MontarFicha(new(Guid.NewGuid()), Caso());
        resultado.Should().BeOfType<BadRequestObjectResult>();
        await _conversas.DidNotReceiveWithAnyArgs().ObterComMensagensAsync(default, default, default, default);
    }
}
