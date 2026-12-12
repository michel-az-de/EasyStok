using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>O LLM é um fake (<see cref="IAgenteLlmClient"/> substituído): nenhuma chamada de rede.</summary>
public partial class AgenteAtendimentoServiceTests
{
    private const string WaId = "5511999998888";
    private static readonly DateTime Agora = new(2026, 9, 26, 15, 0, 0, DateTimeKind.Utc);

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IAgenteLlmClient _llm = Substitute.For<IAgenteLlmClient>();
    private readonly IConversaRepository _conversaRepository = Substitute.For<IConversaRepository>();
    private readonly IConfiguracaoAtendimentoRepository _configuracaoRepository = Substitute.For<IConfiguracaoAtendimentoRepository>();
    private readonly IClienteRepository _clienteRepository = Substitute.For<IClienteRepository>();
    private readonly IClienteCrmRepository _crm = Substitute.For<IClienteCrmRepository>();
    private readonly IHistoricoPedidosClienteQueries _historicoPedidos = Substitute.For<IHistoricoPedidosClienteQueries>();
    private readonly IDomicilioQueries _domicilio = Substitute.For<IDomicilioQueries>();
    private readonly IEscaladorConversa _escalador = Substitute.For<IEscaladorConversa>();
    private readonly IWhatsAppCloudClient _cloudClient = Substitute.For<IWhatsAppCloudClient>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly IFerramentaAgente _consultarPedido = Substitute.For<IFerramentaAgente>();
    private readonly ICadernoRepository _caderno = Substitute.For<ICadernoRepository>();
    private readonly IPedidoRepository _pedidos = Substitute.For<IPedidoRepository>();
    private readonly IExpedienteLojaRepository _expedientes = Substitute.For<IExpedienteLojaRepository>();
    private readonly List<RequisicaoLlm> _requisicoes = [];
    private readonly Conversa _conversa;
    private readonly List<Mensagem> _historico = [];

    /// <summary>Situação "no banco", relida antes do envio; nulo = a mesma da conversa carregada.</summary>
    private SituacaoConversa? _situacaoNoBanco;

    public AgenteAtendimentoServiceTests()
    {
        _llm.Disponivel.Returns(true); _llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _llm.When(l => l.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()))
            .Do(ci => _requisicoes.Add(ci.Arg<RequisicaoLlm>()));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("ok"));

        _conversa = Conversa.Abrir(_empresaId, WaId, Agora.AddMinutes(-1), "Maria");
        _conversa.RegistrarEntrada(Agora.AddMinutes(-1));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto,
            "quanto tempo falta?", "wamid.in1"));
        _conversaRepository.ObterComMensagensAsync(_empresaId, _conversa.Id, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ConversaComMensagens(_conversa, _historico));
        _conversaRepository.ObterSituacaoAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>())
            .Returns(_ => _situacaoNoBanco ?? _conversa.Situacao);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_conversa);
        _unitOfWork.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<string>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<CancellationToken, Task<string>>>()(c.Arg<CancellationToken>()));
        _unitOfWork.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<ResultadoTurnoAgente>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<CancellationToken, Task<ResultadoTurnoAgente>>>()(c.Arg<CancellationToken>()));

        // #1889: o padrão nasce desligado; estes cenários exercitam o agente ligado pela dona.
        var ligada = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        ligada.Ativo = true;
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(ligada);
        _cloudClient.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.out1"));

        _consultarPedido.Nome.Returns("consultar_pedido");
        _consultarPedido.Descricao.Returns("Consulta o pedido");
        _consultarPedido.SchemaJson.Returns("""{"type":"object","properties":{}}""");
        _consultarPedido.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>())
            .Returns("""{"status":"EmPreparo","previsao":"15:40"}""");
    }

    private AgenteAtendimentoService CriarServico(params IFerramentaAgente[] adicionais) => new(
        _llm, _conversaRepository, _configuracaoRepository, _clienteRepository,
        [_consultarPedido, .. adicionais], _escalador, _cloudClient, _unitOfWork,
        new ObterDossieClienteUseCase(_clienteRepository, _crm, _historicoPedidos, _domicilio, _conversaRepository),
        _caderno, _log, _turnos, Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions()),
        _pedidos,
        modelos: Microsoft.Extensions.Options.Options.Create(_modelos), expedientes: _expedientes);

    private AgenteAtendimentoService CriarServicoComLimite(int maximoPorHora) => new(
        _llm, _conversaRepository, _configuracaoRepository, _clienteRepository,
        [_consultarPedido], _escalador, _cloudClient, _unitOfWork,
        new ObterDossieClienteUseCase(_clienteRepository, _crm, _historicoPedidos, _domicilio, _conversaRepository),
        _caderno, NullLogger<AgenteAtendimentoService>.Instance, _turnos,
        Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions { MaximoPorHora = maximoPorHora }),
        _pedidos);

    /// <summary>Contato da equipe (#2211, #2493): o serviço de sempre, com o aviso da equipe injetado.</summary>
    private AgenteAtendimentoService CriarServicoComEquipe(EasyStock.Application.Services.Notifications.IContatoDaEquipeAvisada equipe) => new(
        _llm, _conversaRepository, _configuracaoRepository, _clienteRepository,
        [_consultarPedido], _escalador, _cloudClient, _unitOfWork,
        new ObterDossieClienteUseCase(_clienteRepository, _crm, _historicoPedidos, _domicilio, _conversaRepository),
        _caderno, NullLogger<AgenteAtendimentoService>.Instance, _turnos,
        Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions()),
        _pedidos, equipe);

    private void RespostasDoAgenteNaUltimaHora(int total) =>
        _conversaRepository.ContarRespostasDoAgenteDesdeAsync(_empresaId, _conversa.Id, Agora.AddHours(-1), Arg.Any<CancellationToken>())
            .Returns(total);

    [Fact]
    public async Task ReclamacaoDoClienteEscalaSemChamarOModelo()
    {
        // #3340 (R2I-05): o modelo não tem como prometer estorno nem Procon; a dona atende antes dele.
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora, TipoConteudoMensagem.Texto,
            "quero meu dinheiro de volta, vou no Procon", "wamid.in2"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Should().Be(new ResultadoTurnoAgente(ChamouLlm: false, Respondeu: false, Escalou: true));
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa,
            Arg.Is<string>(m => m.Contains("cobra dinheiro")), Agora, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PerguntaComumNaoEscalaEChamaOModelo()
    {
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora, TipoConteudoMensagem.Texto,
            "qual o horário de vocês?", "wamid.in3"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeTrue();
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task NoLimiteDeRespostasDaHora_NaoChamaOLlmEPassaParaADona()
    {
        // #2285: anti-loop de custo. Outro robô do lado do cliente faria o agente responder (e gastar) sem fim.
        RespostasDoAgenteNaUltimaHora(LimiteRespostasAgenteOptions.PadraoPorHora);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Should().Be(new ResultadoTurnoAgente(ChamouLlm: false, Respondeu: false, Escalou: true));
        _requisicoes.Should().BeEmpty();
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa,
            AgenteAtendimentoService.MotivoLimiteRespostas(LimiteRespostasAgenteOptions.PadraoPorHora), Agora, Arg.Any<CancellationToken>());
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task AbaixoDoLimite_RespondeNormalmente()
    {
        RespostasDoAgenteNaUltimaHora(LimiteRespostasAgenteOptions.PadraoPorHora - 1);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeTrue();
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task LimiteVemDaConfiguracao_EZeroDesliga()
    {
        RespostasDoAgenteNaUltimaHora(5);

        (await CriarServicoComLimite(5).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora)).ChamouLlm.Should().BeFalse();
        (await CriarServicoComLimite(0).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora)).ChamouLlm.Should().BeTrue();
    }

    private static RespostaLlm Texto(string texto) =>
        new("end_turn", [new BlocoTextoLlm(texto)], 100, 20);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CorrecaoDeVinculoEnquantoLlmRespondeImpedeFerramentaEEnvio(bool ferramenta)
    {
        var aguardando = new TaskCompletionSource<RespostaLlm>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chamou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(_ => { chamou.SetResult(); return aguardando.Task; });
        var turno = CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        await chamou.Task;
        _conversa.VincularCliente(Guid.NewGuid());
        aguardando.SetResult(ferramenta ? UsoFerramenta("consultar_pedido") : Texto("Resposta da pessoa anterior."));
        var resultado = await turno;
        resultado.Respondeu.Should().BeFalse(); resultado.Escalou.Should().BeFalse();
        await _consultarPedido.DidNotReceiveWithAnyArgs().ExecutarAsync(default!, default, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
        TurnoGravado().Desfecho.Should().Be(DesfechoTurnoAgente.Interrompido);
    }

    [Fact]
    public async Task EnvioFicaNaMesmaTransacaoDaConferenciaDoVinculoELlmFicaFora()
    {
        var transacao = false;
        _unitOfWork.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<ResultadoTurnoAgente>>>(), Arg.Any<CancellationToken>())
            .Returns(async c => { transacao = true; try { return await c.Arg<Func<CancellationToken, Task<ResultadoTurnoAgente>>>()(c.Arg<CancellationToken>()); } finally { transacao = false; } });
        _llm.When(l => l.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())).Do(_ => transacao.Should().BeFalse());
        _conversaRepository.When(r => r.ObterPorIdComLockAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>())).Do(_ => transacao.Should().BeTrue());
        _cloudClient.When(c => c.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())).Do(_ => transacao.Should().BeTrue());
        (await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora)).Respondeu.Should().BeTrue();
        transacao.Should().BeFalse();
    }

    [Fact]
    public async Task FerramentaComProvedorExternoRodaForaDaTransacaoDaConversa()
    {
        // #2544: enviar_link_pagamento chama o Mercado Pago; a conversa não pode ficar travada durante a rede.
        var transacao = false;
        _unitOfWork.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<string>>>(), Arg.Any<CancellationToken>())
            .Returns(async c => { transacao = true; try { return await c.Arg<Func<CancellationToken, Task<string>>>()(c.Arg<CancellationToken>()); } finally { transacao = false; } });
        var link = Substitute.For<IFerramentaAgente, IFerramentaForaDaTransacao>();
        link.Nome.Returns("enviar_link_pagamento");
        var dentro = (bool?)null;
        link.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>())
            .Returns(_ => { dentro = transacao; return "{}"; });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(UsoFerramenta("enviar_link_pagamento"), Texto("Pronto"));

        await CriarServico(link).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        dentro.Should().BeFalse("a chamada ao provedor sai depois de conferir o vínculo, fora da transação");
        await _conversaRepository.Received().ObterPorIdComLockAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NovaRevisaoEntreFerramentasInterrompeRestanteDoTurno()
    {
        var travas = 0;
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++travas == 2) _conversa.VincularCliente(Guid.NewGuid());
            return _conversa;
        });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
            [new BlocoUsoFerramentaLlm("um", "consultar_pedido", JsonSerializer.SerializeToElement(new { })),
             new BlocoUsoFerramentaLlm("dois", "consultar_pedido", JsonSerializer.SerializeToElement(new { }))], 10, 5));
        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        resultado.Respondeu.Should().BeFalse(); _requisicoes.Should().ContainSingle();
        await _consultarPedido.Received(1).ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>());
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task FerramentaQueAlteraEntidadeELancaDescartaTrackerAntesDoConsumo()
    {
        var pendente = false;
        _consultarPedido.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>()).Returns<string>(_ =>
        {
            pendente = true;
            _conversa.VincularCliente(Guid.NewGuid());
            throw new InvalidOperationException("falha depois da mutação");
        });
        _unitOfWork.When(u => u.DescartarAlteracoesPendentes()).Do(_ => pendente = false);
        _unitOfWork.CommitAsync().Returns(_ => { pendente.Should().BeFalse("a mutação abortada nunca chega ao commit posterior"); return 1; });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(UsoFerramenta("consultar_pedido"), Texto("Não pode sair"));
        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        // #3340: a mutação abortada segue descartada (o invariante acima). O vínculo continua "em revisão" na entidade
        // em memória (o dublê de rollback não a reverte), então o guarda de vínculo interrompe a finalização: sem texto ao
        // cliente. Escalada nesse caso fica como lacuna registrada (ver relatório #3340).
        resultado.Respondeu.Should().BeFalse();
        _unitOfWork.Received(1).DescartarAlteracoesPendentes();
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    private static RespostaLlm UsoFerramenta(string nome, string id = "toolu_1") =>
        new(RespostaLlm.StopToolUse,
            [new BlocoTextoLlm("Vou verificar."), new BlocoUsoFerramentaLlm(id, nome, JsonDocument.Parse("{}").RootElement)],
            80, 10);

    [Fact]
    public async Task ExecutaFerramentaEResponde()
    {
        VerificarConsulta("Seu pedido fica pronto por volta das 15h40.");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("consultar_pedido"), Texto("Seu pedido fica pronto por volta das 15h40."));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        _requisicoes.Should().HaveCount(2);
        _requisicoes[0].Ferramentas.Select(f => f.Nome).Should().Contain("consultar_pedido");
        _requisicoes[0].Mensagens.Should().ContainSingle()
            .Which.Conteudo.OfType<BlocoTextoLlm>().Single().Texto.Should().Contain("quanto tempo falta?");

        // Continuação: assistant com o tool_use + user com o tool_result da ferramenta.
        var continuacao = _requisicoes[1].Mensagens;
        continuacao.Should().HaveCount(3);
        continuacao[1].Papel.Should().Be(MensagemLlm.Assistente);
        continuacao[1].Conteudo.OfType<BlocoUsoFerramentaLlm>().Single().Nome.Should().Be("consultar_pedido");
        continuacao[2].Papel.Should().Be(MensagemLlm.Usuario);
        var resultadoFerramenta = continuacao[2].Conteudo.OfType<BlocoResultadoFerramentaLlm>().Single();
        resultadoFerramenta.UsoFerramentaId.Should().Be("toolu_1");
        resultadoFerramenta.Conteudo.Should().Contain("15:40");

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Seu pedido fica pronto por volta das 15h40.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Agente && m.ExternoId == "wamid.out1"),
            Arg.Any<CancellationToken>());
        // #3291 (D2): o consumo do turno mora no registro dele; o agregado mensal saiu do caminho.
        TurnoGravado().TotalTokens.Should().Be(210);
        await _unitOfWork.Received().CommitAsync();
    }

    [Fact]
    public async Task FotoAntigaNaoViraPedidoNovoEDespedidaFechaUmaVez()
    {
        _situacaoNoBanco = SituacaoConversa.Automatica;
        _historico.Clear();
        var foto = Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddDays(-2), TipoConteudoMensagem.Imagem,
            "foto do teste anterior", "wamid.foto-antiga");
        foto.MarcarProcessada(Agora.AddDays(-2).AddSeconds(1));
        _historico.Add(foto);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora.AddDays(-2).AddSeconds(2),
            TipoConteudoMensagem.Texto, "Foto recebida.", "wamid.resposta-antiga"));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto,
            "Obrigado, era só isso. Até mais!", "wamid.despedida"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(UsoFerramenta("encerrar_conversa"));
        var servico = CriarServico(new EncerrarConversaFerramenta());

        var resultado = await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        _conversa.Situacao.Should().Be(SituacaoConversa.Encerrada);
        var textos = _requisicoes.Single().Mensagens.SelectMany(m => m.Conteudo.OfType<BlocoTextoLlm>()).Select(b => b.Texto).ToList();
        textos.Should().Contain(t => t.StartsWith("[histórico de ") && t.Contains("foto do teste anterior"));
        textos[^1].Should().StartWith("[entrada nova de ").And.Contain("Obrigado, era só isso. Até mais!");
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Combinado. Até a próxima!", Arg.Any<string?>(), Arg.Any<CancellationToken>());
        (await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora)).ChamouLlm.Should().BeFalse();
    }
    [Fact]
    public async Task AudioTranscritoChegaComoTextoAoAgente()
    {
        // #1398: com transcrição, o agente lê o que o cliente falou no lugar do marcador genérico.
        _historico.Clear();
        var audio = Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Audio,
            externoId: "wamid.audio1");
        audio.RegistrarTranscricao("quero dois bolos de cenoura");
        _historico.Add(audio);

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _requisicoes[0].Mensagens.Single().Conteudo.OfType<BlocoTextoLlm>().Single().Texto
            .Should().Contain("[áudio] quero dois bolos de cenoura");
    }

    [Fact]
    public async Task RespostaDoAgenteSaiSemTravessao()
    {
        // #1330: travessão vira pontuação simples antes de ir ao WhatsApp e ao histórico.
        VerificarConsulta("Temos ravioli de carne — R$ 22,50.");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("consultar_pedido"), Texto("Texto livre ignorado."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Temos ravioli de carne, R$ 22,50.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Agente && m.Texto == "Temos ravioli de carne, R$ 22,50."),
            Arg.Any<CancellationToken>());
    }

    private void VerificarConsulta(string texto) =>
        _consultarPedido.When(f => f.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>()))
            .Do(c => c.Arg<ContextoTurnoAgente>().RegistrarRespostaVerificada(texto));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextoLivreOuJsonDeFerramentaSemRespostaVerificadaEncaminhaParaEquipe(bool consultar)
    {
        var falso = Texto("Seu estorno já caiu na conta.");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(consultar ? UsoFerramenta("consultar_pedido") : falso, falso);
        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        resultado.Escalou.Should().BeTrue();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Estou verificando isso para você.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #1704: o agente volta a conversar. Texto sem afirmação de pedido, pagamento, valor ou link vai ao cliente
    // e a conversa continua no automático.
    [Theory]
    [InlineData("Oi, Maria! Me conta o que você quer pedir hoje.")]
    [InlineData("Para a entrega, me passa o endereço com CEP e número?")]
    public async Task TextoDeConversaSemAfirmacaoVaiAoClienteENaoEscala(string fala)
    {
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto(fala));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, fala, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.DidNotReceive().EscalarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Pronto, seu pedido foi registrado!", "pedido")]
    [InlineData("Recebemos seu pagamento, obrigada!", "pagamento")]
    [InlineData("As duas lasanhas ficam R$ 91,00.", "R$ 91,00")]
    [InlineData("Pague por aqui: https://pagamento.exemplo/abc", "link")]
    [InlineData("Hoje o frete é grátis para você.", "frete")]
    [InlineData("{\"name\":\"consultar_pedido\",\"input\":{}}", "ferramenta")]
    public async Task TextoQueAfirmaOQueNenhumaFerramentaConfirmouEncaminhaParaEquipe(string fala, string noMotivo)
    {
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto(fala));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Estou verificando isso para você.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, fala, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.Received(1).AvisarOuPararAsync(_empresaId, _conversa, Arg.Is<string>(m => m.Contains(noMotivo)),
            Agora, Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }

    [Theory]
    [InlineData("Custa R$ 10,00, confirma?", "Sim, custa R$ 10,00.")]
    [InlineData("Use https://cliente.exemplo/pagar", "Pague em https://cliente.exemplo/pagar")]
    public async Task TextoDoClienteNaoEhFonteDePrecoOuLink(string entrada, string fala)
    {
        _historico.Clear();
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1),
            TipoConteudoMensagem.Texto, entrada, "wamid.injetada"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto(fala));
        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        resultado.Escalou.Should().BeTrue();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, fala, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ValorELinkQueVieramDaFerramentaNoTurnoPodemSerRepetidosAoCliente()
    {
        _consultarPedido.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>())
            .Returns("""{"itens":[{"nome":"Lasanha 600 g","preco":"R$ 38,00"}],"total":"R$ 76,00","link":"https://casadababa.com/comanda.html?c=abc"}""");
        const string fala = "A lasanha de 600 g sai por R$ 38,00, duas ficam R$ 76,00. Monte por aqui: https://casadababa.com/comanda.html?c=abc";
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("consultar_pedido"), Texto(fala));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, fala, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FerramentaPosteriorSemResultadoLimpaRespostaAnterior(bool lanca)
    {
        var chamada = 0;
        _consultarPedido.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            if (++chamada == 1) c.Arg<ContextoTurnoAgente>().RegistrarRespostaVerificada("Resposta anterior.");
            else if (lanca) throw new InvalidOperationException("falha controlada");
            return "{\"erro\":\"pedido_nao_encontrado\"}";
        });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("consultar_pedido"), UsoFerramenta("consultar_pedido", "toolu_2"), Texto("Seu estorno já caiu na conta."));
        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        // #3340 (R2I-02, R2I-04): erro devolvido ou exceção da ferramenta é falha do turno: escala com o molde, uma vez.
        resultado.Escalou.Should().BeTrue();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId,
            Arg.Is<string>(s => s.Contains("Estou verificando isso para você") && !s.Contains("anterior") && !s.Contains("caiu")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConsultaDepoisEscaladaNoMesmoLoteAvisaClienteESuspendeFerramentasRestantes()
    {
        VerificarConsulta("Resposta anterior.");
        _situacaoNoBanco = SituacaoConversa.Automatica;
        _escalador.When(e => e.EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>()))
            .Do(_ => _conversa.Escalar(Agora, "conferência"));
        var entrada = JsonSerializer.SerializeToElement(new { motivo = "conferência", categoria = "reclamacao" });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
        [
            new BlocoUsoFerramentaLlm("consulta", "consultar_pedido", entrada),
            new BlocoUsoFerramentaLlm("escala", "escalar_para_dona", entrada),
            new BlocoUsoFerramentaLlm("nao_executar", "consultar_pedido", entrada)
        ], 1, 1));
        var resultado = await CriarServico(new EscalarParaDonaFerramenta(_escalador)).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        resultado.Escalou.Should().BeTrue(); resultado.Respondeu.Should().BeTrue();
        _requisicoes.Should().ContainSingle();
        await _consultarPedido.Received(1).ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Estou verificando isso para você.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EncerramentoPelaFerramentaEnviaDespedidaFixaENaoExecutaRestanteDoLoteOuReplay()
    {
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var entrada = JsonSerializer.SerializeToElement(new { });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
        [new BlocoUsoFerramentaLlm("fechar", "encerrar_conversa", entrada), new BlocoUsoFerramentaLlm("ignorar", "consultar_pedido", entrada)], 1, 1));
        var servico = CriarServico(new EncerrarConversaFerramenta());
        var resultado = await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        resultado.Respondeu.Should().BeTrue(); resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Combinado. Até a próxima!",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _consultarPedido.DidNotReceiveWithAnyArgs().ExecutarAsync(default!, default, default);
        (await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora)).ChamouLlm.Should().BeFalse();
        _requisicoes.Should().ContainSingle();
    }

    [Fact]
    public async Task EncerramentoComPedidoVinculadoEncaminhaParaEquipeSemDespedidaOuRespostaLivre()
    {
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var pedidoId = Guid.NewGuid();
        _conversa.DefinirPedidoEmAndamento(pedidoId);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("encerrar_conversa"),
            new RespostaLlm("end_turn", [new BlocoTextoLlm("Pedido concluído e conversa encerrada.")], 1, 1));
        var servico = CriarServico(new EncerrarConversaFerramenta());

        var resultado = await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().BeTrue();
        _conversa.Situacao.Should().NotBe(SituacaoConversa.Encerrada);
        _conversa.PedidoEmAndamentoId.Should().Be(pedidoId);
        await _cloudClient.Received(1).EnviarTextoAsync(WaId,
            "Estou verificando isso para você.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        // #3682: pedido vinculado é da equipe; a recusa da ferramenta para o Assistente, não só avisa.
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>());
        await _escalador.DidNotReceiveWithAnyArgs().AvisarOuPararAsync(default, default!, default!, default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PedidoJaFinalizadoSoltaDaConversaAntesDoTurno(bool entregue)
    {
        // #2126: "quero uma lasanha" numa conversa ainda presa à comanda cancelada devolvia a comanda antiga.
        var pedido = Pedido.Criar(_empresaId, origem: "whatsapp");
        if (entregue)
        {
            pedido.MudarStatus(StatusPedido.Preparando);
            pedido.MudarStatus(StatusPedido.Pronto);
            pedido.MudarStatus(StatusPedido.Entregue);
        }
        else pedido.Cancelar();
        VincularFinalizado(pedido, noBanco: pedido.Id);
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddSeconds(-30), TipoConteudoMensagem.Texto,
            "Eu quero uma lasanha", "wamid.in2"));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _conversa.PedidoEmAndamentoId.Should().BeNull();
        _requisicoes[0].TextoCompleto().Should().Contain("Pedido em andamento: nenhum")
            .And.NotContain(pedido.Id.ToString());
        await _conversaRepository.Received(1).TravarParaPedidoAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PedidoNovoVinculadoDuranteASolturaNaoEApagado()
    {
        var cancelado = Pedido.Criar(_empresaId, origem: "whatsapp");
        cancelado.Cancelar();
        var novo = Guid.NewGuid();
        VincularFinalizado(cancelado, noBanco: novo);

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _conversa.PedidoEmAndamentoId.Should().Be(novo);
    }

    [Fact]
    public async Task ConversaPresaAPedidoCanceladoVoltaAEncerrar()
    {
        var cancelado = Pedido.Criar(_empresaId, origem: "whatsapp");
        cancelado.Cancelar();
        VincularFinalizado(cancelado, noBanco: cancelado.Id);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("encerrar_conversa"), Texto("Até mais!"));

        await CriarServico(new EncerrarConversaFerramenta()).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _conversa.Situacao.Should().Be(SituacaoConversa.Encerrada);
    }

    private void VincularFinalizado(Pedido pedido, Guid? noBanco)
    {
        _pedidos.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);
        _conversa.DefinirPedidoEmAndamento(pedido.Id);
        _conversaRepository.TravarParaPedidoAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>()).Returns(noBanco);
        _unitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task>>()(CancellationToken.None));
    }

    [Fact]
    public async Task PedidoEmAndamentoContinuaVinculado()
    {
        var pedido = Pedido.Criar(_empresaId, origem: "whatsapp");
        pedido.MudarStatus(StatusPedido.Preparando);
        _pedidos.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);
        _conversa.DefinirPedidoEmAndamento(pedido.Id);

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _conversa.PedidoEmAndamentoId.Should().Be(pedido.Id);
        _requisicoes[0].TextoCompleto().Should().Contain(pedido.Id.ToString());
    }

    [Fact]
    public async Task PedidoEmAndamentoNoDossie_MostraItensETotal()
    {
        var pedido = new Pedido { Id = Guid.NewGuid(), EmpresaId = _empresaId, Origem = "mobile", CriadoEm = Agora.AddHours(-1), Total = Dinheiro.FromDecimal(45m) };
        pedido.Itens.Add(new PedidoItem { Nome = "Rondelli", Quantidade = 2, CardapioItemId = Guid.NewGuid() });
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        _conversa.DefinirPedidoEmAndamento(pedido.Id);

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var texto = _requisicoes[0].TextoCompleto();
        texto.Should().Contain("2 x Rondelli");
        texto.Should().Contain("45,00");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnvioEfetivoNaoDuplicaRespostaENaoPerdeHistoricoQuandoFerramentaPosteriorFalha(bool falhaPosterior)
    {
        _consultarPedido.When(f => f.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>()))
            .Do(c => c.Arg<ContextoTurnoAgente>().RegistrarEnvioVerificado());
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(UsoFerramenta("consultar_pedido"),
            falhaPosterior ? UsoFerramenta("inexistente", "toolu_2") : Texto("Texto livre ignorado."), Texto("Texto livre ignorado."));
        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        resultado.Respondeu.Should().BeTrue(); resultado.Escalou.Should().Be(falhaPosterior);
        if (falhaPosterior)
            await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Estou verificando isso para você")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        else
            await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    /// <summary>
    /// #2515, conversa 96ca9f9e: listar_janelas mandava as janelas no meio do laço e o texto do agente, que pedia para
    /// confirmar o endereço, chegava depois do menu. O menu fica para o fim do turno e sai depois do texto; sem texto
    /// do agente, sai só o menu; com o texto barrado ou a conversa escalada, o menu não sai.
    /// </summary>
    [Theory]
    [InlineData("Confirma o endereço de entrega? Depois é só escolher a janela.", new[] { "texto", "menu" }, false)]
    [InlineData("", new[] { "menu" }, false)]
    [InlineData("Seu pedido foi registrado.", new[] { "texto" }, true)]
    public async Task MenuAdiadoPorFerramentaSaiDepoisDoTextoDoAgente(string fala, string[] esperado, bool escala)
    {
        var ordem = new List<string>();
        var janelas = Substitute.For<IFerramentaAgente>();
        janelas.Nome.Returns("listar_janelas");
        janelas.Descricao.Returns("Lista as janelas");
        janelas.SchemaJson.Returns("""{"type":"object","properties":{}}""");
        janelas.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                c.Arg<ContextoTurnoAgente>().AdiarEnvio(_ =>
                {
                    ordem.Add("menu");
                    return Task.FromResult(true);
                });
                return """{"opcoesNoMenu":2}""";
            });
        _cloudClient.When(c => c.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()))
            .Do(_ => ordem.Add("texto"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("listar_janelas"), Texto(fala));

        var resultado = await CriarServico(janelas).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        ordem.Should().Equal(esperado);
        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().Be(escala);
    }

    /// <summary>
    /// #2515 (revisão): o cliente foi convidado a escolher e o menu não saiu (sessão caída). Sem resposta nenhuma, sai o
    /// encaminhamento; em todo caso a conversa vai para a equipe.
    /// </summary>
    [Theory]
    [InlineData("", new[] { "menu", "texto" })]
    [InlineData("Escolha uma das janelas abaixo.", new[] { "texto", "menu" })]
    public async Task MenuAdiadoQueNaoSaiEscalaParaAEquipe(string fala, string[] esperado)
    {
        var ordem = new List<string>();
        var janelas = Substitute.For<IFerramentaAgente>();
        janelas.Nome.Returns("listar_janelas");
        janelas.Descricao.Returns("Lista as janelas");
        janelas.SchemaJson.Returns("""{"type":"object","properties":{}}""");
        janelas.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                c.Arg<ContextoTurnoAgente>().AdiarEnvio(_ =>
                {
                    ordem.Add("menu");
                    return Task.FromResult(false);
                });
                return """{"opcoesNoMenu":2}""";
            });
        _cloudClient.When(c => c.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()))
            .Do(_ => ordem.Add("texto"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("listar_janelas"), Texto(fala));

        var resultado = await CriarServico(janelas).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        ordem.Should().Equal(esperado);
        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().BeTrue();
    }

    /// <summary>
    /// #2544 (S72): a foto do produto já chegou ao cliente. Sem texto do agente, a foto basta e nada vai para a equipe;
    /// com texto, ele sai depois da foto.
    /// </summary>
    [Theory]
    [InlineData("", new[] { "foto" })]
    [InlineData("Essa é a lasanha. Quer pedir?", new[] { "foto", "texto" })]
    public async Task FotoDoProdutoNaoEhRespostaVaziaNemEscala(string fala, string[] esperado)
    {
        var ordem = new List<string>();
        var foto = Substitute.For<IFerramentaAgente>();
        foto.Nome.Returns("enviar_foto_produto");
        foto.Descricao.Returns("Manda a foto");
        foto.SchemaJson.Returns("""{"type":"object","properties":{}}""");
        foto.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                ordem.Add("foto");
                c.Arg<ContextoTurnoAgente>().RegistrarFotoEnviada();
                return """{"enviado":true}""";
            });
        _cloudClient.When(c => c.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()))
            .Do(_ => ordem.Add("texto"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("enviar_foto_produto"), Texto(fala));

        var resultado = await CriarServico(foto).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        ordem.Should().Equal(esperado);
        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().BeFalse();
    }

    [Fact]
    public async Task CadernoEntraNoPromptAntesDoDossie()
    {
        var horario = TrechoCaderno.Criar(_empresaId, "Horário", "Abrimos de terça a sábado.", null, nucleo: true, Agora);
        var troca = TrechoCaderno.Criar(_empresaId, "Troca", "Trocamos em até 24 h.", "troca", nucleo: false, Agora);
        _caderno.ListarAsync(_empresaId, false, Arg.Any<CancellationToken>()).Returns([horario, troca]);

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var system = _requisicoes[0].TextoCompleto();
        system.Should().Contain("Abrimos de terça a sábado.").And.Contain($"[{troca.Codigo}] Troca");
        system.IndexOf("Abrimos de terça a sábado.", StringComparison.Ordinal)
            .Should().BeLessThan(system.IndexOf("Dossiê desta conversa", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SemCadernoOPromptNaoMuda()
    {
        _caderno.ListarAsync(_empresaId, false, Arg.Any<CancellationToken>()).Returns([]);

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _requisicoes[0].TextoCompleto().Should().NotContain("Caderno da loja")
            .And.StartWith(PromptAtendimento.Montar(ConfiguracaoAtendimento.CriarPadrao(_empresaId)) + "\n\nDossiê desta conversa");
    }

    [Fact]
    public async Task NaoRespondeQuandoAssumida()
    {
        _conversa.Assumir(Agora);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task EncaminharParaResponsavelPausaAPessoaEEnviaOMoldeComOPrimeiroNome()
    {
        // #2249: fornecedor pedindo retorno de orçamento vai para a responsável; o robô para de atender a pessoa.
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var cliente = Cliente.Criar(_empresaId, "Joao Fornecedor");
        _clienteRepository.GetByIdAsync(_empresaId, cliente.Id).Returns(cliente);
        _conversa.VincularCliente(cliente.Id);
        _escalador.When(e => e.EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>()))
            .Do(_ => _conversa.Escalar(Agora, "encaminhado"));
        var entrada = JsonSerializer.SerializeToElement(new { assunto = "retorno do orçamento de embalagens" });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
            [new BlocoTextoLlm("Não trabalhamos com isso."), new BlocoUsoFerramentaLlm("enc", "encaminhar_para_responsavel", entrada)], 1, 1));

        var resultado = await CriarServico(new EncaminharParaResponsavelFerramenta(_escalador, _clienteRepository))
            .ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        cliente.AtendimentoAutomaticoPausado.Should().BeTrue();
        cliente.MotivoPausaAtendimento.Should().Be("retorno do orçamento de embalagens");
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa,
            "encaminhado à responsável: retorno do orçamento de embalagens", Agora, Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId,
            "Oi, Joao! Recebi sua mensagem e já passei para a equipe, que te responde por aqui.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EscaladaComumUsaOMoldeDaLoja()
    {
        // #2249: o texto de cada ação é da loja, editável na aba Atendimento.
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        configuracao.Ativo = true;
        configuracao.DefinirMoldes("Já chamei a equipe, {nome}. Respondemos por aqui.", null);
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(configuracao);
        _escalador.When(e => e.EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>()))
            .Do(_ => _conversa.Escalar(Agora, "quer falar com gente"));
        var entrada = JsonSerializer.SerializeToElement(new { motivo = "quer falar com gente", categoria = "reclamacao" });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
            [new BlocoUsoFerramentaLlm("esc", "escalar_para_dona", entrada)], 1, 1));

        await CriarServico(new EscalarParaDonaFerramenta(_escalador)).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Já chamei a equipe, Maria. Respondemos por aqui.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ContatoPausadoNaoChamaLlmNemRespondeEFicaComAEquipe()
    {
        var cliente = Cliente.Criar(_empresaId, "Joao Fornecedor");
        cliente.PausarAtendimentoAutomatico("orçamento", Agora.AddDays(-1));
        _clienteRepository.GetByIdAsync(_empresaId, cliente.Id).Returns(cliente);
        _conversa.VincularCliente(cliente.Id);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
        resultado.Escalou.Should().BeTrue();
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa,
            EscalarConversaUseCase.MotivoContatoPausado(cliente), Agora, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ClienteBloqueadoNoMeioDaConversaEscalaSemChamarLlm()
    {
        var cliente = Cliente.Criar(_empresaId, "Maria");
        cliente.Bloquear("golpe", Agora.AddHours(-1));
        _clienteRepository.GetByIdAsync(_empresaId, cliente.Id).Returns(cliente);
        _conversa.VincularCliente(cliente.Id);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
        resultado.Escalou.Should().BeTrue();
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, "cliente bloqueado: golpe", Agora, Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task NaoChamaLlmQuandoDesligadoEEscalaParaADona()
    {
        _llm.Disponivel.Returns(false); _llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
        resultado.Escalou.Should().BeTrue();
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        // #1288: "fica para a dona" precisa assumir de fato, senão a conversa fica sem ninguém e fora do lembrete.
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa,
            Arg.Is<string>(m => m.Contains("desligado")), Agora, Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task AtendimentoAutomaticoDesligadoNaConfiguracaoPassaParaADonaSemChamarOLlm()
    {
        // #1475: o interruptor "Atendimento automático" do console grava Ativo; desligado, o agente não responde.
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        configuracao.Atualizar(null, null, null, null, null, null, null, null, ativo: false);
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(configuracao);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
        resultado.Respondeu.Should().BeFalse();
        resultado.Escalou.Should().BeTrue();
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa,
            AgenteAtendimentoService.MotivoAtendimentoAutomaticoDesligado, Agora, Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task TimeoutDoLlmComCtVivoEscala()
    {
        // #1288: o timeout do HttpClient chega como TaskCanceledException com o ct do turno vivo.
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns<RespostaLlm>(_ => throw new TaskCanceledException("timeout do HttpClient"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeTrue();
        resultado.Escalou.Should().BeTrue();
        // #3682: falha transitória do modelo avisa e segue; o Assistente não cala.
        _conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
        await _escalador.Received(1).AvisarOuPararAsync(_empresaId, _conversa,
            Arg.Is<string>(m => m.Contains("falha ao chamar o LLM")), Agora, Arg.Any<CancellationToken>(), MotivoDoTurno.FalhaLlm);
        // #1791: a resposta é gravada logo depois do envio; o fim do turno faz o segundo commit.
        await _unitOfWork.Received(2).CommitAsync();
    }

    [Fact]
    public async Task BlipDoLlmNaoEscala_TentaDeNovoUmaVezEResponde()
    {
        // #2285: uma queda de rede no POST do LLM não pode mandar a conversa para a dona; 1 nova tentativa antes de escalar.
        VerificarConsulta("Seu pedido fica pronto por volta das 15h40.");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns<RespostaLlm>(_ => throw new HttpRequestException("connection reset"),
                _ => UsoFerramenta("consultar_pedido"), _ => Texto("Seu pedido fica pronto por volta das 15h40."));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().BeFalse();
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
        await _llm.Received(3).EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LlmQueFalhaNasDuasTentativasEscalaSemTerceira()
    {
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns<RespostaLlm>(_ => throw new HttpRequestException("fora do ar"));
        _escalador.When(e => e.EscalarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()))
            .Do(ci => ci.Arg<Conversa>().Assumir(ci.Arg<DateTime>()));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _llm.Received(2).EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChamadaQueNemSaiuEscalaSemNovaTentativa()
    {
        // #3064: cota estourada ou disjuntor aberto não se repetem (a segunda tentativa gravaria outra cota_estourada).
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns<RespostaLlm>(_ => throw new EasyStock.Application.Ports.Output.Ai.ProvedorIaIndisponivelException("cota estourada"));
        _escalador.When(e => e.EscalarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()))
            .Do(ci => ci.Arg<Conversa>().Assumir(ci.Arg<DateTime>()));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _llm.Received(1).EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelamentoDoTurnoPropaga()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns<RespostaLlm>(ci => throw new OperationCanceledException(ci.Arg<CancellationToken>()));

        var act = () => CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task TimeoutNaFerramentaEscalaEDescartaPossiveisEscritas()
    {
        // #3340 (R2I-04): timeout de ferramenta com o ct do turno vivo é falha, não interrupção: escala com o molde.
        _consultarPedido.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>())
            .Returns<string>(_ => throw new TaskCanceledException("timeout"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("consultar_pedido"), Texto("Vou confirmar com o estoque."));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        _unitOfWork.Received(1).DescartarAlteracoesPendentes();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("estoque")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Estou verificando isso para você")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    private static IFerramentaAgente Ferramenta(string nome, Func<NSubstitute.Core.CallInfo, string> efeito)
    {
        var ferramenta = Substitute.For<IFerramentaAgente>();
        ferramenta.Nome.Returns(nome);
        ferramenta.Descricao.Returns(nome);
        ferramenta.SchemaJson.Returns("""{"type":"object","properties":{}}""");
        ferramenta.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>()).Returns(efeito);
        return ferramenta;
    }

    // #3340 (R2I-02): recusa devolvida pela ferramenta (linkGerado:false, erro) é falha; o "já enviei" do modelo não sai.
    [Theory]
    [InlineData("""{"linkGerado":false,"motivo":"pagamento_indisponivel"}""")]
    [InlineData("""{"erro":"itens_invalidos"}""")]
    public async Task RecusaDeFerramentaEFalhaENaoSaiConfirmacaoDoModelo(string recusa)
    {
        var pagamento = Ferramenta("enviar_link_pagamento", _ => recusa);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("enviar_link_pagamento"), Texto("Pronto, enviei o link de pagamento pra você!"));

        var resultado = await CriarServico(pagamento).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Pronto")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Estou verificando isso para você")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (revisão dos deltas, I4): a ferramenta que devolve "enviado:false" ou "linkGerado:false" que só orienta não enviou
    // nada; o "já mandei" do modelo no mesmo turno é barrado pela guarda e a conversa vai à equipe.
    [Theory]
    [InlineData("enviar_resumo_pedido", """{"enviado":false,"motivo":"resumo_indisponivel","orientacao":"Chame a equipe."}""", "Já mandei o resumo do seu pedido!")]
    [InlineData("enviar_link_pagamento", """{"linkGerado":false,"motivo":"aguardando_ok","orientacao":"Espere o cliente confirmar."}""", "Já enviei o link de pagamento pra você!")]
    public async Task EnvioQueAFerramentaNaoConfirmouNaoViraJaMandei(string nome, string retorno, string fala)
    {
        var ferramenta = Ferramenta(nome, _ => retorno);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(UsoFerramenta(nome), Texto(fala));

        var resultado = await CriarServico(ferramenta).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Arg.Is<string>(s => s.StartsWith("Já ")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (revisão final, I1): a ferramenta que diz que o envio JÁ foi feito antes na conversa não derruba o "já te mandei".
    [Theory]
    [InlineData("enviar_cardapio_imagem", """{"enviado":false,"motivo":"comanda_ja_enviada","orientacao":"O cliente já recebeu a comanda."}""", "Já te mandei a comanda, é só marcar os itens no link.")]
    [InlineData("enviar_resumo_pedido", """{"enviado":false,"motivo":"resumo_ja_enviado","orientacao":"Peça o ok."}""", "Já mandei o resumo do seu pedido, me diga se está certo.")]
    public async Task EnvioJaFeitoAntesContinuaValendoNaGuarda(string nome, string retorno, string fala)
    {
        var ferramenta = Ferramenta(nome, _ => retorno);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(UsoFerramenta(nome), Texto(fala));

        var resultado = await CriarServico(ferramenta).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(s => s.StartsWith("Já ")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (revisão da PR): recusa que só orienta a ordem dos passos (resumo antes do link, esperar o ok, pedido já pago)
    // o modelo resolve na própria volta; escalar o pedido comum à equipe por isso seria ruído.
    [Theory]
    [InlineData("""{"linkGerado":false,"motivo":"resumo_nao_enviado","orientacao":"Mande o resumo."}""")]
    [InlineData("""{"linkGerado":false,"motivo":"aguardando_ok","orientacao":"Espere o cliente confirmar."}""")]
    [InlineData("""{"linkGerado":false,"motivo":"pedido_ja_pago","orientacao":"Já está pago."}""")]
    public async Task RecusaQueSoOrientaOModeloNaoEscala(string recusa)
    {
        var pagamento = Ferramenta("enviar_link_pagamento", _ => recusa);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("enviar_link_pagamento"), Texto("Só falta o seu ok para eu mandar o link."));

        var resultado = await CriarServico(pagamento).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
    }

    // #3340: consulta sem resultado ou dado que falta é conversa normal: o modelo pergunta ao cliente, sem escalar.
    [Theory]
    [InlineData("""{"erro":"pedido_nao_encontrado"}""")]
    [InlineData("""{"erro":"informe_endereco"}""")]
    public async Task ErroDeConsultaOuDadoFaltandoNaoEscala(string erro)
    {
        _consultarPedido.ExecutarAsync(Arg.Any<ContextoTurnoAgente>(), Arg.Any<JsonElement>(), Arg.Any<CancellationToken>()).Returns(erro);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("consultar_pedido"), Texto("Não achei esse pedido. Pode me passar o número ou o endereço?"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Pode me passar")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (R2I-03): o link de pagamento sobrevive a uma ferramenta posterior na mesma volta.
    [Fact]
    public async Task LinkDePagamentoSobreviveAFerramentaPosteriorNaMesmaVolta()
    {
        const string link = "Pague por Pix ou cartão neste link: https://pagamento.test/abc";
        var pagamento = Ferramenta("enviar_link_pagamento", c =>
        {
            c.Arg<ContextoTurnoAgente>().RegistrarRespostaVerificada(link, duravel: true);
            return """{"linkGerado":true}""";
        });
        var nota = Ferramenta("registrar_nota", _ => """{"ok":true}""");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("enviar_link_pagamento"), UsoFerramenta("registrar_nota", "toolu_2"),
            Texto("Pronto, mandei o link de pagamento pra você."));

        var resultado = await CriarServico(pagamento, nota).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, link, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (revisão da PR): a resposta de uma consulta vale só até a próxima ferramenta. Sem isso o status de uma consulta
    // antiga saía no lugar do texto do modelo ("confere o resumo?"), que nem passava pela guarda.
    [Fact]
    public async Task ConsultaSeguidaDeOutraFerramentaNaoTomaOLugarDoTextoDoModelo()
    {
        var consulta = Ferramenta("consulta_de_teste", c =>
        {
            c.Arg<ContextoTurnoAgente>().RegistrarRespostaVerificada("Seu pedido 12 está em preparo.");
            return """{"ok":true}""";
        });
        var nota = Ferramenta("registrar_nota", _ => """{"ok":true}""");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("consulta_de_teste"), UsoFerramenta("registrar_nota", "toolu_2"),
            Texto("Posso ajudar em mais alguma coisa?"));

        var resultado = await CriarServico(consulta, nota).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Posso ajudar em mais alguma coisa?", Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("preparo")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (revisão da PR): o link só existe na resposta verificada (o JSON ao modelo não leva a URL); erro de uma consulta
    // posterior não o apaga, senão o cliente recebe "mandei o link" sem link.
    [Fact]
    public async Task LinkDePagamentoSobreviveAErroDeFerramentaPosterior()
    {
        const string link = "Pague por Pix ou cartão neste link: https://pagamento.test/abc";
        var pagamento = Ferramenta("enviar_link_pagamento", c =>
        {
            c.Arg<ContextoTurnoAgente>().RegistrarRespostaVerificada(link, duravel: true);
            return """{"linkGerado":true}""";
        });
        var consulta = Ferramenta("consulta_de_teste", _ => """{"erro":"pedido_nao_encontrado"}""");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("enviar_link_pagamento"), UsoFerramenta("consulta_de_teste", "toolu_2"),
            Texto("Pronto, mandei o link de pagamento pra você."));

        var resultado = await CriarServico(pagamento, consulta).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, link, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (revisão da PR): ferramenta que lançou pode ter agido no mundo (a Meta entregou a comanda e o timeout veio depois).
    // Devolver o erro ao modelo o faria chamar de novo e o cliente receberia duas vezes: o turno acaba e escala.
    [Fact]
    public async Task ExcecaoDeFerramentaNaoVoltaAoModeloParaRepetirOEfeito()
    {
        var chamadas = 0;
        var comanda = Ferramenta("enviar_cardapio_imagem", _ =>
        {
            chamadas++;
            throw new WhatsAppCloudException(131000, "Meta fora do ar", ehPermanente: false, statusHttp: 502);
        });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("enviar_cardapio_imagem"), UsoFerramenta("enviar_cardapio_imagem", "toolu_2"), Texto("Mandei a comanda!"));

        var resultado = await CriarServico(comanda).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        chamadas.Should().Be(1);
        resultado.Escalou.Should().BeTrue();
    }

    // #3340: falha do banco numa ferramenta não escala: o turno é interrompido, como antes da #3340, e as entradas seguem
    // pendentes para o próximo turno.
    [Fact]
    public async Task FalhaDoBancoNaFerramentaInterrompeSemEscalar()
    {
        var comanda = Ferramenta("enviar_cardapio_imagem", _ => throw new BancoFalso("22012: division_by_zero"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("enviar_cardapio_imagem"), Texto("Mandei a comanda!"));

        var resultado = await CriarServico(comanda).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    private sealed class BancoFalso(string mensagem) : System.Data.Common.DbException(mensagem);

    // #3340 (revisão dos deltas): uma ferramenta que já mandou algo ao cliente (resumo, foto) e outra que lança no mesmo
    // turno: o envio anterior não pode valer como "o turno respondeu". O cliente ficaria com o resumo sem o link, na
    // conversa automática, e a falha só apareceria no log.
    [Fact]
    public async Task ExcecaoDepoisDeUmEnvioNoMesmoTurnoEscalaMesmoAssim()
    {
        var resumo = Ferramenta("enviar_resumo_de_teste", c =>
        {
            c.Arg<ContextoTurnoAgente>().RegistrarEnvio();
            return """{"enviado":true}""";
        });
        var comanda = Ferramenta("enviar_cardapio_imagem",
            _ => throw new WhatsAppCloudException(131000, "Meta fora do ar", ehPermanente: false, statusHttp: 502));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("enviar_resumo_de_teste"), UsoFerramenta("enviar_cardapio_imagem", "toolu_2"), Texto("Pronto!"));

        var resultado = await CriarServico(resumo, comanda).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Estou verificando isso para você")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (R2I-04): exceção do envio da comanda (Meta fora do ar) escala com o molde, uma vez, sem a frase do modelo.
    [Fact]
    public async Task ComandaQueLancaExcecaoEscalaComMoldeUmaVez()
    {
        var comanda = Ferramenta("enviar_cardapio_imagem",
            _ => throw new WhatsAppCloudException(131000, "Meta fora do ar", ehPermanente: false, statusHttp: 502));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("enviar_cardapio_imagem"), Texto("Mandei a comanda!"));

        var resultado = await CriarServico(comanda).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        _unitOfWork.Received(1).DescartarAlteracoesPendentes();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Mandei")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Estou verificando isso para você")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3340 (revisão da PR): a exceção da ferramenta solta as entidades do contexto (`DescartarAlteracoesPendentes`) e a
    // finalização trava a conversa de novo, o que traz uma instância nova. A escalada tem de acontecer nela: na instância
    // antiga, solta do contexto, o `SaveChanges` não grava a situação e a conversa seguiria automática.
    [Fact]
    public async Task ExcecaoDeFerramentaEscalaNaInstanciaQueOBancoReleu()
    {
        var viva = Conversa.Abrir(_empresaId, WaId, Agora.AddMinutes(-1), "Maria");
        typeof(Conversa).GetProperty(nameof(Conversa.Id))!.SetValue(viva, _conversa.Id);
        viva.RegistrarEntrada(Agora.AddMinutes(-1));
        var soltou = false;
        _unitOfWork.When(u => u.DescartarAlteracoesPendentes()).Do(_ => soltou = true);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>())
            .Returns(_ => soltou ? viva : _conversa);
        var comanda = Ferramenta("enviar_cardapio_imagem",
            _ => throw new WhatsAppCloudException(131000, "Meta fora do ar", ehPermanente: false, statusHttp: 502));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("enviar_cardapio_imagem"), Texto("Mandei a comanda!"));

        var resultado = await CriarServico(comanda).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _escalador.Received(1).EscalarAsync(_empresaId, viva, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>());
        await _escalador.DidNotReceive().EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    // #3340 (R2I-10): a segunda comanda da volta devolve "já enviada" e não apaga o envio da primeira.
    [Fact]
    public async Task ComandaJaEnviadaNaMesmaVoltaNaoEcoaOTextoDoModelo()
    {
        var chamadas = 0;
        var comanda = Ferramenta("enviar_cardapio_imagem", c =>
        {
            if (++chamadas == 1)
            {
                c.Arg<ContextoTurnoAgente>().RegistrarEnvioVerificado();
                return """{"enviado":true}""";
            }
            return """{"enviado":false,"motivo":"comanda_ja_enviada"}""";
        });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("enviar_cardapio_imagem"), UsoFerramenta("enviar_cardapio_imagem", "toolu_2"),
            Texto("Mandei a comanda!"));

        var resultado = await CriarServico(comanda).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Arg.Is<string>(s => s.Contains("Mandei")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TimeoutNoEnvioGravaMensagemComFalha()
    {
        _cloudClient.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<EnvioWhatsAppResult>(_ => throw new TaskCanceledException("timeout"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeFalse();
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Agente && m.Status == StatusMensagem.Falhou),
            Arg.Any<CancellationToken>());
        // #1791: a resposta é gravada logo depois do envio; o fim do turno faz o segundo commit.
        await _unitOfWork.Received(2).CommitAsync();
    }

    [Fact]
    public async Task MensagemEmRajadaNaoProcessadaChamaLlm()
    {
        // #1288: a 2ª mensagem chegou com o timestamp da Meta (truncado em segundos) enquanto o turno 1
        // rodava; a resposta do turno 1 ficou com EnviadaEm do início do turno, depois dela na ordenação.
        var t = Agora.AddMinutes(-1);
        _historico.Clear();
        var primeira = Mensagem.Entrada(_empresaId, _conversa.Id, t, TipoConteudoMensagem.Texto, "oi", "wamid.in1");
        primeira.MarcarProcessada(t.AddSeconds(1));
        var segunda = Mensagem.Entrada(_empresaId, _conversa.Id, t, TipoConteudoMensagem.Texto, "quero um bolo de cenoura", "wamid.in2");
        _historico.Add(primeira);
        _historico.Add(segunda);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, t.AddSeconds(1),
            TipoConteudoMensagem.Texto, "Olá! Como posso ajudar?", "wamid.out0"));
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, "wamid.in2", Arg.Any<CancellationToken>()).Returns(segunda);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeTrue();
        var mensagens = _requisicoes.Should().ContainSingle().Subject.Mensagens;
        mensagens[^1].Papel.Should().Be(MensagemLlm.Usuario);
        mensagens[^1].Conteudo.OfType<BlocoTextoLlm>().Single().Texto.Should().StartWith("[entrada nova de ").And.EndWith("quero um bolo de cenoura");
        segunda.ProcessadaEm.Should().Be(Agora);
    }

    [Fact]
    public async Task EntradasJaProcessadasNaoChamamLlm()
    {
        // Job repetido depois de o turno marcar a entrada: não responde de novo.
        _historico[0].MarcarProcessada(Agora.AddSeconds(-50));
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora.AddSeconds(-50),
            TipoConteudoMensagem.Texto, "Já respondi", "wamid.out0"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
    }

    [Fact]
    public async Task EntradaRespondidaPelaDonaNaoEPendente()
    {
        _historico[0].MarcarProcessada(Agora.AddSeconds(-50));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddSeconds(-40), TipoConteudoMensagem.Texto,
            "tem de chocolate?", "wamid.in2"));
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Dona, Agora.AddSeconds(-30),
            TipoConteudoMensagem.Texto, "Tem sim!", "wamid.dona1"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
    }

    // ── #2004 atendimento-03: mensagem que falhou ao enviar não é mensagem entregue ──────────────────────

    private Mensagem SaidaQueFalhou(AutorMensagem autor, DateTime em, string texto, TipoFalhaEnvio tipo = TipoFalhaEnvio.Permanente)
    {
        var saida = Mensagem.Saida(_empresaId, _conversa.Id, autor, em, TipoConteudoMensagem.Texto, texto);
        saida.RegistrarFalhaEnvio("Falha no canal (código Meta 131026).", tipo, em);
        return saida;
    }

    [Fact]
    public async Task EntradaCujaRespostaDaDonaFalhouAoEnviarAindaEPendente()
    {
        // A resposta da dona nunca chegou ao cliente: a entrada dele segue sem resposta e o agente precisa atender.
        _historico[0].MarcarProcessada(Agora.AddSeconds(-50));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddSeconds(-40), TipoConteudoMensagem.Texto,
            "tem de chocolate?", "wamid.in2"));
        _historico.Add(SaidaQueFalhou(AutorMensagem.Dona, Agora.AddSeconds(-30), "Tem sim!"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeTrue();
    }

    [Theory]
    [InlineData(AutorMensagem.Agente, TipoFalhaEnvio.Permanente)]
    [InlineData(AutorMensagem.Dona, TipoFalhaEnvio.Permanente)]
    public async Task SaidaQueFalhouDeVezNaoEntraNaConversaDoLlm(AutorMensagem autor, TipoFalhaEnvio tipo)
    {
        // Senão o agente responde "já te mandei o link acima" sobre algo que o cliente nunca recebeu.
        _historico[0].MarcarProcessada(Agora.AddMinutes(-3));
        _historico.Add(SaidaQueFalhou(autor, Agora.AddMinutes(-2), "Aqui está o link do cardápio: https://x.test/cardapio", tipo));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto,
            "e o link?", "wamid.in2"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeTrue();
        var textos = _requisicoes.Should().ContainSingle().Subject.Mensagens
            .SelectMany(m => m.Conteudo.OfType<BlocoTextoLlm>()).Select(b => b.Texto).ToList();
        textos.Should().NotContain(t => t.Contains("link do cardápio"));
        textos.Should().Contain(t => t.Contains("e o link?"));
    }

    [Theory]
    [InlineData(TipoFalhaEnvio.Incerta, "(sem resposta do canal)")]
    [InlineData(TipoFalhaEnvio.Temporaria, "reenvio agendado")]
    public async Task SaidaIncertaOuComReenvioAgendadoEntraNoLlmMarcadaComoNaoConfirmada(TipoFalhaEnvio tipo, string _)
    {
        // Pode ter chegado (incerta) ou vai chegar sozinha (reenvio agendado): some do histórico só a falha definitiva.
        _historico[0].MarcarProcessada(Agora.AddMinutes(-3));
        _historico.Add(SaidaQueFalhou(AutorMensagem.Agente, Agora.AddMinutes(-2), "Seu pedido sai às 15h.", tipo));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto,
            "e agora?", "wamid.in2"));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _requisicoes.Single().Mensagens.SelectMany(m => m.Conteudo.OfType<BlocoTextoLlm>()).Select(b => b.Texto)
            .Should().Contain(t => t.Contains("[não confirmada]") && t.Contains("Seu pedido sai às 15h."));
    }

    [Fact]
    public async Task SaidaTemporariaSemReenvioAgendadoEFalhaDefinitivaNaoEntraNoLlm()
    {
        _historico[0].MarcarProcessada(Agora.AddMinutes(-3));
        var semReenvio = Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora.AddMinutes(-2),
            TipoConteudoMensagem.Texto, "Seu pedido sai às 15h.");
        semReenvio.RegistrarFalhaEnvio("Falha no canal.", TipoFalhaEnvio.Temporaria, Agora.AddMinutes(-2), reenvioAutomatico: false);
        _historico.Add(semReenvio);
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto,
            "e agora?", "wamid.in2"));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _requisicoes.Single().Mensagens.SelectMany(m => m.Conteudo.OfType<BlocoTextoLlm>()).Select(b => b.Texto)
            .Should().NotContain(t => t.Contains("Seu pedido sai às 15h."));
    }

    [Fact]
    public async Task SaidaReenviadaComSucessoVoltaParaAConversaDoLlm()
    {
        // Controle: a falha que o reenvio resolveu (Status Enviada) é mensagem entregue como as outras.
        _historico[0].MarcarProcessada(Agora.AddMinutes(-3));
        var reenviada = SaidaQueFalhou(AutorMensagem.Agente, Agora.AddMinutes(-2), "Seu pedido sai às 15h.", TipoFalhaEnvio.Temporaria);
        reenviada.RegistrarReenviada("wamid.reenvio");
        _historico.Add(reenviada);
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto,
            "obrigada!", "wamid.in2"));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _requisicoes.Single().Mensagens.SelectMany(m => m.Conteudo.OfType<BlocoTextoLlm>()).Select(b => b.Texto)
            .Should().Contain(t => t.Contains("Seu pedido sai às 15h."));
    }

    [Fact]
    public async Task DonaAssumeDuranteOTurnoNaoEnvia()
    {
        // #1288: a dona escreveu pelo console (Assumir em outro escopo) enquanto o LLM respondia.
        _llm.When(l => l.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()))
            .Do(_ => _situacaoNoBanco = SituacaoConversa.Assumida);

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeTrue();
        resultado.Respondeu.Should().BeFalse();
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _conversaRepository.DidNotReceive().AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Agente), Arg.Any<CancellationToken>());
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
        TurnoGravado().Desfecho.Should().Be(DesfechoTurnoAgente.Interrompido);
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task DonaAssumeDuranteOTurnoNaoEnviaFraseDeEsperaNemEscala()
    {
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(_ => UsoFerramenta("consultar_pedido", "toolu_" + _requisicoes.Count));
        _situacaoNoBanco = SituacaoConversa.Assumida;

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeFalse();
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    [Theory]
    [InlineData(CanalConversa.Instagram, "IGSID-9")]
    [InlineData(CanalConversa.Messenger, "PSID-3")]
    public async Task AgenteNaoRespondeForaDoWhatsApp(CanalConversa canal, string contato)
    {
        // S35: o agente envia pelo cliente do WhatsApp; em outro canal sairia pelo canal errado.
        var conversa = Conversa.Abrir(_empresaId, contato, Agora.AddMinutes(-1), canal: canal);
        conversa.RegistrarEntrada(Agora.AddMinutes(-1));
        _conversaRepository.ObterComMensagensAsync(_empresaId, conversa.Id, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new ConversaComMensagens(conversa, [Mensagem.Entrada(_empresaId, conversa.Id, Agora.AddMinutes(-1),
                TipoConteudoMensagem.Texto, "oi", "mid-1")]));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        // #1288: sem agente no canal, a conversa passa de fato para a dona.
        resultado.Escalou.Should().BeTrue();
        await _escalador.Received(1).EscalarAsync(_empresaId, conversa, Arg.Is<string>(m => m.Contains(canal.ToString())),
            Agora, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NaoRespondeForaDaJanela24h()
    {
        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora.AddHours(25));

        resultado.ChamouLlm.Should().BeFalse();
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
    }

    [Fact]
    public async Task LimiteDeIteracoesEscala()
    {
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(_ => UsoFerramenta("consultar_pedido", "toolu_" + _requisicoes.Count));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        _requisicoes.Should().HaveCount(AgenteAtendimentoService.MaximoIteracoes);
        var espera = "Estou verificando isso para você.";
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, espera, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.Received(1).AvisarOuPararAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }

    [Fact]
    public async Task NotaInternaMarcadaComoInterno()
    {
        _historico.Insert(0, Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Sistema, Agora.AddMinutes(-2),
            TipoConteudoMensagem.Texto, "cliente pediu desconto na última compra"));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var requisicao = _requisicoes.Should().ContainSingle().Subject;
        requisicao.TextoCompleto().Should().Contain("[interno] cliente pediu desconto na última compra");
        requisicao.Mensagens.SelectMany(m => m.Conteudo).OfType<BlocoTextoLlm>()
            .Should().NotContain(b => b.Texto.Contains("desconto"));
    }

    [Fact]
    public async Task DossieDoClienteEntraNoSystemComNotasInterno()
    {
        var cliente = Cliente.Criar(_empresaId, "Maria");
        cliente.AdicionarTag("vegano", OrigemClienteTag.Dona, Agora);
        _clienteRepository.GetByIdAsync(_empresaId, cliente.Id).Returns(cliente);
        _clienteRepository.GetByIdWithDetailsAsync(_empresaId, cliente.Id).Returns(cliente);
        _crm.ObterComTagsAsync(_empresaId, cliente.Id, Arg.Any<CancellationToken>()).Returns(cliente);
        _crm.ListarNotasAsync(_empresaId, cliente.Id, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([ClienteNota.Criar(_empresaId, cliente.Id, "não gosta de coco", "Baba", Agora)]);
        _conversa.VincularCliente(cliente.Id);

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var requisicao = _requisicoes.Should().ContainSingle().Subject;
        requisicao.TextoCompleto().Should().Contain("vegano");
        requisicao.TextoCompleto().Should().Contain("[interno] ").And.Contain("não gosta de coco");
        requisicao.TextoCompleto().Split('\n').Where(l => l.Contains("coco"))
            .Should().OnlyContain(l => l.StartsWith("- [interno]"));
    }

    [Fact]
    public async Task UltimaMensagemNaoEDoClienteNaoResponde()
    {
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora.AddSeconds(-30),
            TipoConteudoMensagem.Texto, "Já respondi", "wamid.out0"));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeFalse();
    }

    // #1791: banco simulado. Só o que passou por um commit bem-sucedido fica visível para o webhook
    // (status e eco procuram a mensagem pelo wamid); commit que falha não grava nada.
    private readonly List<Mensagem> _pendentes = [];
    private readonly List<Mensagem> _gravadas = [];
    private readonly HashSet<string> _entradasProcessadasGravadas = [];
    private Func<bool> _commitFalha = () => false;

    private void SimularBanco()
    {
        _conversaRepository.When(r => r.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>()))
            .Do(c => _pendentes.Add(c.Arg<Mensagem>()));
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => _historico.FirstOrDefault(m => m.ExternoId == c.ArgAt<string>(1)));
        _unitOfWork.CommitAsync().Returns(_ =>
        {
            if (_commitFalha()) throw new InvalidOperationException("banco fora do ar");
            _gravadas.AddRange(_pendentes);
            _pendentes.Clear();
            foreach (var entrada in _historico.Where(m => m.Autor == AutorMensagem.Cliente && m.ProcessadaEm is not null))
                _entradasProcessadasGravadas.Add(entrada.ExternoId!);
            return 1;
        });
    }

    private EnviarCardapioImagemFerramenta CriarFerramentaCardapio()
    {
        var storefront = Substitute.For<IStorefrontRepository>();
        _cloudClient.EnviarTextoAsync(WaId, Arg.Is<string>(t => t.Contains("comanda", StringComparison.OrdinalIgnoreCase)),
            Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new EnvioWhatsAppResult("wamid.cardapio"));
        var saudacao = new SaudacaoAtendimento(storefront, new ConfigurationBuilder().Build());
        var link = new LinkCardapioConversaService(new LinkCardapioConversaServiceTests.RepositorioEmMemoria(), saudacao);
        return new EnviarCardapioImagemFerramenta(new EnvioCardapioConversaService(storefront, link, _cloudClient, _conversaRepository),
            link, _conversaRepository);
    }

    [Fact]
    public async Task SaidaDaFerramentaFicaGravadaAntesDeOLlmContinuar()
    {
        // #1791: o status (sent/failed) e o eco da comanda chegam pelo webhook enquanto o LLM ainda
        // responde. Se a mensagem só fosse gravada no fim do turno, o status cairia em "wamid
        // desconhecido" (sem reenvio S57 nem SMS S60) e o eco viraria Mensagem(Dona) assumindo a conversa.
        SimularBanco();
        var ferramenta = CriarFerramentaCardapio();
        string?[] gravadasNaContinuacao = [];
        var entradaProcessadaNaContinuacao = false;
        var chamada = 0;
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++chamada == 1) return UsoFerramenta("enviar_cardapio_imagem");
            gravadasNaContinuacao = _gravadas.Select(m => m.ExternoId).ToArray();
            entradaProcessadaNaContinuacao = _entradasProcessadasGravadas.Contains("wamid.in1");
            return Texto("Texto livre ignorado.");
        });

        var resultado = await CriarServico(ferramenta).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        gravadasNaContinuacao.Should().Contain("wamid.cardapio");
        entradaProcessadaNaContinuacao.Should().BeTrue();
    }

    [Fact]
    public async Task CommitFinalQueFalhaNaoFazOProximoTurnoResponderDeNovo()
    {
        // #1791: a comanda já saiu pela Meta; se o commit do fim do turno falhar, as entradas
        // precisam continuar processadas, senão o próximo job responde de novo ao cliente.
        SimularBanco();
        var ferramenta = CriarFerramentaCardapio();
        var chamadas = 0;
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(_ =>
            ++chamadas == 1 ? UsoFerramenta("enviar_cardapio_imagem") : Texto("Texto livre ignorado."));
        // Falha o commit do fim do turno, depois de o LLM concluir.
        _commitFalha = () => chamadas >= 2;
        var servico = CriarServico(ferramenta);

        var primeiro = () => servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        await primeiro.Should().ThrowAsync<InvalidOperationException>();

        // O próximo job relê o banco: só o que foi gravado.
        var entrada = Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto,
            "quanto tempo falta?", "wamid.in1");
        if (_entradasProcessadasGravadas.Contains("wamid.in1")) entrada.MarcarProcessada(Agora);
        _historico.Clear();
        _historico.Add(entrada);
        _historico.AddRange(_gravadas);
        _requisicoes.Clear();
        _commitFalha = () => false;

        var segundo = await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora.AddSeconds(5));

        segundo.ChamouLlm.Should().BeFalse();
        _gravadas.Select(m => m.ExternoId).Should().Contain("wamid.cardapio");
    }

    [Fact]
    public async Task ContatoDaEquipeAvisadaVaiParaAgenteSemChamarOLlm()
    {
        // #2211: a pessoa que recebe os avisos responde pelo número da loja; o robô não conversa com ela.
        var equipe = Substitute.For<EasyStock.Application.Services.Notifications.IContatoDaEquipeAvisada>();
        equipe.EhInscritoAsync(_empresaId, WaId, Arg.Any<CancellationToken>()).Returns(true);
        var servico = CriarServicoComEquipe(equipe);

        var resultado = await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Should().Be(new ResultadoTurnoAgente(ChamouLlm: false, Respondeu: false, Escalou: true));
        _requisicoes.Should().BeEmpty();
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, AgenteAtendimentoService.MotivoContatoDaEquipe,
            Agora, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ContatoDaEquipeComConversaDevolvidaAoRoboRecebeResposta()
    {
        // #2493: "devolver ao robô" era desfeito na mensagem seguinte pela regra da #2211.
        var equipe = Substitute.For<EasyStock.Application.Services.Notifications.IContatoDaEquipeAvisada>();
        equipe.EhInscritoAsync(_empresaId, WaId, Arg.Any<CancellationToken>()).Returns(true);
        _conversa.Assumir(Agora.AddMinutes(-5), Guid.NewGuid());
        _conversa.LiberarAutomatico();
        var servico = CriarServicoComEquipe(equipe);

        var resultado = await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.ChamouLlm.Should().BeTrue();
        await _escalador.DidNotReceive().EscalarAsync(_empresaId, _conversa, AgenteAtendimentoService.MotivoContatoDaEquipe,
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }
}
