using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Pdf;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.Services.Notifications.Anexos;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// S67 (#2534): cada turno que chama o modelo grava um <see cref="TurnoAgente"/> com os números que o cliente LLM
/// devolveu, as ferramentas pedidas, o desfecho e os ids das mensagens. Portão silencioso (janela, situação) não grava.
/// </summary>
public partial class AgenteAtendimentoServiceTests
{
    private const string ModeloRespondido = "claude-sonnet-5-20261101";

    private readonly ITurnoAgenteRepository _turnos = Substitute.For<ITurnoAgenteRepository>();

    private TurnoAgente TurnoGravado() =>
        _turnos.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ITurnoAgenteRepository.AddAsync))
            .Select(c => (TurnoAgente)c.GetArguments()[0]!)
            .Should().ContainSingle().Subject;

    private List<Mensagem> CapturarSaidas()
    {
        var saidas = new List<Mensagem>();
        _conversaRepository.When(r => r.AddMensagemAsync(Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Agente), Arg.Any<CancellationToken>()))
            .Do(c => saidas.Add(c.Arg<Mensagem>()));
        return saidas;
    }

    [Fact]
    public async Task TurnoRespondidoGravaTokensModeloFerramentasEIds()
    {
        VerificarConsulta("Seu pedido fica pronto por volta das 15h40.");
        var saidas = CapturarSaidas();
        // #3365 (D2): o custo vem de cada chamada (quem a registra em chamada_ia o calcula); o turno só soma. Os valores
        // não saem de nenhuma tabela, para provar que o serviço não recalcula.
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("consultar_pedido") with { TokensCacheLido = 500, Modelo = ModeloRespondido, CustoUsd = 0.5m },
            Texto("Seu pedido fica pronto por volta das 15h40.") with { Modelo = ModeloRespondido, CustoUsd = 0.25m });

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var turno = TurnoGravado();
        turno.EmpresaId.Should().Be(_empresaId);
        turno.ConversaId.Should().Be(_conversa.Id);
        turno.MensagemClienteId.Should().Be(_historico[0].Id);
        turno.MensagemRespostaId.Should().Be(saidas.Should().ContainSingle().Subject.Id);
        turno.Modelo.Should().Be(ModeloRespondido);
        turno.TokensEntrada.Should().Be(180);
        turno.TokensSaida.Should().Be(30);
        turno.TokensCacheLido.Should().Be(500);
        turno.Passos.Should().Be(2);
        turno.Ferramentas.Should().Equal(new FerramentaDoTurno("consultar_pedido", true));
        turno.Desfecho.Should().Be(DesfechoTurnoAgente.Respondeu);
        turno.CustoEstimado.Should().Be(0.75m, "é a soma do custo das duas chamadas, sem tabela de preço no turno");
        turno.DuracaoMs.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task ChamadaSemCustoDeixaOCustoDoTurnoGravadoNulo()
    {
        // #3365 (D2): sem custo vindo da chamada (modelo sem preço ou cliente sem registro), o turno fica sem custo e o painel
        // o conta como "fora da conta"; o serviço não tem mais tabela de preço para recalcular.
        VerificarConsulta("Seu pedido fica pronto por volta das 15h40.");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("consultar_pedido") with { Modelo = ModeloRespondido, CustoUsd = 0.5m },
            Texto("Seu pedido fica pronto por volta das 15h40.") with { Modelo = ModeloRespondido });

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        TurnoGravado().CustoEstimado.Should().BeNull("uma das duas chamadas veio sem custo");
    }

    [Fact]
    public async Task TodaChamadaDoTurnoLevaOIdDoTurnoGravado()
    {
        // #3287 (R5): o id nasce antes das chamadas e é o mesmo do TurnoAgente, para ligar chamada_ia ao turno.
        var requisicoes = new List<RequisicaoLlm>();
        _llm.EnviarAsync(Arg.Do<RequisicaoLlm>(requisicoes.Add), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("consultar_pedido"), Texto("Seu pedido fica pronto por volta das 15h40."));
        VerificarConsulta("Seu pedido fica pronto por volta das 15h40.");

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var turno = TurnoGravado();
        requisicoes.Should().HaveCount(2).And.OnlyContain(r => r.TurnoAgenteId == turno.Id);
    }

    [Fact]
    public async Task ChamadaQueFalhaTambemLevaOIdDoTurnoGravadoComErro()
    {
        var requisicoes = new List<RequisicaoLlm>();
        _llm.EnviarAsync(Arg.Do<RequisicaoLlm>(requisicoes.Add), Arg.Any<CancellationToken>())
            .Returns<RespostaLlm>(_ => throw new HttpRequestException("fora do ar"));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var turno = TurnoGravado();
        turno.Desfecho.Should().Be(DesfechoTurnoAgente.Erro);
        requisicoes.Should().NotBeEmpty().And.OnlyContain(r => r.TurnoAgenteId == turno.Id);
    }

    [Fact]
    public async Task FalhaDoLlmGravaTurnoComErro()
    {
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns<RespostaLlm>(_ => throw new HttpRequestException("fora do ar"));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var turno = TurnoGravado();
        turno.Desfecho.Should().Be(DesfechoTurnoAgente.Erro);
        turno.Passos.Should().Be(0);
        turno.TotalTokens.Should().Be(0);
        turno.Modelo.Should().Be("desconhecido");
        turno.CustoEstimado.Should().BeNull("modelo sem preço dá custo nulo");
    }

    [Fact]
    public async Task RespostaBarradaGravaTurnoQueEscalou()
    {
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Seu estorno já caiu na conta."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var turno = TurnoGravado();
        turno.Desfecho.Should().Be(DesfechoTurnoAgente.Escalou);
        turno.Passos.Should().Be(1);
        turno.Ferramentas.Should().BeEmpty();
    }

    [Fact]
    public async Task PromessaComONomeDaDonaDaLojaEBarradaNoTurno()
    {
        // #3278 (R4): a guarda conhece o nome configurado da dona; loja que não é a Casa da Baba também escala.
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        configuracao.Ativo = true;
        configuracao.DefinirAssistente("Fulana", null, null, null, null);
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(configuracao);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(Texto("A Fulana vai combinar com você a entrega e o frete."));

        var resultado = await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, Arg.Is<string>(t => t.Contains("Fulana vai combinar")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        TurnoGravado().Motivo.Should().Be("guarda:promete_encaminhar");
    }

    [Fact]
    public async Task FerramentaQueFalhaFicaMarcadaSemOk()
    {
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("inexistente"), Texto("Texto livre ignorado."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        TurnoGravado().Ferramentas.Should().Equal(new FerramentaDoTurno("inexistente", false));
    }

    [Fact]
    public async Task ConversaCorrigidaDuranteOTurnoGravaInterrompido()
    {
        var aguardando = new TaskCompletionSource<RespostaLlm>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chamou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(_ => { chamou.SetResult(); return aguardando.Task; });
        var turno = CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        await chamou.Task;
        _conversa.VincularCliente(Guid.NewGuid());
        aguardando.SetResult(Texto("Resposta da pessoa anterior."));
        await turno;

        var gravado = TurnoGravado();
        gravado.Desfecho.Should().Be(DesfechoTurnoAgente.Interrompido);
        gravado.MensagemRespostaId.Should().BeNull();
    }

    [Fact]
    public async Task PortaoSilenciosoNaoGravaTurno()
    {
        // #3175: os portoes que escalam gravam turno (motivo portao:*); a janela de 24 h barra calada e nao grava.
        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora.AddHours(25));

        await _turnos.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    // #3449 (fatia 2): o pedido que o código montou sai com o resumo, mesmo que o modelo não chame enviar_resumo_pedido.
    [Fact]
    public async Task PedidoCriadoNoTurnoSaiComOResumoAntesDoTextoDoModelo()
    {
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("criar_pedido"), Texto("Confira o resumo que te mandei."));

        await CriarServicoComResumo(Ferramenta("criar_pedido", ci => CriadoCom(ci, pedido))).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        var legenda = ResumoPedidoAtendimento.Legenda(pedido.Id);
        Received.InOrder(() =>
        {
            _cloudClient.EnviarImagemAsync(WaId, Arg.Any<string>(), legenda, Arg.Any<CancellationToken>());
            _cloudClient.EnviarTextoAsync(WaId, "Confira o resumo que te mandei.", Arg.Any<string?>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task PedidoQueJaTeveResumoNaConversaNaoDuplica()
    {
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        var jaEnviado = Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora, TipoConteudoMensagem.Imagem,
            ResumoPedidoAtendimento.Legenda(pedido.Id), "wamid.resumo.antes");
        _conversaRepository.ListarMensagensDepoisAsync(_empresaId, _conversa.Id, null, 500, Arg.Any<CancellationToken>())
            .Returns(new List<Mensagem> { jaEnviado });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("criar_pedido"), Texto("Confira o resumo que te mandei."));

        await CriarServicoComResumo(Ferramenta("criar_pedido", ci => CriadoCom(ci, pedido))).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarImagemAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task CriarPedidoQueFalhouNaoManda()
    {
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("criar_pedido"), Texto("Não consegui montar o pedido."));

        await CriarServicoComResumo(Ferramenta("criar_pedido", _ => """{"erro":"itens_invalidos"}""")).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarImagemAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task PedidoCriadoEEscaladoNoMesmoTurnoNaoManda()
    {
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        _escalador.When(e => e.EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>()))
            .Do(_ => _conversa.Escalar(Agora, "quer falar com a dona"));
        var entrada = JsonSerializer.SerializeToElement(new { motivo = "quer falar com a dona", categoria = "reclamacao" });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("criar_pedido"),
            new RespostaLlm(RespostaLlm.StopToolUse, [new BlocoUsoFerramentaLlm("esc", "escalar_para_dona", entrada)], 1, 1));

        await CriarServicoComResumo(Ferramenta("criar_pedido", ci => CriadoCom(ci, pedido)), new EscalarParaDonaFerramenta(_escalador))
            .ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarImagemAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task EnvioDoResumoQueFalhaBarraOTextoQueDizQueMandou()
    {
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        var saidas = CapturarSaidas();
        var servico = CriarServicoComResumo(Ferramenta("criar_pedido", ci => CriadoCom(ci, pedido)));
        _cloudClient.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("WhatsApp fora do ar"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("criar_pedido"), Texto("Confira o resumo que te mandei."));

        await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, "Confira o resumo que te mandei.", Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.Received(1).AvisarOuPararAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>(), Arg.Any<string?>());
        saidas.Should().NotContain(m => m.TipoConteudo == TipoConteudoMensagem.Imagem);
        TurnoGravado().Desfecho.Should().Be(DesfechoTurnoAgente.Escalou);
    }

    [Fact]
    public async Task PedidoCriadoNoChatDoSiteSaiComOResumoComoTexto()
    {
        var conversa = Conversa.Abrir(_empresaId, "sessao-resumo", Agora.AddMinutes(-1), "Visitante", canal: CanalConversa.ChatSite);
        conversa.RegistrarEntrada(Agora.AddMinutes(-1));
        var entradaSite = Mensagem.Entrada(_empresaId, conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto,
            "quero uma lasanha", "chatsite:in-resumo");
        _conversaRepository.ObterComMensagensAsync(_empresaId, conversa.Id, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new ConversaComMensagens(conversa, [entradaSite]));
        _conversaRepository.ObterSituacaoAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(SituacaoConversa.Automatica);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("criar_pedido"), Texto("Confira o resumo acima."));

        await CriarServicoComResumo(Ferramenta("criar_pedido", ci => CriadoCom(ci, pedido))).ProcessarTurnoAsync(_empresaId, conversa.Id, Agora);

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarImagemAsync(default!, default!, default, default);
        await _conversaRepository.Received().AddMensagemAsync(Arg.Is<Mensagem>(m =>
            m.Autor == AutorMensagem.Agente && ResumoPedidoAtendimento.EhResumo(m.Texto, pedido.Id)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ErroNoEnvioDoResumoNaoDerrubaOTurno()
    {
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).ThrowsAsync(new InvalidOperationException("banco fora"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("criar_pedido"), Texto("Confira o resumo que te mandei."));

        var resultado = await CriarServicoComResumo(Ferramenta("criar_pedido", ci => CriadoCom(ci, pedido)))
            .ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        TurnoGravado().Desfecho.Should().NotBe(DesfechoTurnoAgente.Interrompido);
        await _unitOfWork.Received().CommitAsync();
    }

    [Fact]
    public async Task ResumoSaiAntesDoTextoNaOrdemDoHistorico()
    {
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        var saidas = CapturarSaidas();
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("criar_pedido"), Texto("Confira o resumo acima."));

        await CriarServicoComResumo(Ferramenta("criar_pedido", ci => CriadoCom(ci, pedido))).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        // O repositório ordena o histórico por EnviadaEm: o resumo tem de vir estritamente antes do texto, sem empate.
        var historico = saidas.OrderBy(m => m.EnviadaEm).ToList();
        historico.Should().HaveCount(2);
        historico[0].TipoConteudo.Should().Be(TipoConteudoMensagem.Imagem);
        historico[1].Texto.Should().Be("Confira o resumo acima.");
        historico[0].EnviadaEm.Should().BeBefore(historico[1].EnviadaEm);
    }

    [Fact]
    public async Task ErroAoGravarOResumoJaEnviadoNaoInterrompeOTurno()
    {
        _situacaoNoBanco = SituacaoConversa.Automatica;
        var pedido = PedidoDeTeste();
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        _conversaRepository.AddMensagemAsync(Arg.Is<Mensagem>(m => m.TipoConteudo == TipoConteudoMensagem.Imagem), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("banco fora depois do envio"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(UsoFerramenta("criar_pedido"), Texto("Confira o resumo que te mandei."));

        var resultado = await CriarServicoComResumo(Ferramenta("criar_pedido", ci => CriadoCom(ci, pedido)))
            .ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        TurnoGravado().Desfecho.Should().NotBe(DesfechoTurnoAgente.Interrompido);
        await _unitOfWork.Received().CommitAsync();
    }

    private static string CriadoCom(NSubstitute.Core.CallInfo ci, Pedido pedido)
    {
        ci.Arg<ContextoTurnoAgente>().RegistrarPedidoCriado(pedido.Id);
        return $$"""{"pedido_id":"{{pedido.Id}}"}""";
    }

    private AgenteAtendimentoService CriarServicoComResumo(params IFerramentaAgente[] ferramentas) => new(
        _llm, _conversaRepository, _configuracaoRepository, _clienteRepository,
        [_consultarPedido, .. ferramentas], _escalador, _cloudClient, _unitOfWork,
        new ObterDossieClienteUseCase(_clienteRepository, _crm, _historicoPedidos, _domicilio, _conversaRepository),
        _caderno, NullLogger<AgenteAtendimentoService>.Instance, _turnos,
        Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions()),
        _pedidos, envioResumo: CriarEnvioResumo());

    private EnvioResumoPedido CriarEnvioResumo()
    {
        var storefronts = Substitute.For<IStorefrontRepository>();
        storefronts.GetByEmpresaAsync(_empresaId, Arg.Any<CancellationToken>())
            .Returns(StorefrontEntity.Criar(_empresaId, "loja", "Casa da Massa", 0m));
        var renderizador = Substitute.For<IRenderizadorResumoPedido>();
        renderizador.RenderizarAsync(Arg.Any<ResumoPedidoDto>(), Arg.Any<CancellationToken>())
            .Returns(new AnexoGerado([1, 2, 3], "image/png", "png"));
        var armazenamento = Substitute.For<IFileStorage>();
        armazenamento.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StoredFileResult("k", "https://loja.exemplo/files/resumo.png", "image/png", 3));
        _cloudClient.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.resumo"));
        var configuracao = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["App:BaseUrl"] = "https://loja.exemplo" }).Build();
        return new EnvioResumoPedido(_pedidos, storefronts, _conversaRepository, _cloudClient, configuracao, renderizador, armazenamento);
    }

    private Pedido PedidoDeTeste()
    {
        var pedido = Pedido.Criar(_empresaId, origem: "whatsapp");
        pedido.Status = StatusPedidoMapper.AguardandoPagamento;
        pedido.EnderecoEntrega = "Rua das Flores, 10";
        var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Lasanha", Quantidade = 2, PrecoUnitario = 30m };
        item.RecalcularSubtotal();
        pedido.Itens.Add(item);
        pedido.RecalcularTotal();
        return pedido;
    }
}
