using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Application.Tests.UseCases.Atendimento.Lembretes;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Storefront;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3683: loja fechada, o aviso de expediente sai uma vez por período e o Assistente segue atendendo.</summary>
public partial class AgenteAtendimentoServiceTests
{
    // 01:00 UTC de 27/09/2026 = 22:00 em São Paulo (domingo); a loja abre às 10:00 locais, 13:00 UTC.
    private static DateTime NoitePassada => Agora.AddHours(10);
    private static readonly DateTime AberturaUtc = new(2026, 9, 27, 13, 0, 0, DateTimeKind.Utc);

    private readonly LembreteRepositoryEmMemoria _lembretes = new();

    private AgenteAtendimentoService ServicoComLembretes(params IFerramentaAgente[] adicionais) => new(
        _llm, _conversaRepository, _configuracaoRepository, _clienteRepository,
        [_consultarPedido, .. adicionais], _escalador, _cloudClient, _unitOfWork,
        new ObterDossieClienteUseCase(_clienteRepository, _crm, _historicoPedidos, _domicilio, _conversaRepository),
        _caderno, _log, _turnos, Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions()),
        _pedidos, modelos: Microsoft.Extensions.Options.Options.Create(_modelos), expedientes: _expedientes, lembretes: _lembretes);

    private ExpedienteLoja LojaDas10As18(ControleManualLoja? controle = null)
    {
        var loja = ExpedienteLoja.CriarPadrao(_empresaId);
        loja.DefinirHorarios(Enumerable.Range(0, 7).Select(d => new HorarioFuncionamento(d, new TimeOnly(10, 0), new TimeOnly(18, 0))));
        if (controle is { } c) loja.DefinirControle(c, null, Agora);
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(loja);
        LojaLigada();
        return loja;
    }

    private void NovaEntradaDoCliente(DateTime em, string texto) =>
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, em, TipoConteudoMensagem.Texto, texto, "wamid." + Guid.NewGuid().ToString("N")));

    [Fact]
    public async Task LojaAberta_NaoAvisaNemCriaLembrete()
    {
        LojaDas10As18();

        var resultado = await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        _lembretes.Todos.Should().BeEmpty();
        await _escalador.DidNotReceiveWithAnyArgs().AvisarAsync(default, default!, default!, default, default, default);
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LojaFechada_AvisaOClienteUmaVez_AEquipeUmaVez_ELembreteNaAbertura_EOAssistenteSegue()
    {
        var loja = LojaDas10As18();

        var resultado = await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, NoitePassada);

        resultado.ChamouLlm.Should().BeTrue("o Assistente segue atendendo");
        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, loja.MensagemParaCliente(NoitePassada)!, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "ok", Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.Received(1).AvisarAsync(_empresaId, _conversa, AvisoDeLojaFechada.MotivoAvisoEquipe, NoitePassada,
            Arg.Any<CancellationToken>(), "loja_fechada");
        await _escalador.DidNotReceiveWithAnyArgs().AvisarOuPararAsync(default, default!, default!, default, default, default);
        var lembrete = _lembretes.Todos.Should().ContainSingle().Subject;
        lembrete.Tipo.Should().Be(TipoLembrete.LojaFechadaRetomar);
        lembrete.VenceEm.Should().Be(AberturaUtc);
        lembrete.ConversaId.Should().Be(_conversa.Id);
        lembrete.Referencia.Should().Be($"{_conversa.Id:N}:202609271300").And.HaveLength(45);
        TurnoGravado().Desfecho.Should().Be(DesfechoTurnoAgente.Respondeu, "o disjuntor lê o turno anterior e este não escalou");
        // O modelo sabe que a loja está fechada e que pode anotar e agendar.
        _requisicoes[0].TextoCompleto().Should().Contain("A loja está fechada agora").And.Contain("Não prometa preparo");
    }

    [Fact]
    public async Task DuasMensagensNoMesmoPeriodoFechado_UmAvisoUmaEquipeUmLembrete()
    {
        LojaDas10As18();
        var servico = ServicoComLembretes();
        await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, NoitePassada);

        // 30 min depois (a janela de 10 min do aviso à equipe já passou): outra mensagem, mesmo período.
        var depois = NoitePassada.AddMinutes(30);
        NovaEntradaDoCliente(depois.AddMinutes(-1), "e vocês têm brownie?");
        await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, depois);

        await _cloudClient.Received(1).EnviarTextoAsync(WaId,
            Arg.Is<string>(t => t.Contains("abre")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.Received(1).AvisarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>(), "loja_fechada");
        _lembretes.Todos.Should().ContainSingle();
    }

    [Fact]
    public async Task ExcecaoNoModeloDepoisDaReivindicacao_AindaEntregaOAvisoEAEquipeUmaVez_ESegundaMensagemNaoRepete()
    {
        var loja = LojaDas10As18();
        var aviso = loja.MensagemParaCliente(NoitePassada)!;
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns<RespostaLlm>(_ => throw new InvalidOperationException("modelo caiu"));
        var servico = ServicoComLembretes();

        try { await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, NoitePassada); }
        catch (InvalidOperationException) { /* a falha do modelo pode subir; o aviso já saiu antes dela */ }

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, aviso, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.Received(1).AvisarAsync(_empresaId, _conversa, AvisoDeLojaFechada.MotivoAvisoEquipe, NoitePassada,
            Arg.Any<CancellationToken>(), "loja_fechada");
        _lembretes.Todos.Should().ContainSingle();

        var depois = NoitePassada.AddMinutes(30);
        NovaEntradaDoCliente(depois.AddMinutes(-1), "alguém aí?");
        try { await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, depois); }
        catch (InvalidOperationException) { /* idem */ }

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, aviso, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.Received(1).AvisarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>(), "loja_fechada");
        _lembretes.Todos.Should().ContainSingle();
    }

    [Fact]
    public async Task AvisoSaiAntesDoModeloEDoTextoDele_EAEquipeEhAvisadaEGravadaAntesDoModelo()
    {
        var loja = LojaDas10As18();
        var eventos = new List<string>();
        _llm.When(l => l.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())).Do(_ => eventos.Add("modelo"));
        _cloudClient.When(c => c.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()))
            .Do(c => eventos.Add("envio:" + c.ArgAt<string>(1)));
        _escalador.When(e => e.AvisarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>(), "loja_fechada"))
            .Do(_ => eventos.Add("equipe"));

        await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, NoitePassada);

        var aviso = "envio:" + loja.MensagemParaCliente(NoitePassada);
        eventos.IndexOf("equipe").Should().BeGreaterThanOrEqualTo(0).And.BeLessThan(eventos.IndexOf("modelo"));
        eventos.IndexOf(aviso).Should().BeGreaterThanOrEqualTo(0).And.BeLessThan(eventos.IndexOf("modelo"));
        eventos.IndexOf(aviso).Should().BeLessThan(eventos.IndexOf("envio:ok"), "o aviso sai antes do texto do modelo");
    }

    [Fact]
    public async Task FalhaNoAvisoAEquipe_NaoImpedeOAvisoAoCliente_ENaoDerrubaOTurno()
    {
        var loja = LojaDas10As18();
        _escalador.When(e => e.AvisarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>(), "loja_fechada"))
            .Do(_ => throw new InvalidOperationException("banco fora"));

        var resultado = await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, NoitePassada);

        resultado.ChamouLlm.Should().BeTrue("a falha no aviso à equipe não derruba o turno");
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, loja.MensagemParaCliente(NoitePassada)!, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void InstrucaoLojaFechada_NaoAfirmaQueOAvisoDizQuandoAbre_EMantemOAtendimento()
    {
        var texto = GeracaoAgenteAtendimento.InstrucaoLojaFechada("aviso x", clienteJaRecebeu: true);

        texto.Should().NotContain("diz quando abre").And.Contain("já recebeu este aviso").And.Contain("continua atendendo agora")
            .And.Contain("não invente horário de abertura");

        // Aviso que não saiu (falha do canal): o modelo não ouve que o cliente já foi avisado.
        GeracaoAgenteAtendimento.InstrucaoLojaFechada("aviso x", clienteJaRecebeu: false)
            .Should().NotContain("já recebeu").And.Contain("não chegou ao cliente").And.Contain("aviso x");
    }

    [Fact]
    public async Task LembreteJaCriadoPeloWebhook_OTurnoNaoRepeteAvisoNemEquipe()
    {
        var loja = LojaDas10As18();
        await _lembretes.AddAsync(Lembrete.Automatico(_empresaId, TipoLembrete.LojaFechadaRetomar,
            AvisoDeLojaFechada.Referencia(_conversa.Id, AberturaUtc), "x", NoitePassada, conversaId: _conversa.Id, venceEm: AberturaUtc));

        await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, NoitePassada);

        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, loja.MensagemParaCliente(NoitePassada)!, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.DidNotReceiveWithAnyArgs().AvisarAsync(default, default!, default!, default, default, default);
        _lembretes.Todos.Should().ContainSingle();
    }

    [Fact]
    public async Task LojaFechadaNaMao_UsaOTextoDeLojaFechada_ELembreteVenceAgoraComOInstanteDoControle()
    {
        var loja = LojaDas10As18(ControleManualLoja.ForcarFechada);

        await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, loja.MensagemLojaFechada, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        var lembrete = _lembretes.Todos.Should().ContainSingle().Subject;
        lembrete.VenceEm.Should().Be(Agora);
        lembrete.Referencia.Should().Be(AvisoDeLojaFechada.Referencia(_conversa.Id, Agora));
    }

    [Fact]
    public async Task LojaFechadaNaMaoSemInstanteDoControle_UsaODiaLocal()
    {
        var loja = LojaDas10As18(ControleManualLoja.ForcarFechada);
        typeof(ExpedienteLoja).GetProperty(nameof(ExpedienteLoja.ControleAlteradoEm))!.SetValue(loja, null);

        await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        // 26/09 00:00 em São Paulo = 03:00 UTC: o período vira à meia-noite local.
        _lembretes.Todos.Should().ContainSingle().Which.Referencia.Should().Be($"{_conversa.Id:N}:202609260300");
    }

    [Fact]
    public async Task SemExpedienteCadastrado_ValeOPadraoDas8As22_SoNaDecisaoDeLojaFechada()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns((ExpedienteLoja?)null);
        LojaLigada();

        await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora.AddHours(11)); // 23:00 locais

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(t => t.Contains("abre")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        _lembretes.Todos.Should().ContainSingle();
    }

    [Fact]
    public void Referencia_CabeNoTeto() =>
        AvisoDeLojaFechada.Referencia(Guid.NewGuid(), AberturaUtc).Length.Should().Be(45).And.BeLessThanOrEqualTo(Lembrete.ReferenciaTamanhoMaximo);

    [Fact]
    public async Task ViolacaoDoIndiceUnico_ContaComoJaAvisado_SemAvisoNemEquipe_ESegueOTurno()
    {
        var loja = LojaDas10As18();
        var primeiro = true;
        _unitOfWork.CommitAsync().Returns(_ =>
        {
            if (!primeiro) return Task.FromResult(1);
            primeiro = false;
            throw new InvalidOperationException("23505");
        });
        _unitOfWork.EhViolacaoDeUnicidade(Arg.Any<Exception>()).Returns(true);

        var resultado = await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, _conversa.Id, NoitePassada);

        _unitOfWork.Received(1).DescartarAlteracoesPendentes();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, loja.MensagemParaCliente(NoitePassada)!, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.DidNotReceiveWithAnyArgs().AvisarAsync(default, default!, default!, default, default, default);
        resultado.Respondeu.Should().BeTrue("o Assistente segue");
    }

    [Fact]
    public async Task EscaladaComLojaFechada_NaoDobraOExpediente()
    {
        var loja = LojaDas10As18();
        _situacaoNoBanco = SituacaoConversa.Automatica;
        _escalador.When(e => e.EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), NoitePassada, Arg.Any<CancellationToken>()))
            .Do(_ => _conversa.Escalar(NoitePassada, "quer falar com gente"));
        var entrada = JsonSerializer.SerializeToElement(new { motivo = "quer falar com gente", categoria = "reclamacao" });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
            [new BlocoUsoFerramentaLlm("esc", "escalar_para_dona", entrada)], 1, 1));

        await ServicoComLembretes(new EscalarParaDonaFerramenta(_escalador)).ProcessarTurnoAsync(_empresaId, _conversa.Id, NoitePassada);

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, loja.MensagemParaCliente(NoitePassada)!, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(2).EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChatDoSite_RecebeOAvisoPeloCanalDoSite_UmaVez()
    {
        LojaDas10As18();
        var conversa = Conversa.Abrir(_empresaId, "sessao-fechada", NoitePassada.AddMinutes(-1), "Visitante", canal: CanalConversa.ChatSite);
        conversa.RegistrarEntrada(NoitePassada.AddMinutes(-1));
        var entradaSite = Mensagem.Entrada(_empresaId, conversa.Id, NoitePassada.AddMinutes(-1), TipoConteudoMensagem.Texto, "oi", "chatsite:in-fechada");
        _conversaRepository.ObterComMensagensAsync(_empresaId, conversa.Id, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new ConversaComMensagens(conversa, [entradaSite]));
        _conversaRepository.ObterSituacaoAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(SituacaoConversa.Automatica);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        await ServicoComLembretes().ProcessarTurnoAsync(_empresaId, conversa.Id, NoitePassada);

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _conversaRepository.Received(1).AddMensagemAsync(Arg.Is<Mensagem>(m =>
            m.Autor == AutorMensagem.Agente && m.ExternoId!.StartsWith("chatsite:") && m.Texto!.Contains("abre")), Arg.Any<CancellationToken>());
        _lembretes.Todos.Should().ContainSingle().Which.ConversaId.Should().Be(conversa.Id);
    }
}
