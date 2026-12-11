using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Notifications;

namespace EasyStock.Application.Tests.UseCases.Atendimento;

public class EscalarConversaUseCaseTests
{
    private static readonly DateTime Agora = new(2026, 9, 26, 15, 0, 0, DateTimeKind.Utc);
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IConversaRepository _conversaRepository = Substitute.For<IConversaRepository>();
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();
    private readonly IOperacaoEventPublisher _eventPublisher = Substitute.For<IOperacaoEventPublisher>();
    private readonly EscalarConversaUseCase _useCase;

    public EscalarConversaUseCaseTests()
    {
        _useCase = new EscalarConversaUseCase(_conversaRepository, _notificador, _eventPublisher);
    }

    private Conversa NovaConversa()
    {
        var conversa = Conversa.Abrir(_empresaId, "5511999998888", Agora, "Maria");
        conversa.RegistrarEntrada(Agora);
        return conversa;
    }

    [Fact]
    public async Task PushParaTodasSubscriptions()
    {
        var conversa = NovaConversa();

        await _useCase.EscalarAsync(_empresaId, conversa, "cliente pediu desconto", Agora);

        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.ExternoId == null
                                  && m.Texto!.Contains("cliente pediu desconto")),
            Arg.Any<CancellationToken>());

        // Evento no outbox (ADR-0030), sem usuário alvo: o Push vai para todas as subscriptions da empresa.
        await _notificador.Received(1).EnfileirarEventoAsync(
            TipoEventoNotificacao.ConversaEscalada,
            _empresaId,
            Arg.Is<string>(json => PayloadSemUsuarioComMotivo(json, conversa.Id)),
            conversa.Id,
            Arg.Any<CancellationToken>());

        await _eventPublisher.Received(1).PublicarAsync(
            "conversa.escalada", _empresaId, Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GuardaOMotivoQueOResumoDaInboxMostra()
    {
        var conversa = NovaConversa();

        await _useCase.EscalarAsync(_empresaId, conversa, "o agente não conseguiu responder", Agora);

        conversa.MotivoEscalada.Should().Be("o agente não conseguiu responder");
        (await ResumoDaInboxAsync(conversa)).MotivoEscalada.Should().Be("o agente não conseguiu responder");
    }

    private static async Task<ConversaResumoResult> ResumoDaInboxAsync(Conversa conversa)
    {
        var repo = Substitute.For<IConversaRepository>();
        repo.ListarInboxAsync(default, default, default, default, default, default, default)
            .ReturnsForAnyArgs([ConversaInboxItem.De(conversa, null)]);
        var configuracoes = Substitute.For<IConfiguracaoAtendimentoRepository>();
        configuracoes.GetByEmpresaIdAsync(conversa.EmpresaId).Returns(ConfiguracaoAtendimento.CriarPadrao(conversa.EmpresaId));
        var itens = await new ListarConversasAtendimentoUseCase(repo, configuracoes, Microsoft.Extensions.Options.Options.Create(new EasyStock.Application.Services.Notifications.PrazosOptions()))
            .ExecuteAsync(new ListarConversasAtendimentoQuery(conversa.EmpresaId, null, null, 1, 10));
        return itens.Single();
    }

    [Fact]
    public async Task ConversaEncerradaNaoEscala()
    {
        var conversa = NovaConversa();
        conversa.Encerrar(Agora);

        await _useCase.EscalarAsync(_empresaId, conversa, "qualquer", Agora);

        await _conversaRepository.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
        await _notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default);
        await _eventPublisher.DidNotReceiveWithAnyArgs().PublicarAsync(default!, default, default!, default);
    }

    [Fact]
    public void ConversaEscaladaTemValor46() =>
        ((int)TipoEventoNotificacao.ConversaEscalada).Should().Be(46);

    private static bool PayloadSemUsuarioComMotivo(string json, Guid conversaId)
    {
        using var doc = JsonDocument.Parse(json);
        var raiz = doc.RootElement;
        return !raiz.TryGetProperty("usuarioId", out _)
               && raiz.GetProperty("conversaId").GetString() == conversaId.ToString()
               && raiz.GetProperty("cliente").GetString() == "Maria"
               && raiz.GetProperty("motivo").GetString() == "cliente pediu desconto";
    }

    [Fact]
    public async Task EscaladaAvisaAEquipeInscritaPeloWhatsApp()
    {
        var conversa = NovaConversa();

        await _useCase.EscalarAsync(_empresaId, conversa, "cliente pediu desconto", Agora);

        // #2211: além do Push, o aviso da equipe com o motivo; sem rotina ligada o avaliador descarta.
        await _notificador.Received(1).EnfileirarEventoAsync(
            TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento, _empresaId,
            Arg.Is<string>(json => json.Contains("cliente pediu desconto")), conversa.Id, Arg.Any<CancellationToken>(),
            Arg.Any<string?>());
    }

    [Fact]
    public async Task ConversaDaPropriaPessoaAvisadaNaoGeraOutroAviso()
    {
        var equipe = Substitute.For<EasyStock.Application.Services.Notifications.IContatoDaEquipeAvisada>();
        equipe.EhInscritoAsync(_empresaId, "5511999998888", Arg.Any<CancellationToken>()).Returns(true);
        var useCase = new EscalarConversaUseCase(_conversaRepository, _notificador, _eventPublisher, equipe);
        var conversa = NovaConversa();

        await useCase.EscalarAsync(_empresaId, conversa, "contato da equipe", Agora);

        // A resposta ao aviso não vira outro aviso (laço); o console continua sabendo da conversa.
        await _notificador.DidNotReceive().EnfileirarEventoAsync(
            TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento, Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid?>(),
            Arg.Any<CancellationToken>(), Arg.Any<string?>());
        await _notificador.Received(1).EnfileirarEventoAsync(
            TipoEventoNotificacao.ConversaEscalada, _empresaId, Arg.Any<string>(), conversa.Id, Arg.Any<CancellationToken>(),
            Arg.Any<string?>());
    }

    // #3682: avisar e seguir. O Push e o WhatsApp saem como na escalada; a conversa não muda de situação nem de responsável.
    private EscalarConversaUseCase UseCaseDoAviso(IEventoNotificacaoRepository? eventos = null, ITurnoAgenteRepository? turnos = null) =>
        new(_conversaRepository, _notificador, _eventPublisher, equipe: null, turnos: turnos, eventos: eventos);

    private static ITurnoAgenteRepository TurnoAnterior(DesfechoTurnoAgente? desfecho)
    {
        var turnos = Substitute.For<ITurnoAgenteRepository>();
        IReadOnlyList<TurnoAgenteLido> itens = desfecho is null ? [] :
            [new TurnoAgenteLido(Guid.NewGuid(), Guid.NewGuid(), Agora, "m", 0, 0, 0, null, [], 0, desfecho.Value, 0, null, null)];
        turnos.ListarAsync(default, default!, default).ReturnsForAnyArgs(new PaginaTurnosAgente(itens, itens.Count));
        return turnos;
    }

    [Fact]
    public async Task Avisar_AvisaAEquipeNosDoisCanaisENaoMudaSituacaoNemResponsavel()
    {
        var conversa = NovaConversa();
        var responsavel = conversa.AssumidaPorUsuarioId;

        await UseCaseDoAviso().AvisarAsync(_empresaId, conversa, "a guarda barrou a resposta", Agora, categoria: "guarda:valor");

        conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
        conversa.AssumidaPorUsuarioId.Should().Be(responsavel);
        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.ConversaEscalada, _empresaId,
            Arg.Any<string>(), conversa.Id, Arg.Any<CancellationToken>(), Arg.Is<string?>(c => c != null));
        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento, _empresaId,
            Arg.Any<string>(), conversa.Id, Arg.Any<CancellationToken>(), Arg.Is<string?>(c => c != null));
        await _eventPublisher.Received(1).PublicarAsync("conversa.escalada", _empresaId, Arg.Any<object>(), Arg.Any<CancellationToken>());
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.Texto!.StartsWith(EscalarConversaUseCase.PrefixoAviso)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Avisar_MesmaConversaECategoriaNaJanela_UsaAMesmaChaveNasDuasFilas_EForaDelaMuda()
    {
        var conversa = NovaConversa();

        // Um use case por chamada: turnos diferentes, cada um com a sua unidade de trabalho.
        await UseCaseDoAviso().AvisarAsync(_empresaId, conversa, "m1", Agora, categoria: "iteracoes");
        await UseCaseDoAviso().AvisarAsync(_empresaId, conversa, "m2", Agora.AddMinutes(9), categoria: "iteracoes");
        await UseCaseDoAviso().AvisarAsync(_empresaId, conversa, "m3", Agora.AddMinutes(25), categoria: "iteracoes");

        var chaves = _notificador.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(INotificadorService.EnfileirarEventoAsync))
            .GroupBy(c => (TipoEventoNotificacao)c.GetArguments()[0]!)
            .ToDictionary(g => g.Key, g => g.Select(c => (string)c.GetArguments()[5]!).ToList());
        foreach (var tipo in new[] { TipoEventoNotificacao.ConversaEscalada, TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento })
        {
            chaves[tipo].Should().HaveCount(3);
            chaves[tipo][0].Should().Be(chaves[tipo][1]).And.NotBe(chaves[tipo][2]);
            // O CorrelationId é varchar(64) com índice único por empresa.
            chaves[tipo].Should().OnlyContain(c => c.Length <= 64);
        }
        // Chave igual nas duas filas quebraria o índice único no commit do turno.
        chaves[TipoEventoNotificacao.ConversaEscalada][0]
            .Should().NotBe(chaves[TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento][0]);
    }

    [Fact]
    public async Task Avisar_ChaveJaEnfileirada_NaoRepeteNenhumaDasFilas()
    {
        var conversa = NovaConversa();
        var eventos = Substitute.For<IEventoNotificacaoRepository>();
        eventos.ExisteCorrelacaoAsync(default, default!, default).ReturnsForAnyArgs(true);

        await UseCaseDoAviso(eventos).AvisarAsync(_empresaId, conversa, "repetido", Agora, categoria: "menu");

        await _notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default, default);
        await _conversaRepository.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
    }

    [Fact]
    public async Task AvisarOuParar_TurnoAnteriorNaoTerminouEmAviso_AvisaESegue()
    {
        var conversa = NovaConversa();

        await UseCaseDoAviso(turnos: TurnoAnterior(DesfechoTurnoAgente.Respondeu)).AvisarOuPararAsync(_empresaId, conversa, "iteracoes", Agora);

        conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
    }

    [Fact]
    public async Task AvisarOuParar_PrimeiroTurnoDaConversa_AvisaESegue()
    {
        var conversa = NovaConversa();

        await UseCaseDoAviso(turnos: TurnoAnterior(null)).AvisarOuPararAsync(_empresaId, conversa, "iteracoes", Agora);

        conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
    }

    // Disjuntor: dois turnos seguidos de aviso (o anterior gravou Escalou) param o Assistente.
    [Fact]
    public async Task AvisarOuParar_TurnoAnteriorJaAvisou_ParaOAssistente()
    {
        var conversa = NovaConversa();

        await UseCaseDoAviso(turnos: TurnoAnterior(DesfechoTurnoAgente.Escalou)).AvisarOuPararAsync(_empresaId, conversa, "iteracoes", Agora);

        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Texto!.StartsWith(EscalarConversaUseCase.PrefixoMotivo)), Arg.Any<CancellationToken>());
    }

    // A falha do modelo grava o turno com Erro, não Escalou: duas seguidas também param.
    [Fact]
    public async Task AvisarOuParar_TurnoAnteriorTerminouEmErro_ParaOAssistente()
    {
        var conversa = NovaConversa();

        await UseCaseDoAviso(turnos: TurnoAnterior(DesfechoTurnoAgente.Erro)).AvisarOuPararAsync(_empresaId, conversa, "falha_llm", Agora);

        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
    }

    // O evento só estagiado não aparece em ExisteCorrelacaoAsync: a mesma instância (uma por turno) não enfileira a chave de novo.
    [Fact]
    public async Task Avisar_DuasChamadasNaMesmaInstancia_EnfileiraUmaVezEmCadaFila()
    {
        var conversa = NovaConversa();
        var eventos = Substitute.For<IEventoNotificacaoRepository>();
        eventos.ExisteCorrelacaoAsync(default, default!, default).ReturnsForAnyArgs(false);
        var uc = UseCaseDoAviso(eventos);

        await uc.AvisarAsync(_empresaId, conversa, "m1", Agora, categoria: "menu");
        await uc.AvisarAsync(_empresaId, conversa, "m2", Agora, categoria: "menu");

        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.ConversaEscalada, _empresaId,
            Arg.Any<string>(), conversa.Id, Arg.Any<CancellationToken>(), Arg.Any<string?>());
        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento, _empresaId,
            Arg.Any<string>(), conversa.Id, Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }
}
