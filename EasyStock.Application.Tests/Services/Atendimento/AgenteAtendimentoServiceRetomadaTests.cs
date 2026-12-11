using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Application.UseCases.Cliente.Dossie;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// #3068: a equipe não respondeu no prazo e o turno chega marcado como retomada. O próprio turno decide: confere a
/// espera, os portões e a guarda por mensagem, devolve a conversa ao Assistente e responde.
/// </summary>
public partial class AgenteAtendimentoServiceTests
{
    private static readonly TimeSpan AlemDoPrazo = TimeSpan.FromSeconds(61);
    private static readonly TimeSpan AntesDoPrazo = TimeSpan.FromSeconds(30);

    private const string Encaminhamento = "Estou verificando isso para você.";

    private AgenteAtendimentoService CriarServicoComRetomada(int segundos = 60, params IFerramentaAgente[] adicionais) =>
        CriarServicoComRetomada(null, segundos, adicionais);

    /// <summary>Com o contato da equipe que o grupo da loja consulta; sem ele, o portão da equipe sempre passa.</summary>
    private AgenteAtendimentoService CriarServicoComRetomada(
        IContatoDaEquipeAvisada? equipe, int segundos = 60, params IFerramentaAgente[] adicionais)
    {
        // A retomada decide dentro de uma transação, com a conversa travada.
        _unitOfWork.ExecuteInTransactionSemRetryAsync(
                Arg.Any<Func<CancellationToken, Task<(ConversaComMensagens, Mensagem)?>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<CancellationToken, Task<(ConversaComMensagens, Mensagem)?>>>()(c.Arg<CancellationToken>()));
        return new(
            _llm, _conversaRepository, _configuracaoRepository, _clienteRepository,
            [_consultarPedido, .. adicionais], _escalador, _cloudClient, _unitOfWork,
            new ObterDossieClienteUseCase(_clienteRepository, _crm, _historicoPedidos, _domicilio, _conversaRepository),
            _caderno, _log, _turnos, Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions()),
            _pedidos, equipe,
            eventos: _eventos, retomadaOpcoes: Microsoft.Extensions.Options.Options.Create(new RetomadaAssistenteOptions { Segundos = segundos }),
            expedientes: _expedientesDaRetomada);
    }

    private IExpedienteLojaRepository? _expedientesDaRetomada;

    /// <summary>#3722: a loja abre das 13h às 18h; Agora (12h em Sao Paulo) está fora do horário.</summary>
    private void LojaFechadaAgora()
    {
        var expediente = EasyStock.Domain.Entities.Storefront.ExpedienteLoja.CriarPadrao(_empresaId);
        expediente.DefinirHorarios(Enumerable.Range(0, 7)
            .Select(d => new EasyStock.Domain.Entities.Storefront.HorarioFuncionamento(d, new TimeOnly(13, 0), new TimeOnly(18, 0))));
        _expedientesDaRetomada = Substitute.For<IExpedienteLojaRepository>();
        _expedientesDaRetomada.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(expediente);
    }

    [Fact]
    public async Task Retomada_LojaFechada_ConversaFicaComAEquipeSemResposta()
    {
        EscaladaPeloRoboHa(AlemDoPrazo);
        LojaFechadaAgora();

        var resultado = await Retomar();

        resultado.Respondeu.Should().BeFalse();
        _conversa.Situacao.Should().NotBe(SituacaoConversa.Automatica);
        NotasGravadas().Should().NotContain(m => m.Texto!.StartsWith(RetomadaDoAssistente.PrefixoNota));
        _requisicoes.Should().BeEmpty();
    }

    private Task<ResultadoTurnoAgente> Retomar(int segundos = 60) =>
        CriarServicoComRetomada(segundos).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora, retomada: true);

    /// <summary>O robô respondeu a entrada com o encaminhamento e passou a conversa para a fila da equipe.</summary>
    private Mensagem EscaladaPeloRoboHa(TimeSpan espera)
    {
        var quando = Agora - espera;
        _historico.Clear();
        var entrada = Mensagem.Entrada(_empresaId, _conversa.Id, quando.AddSeconds(-5), TipoConteudoMensagem.Texto,
            "quero falar com uma pessoa", "wamid.in9");
        entrada.MarcarProcessada(quando);
        _historico.Add(entrada);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Sistema, quando, TipoConteudoMensagem.Texto,
            EscalarConversaUseCase.PrefixoMotivo + "cliente pediu uma pessoa"));
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, quando, TipoConteudoMensagem.Texto,
            "Estou verificando isso para você.", "wamid.out9"));
        _conversa.Escalar(quando, "cliente pediu uma pessoa");
        return entrada;
    }

    /// <summary>A atendente assumiu, o cliente escreveu e ninguém respondeu.</summary>
    private Mensagem ClienteEscreveuComAEquipeHa(TimeSpan espera)
    {
        _historico.Clear();
        _conversa.Assumir(Agora.AddMinutes(-10), Guid.NewGuid());
        var entrada = Mensagem.Entrada(_empresaId, _conversa.Id, Agora - espera, TipoConteudoMensagem.Texto,
            "alguém aí?", "wamid.in8");
        _historico.Add(entrada);
        return entrada;
    }

    private IEnumerable<Mensagem> NotasGravadas() => _conversaRepository.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(_conversaRepository.AddMensagemAsync))
        .Select(c => (Mensagem)c.GetArguments()[0]!)
        .Where(m => m.Autor == AutorMensagem.Sistema);

    private static string TextoDe(MensagemLlm mensagem) =>
        string.Join("\n", mensagem.Conteudo.OfType<BlocoTextoLlm>().Select(b => b.Texto));

    [Fact]
    public async Task Retomada_EquipeNaoRespondeuNoPrazo_AssistenteAssumeRespondeEAnota()
    {
        var entrada = EscaladaPeloRoboHa(AlemDoPrazo);

        var resultado = await Retomar();

        resultado.Should().Be(new ResultadoTurnoAgente(ChamouLlm: true, Respondeu: true, Escalou: false));
        _conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
        _conversa.RetomadaPorTempoDecidida(entrada.Id).Should().BeTrue();
        NotasGravadas().Should().ContainSingle(m => m.Texto!.StartsWith(RetomadaDoAssistente.PrefixoNota))
            .Which.Texto.Should().Contain("60 s");
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task Retomada_ReabreAEntradaDoClienteEAvisaOModeloParaNaoEscalarDeNovo()
    {
        EscaladaPeloRoboHa(AlemDoPrazo);

        await Retomar();

        var requisicao = _requisicoes.Should().ContainSingle().Subject;
        requisicao.Mensagens[^1].Papel.Should().Be(MensagemLlm.Usuario);
        TextoDe(requisicao.Mensagens[^1]).Should().Contain("[entrada nova").And.Contain("quero falar com uma pessoa");
        requisicao.SystemVolatil.Should().Contain(RetomadaDoAssistente.MarcaNoPrompt)
            .And.Contain("escalar_para_dona");
    }

    [Fact]
    public async Task Retomada_ReacaoPendenteDepoisDaPergunta_APerguntaVoltaComoEntradaNova()
    {
        EscaladaPeloRoboHa(TimeSpan.FromMinutes(3));
        // A reação fica gravada sem ser processada: sozinha, ela seria a única entrada nova do turno.
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - AlemDoPrazo, TipoConteudoMensagem.Outro, null, "wamid.in16"));

        await Retomar();

        var requisicao = _requisicoes.Should().ContainSingle().Subject;
        var novas = TextoDe(requisicao.Mensagens[^1]);
        novas[novas.IndexOf("[entrada nova", StringComparison.Ordinal)..].Should().Contain("quero falar com uma pessoa");
    }

    [Fact]
    public async Task Retomada_ClienteEscreveuComAEquipeESemResposta_AssistenteAssume()
    {
        var entrada = ClienteEscreveuComAEquipeHa(AlemDoPrazo);

        var resultado = await Retomar();

        resultado.Respondeu.Should().BeTrue();
        _conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
        _conversa.AssumidaPorUsuarioId.Should().BeNull();
        _conversa.RetomadaPorTempoDecidida(entrada.Id).Should().BeTrue();
    }

    [Fact]
    public async Task Retomada_AntesDoPrazo_NaoMexeNaConversa()
    {
        EscaladaPeloRoboHa(AntesDoPrazo);

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _requisicoes.Should().BeEmpty();
        NotasGravadas().Should().BeEmpty();
    }

    [Fact]
    public async Task Retomada_EquipeRespondeuDepoisDaEntrada_NaoRetoma()
    {
        EscaladaPeloRoboHa(TimeSpan.FromMinutes(10));
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Atendente, Agora.AddMinutes(-5),
            TipoConteudoMensagem.Texto, "Oi, aqui é a Thati. Já vejo isso.", "wamid.out10"));

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _requisicoes.Should().BeEmpty();
    }

    [Fact]
    public async Task Retomada_RoboJaTinhaRespondidoEEquipeSoAssumiu_NaoRetoma()
    {
        _historico.Clear();
        var entrada = Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddMinutes(-10), TipoConteudoMensagem.Texto,
            "vocês abrem domingo?", "wamid.in7");
        entrada.MarcarProcessada(Agora.AddMinutes(-10));
        _historico.Add(entrada);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora.AddMinutes(-10),
            TipoConteudoMensagem.Texto, "Abrimos sim, das 10h às 15h.", "wamid.out7"));
        _conversa.Assumir(Agora.AddMinutes(-9), Guid.NewGuid());

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado, "ninguém está esperando resposta");
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _requisicoes.Should().BeEmpty();
    }

    [Fact]
    public async Task Retomada_MesmaMensagemDoClienteSoUmaVez()
    {
        EscaladaPeloRoboHa(AlemDoPrazo);
        await Retomar();
        // O robô passou de novo para a equipe sem o cliente escrever nada.
        _conversa.Escalar(Agora, "cliente insiste em falar com uma pessoa");

        var segunda = await CriarServicoComRetomada().ProcessarTurnoAsync(
            _empresaId, _conversa.Id, Agora.AddMinutes(5), retomada: true);

        segunda.Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _requisicoes.Should().ContainSingle("a segunda retomada da mesma mensagem não chama o modelo");
    }

    [Fact]
    public async Task Retomada_PortaoQueBarra_NaoRetomaNemEscalaDeNovo()
    {
        var entrada = EscaladaPeloRoboHa(AlemDoPrazo);
        var desligada = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        desligada.Ativo = false;
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(desligada);

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _conversa.MotivoEscalada.Should().Be("cliente pediu uma pessoa", "a conversa fica como a equipe deixou");
        _conversa.RetomadaPorTempoDecidida(entrada.Id).Should().BeTrue("a varredura não reavalia a mesma mensagem a cada passada");
        _requisicoes.Should().BeEmpty();
        NotasGravadas().Should().BeEmpty();
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    // #3682: a variante curta também segue a categoria.
    [Theory]
    [InlineData("dinheiro", "Continuo verificando isso para você.")]
    public async Task Retomada_VarianteCurtaSegueACategoria(string categoria, string esperado)
    {
        EscaladaPeloRoboHa(AlemDoPrazo + TimeSpan.FromMinutes(1));
        // A fala anterior do robô é o texto da própria categoria; só então o novo aviso seria idêntico.
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora - AlemDoPrazo - TimeSpan.FromSeconds(30),
            TipoConteudoMensagem.Texto, categoria == "duvida_produto" ? ConfiguracaoAtendimento.MensagemEscaladaCozinha : Encaminhamento, "wamid.out12"));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - AlemDoPrazo, TipoConteudoMensagem.Texto,
            "e então?", "wamid.in12"));

        await RetomarComOModeloEscalando(categoria);

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, esperado, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>O modelo insiste em passar para a equipe no turno retomado.</summary>
    private Task<ResultadoTurnoAgente> RetomarComOModeloEscalando(string? categoria = null)
    {
        _situacaoNoBanco = SituacaoConversa.Automatica;
        _escalador.When(e => e.EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>()))
            .Do(_ => _conversa.Escalar(Agora, "dúvida sobre o pedido"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
            [new BlocoUsoFerramentaLlm("escala", "escalar_para_dona", JsonSerializer.SerializeToElement(new { motivo = "dúvida sobre o pedido", categoria = categoria ?? "dinheiro" }))], 1, 1));
        return CriarServicoComRetomada(60, new EscalarParaDonaFerramenta(_escalador))
            .ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora, retomada: true);
    }

    [Fact]
    public async Task Retomada_RoboEscalaDeNovo_NaoRepeteOEncaminhamentoQueOClienteJaRecebeu()
    {
        EscaladaPeloRoboHa(AlemDoPrazo);

        var resultado = await RetomarComOModeloEscalando();

        resultado.Escalou.Should().BeTrue();
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Encaminhamento, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3663: o cliente escreveu de novo depois do aviso e o robô escala outra vez: sai uma variante curta, nunca o mesmo texto nem silêncio.
    [Fact]
    public async Task Retomada_ClienteEscreveuDepoisDoAviso_EnviaVariantePorqueNaoRepeteNemCala()
    {
        EscaladaPeloRoboHa(AlemDoPrazo + TimeSpan.FromMinutes(1));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - AlemDoPrazo, TipoConteudoMensagem.Texto,
            "e então?", "wamid.in10"));

        var resultado = await RetomarComOModeloEscalando();

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Encaminhamento, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Continuo verificando isso para você.", Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3663: o encaminhamento (ferramenta encaminhar_para_responsavel) também não se repete igual quando o cliente escreve de novo.
    [Fact]
    public async Task Retomada_EncaminhamentoIgualAUltimaFala_EnviaVarianteCurta()
    {
        ClienteEscreveuComAEquipeHa(AlemDoPrazo);
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var cliente = Cliente.Criar(_empresaId, "Joao Fornecedor");
        _clienteRepository.GetByIdAsync(_empresaId, cliente.Id).Returns(cliente);
        _conversa.VincularCliente(cliente.Id);
        _escalador.When(e => e.EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()))
            .Do(_ => _conversa.Escalar(Agora, "encaminhado"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
            [new BlocoUsoFerramentaLlm("enc", "encaminhar_para_responsavel", JsonSerializer.SerializeToElement(new { assunto = "orçamento" }))], 1, 1));
        var servico = CriarServicoComRetomada(60, new EncaminharParaResponsavelFerramenta(_escalador, _clienteRepository));
        await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora, retomada: true);
        var enviado = (string)_cloudClient.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(_cloudClient.EnviarTextoAsync)).GetArguments()[1]!;

        // O cliente escreve de novo e a conversa volta à retomada com a mesma fala do robô como última.
        _cloudClient.ClearReceivedCalls();
        cliente.RetomarAtendimentoAutomatico(Agora);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora.AddMinutes(-20), TipoConteudoMensagem.Texto, enviado, "wamid.out11"));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - AlemDoPrazo, TipoConteudoMensagem.Texto, "e então?", "wamid.in11"));
        _situacaoNoBanco = SituacaoConversa.Automatica;
        await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora.AddMinutes(10), retomada: true);

        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, enviado, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Continuo verificando isso para você.", Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3663: quem pediu uma pessoa lê um texto factual, sem oferecer cardápio.
    [Fact]
    public async Task Retomada_EscaladaPorPedidoDePessoa_TextoFactualSemPrazo()
    {
        ClienteEscreveuComAEquipeHa(AlemDoPrazo);
        _escalador.When(e => e.EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>()))
            .Do(_ => _conversa.Escalar(Agora, "cliente pediu uma pessoa"));
        _situacaoNoBanco = SituacaoConversa.Automatica;
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(new RespostaLlm(RespostaLlm.StopToolUse,
            [new BlocoUsoFerramentaLlm("escala", "escalar_para_dona", JsonSerializer.SerializeToElement(new { motivo = "cliente pediu uma pessoa", categoria = "reclamacao" }))], 1, 1));

        await CriarServicoComRetomada(60, new EscalarParaDonaFerramenta(_escalador))
            .ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora, retomada: true);

        await _cloudClient.Received(1).EnviarTextoAsync(WaId, "Certo, deixei registrado que você quer falar com uma pessoa da loja.",
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // #3298 (R11): o encaminhamento da escalada anterior que falhou no envio não chegou ao cliente: não vale como aviso dado.
    [Fact]
    public async Task Retomada_EncaminhamentoAnteriorQueFalhouNoEnvio_AvisaOClienteDeNovo()
    {
        EscaladaPeloRoboHa(AlemDoPrazo);
        _historico[^1].RegistrarFalhaEnvio("fora do ar", TipoFalhaEnvio.Permanente, Agora, reenvioAutomatico: false);

        var resultado = await RetomarComOModeloEscalando();

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Encaminhamento, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Retomada_RoboEscalaPelaPrimeiraVez_AvisaOClienteDoEncaminhamento()
    {
        ClienteEscreveuComAEquipeHa(AlemDoPrazo);

        var resultado = await RetomarComOModeloEscalando();

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, Encaminhamento, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Retomada_EventoEscaladoPelaGuarda_FicaComAEquipeMesmoComPrazoVencido()
    {
        _historico.Clear();
        var quando = Agora - AlemDoPrazo;
        var entrada = Mensagem.Entrada(_empresaId, _conversa.Id, quando.AddSeconds(-5), TipoConteudoMensagem.Texto,
            "Orçamento pra evento de 50 pessoas", "wamid.in10");
        entrada.MarcarProcessada(quando);
        _historico.Add(entrada);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Sistema, quando, TipoConteudoMensagem.Texto,
            EscalarConversaUseCase.PrefixoMotivo + GuardaRespostaAgente.MotivoEventoOuEncomenda));
        _conversa.Escalar(quando, GuardaRespostaAgente.MotivoEventoOuEncomenda);

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        NotasGravadas().Should().BeEmpty();
    }

    // #3728: a escalada veio do próprio modelo (escalar_para_dona com motivo livre); o pedido do histórico é evento.
    [Fact]
    public async Task Retomada_EventoEscaladoPeloModeloFicaComAEquipeMesmoComPrazoVencido()
    {
        _historico.Clear();
        var quando = Agora - AlemDoPrazo;
        var entrada = Mensagem.Entrada(_empresaId, _conversa.Id, quando.AddSeconds(-5), TipoConteudoMensagem.Texto,
            "quero 30 marmitas pra sexta", "wamid.in13");
        entrada.MarcarProcessada(quando);
        _historico.Add(entrada);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Sistema, quando, TipoConteudoMensagem.Texto,
            EscalarConversaUseCase.PrefixoMotivo + "cliente quer encomenda de 30 marmitas"));
        _conversa.Escalar(quando, "cliente quer encomenda de 30 marmitas");

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        NotasGravadas().Should().BeEmpty();
    }

    // #3728: a guarda escalou o evento, e a nova mensagem do cliente ("ok, aguardo") não pode devolver a conversa ao robô.
    [Fact]
    public async Task Retomada_EscaladaDaGuardaSeguidaDeOkAguardoFicaComAEquipeENaoReenviaEncaminhamento()
    {
        _historico.Clear();
        var quando = Agora - TimeSpan.FromMinutes(3);
        var pedido = Mensagem.Entrada(_empresaId, _conversa.Id, quando.AddSeconds(-5), TipoConteudoMensagem.Texto,
            "Orçamento pra evento de 50 pessoas", "wamid.in14");
        pedido.MarcarProcessada(quando);
        _historico.Add(pedido);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Sistema, quando, TipoConteudoMensagem.Texto,
            EscalarConversaUseCase.PrefixoMotivo + GuardaRespostaAgente.MotivoEventoOuEncomenda));
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, quando, TipoConteudoMensagem.Texto,
            Encaminhamento, "wamid.out14"));
        _conversa.Escalar(quando, GuardaRespostaAgente.MotivoEventoOuEncomenda);
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, quando.AddSeconds(10), TipoConteudoMensagem.Texto,
            "ok, aguardo", "wamid.in15"));

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Encaminhamento, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        NotasGravadas().Should().BeEmpty();
    }

    // #3728: a nota que FinalizacaoDoTurno grava ao barrar a resposta ("resposta do agente barrada (...)") também prende a conversa.
    [Fact]
    public async Task Retomada_NotaDaBarragemNoFormatoDoFechamentoFicaComAEquipe()
    {
        _historico.Clear();
        var quando = Agora - AlemDoPrazo;
        var entrada = Mensagem.Entrada(_empresaId, _conversa.Id, quando.AddSeconds(-5), TipoConteudoMensagem.Texto,
            "Orçamento pra evento de 50 pessoas", "wamid.in16");
        entrada.MarcarProcessada(quando);
        _historico.Add(entrada);
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Sistema, quando, TipoConteudoMensagem.Texto,
            EscalarConversaUseCase.PrefixoMotivo
            + $"resposta do agente barrada ({GuardaRespostaAgente.MotivoEventoOuEncomenda}); precisa de conferência humana"));
        _conversa.Escalar(quando, GuardaRespostaAgente.MotivoEventoOuEncomenda);

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        await _llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        NotasGravadas().Should().BeEmpty();
    }

    [Fact]
    public async Task Retomada_PrazoZeroDesliga()
    {
        EscaladaPeloRoboHa(TimeSpan.FromHours(1));

        var resultado = await Retomar(segundos: 0);

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
    }

    [Fact]
    public async Task SemRetomada_ConversaComAEquipeContinuaSemResposta()
    {
        EscaladaPeloRoboHa(AlemDoPrazo);

        var resultado = await CriarServicoComRetomada().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado, "só a varredura da retomada devolve a conversa");
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
    }

    [Fact]
    public async Task Retomada_ClienteSoReagiuDepoisDaRespostaDaEquipe_NaoRetoma()
    {
        ClienteEscreveuComAEquipeHa(TimeSpan.FromMinutes(5));
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Atendente, Agora.AddMinutes(-4),
            TipoConteudoMensagem.Texto, "Sai às 18h.", "wamid.out12"));
        // Reação, figurinha, vídeo sem legenda e mensagem sem suporte chegam como Outro: o fluxo normal não as leva ao robô.
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - AlemDoPrazo, TipoConteudoMensagem.Outro, null, "wamid.in12"));

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _requisicoes.Should().BeEmpty();
    }

    [Fact]
    public async Task Retomada_SoFigurinhaNaConversa_NaoRetoma()
    {
        _historico.Clear();
        _conversa.Assumir(Agora.AddMinutes(-10), Guid.NewGuid());
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - AlemDoPrazo, TipoConteudoMensagem.Outro, null, "wamid.in13"));

        (await Retomar()).Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
    }

    [Fact]
    public async Task Retomada_ClienteSoTocouBotaoDeAcaoDepoisDaRespostaDaEquipe_NaoRetoma()
    {
        ClienteEscreveuComAEquipeHa(TimeSpan.FromMinutes(5));
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Atendente, Agora.AddMinutes(-4),
            TipoConteudoMensagem.Texto, "Sai às 18h.", "wamid.out14"));
        // Botão "acao:" é resolvido sem o robô no fluxo normal: o toque não é pergunta esperando resposta.
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - AlemDoPrazo, TipoConteudoMensagem.Botao,
            "Avaliar", "wamid.in14", "acao:avaliar:5"));

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _requisicoes.Should().BeEmpty();
    }

    [Fact]
    public async Task Retomada_ClienteRespondeuPorBotaoComum_Retoma()
    {
        _historico.Clear();
        _conversa.Assumir(Agora.AddMinutes(-10), Guid.NewGuid());
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - AlemDoPrazo, TipoConteudoMensagem.Botao,
            "Quero falar do pedido", "wamid.in15", "menu:pedido"));

        (await Retomar()).Should().NotBe(ResultadoTurnoAgente.Ignorado);
    }

    [Fact]
    public async Task Retomada_AtendenteAcabouDeAssumir_OPrazoComecaAli()
    {
        ClienteEscreveuComAEquipeHa(AlemDoPrazo);
        var atendente = Guid.NewGuid();
        _conversa.Assumir(Agora.AddSeconds(-5), atendente);

        (await Retomar()).Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.AssumidaPorUsuarioId.Should().Be(atendente);
        _requisicoes.Should().BeEmpty();
    }

    [Fact]
    public async Task Retomada_ConversaAcabouDeSerTransferida_OPrazoComecaAli()
    {
        ClienteEscreveuComAEquipeHa(AlemDoPrazo);
        var destino = Guid.NewGuid();
        _conversa.Transferir(destino, Agora.AddSeconds(-5));

        (await Retomar()).Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.AssumidaPorUsuarioId.Should().Be(destino);
    }

    [Fact]
    public async Task Retomada_EquipeRespondeEnquantoOTurnoDecide_NaoRetomaNemResponde()
    {
        var entrada = ClienteEscreveuComAEquipeHa(AlemDoPrazo);
        // Cada leitura devolve uma foto do histórico: só quem relê depois do lock enxerga a resposta da atendente,
        // que entra no banco depois da primeira leitura do turno.
        _conversaRepository.ObterComMensagensAsync(_empresaId, _conversa.Id, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ConversaComMensagens(_conversa, _historico.ToList()));
        var respondeu = false;
        _conversaRepository.When(r => r.ObterPorIdComLockAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>()))
            .Do(_ =>
            {
                if (respondeu) return;
                respondeu = true;
                _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Atendente, Agora,
                    TipoConteudoMensagem.Texto, "Oi, já te respondo.", "wamid.out11"));
            });

        var resultado = await Retomar();

        resultado.Should().Be(ResultadoTurnoAgente.Ignorado);
        _conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _conversa.RetomadaPorTempoDecidida(entrada.Id).Should().BeFalse();
        _requisicoes.Should().BeEmpty();
        NotasGravadas().Should().BeEmpty();
    }

    [Fact]
    public async Task Retomada_FalhaAoGravar_DescartaOQueFicouPendente()
    {
        ClienteEscreveuComAEquipeHa(AlemDoPrazo);
        var servico = CriarServicoComRetomada();
        // A falha vem no commit, com a retomada já aplicada na entidade rastreada.
        var situacaoNoCommit = (SituacaoConversa?)null;
        _unitOfWork.CommitAsync().Returns<Task<int>>(_ =>
        {
            situacaoNoCommit = _conversa.Situacao;
            throw new InvalidOperationException("banco fora");
        });

        var acao = () => servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora, retomada: true);

        await acao.Should().ThrowAsync<InvalidOperationException>();
        situacaoNoCommit.Should().Be(SituacaoConversa.Automatica, "a retomada estava pendente quando o banco falhou");
        _unitOfWork.Received().DescartarAlteracoesPendentes();
        _requisicoes.Should().BeEmpty();
    }

    /// <summary>
    /// #3111: a conversa foi para a equipe por frete a combinar, a equipe combinou o frete (nota e aviso automático no
    /// dossiê), o motivo ficou velho e o cliente voltou só com uma saudação.
    /// </summary>
    private void FreteCombinadoPelaEquipeESaudacaoHa(TimeSpan espera)
    {
        var combinou = Agora.AddHours(-3);
        _historico.Clear();
        _conversa.Escalar(combinou.AddMinutes(-5), "Entrega e frete a combinar. Confira o endereço e a seleção da comanda.");
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Sistema, combinou, TipoConteudoMensagem.Texto,
            "Frete de R$ 8,00 combinado pela atendente. O cliente precisa conferir e confirmar o total na comanda."));
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Sistema, combinou, TipoConteudoMensagem.Texto,
            "O frete combinado é R$ 8,00. Confira e confirme o total na comanda para enviar o pedido.", "wamid.out20"));
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora - espera, TipoConteudoMensagem.Texto, "boa noite", "wamid.in20"));
    }

    [Fact]
    public async Task Retomada_FreteACombinarESaudacao_OrientaANaoAfirmarFrete()
    {
        FreteCombinadoPelaEquipeESaudacaoHa(AlemDoPrazo);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Boa noite! Em que posso ajudar?"));

        var resultado = await Retomar();

        resultado.Should().Be(new ResultadoTurnoAgente(ChamouLlm: true, Respondeu: true, Escalou: false));
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
        var volatil = _requisicoes.Should().ContainSingle().Subject.SystemVolatil!;
        var marca = volatil.IndexOf(RetomadaDoAssistente.MarcaNoPrompt, StringComparison.Ordinal);
        volatil[..marca].Should().Contain("R$ 8,00", "o dossiê do incidente leva o frete combinado ao modelo");
        var orientacao = volatil[marca..];
        orientacao.Should().Contain("Sem uma ferramenta deste turno mostrar, não afirme nada como combinado ou acertado sobre frete")
            .And.Contain("Se for só um cumprimento", "a frase sobre a equipe fica para a mensagem com pedido")
            .And.Contain("mensagens automáticas", "o frete combinado do dossiê não se repete ao cliente")
            .And.Contain("pergunte em que pode ajudar", "saudação não reabre o assunto que estava com a equipe");
    }

    [Fact]
    public async Task Retomada_ModeloAfirmaFreteCombinadoSemFerramenta_GuardaContinuaBarrando()
    {
        FreteCombinadoPelaEquipeESaudacaoHa(AlemDoPrazo);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(Texto("Boa noite! O frete combinado é R$ 8,00, é só confirmar na comanda."));

        var resultado = await Retomar();

        resultado.Escalou.Should().BeTrue();
        await _escalador.Received(1).AvisarOuPararAsync(_empresaId, _conversa,
            Arg.Is<string>(m => m.Contains("afirma frete combinado")), Agora, Arg.Any<CancellationToken>(), Arg.Any<string?>());
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Arg.Is<string>(t => t.Contains("R$ 8,00")), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }
}
