using EasyStock.Api.UnitTests.Helpers;
using EasyStock.Api.Controllers;
using EasyStock.Api.Http;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.UseCases.AdicionarClienteEndereco;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.ClienteDaConversa;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Application.UseCases.Atendimento.Reenvio;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Application.UseCases.GerenciarUploads;
using EasyStock.Application.UseCases.Storefront.Frete;
using ClienteEntity = EasyStock.Domain.Entities.Cliente;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Enums.Atendimento;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>
/// Handoff pelo console (S07). Use cases reais sobre um repositório em memória; o canal é substituto
/// (nenhuma chamada à Meta).
/// </summary>
public partial class AtendimentoConversasControllerTests
{
    private const string WaId = "5511999998888";

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly Guid _usuarioId = Guid.NewGuid();
    private readonly ConversaRepositoryEmMemoria _repositorio = new();
    private readonly ICanalMensageria _canal = Substitute.For<ICanalMensageria, ICanalComAudio>();
    // #1792: envio, reenvio e ações do console rodam em transação; o dublê executa o bloco.
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>()
        .SetupExecuteInTransactionSemRetry<MensagemAtendimentoResult>()
        .SetupExecuteInTransactionSemRetry<ConversaSituacaoResult>()
        .SetupExecuteInTransactionSemRetry<ClienteDaConversaResult>();
    private readonly ICurrentUserAccessor _currentUser = Substitute.For<ICurrentUserAccessor>();
    private readonly IAtendenteRepository _atendentes = Substitute.For<IAtendenteRepository>();
    private readonly ILinkCardapioConversaRepository _links = Substitute.For<ILinkCardapioConversaRepository>();
    private readonly IFileStorage _fileStorage = Substitute.For<IFileStorage>();
    private readonly IImageProcessor _imageProcessor = Substitute.For<IImageProcessor>();
    private readonly IStorefrontRepository _storefronts = Substitute.For<IStorefrontRepository>();
    private readonly ICardapioItemRepository _cardapioItens = Substitute.For<ICardapioItemRepository>();
    private readonly EnviarMensagemConsoleUseCase _enviarUseCase;
    private readonly AtendimentoConversasController _controller;

    internal static LinkCardapioConversaService LinkCardapio(ILinkCardapioConversaRepository links) =>
        new(links, new SaudacaoAtendimento(Substitute.For<IStorefrontRepository>(),
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()));

    public AtendimentoConversasControllerTests()
    {
        _currentUser.EmpresaId.Returns(_empresaId);
        _currentUser.UsuarioId.Returns(_usuarioId);
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(true);
        _canal.Canal.Returns(CanalConversa.WhatsApp);
        _canal.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.dona1");
        // #1786: reenviar e encerrar rodam numa transação com trava; o corpo precisa executar.
        _unitOfWork.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<MensagemAtendimentoResult>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<CancellationToken, Task<MensagemAtendimentoResult>>>()(c.Arg<CancellationToken>()));
        _unitOfWork.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<ConversaSituacaoResult>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<CancellationToken, Task<ConversaSituacaoResult>>>()(c.Arg<CancellationToken>()));

        var resolvedor = new ResolvedorCanal([_canal]);
        var uploads = new GerenciarUploadsUseCase(
            _fileStorage, _imageProcessor, Substitute.For<IProdutoRepository>(),
            Substitute.For<IUsuarioRepository>(), Substitute.For<ILojaRepository>(), _storefronts,
            _cardapioItens, _unitOfWork);
        _enviarUseCase = new EnviarMensagemConsoleUseCase(_repositorio, resolvedor, uploads, _unitOfWork);

        _controller = new AtendimentoConversasController(
            new ListarConversasAtendimentoUseCase(_repositorio, ConfiguracoesPadrao(), Microsoft.Extensions.Options.Options.Create(new EasyStock.Application.Services.Notifications.PrazosOptions())),
            new ListarMensagensConversaUseCase(_repositorio),
            _enviarUseCase,
            new ReenviarMensagemUseCase(_repositorio, ConfiguracoesPadrao(), resolvedor,
                new ReservaSmsAtendimento(resolvedor, ReservaSmsOpcoes.Desligada, NullLogger<ReservaSmsAtendimento>.Instance),
                _unitOfWork, TimeProvider.System, Substitute.For<EasyStock.Application.Ports.Output.Atendimento.ICatalogoModelosAtendimento>()),
            new ListarNaoEntreguesUseCase(_repositorio),
            new GerenciarConversaAtendimentoUseCase(_repositorio, _unitOfWork),
            new TransferirConversaUseCase(_repositorio, _atendentes, _unitOfWork),
            new ObterDossieClienteUseCase(
                Substitute.For<IClienteRepository>(), Substitute.For<IClienteCrmRepository>(),
                Substitute.For<IHistoricoPedidosClienteQueries>(), Substitute.For<IDomicilioQueries>(), _repositorio),
            new GerarLinkCardapioConversaUseCase(_repositorio, LinkCardapio(_links), _unitOfWork, TimeProvider.System),
            _currentUser);
    }

    private Conversa ConversaComClienteAgora(DateTime? ultimaEntrada = null)
    {
        var entrada = ultimaEntrada ?? DateTime.UtcNow.AddMinutes(-5);
        var conversa = Conversa.Abrir(_empresaId, WaId, entrada.AddMinutes(-1), "Maria");
        conversa.RegistrarEntrada(entrada);
        _repositorio.Conversas.Add(conversa);
        _repositorio.Mensagens.Add(Mensagem.Entrada(_empresaId, conversa.Id, entrada, TipoConteudoMensagem.Texto, "oi", "wamid.in1"));
        return conversa;
    }

    private static IConfiguracaoAtendimentoRepository ConfiguracoesPadrao()
    {
        var configuracoes = Substitute.For<IConfiguracaoAtendimentoRepository>();
        configuracoes.GetOrDefaultAsync(Arg.Any<Guid>()).Returns(c => ConfiguracaoAtendimento.CriarPadrao(c.Arg<Guid>()));
        configuracoes.GetByEmpresaIdAsync(Arg.Any<Guid>()).Returns(c => ConfiguracaoAtendimento.CriarPadrao(c.Arg<Guid>()));
        return configuracoes;
    }

    [Fact]
    public async Task ChaveDoEnvioVemDoHeaderEPermanenceNoPostENaListagem()
    {
        var conversa = ConversaComClienteAgora();
        var chave = new string('a', 120);
        _controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        _controller.Request.Headers["Idempotency-Key"] = chave;
        var enviada = Dados<MensagemAtendimentoResult>(await _controller.EnviarMensagem(conversa.Id, new("Oi")));
        enviada.ChaveEnvio.Should().Be(chave);
        var listadas = Dados<IReadOnlyList<MensagemAtendimentoResult>>(await _controller.ListarMensagens(conversa.Id, null));
        listadas.Should().ContainSingle(m => m.Id == enviada.Id && m.ChaveEnvio == chave);
        _repositorio.Mensagens.Single(m => m.Id == enviada.Id).ChaveEnvio.Should().Be(chave);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(121)]
    public async Task ChaveDoEnvioInvalidaNaoChamaCanal(int tamanho)
    {
        var conversa = ConversaComClienteAgora();
        var enviar = () => _enviarUseCase.EnviarTextoAsync(new(_empresaId, _usuarioId, conversa.Id, "Oi",
            ChaveEnvio: new string('a', tamanho)));
        await enviar.Should().ThrowAsync<EasyStock.Domain.Exceptions.RegraDeDominioVioladaException>();
        await _canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    [Fact]
    public async Task EnviarMarcaAssumida()
    {
        var conversa = ConversaComClienteAgora();

        var result = await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("Oi Maria, é a Baba!"), default);

        result.Should().BeOfType<OkObjectResult>();
        Dados<MensagemAtendimentoResult>(result).ChaveEnvio.Should().BeNull();
        await _canal.Received(1).EnviarTextoAsync(WaId, "Oi Maria, é a Baba!", Arg.Any<CancellationToken>());
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        conversa.AssumidaPorUsuarioId.Should().Be(_usuarioId);
        _repositorio.Mensagens.Should().ContainSingle(m => m.Autor == AutorMensagem.Dona
            && m.Direcao == DirecaoMensagem.Saida && m.ExternoId == "wamid.dona1" && m.Status == StatusMensagem.Enviada);
        await _unitOfWork.Received(1).CommitAsync();

        // A mensagem seguinte do cliente não aciona o agente (RN-04).
        var agora = DateTime.UtcNow;
        conversa.RegistrarEntrada(agora);
        _repositorio.Mensagens.Add(Mensagem.Entrada(_empresaId, conversa.Id, agora, TipoConteudoMensagem.Texto, "e aí?", "wamid.in2"));
        var llm = Substitute.For<IAgenteLlmClient>();
        llm.Disponivel.Returns(true); llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        var agente = new AgenteAtendimentoService(
            llm, _repositorio, Substitute.For<IConfiguracaoAtendimentoRepository>(), Substitute.For<IClienteRepository>(),
            Array.Empty<IFerramentaAgente>(), Substitute.For<IEscaladorConversa>(), Substitute.For<IWhatsAppCloudClient>(),
            _unitOfWork,
            new ObterDossieClienteUseCase(
                Substitute.For<IClienteRepository>(), Substitute.For<IClienteCrmRepository>(),
                Substitute.For<IHistoricoPedidosClienteQueries>(), Substitute.For<IDomicilioQueries>(), _repositorio),
            Substitute.For<ICadernoRepository>(), NullLogger<AgenteAtendimentoService>.Instance,
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.Atendimento.ITurnoAgenteRepository>(),
            Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions()));

        var turno = await agente.ProcessarTurnoAsync(_empresaId, conversa.Id, agora);

        turno.ChamouLlm.Should().BeFalse();
        turno.Respondeu.Should().BeFalse();
        await llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
    }

    [Fact]
    public async Task ReenviarMensagemQueFalhou()
    {
        var conversa = ConversaComClienteAgora();
        var falhou = Mensagem.Saida(_empresaId, conversa.Id, AutorMensagem.Agente, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Temos ravioli!");
        falhou.RegistrarFalhaEnvio("Meta fora", TipoFalhaEnvio.Permanente, DateTime.UtcNow);
        _repositorio.Mensagens.Add(falhou);

        var result = await _controller.ReenviarMensagem(conversa.Id, falhou.Id, default);

        result.Should().BeOfType<OkObjectResult>();
        await _canal.Received(1).EnviarTextoAsync(WaId, "Temos ravioli!", Arg.Any<CancellationToken>());
        falhou.Status.Should().Be(StatusMensagem.Enviada);
        falhou.ExternoId.Should().Be("wamid.dona1");
    }

    // #1424: o balão do console mostra o selo "programada" da mensagem que o disparo mandou.
    [Fact]
    public async Task ListarMensagensExpoeProgramada()
    {
        var conversa = ConversaComClienteAgora();
        var programada = Mensagem.Saida(_empresaId, conversa.Id, AutorMensagem.Dona, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Bom dia!");
        programada.MarcarComoProgramada();
        _repositorio.Mensagens.Add(programada);

        var result = await _controller.ListarMensagens(conversa.Id, null, 20, default);

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        var dados = (IReadOnlyList<MensagemAtendimentoResult>)ok.Value!.GetType().GetProperty("Data")!.GetValue(ok.Value)!;
        dados.Should().ContainSingle(m => m.Id == programada.Id).Which.Programada.Should().BeTrue();
        dados.Should().ContainSingle(m => m.Texto == "oi").Which.Programada.Should().BeFalse();
    }

    [Fact]
    public async Task NaoEntreguesListaAMensagemQueFalhou()
    {
        var conversa = ConversaComClienteAgora();
        var falhou = Mensagem.Saida(_empresaId, conversa.Id, AutorMensagem.Agente, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Temos ravioli!");
        falhou.RegistrarFalhaEnvio("Meta fora", TipoFalhaEnvio.Permanente, DateTime.UtcNow);
        _repositorio.Mensagens.Add(falhou);

        var result = await _controller.NaoEntregues(null, default);

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        var dados = (IReadOnlyList<MensagemNaoEntregueResult>)ok.Value!.GetType().GetProperty("Data")!.GetValue(ok.Value)!;
        dados.Should().ContainSingle().Which.Mensagem.Id.Should().Be(falhou.Id);
    }

    [Fact]
    public async Task FalhaDoCanalGravaMensagemFalhouEDevolveIdParaReenviar()
    {
        var conversa = ConversaComClienteAgora();
        _canal.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<string>>(_ => throw new WhatsAppCloudException(131000, "(#131000) Something went wrong", ehPermanente: false), _ => Task.FromResult("wamid.dona1"));

        var result = await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("Temos nhoque!"), default);

        var erro = result.Should().BeOfType<ObjectResult>().Subject;
        erro.StatusCode.Should().Be(StatusCodes.Status502BadGateway);
        var gravada = _repositorio.Mensagens.Should().ContainSingle(m => m.Direcao == DirecaoMensagem.Saida).Subject;
        gravada.Status.Should().Be(StatusMensagem.Falhou);
        // #1765-11: grava o código estável em português; o texto em inglês da Meta fica só no log.
        gravada.Erro.Should().Be("Falha no canal (código Meta 131000).");
        gravada.Autor.Should().Be(AutorMensagem.Dona);
        gravada.ProximoReenvioEm.Should().NotBeNull("131000 é temporária");
        var corpo = erro.Value.Should().BeOfType<ApiErrorResponse>().Subject;
        corpo.Error.Code.Should().Be("CANAL_FALHOU");
        corpo.Error.Details.Should().BeOfType<MensagemAtendimentoResult>().Which.Id.Should().Be(gravada.Id);
        await _unitOfWork.Received(1).CommitAsync();

        var reenvio = await _controller.ReenviarMensagem(conversa.Id, gravada.Id, default);

        reenvio.Should().BeOfType<OkObjectResult>();
        gravada.Status.Should().Be(StatusMensagem.Enviada);
    }

    [Fact]
    public async Task TimeoutDoCanalDevolveODetalheDeEnvioIncerto()
    {
        // #1912: o console reconhece "envio incerto" no detalhe; o texto do timeout da Meta (#1901) caía em "Não foi enviada".
        var conversa = ConversaComClienteAgora();
        _canal.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<string>>(_ => throw new TimeoutException("A Meta não respondeu ao envio a tempo; a mensagem pode ter saído."));

        var result = await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("Temos nhoque!"), default);

        var corpo = result.Should().BeOfType<ObjectResult>().Subject.Value.Should().BeOfType<ApiErrorResponse>().Subject;
        var gravada = _repositorio.Mensagens.Should().ContainSingle(m => m.Direcao == DirecaoMensagem.Saida).Subject;
        corpo.Error.Detail.Should().Contain("Envio incerto").And.Contain(gravada.Erro);
        gravada.ProximoReenvioEm.Should().BeNull("incerta não reenvia sozinha");
    }

    [Fact]
    public async Task AbaFechadaDuranteOEnvioAindaGravaAMensagem()
    {
        // #1787: o POST à Meta já saiu quando a dona fecha a aba. Sem o registro, o agente seguiria respondendo.
        var conversa = ConversaComClienteAgora();
        using var request = new CancellationTokenSource();
        _canal.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var ct = ci.ArgAt<CancellationToken>(2);
                if (!ct.CanBeCanceled) return Task.FromResult("wamid.dona1");
                request.Cancel();
                return Task.FromCanceled<string>(ct);
            });

        await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("Já sai!"), request.Token);

        _repositorio.Mensagens.Should().ContainSingle(m => m.Direcao == DirecaoMensagem.Saida
            && m.ExternoId == "wamid.dona1" && m.Status == StatusMensagem.Enviada);
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
    }

    [Fact]
    public async Task ReenviarMensagemInexistente404()
    {
        var conversa = ConversaComClienteAgora();

        var result = await _controller.ReenviarMensagem(conversa.Id, Guid.NewGuid(), default);

        result.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task ForaDaJanela409()
    {
        var conversa = ConversaComClienteAgora(DateTime.UtcNow.AddHours(-25));

        var result = await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("Oi?"), default);

        var conflito = result.Should().BeOfType<ConflictObjectResult>().Subject;
        conflito.Value.Should().BeEquivalentTo(new { erro = "fora_da_janela_24h", sugestao = "template" });
        await _canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
        _repositorio.Mensagens.Should().NotContain(m => m.Direcao == DirecaoMensagem.Saida);
        conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Meta131047Devolve409SemGravar()
    {
        var conversa = ConversaComClienteAgora();
        _canal.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new WhatsAppCloudException(131047, "janela", ehPermanente: true));

        var result = await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("Oi?"), default);

        result.Should().BeOfType<ConflictObjectResult>()
            .Which.Value.Should().BeEquivalentTo(new { erro = "fora_da_janela_24h", sugestao = "template" });
        _repositorio.Mensagens.Should().NotContain(m => m.Direcao == DirecaoMensagem.Saida);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task LiberarVoltaAutomatica()
    {
        var conversa = ConversaComClienteAgora();
        conversa.Assumir(DateTime.UtcNow, _usuarioId);
        LogadoComo("Thati");

        var result = await _controller.LiberarAutomatico(conversa.Id, default);

        result.Should().BeOfType<OkObjectResult>();
        conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
        conversa.AssumidaPorUsuarioId.Should().BeNull();
        // #1474: a nota é lida pela dona no fio; leva o nome de quem liberou, nunca o id.
        _repositorio.Mensagens.Should().ContainSingle(m => m.Autor == AutorMensagem.Sistema
            && m.ExternoId == null && m.Texto!.Contains("Thati") && !m.Texto.Contains(_usuarioId.ToString()));
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task EncerrarPermiteNovaConversa()
    {
        var conversa = ConversaComClienteAgora();

        var result = await _controller.Encerrar(conversa.Id, default);

        result.Should().BeOfType<OkObjectResult>();
        conversa.Situacao.Should().Be(SituacaoConversa.Encerrada);
        conversa.EncerradaEm.Should().NotBeNull();
        await _unitOfWork.Received(1).CommitAsync();
        // Sem conversa aberta para o contato, a próxima mensagem abre outra Automatica (S05, webhook).
        (await _repositorio.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, WaId)).Should().BeNull();
    }

    [Fact]
    public async Task AssumirSemEnviarSuspendeAgente()
    {
        var conversa = ConversaComClienteAgora();

        var result = await _controller.Assumir(conversa.Id, default);

        result.Should().BeOfType<OkObjectResult>();
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        conversa.AssumidaPorUsuarioId.Should().Be(_usuarioId);
    }

    [Fact]
    public async Task MarcarLidaZeraNaoLidas()
    {
        var conversa = ConversaComClienteAgora();
        conversa.NaoLidas.Should().Be(1);

        var result = await _controller.MarcarLida(conversa.Id, default);

        result.Should().BeOfType<OkObjectResult>();
        conversa.NaoLidas.Should().Be(0);
    }

    [Fact]
    public async Task LiberarForaDeAreaGravaNoContexto()
    {
        var conversa = ConversaComClienteAgora();

        var result = await _controller.LiberarForaDeArea(conversa.Id, new LiberarForaDeAreaBody("cliente fiel"), default);

        result.Should().BeOfType<OkObjectResult>();
        ContextoConversaJson.Ler<bool>(conversa, ContextoConversaJson.ForaDeAreaLiberado).Should().BeTrue();
        ContextoConversaJson.Ler<string>(conversa, ContextoConversaJson.ForaDeAreaMotivo).Should().Be("cliente fiel");
        _repositorio.Mensagens.Should().ContainSingle(m => m.Autor == AutorMensagem.Sistema && m.Texto!.Contains("cliente fiel"));
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task ConversaDeOutraEmpresaDevolve404()
    {
        var outra = Conversa.Abrir(Guid.NewGuid(), WaId, DateTime.UtcNow, "Zé");
        _repositorio.Conversas.Add(outra);

        var result = await _controller.EnviarMensagem(outra.Id, new EnviarMensagemConsoleBody("oi"), default);

        result.Should().BeOfType<NotFoundObjectResult>();
        await _canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    [Fact]
    public async Task EnviarEmConversaEncerradaDevolve409()
    {
        var conversa = ConversaComClienteAgora();
        conversa.Encerrar(DateTime.UtcNow);

        var result = await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("oi"), default);

        result.Should().BeOfType<ConflictObjectResult>();
        await _canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    [Fact]
    public async Task ListarDevolveUltimaMensagem()
    {
        var conversa = ConversaComClienteAgora();

        var result = await _controller.Listar(null, "mar", null, 1, 20, default);

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        var data = (IReadOnlyList<ConversaResumoResult>)ok.Value!.GetType().GetProperty("Data")!.GetValue(ok.Value)!;
        data.Should().ContainSingle(c => c.Id == conversa.Id && c.UltimaMensagemTexto == "oi" && c.NaoLidas == 1);
    }

    [Fact]
    public async Task ListarDizSeOClienteAguardaRespostaEOSlaDaLoja()
    {
        var conversa = ConversaComClienteAgora();

        var data = Dados<IReadOnlyList<ConversaResumoResult>>(await _controller.Listar(null, "mar", null, 1, 20, default));

        var resumo = data.Should().ContainSingle(c => c.Id == conversa.Id).Subject;
        resumo.AguardaResposta.Should().BeTrue("o cliente falou por último");
        resumo.UltimaMensagemEntradaEm.Should().Be(conversa.UltimaMensagemEntradaEm);
        resumo.SlaRespostaMinutos.Should().Be(ConfiguracaoAtendimento.SlaRespostaPadraoMinutos);
    }

    // ── S41: atendentes e atribuição ──────────────────────────────────

    [Fact]
    public async Task DossieSemClienteNaoFalha()
    {
        var conversa = ConversaComClienteAgora();
        conversa.ClienteId.Should().BeNull("é um lead: a conversa não tem cliente vinculado");

        var dossie = Dados<DossieClienteDto>(await _controller.Dossie(conversa.Id, default));

        dossie.Cliente.Should().Be(new DossieClienteDados(null, "Maria", WaId, null, null, null));
        dossie.UltimosPedidos.Should().BeEmpty();
        dossie.Notas.Should().BeEmpty();
        dossie.Domicilio.Should().BeEmpty();
    }

    [Fact]
    public async Task DossieDeConversaInexistenteDevolve404()
    {
        var result = await _controller.Dossie(Guid.NewGuid(), default);
        result.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task LinkCardapioDevolveOLinkDaLojaComTokenDaConversa()
    {
        var conversa = ConversaComClienteAgora();

        var link = Dados<LinkCardapioConversaGerado>(await _controller.LinkCardapio(conversa.Id, default));

        // #1353: o mesmo link que o agente manda (S48), não a tela do console.
        link.Url.Should().StartWith($"{SaudacaoAtendimento.BaseUrlPadrao}/comanda.html?c=");
        await _links.Received(1).AddAsync(Arg.Is<LinkCardapioConversa>(l => l.ConversaId == conversa.Id), Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task LinkCardapioDeConversaDeOutraEmpresaDevolve404()
    {
        var result = await _controller.LinkCardapio(Guid.NewGuid(), default);

        result.Should().BeOfType<NotFoundObjectResult>();
        await _links.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    private static T Dados<T>(IActionResult result)
    {
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        return (T)ok.Value!.GetType().GetProperty("Data")!.GetValue(ok.Value)!;
    }

    private void LogadoComo(string nome) =>
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                    [new System.Security.Claims.Claim("sub", _usuarioId.ToString()), new System.Security.Claims.Claim("nome", nome)], "teste")),
            },
        };

    private void Atendente(Guid usuarioId, NivelAcesso nivel = NivelAcesso.Operador, params Permissao[] explicitas) =>
        _atendentes.ObterUsuarioAtivoAsync(_empresaId, usuarioId, Arg.Any<CancellationToken>())
            .Returns(new UsuarioDaEmpresa(usuarioId, "Bia", "bia@x.com", [new PerfilNaEmpresa(nivel, explicitas)]));

    [Fact]
    public async Task SemPermissaoDeAtender403()
    {
        var conversa = ConversaComClienteAgora();
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(false);

        (await _controller.Assumir(conversa.Id, default)).Should().BeOfType<ForbidResult>();
        (await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("oi"), default)).Should().BeOfType<ForbidResult>();
        (await _controller.Transferir(conversa.Id, new TransferirConversaBody(Guid.NewGuid()), default)).Should().BeOfType<ForbidResult>();
        (await _controller.LiberarAutomatico(conversa.Id, default)).Should().BeOfType<ForbidResult>();
        (await _controller.Encerrar(conversa.Id, default)).Should().BeOfType<ForbidResult>();
        (await _controller.LinkCardapio(conversa.Id, default)).Should().BeOfType<ForbidResult>();

        conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
        await _canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task EnviarGravaQuemEnviou()
    {
        var conversa = ConversaComClienteAgora();

        var result = await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("Oi"), default);

        Dados<MensagemAtendimentoResult>(result).EnviadaPorUsuarioId.Should().Be(_usuarioId);
        _repositorio.Mensagens.Should().ContainSingle(m => m.Autor == AutorMensagem.Dona && m.EnviadaPorUsuarioId == _usuarioId);
    }

    // #2007 (item 10): a operadora não é a dona. O autor segue quem enviou; o id do usuário continua gravado.
    [Theory]
    [InlineData(NivelAcesso.Operador, AutorMensagem.Atendente)]
    [InlineData(NivelAcesso.Gerente, AutorMensagem.Atendente)]
    [InlineData(NivelAcesso.Admin, AutorMensagem.Dona)]
    public async Task EnviarGravaAutorConformeQuemEnviou(NivelAcesso nivel, AutorMensagem autor)
    {
        var conversa = ConversaComClienteAgora();
        _currentUser.Nivel.Returns(nivel);

        var result = await _controller.EnviarMensagem(conversa.Id, new EnviarMensagemConsoleBody("Oi"), default);

        var dados = Dados<MensagemAtendimentoResult>(result);
        dados.Autor.Should().Be(autor);
        dados.EnviadaPorUsuarioId.Should().Be(_usuarioId);
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
    }

    [Fact]
    public async Task TransferirParaAtendenteTrocaResponsavel()
    {
        var conversa = ConversaComClienteAgora();
        conversa.Assumir(DateTime.UtcNow, _usuarioId);
        var bia = Guid.NewGuid();
        Atendente(bia);
        LogadoComo("Thati");

        var result = await _controller.Transferir(conversa.Id, new TransferirConversaBody(bia), default);

        Dados<ConversaSituacaoResult>(result).AssumidaPorUsuarioId.Should().Be(bia);
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        _repositorio.Mensagens.Should().ContainSingle(m => m.Autor == AutorMensagem.Sistema
            && m.Texto!.Contains("Thati") && m.Texto.Contains("Bia")
            && !m.Texto.Contains(_usuarioId.ToString()) && !m.Texto.Contains(bia.ToString()));
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task TransferirParaQuemNaoAtende422()
    {
        var conversa = ConversaComClienteAgora();
        conversa.Assumir(DateTime.UtcNow, _usuarioId);
        var visualizador = Guid.NewGuid();
        Atendente(visualizador, NivelAcesso.Visualizador);
        var restrito = Guid.NewGuid();
        Atendente(restrito, NivelAcesso.Admin, Permissao.GerenciarProdutos);
        var desconhecido = Guid.NewGuid();
        var semPermissoes = Guid.NewGuid();
        _atendentes.ObterUsuarioAtivoAsync(_empresaId, semPermissoes, Arg.Any<CancellationToken>())
            .Returns(new UsuarioDaEmpresa(semPermissoes, "Restrito", "restrito@local",
                [new PerfilNaEmpresa(NivelAcesso.Admin, [], PermissoesExplicitas: true)]));

        foreach (var destino in new[] { visualizador, restrito, desconhecido, semPermissoes })
        {
            var result = await _controller.Transferir(conversa.Id, new TransferirConversaBody(destino), default);
            result.Should().BeOfType<UnprocessableEntityObjectResult>();
        }

        conversa.AssumidaPorUsuarioId.Should().Be(_usuarioId);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task ListarFiltraPorResponsavel()
    {
        var minha = ConversaComClienteAgora();
        minha.Assumir(DateTime.UtcNow, _usuarioId);
        var livre = Conversa.Abrir(_empresaId, "5511999997777", DateTime.UtcNow, "Joana");
        _repositorio.Conversas.Add(livre);
        var daBia = Conversa.Abrir(_empresaId, "5511999996666", DateTime.UtcNow, "Rita");
        var bia = Guid.NewGuid();
        daBia.Transferir(bia, DateTime.UtcNow);
        _repositorio.Conversas.Add(daBia);

        Dados<IReadOnlyList<ConversaResumoResult>>(await _controller.Listar(null, null, "eu", 1, 20, default))
            .Should().ContainSingle(c => c.Id == minha.Id);
        Dados<IReadOnlyList<ConversaResumoResult>>(await _controller.Listar(null, null, "ninguem", 1, 20, default))
            .Should().ContainSingle(c => c.Id == livre.Id);
        Dados<IReadOnlyList<ConversaResumoResult>>(await _controller.Listar(null, null, bia.ToString(), 1, 20, default))
            .Should().ContainSingle(c => c.Id == daBia.Id);
        (await _controller.Listar(null, null, "fulano", 1, 20, default)).Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task ListarAtendentesSoQuemTemPermissao()
    {
        var ana = new UsuarioDaEmpresa(Guid.NewGuid(), "Ana", "ana@x.com", [new PerfilNaEmpresa(NivelAcesso.Operador, [])]);
        var leitor = new UsuarioDaEmpresa(Guid.NewGuid(), "Leo", "leo@x.com", [new PerfilNaEmpresa(NivelAcesso.Visualizador, [])]);
        var semPerfil = new UsuarioDaEmpresa(Guid.NewGuid(), "Sem", "sem@x.com", []);
        // Com dois perfis vale o de maior nível (menor valor), como no login.
        var dupla = new UsuarioDaEmpresa(Guid.NewGuid(), "Duda", "duda@x.com",
            [new PerfilNaEmpresa(NivelAcesso.Visualizador, []), new PerfilNaEmpresa(NivelAcesso.Gerente, [])]);
        var restrito = new UsuarioDaEmpresa(Guid.NewGuid(), "Restrito", "restrito@local",
            [new PerfilNaEmpresa(NivelAcesso.Admin, [], PermissoesExplicitas: true)]);
        _atendentes.ListarUsuariosAtivosAsync(_empresaId, Arg.Any<CancellationToken>()).Returns([ana, leitor, semPerfil, dupla, restrito]);
        var controller = new AtendimentoAtendentesController(new ListarAtendentesUseCase(_atendentes), _currentUser);

        var lista = Dados<IReadOnlyList<AtendenteResult>>(await controller.Listar(default));

        lista.Select(a => a.Nome).Should().BeEquivalentTo(["Ana", "Duda"]);
    }

    // ── #1276: cadastro do cliente da conversa ──────────────────────────────────────────────

    private (CadastrarClienteDaConversaUseCase UseCase, IClienteRepository Clientes) CadastroDoCliente()
    {
        var clientes = Substitute.For<IClienteRepository>();
        clientes.AddAsync(Arg.Do<ClienteEntity>(c => clientes.GetByIdWithDetailsAsync(_empresaId, c.Id).Returns(c)));
        var storefronts = Substitute.For<IStorefrontRepository>();
        var cep = Substitute.For<ICepLookupClient>();
        var frete = new CalcularFreteUseCase(storefronts, Substitute.For<IFreteZonaRepository>(), cep,
            Substitute.For<IGeocodingClient>(), Substitute.For<IRotaClient>(), NullLogger<CalcularFreteUseCase>.Instance);
        var useCase = new CadastrarClienteDaConversaUseCase(
            _repositorio, clientes, _unitOfWork,
            new IdentificarClientePorTelefoneUseCase(clientes, Substitute.For<IClienteStorefrontRepository>(),
                Substitute.For<EasyStock.Application.Ports.Output.Persistence.Atendimento.IVinculoClienteConversaRepository>(), NullLogger<IdentificarClientePorTelefoneUseCase>.Instance),
            new ValidarEnderecoUseCase(storefronts, frete, cep, Substitute.For<IConfiguracaoAtendimentoRepository>(),
                NullLogger<ValidarEnderecoUseCase>.Instance),
            new ConfirmarEnderecoClienteUseCase(clientes, _unitOfWork,
                new AdicionarClienteEnderecoUseCase(clientes, _unitOfWork, NullLogger<AdicionarClienteEnderecoUseCase>.Instance)),
            Substitute.For<IConsentimentoContatoRepository>());
        return (useCase, clientes);
    }

    private Conversa ConversaDoSite()
    {
        var conversa = Conversa.Abrir(_empresaId, "visitante-1", DateTime.UtcNow.AddMinutes(-5), "Visitante do site", canal: CanalConversa.ChatSite);
        _repositorio.Conversas.Add(conversa);
        return conversa;
    }

    [Fact]
    public async Task CadastrarClienteVinculaEDevolveNoEnvelope()
    {
        var conversa = ConversaDoSite();

        var dados = Dados<ClienteDaConversaResult>(await _controller.CadastrarCliente(
            conversa.Id, new CadastrarClienteConversaBody(conversa.ClienteId, conversa.VinculoRevisao, "Maria Souza", "(11) 98765-4321", null), CadastroDoCliente().UseCase, default));

        dados.Nome.Should().Be("Maria Souza");
        dados.Telefone.Should().Be("+5511987654321");
        dados.Novo.Should().BeTrue();
        conversa.ClienteId.Should().Be(dados.ClienteId);
        dados.VinculoRevisao.Should().Be(conversa.VinculoRevisao);
    }

    [Fact]
    public async Task CadastrarClienteSemTelefone400()
    {
        var conversa = ConversaDoSite();

        var result = await _controller.CadastrarCliente(
            conversa.Id, new CadastrarClienteConversaBody(conversa.ClienteId, conversa.VinculoRevisao, "Maria", null, null), CadastroDoCliente().UseCase, default);

        result.Should().BeOfType<BadRequestObjectResult>();
        conversa.ClienteId.Should().BeNull();
    }

    [Fact]
    public async Task CadastrarClienteSemPermissaoDeAtender403()
    {
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(false);
        var conversa = ConversaDoSite();

        var result = await _controller.CadastrarCliente(
            conversa.Id, new CadastrarClienteConversaBody(conversa.ClienteId, conversa.VinculoRevisao, "Maria", "11987654321", null), CadastroDoCliente().UseCase, default);

        result.Should().BeOfType<ForbidResult>();
        conversa.ClienteId.Should().BeNull();
    }

    [Fact]
    public async Task CadastrarClienteConversaInexistente404()
    {
        var ausente = Conversa.Abrir(_empresaId, "visitante-ausente", DateTime.UtcNow, canal: CanalConversa.ChatSite);
        var result = await _controller.CadastrarCliente(
            ausente.Id, new CadastrarClienteConversaBody(ausente.ClienteId, ausente.VinculoRevisao, "Maria", "11987654321", null), CadastroDoCliente().UseCase, default);

        result.Should().BeOfType<NotFoundObjectResult>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CadastrarFichaAnteriorATrocaOuAbaDevolve409SemEscrever(bool restaurarOriginal)
    {
        var conversa = ConversaDoSite();
        var original = Guid.NewGuid();
        conversa.VincularCliente(original);
        var body = new CadastrarClienteConversaBody(conversa.ClienteId, conversa.VinculoRevisao,
            "Nome antigo", "11911112222", new EnderecoDaConversaInput("01310100", "Rua antiga", "10", null, "Centro"));
        conversa.CorrigirVinculoCliente(null, conversa.VinculoRevisao);
        conversa.CorrigirVinculoCliente(Guid.NewGuid(), conversa.VinculoRevisao);
        if (restaurarOriginal)
        {
            conversa.CorrigirVinculoCliente(null, conversa.VinculoRevisao);
            conversa.CorrigirVinculoCliente(original, conversa.VinculoRevisao);
        }
        var (useCase, clientes) = CadastroDoCliente();

        var result = await _controller.CadastrarCliente(conversa.Id, body, useCase, default);

        result.Should().BeOfType<ConflictObjectResult>().Which.Value.Should().BeOfType<ApiErrorResponse>()
            .Which.Error.Code.Should().Be(CadastroClienteConversaAlteradoException.Codigo);
        await clientes.DidNotReceive().UpdateAsync(Arg.Any<ClienteEntity>());
        await clientes.DidNotReceive().AddAsync(Arg.Any<ClienteEntity>());
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Theory]
    [InlineData("{\"vinculoRevisao\":0}")]
    [InlineData("{\"clienteId\":null}")]
    public void CadastroExigePresencaDosDoisCamposDoSnapshot(string json)
    {
        var ler = () => System.Text.Json.JsonSerializer.Deserialize<CadastrarClienteConversaBody>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        ler.Should().Throw<System.Text.Json.JsonException>();
    }

    [Fact]
    public void CadastroSemVinculoAceitaClienteIdExplicitamenteNulo()
    {
        var conversa = ConversaDoSite();
        var json = System.Text.Json.JsonSerializer.Serialize(new { conversa.ClienteId, conversa.VinculoRevisao });

        var body = System.Text.Json.JsonSerializer.Deserialize<CadastrarClienteConversaBody>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        body.Should().NotBeNull();
        body!.ClienteId.Should().BeNull();
        body.VinculoRevisao.Should().Be(conversa.VinculoRevisao);
    }

    // #1430: o telefone do formulário do chat do site já é de um cadastro. 409 com o nome, e nada é ligado
    // até a operadora mandar de novo com a confirmação.
    private (Conversa Conversa, ClienteEntity Existente, CadastrarClienteDaConversaUseCase UseCase) VisitanteComTelefoneDeCadastro()
    {
        var conversa = ConversaDoSite();
        conversa.RegistrarContatoInformado(ContatoInformadoVisitante.Criar(
            "Maria do site", "(11) 98765-4321", "maria@exemplo.com", aceitePrivacidade: true, DateTime.UtcNow.AddMinutes(-6)));
        var (useCase, clientes) = CadastroDoCliente();
        var existente = new ClienteEntity { Id = Guid.NewGuid(), EmpresaId = _empresaId, Nome = "Maria Cadastrada", Telefone = "+5511987654321" };
        clientes.FindByTelefoneAsync(_empresaId, "+5511987654321").Returns(existente);
        clientes.GetByIdWithDetailsAsync(_empresaId, existente.Id).Returns(existente);
        return (conversa, existente, useCase);
    }

    [Fact]
    public async Task CadastrarClienteTelefoneDoVisitanteJaCadastrado409ComONomeESemLigar()
    {
        var (conversa, existente, useCase) = VisitanteComTelefoneDeCadastro();

        var result = await _controller.CadastrarCliente(
            conversa.Id, new CadastrarClienteConversaBody(conversa.ClienteId, conversa.VinculoRevisao, "Maria do site", "+5511987654321", null, "maria@exemplo.com"), useCase, default);

        var erro = result.Should().BeOfType<ConflictObjectResult>().Which.Value.Should().BeOfType<ApiErrorResponse>().Which.Error;
        erro.Code.Should().Be(TelefoneJaCadastradoException.Codigo);
        erro.Message.Should().Contain("Maria Cadastrada");
        erro.Details.Should().BeEquivalentTo(new { clienteId = existente.Id, nome = "Maria Cadastrada" });
        conversa.ClienteId.Should().BeNull();
    }

    [Fact]
    public async Task CadastrarClienteComConfirmacaoLigaAoCadastroExistente()
    {
        var (conversa, existente, useCase) = VisitanteComTelefoneDeCadastro();

        var dados = Dados<ClienteDaConversaResult>(await _controller.CadastrarCliente(
            conversa.Id,
            new CadastrarClienteConversaBody(conversa.ClienteId, conversa.VinculoRevisao, "Maria do site", "+5511987654321", null, "maria@exemplo.com", ConfirmarVinculoExistente: true),
            useCase, default));

        dados.ClienteId.Should().Be(existente.Id);
        dados.Novo.Should().BeFalse();
        conversa.ClienteId.Should().Be(existente.Id);
        existente.Email.Should().BeNull();
    }

    // #1287: mídia recebida do cliente sai do storage privado pelo endpoint autenticado.
    private (ObterMidiaMensagemUseCase UseCase, IFileStorage Storage) MidiaUseCase()
    {
        var storage = Substitute.For<IFileStorage>();
        return (new ObterMidiaMensagemUseCase(_repositorio, storage), storage);
    }

    private Mensagem FotoDoCliente(Guid empresaId, Guid conversaId)
    {
        var foto = Mensagem.Entrada(empresaId, conversaId, DateTime.UtcNow, TipoConteudoMensagem.Imagem, null, "wamid.foto");
        foto.AnexarMidia($"atendimento/{empresaId}/{conversaId}/wamid.foto.jpg", "image/jpeg");
        _repositorio.Mensagens.Add(foto);
        return foto;
    }

    [Fact]
    public async Task MidiaDevolveArquivoDoStorage()
    {
        var conversa = ConversaComClienteAgora();
        var foto = FotoDoCliente(_empresaId, conversa.Id);
        var (useCase, storage) = MidiaUseCase();
        storage.ExistsAsync(foto.MidiaChave!, Arg.Any<CancellationToken>()).Returns(true);
        storage.DownloadAsync(foto.MidiaChave!, Arg.Any<CancellationToken>()).Returns([1, 2, 3]);

        var result = await _controller.Midia(conversa.Id, foto.Id, useCase, default);

        var arquivo = result.Should().BeOfType<FileContentResult>().Subject;
        arquivo.ContentType.Should().Be("image/jpeg");
        arquivo.FileContents.Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task MidiaDeOutraEmpresaDevolve404SemTocarNoStorage()
    {
        var outra = Conversa.Abrir(Guid.NewGuid(), WaId, DateTime.UtcNow, "Zé");
        _repositorio.Conversas.Add(outra);
        var foto = FotoDoCliente(outra.EmpresaId, outra.Id);
        var (useCase, storage) = MidiaUseCase();

        var result = await _controller.Midia(outra.Id, foto.Id, useCase, default);

        result.Should().BeOfType<NotFoundObjectResult>();
        await storage.DidNotReceiveWithAnyArgs().DownloadAsync(default!, default);
    }

    [Fact]
    public async Task MidiaDeMensagemSemArquivoOuForaDoStorageDevolve404()
    {
        var conversa = ConversaComClienteAgora();
        var texto = _repositorio.Mensagens.Single(m => m.ConversaId == conversa.Id);
        var foto = FotoDoCliente(_empresaId, conversa.Id);
        var (useCase, storage) = MidiaUseCase();
        storage.ExistsAsync(foto.MidiaChave!, Arg.Any<CancellationToken>()).Returns(false);

        (await _controller.Midia(conversa.Id, texto.Id, useCase, default)).Should().BeOfType<NotFoundObjectResult>();
        (await _controller.Midia(conversa.Id, foto.Id, useCase, default)).Should().BeOfType<NotFoundObjectResult>();
        await storage.DidNotReceiveWithAnyArgs().DownloadAsync(default!, default);
    }

    // ── #1420: sugestão do agente para a dona ───────────────────────────────────────────────

    private SugerirRespostaAgenteUseCase Sugestao(IAgenteLlmClient llm) => new(
        llm, _repositorio, Substitute.For<IConfiguracaoAtendimentoRepository>(), Substitute.For<IClienteRepository>(),
        Array.Empty<IFerramentaAgente>(),
        new ObterDossieClienteUseCase(
            Substitute.For<IClienteRepository>(), Substitute.For<IClienteCrmRepository>(),
            Substitute.For<IHistoricoPedidosClienteQueries>(), Substitute.For<IDomicilioQueries>(), _repositorio),
        Substitute.For<ICadernoRepository>(), TimeProvider.System, NullLogger<SugerirRespostaAgenteUseCase>.Instance);

    private static IAgenteLlmClient LlmQueResponde(string texto)
    {
        var llm = Substitute.For<IAgenteLlmClient>();
        llm.Disponivel.Returns(true); llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(new RespostaLlm("end_turn", [new BlocoTextoLlm(texto)], 100, 20));
        return llm;
    }

    [Fact]
    public async Task SugestaoDevolveOTextoSemEnviarNemMudarAConversa()
    {
        var conversa = ConversaComClienteAgora();
        conversa.Assumir(DateTime.UtcNow, _usuarioId);
        var mensagensAntes = _repositorio.Mensagens.Count;

        var dados = Dados<SugestaoAgenteResult>(await _controller.Sugestao(
            conversa.Id, Sugestao(LlmQueResponde("Oi Maria! Hoje temos bolo de cenoura.")), default));

        dados.Texto.Should().Be("Oi Maria! Hoje temos bolo de cenoura.");
        _repositorio.Mensagens.Should().HaveCount(mensagensAntes);
        await _canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task SugestaoComAgenteDesligado503()
    {
        var conversa = ConversaComClienteAgora();
        var llm = Substitute.For<IAgenteLlmClient>();
        llm.Disponivel.Returns(false); llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        var result = await _controller.Sugestao(conversa.Id, Sugestao(llm), default);

        var objeto = result.Should().BeOfType<ObjectResult>().Subject;
        objeto.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        var erro = objeto.Value.Should().BeOfType<ApiErrorResponse>().Subject.Error;
        erro.Code.Should().Be("AGENTE_INDISPONIVEL");
        erro.Message.Should().Contain("Anthropic:Enabled");
    }

    [Fact]
    public async Task SugestaoConversaInexistente404()
    {
        var result = await _controller.Sugestao(Guid.NewGuid(), Sugestao(LlmQueResponde("oi")), default);

        result.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task SugestaoSemPermissaoDeAtender403()
    {
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(false);
        var conversa = ConversaComClienteAgora();
        var llm = LlmQueResponde("oi");

        var result = await _controller.Sugestao(conversa.Id, Sugestao(llm), default);

        result.Should().BeOfType<ForbidResult>();
        await llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
    }

    // ── Foto da galeria do cardápio pelo id do item (#1437) ─────────────────────────────────

    /// <summary>Host antigo gravado na produção: o navegador não alcança, o backend lê pela chave.</summary>
    private const string HostAntigo = "https://ez-api.92.113.33.60.sslip.io/files/";

    private static readonly byte[] WebpDaGaleria =
        [0x52, 0x49, 0x46, 0x46, 0x10, 0, 0, 0, 0x57, 0x45, 0x42, 0x50, 0x56, 0x50, 0x38, 0x20];

    private static readonly byte[] JpegConvertido = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private EnviarImagemCardapioConsoleUseCase ImagemCardapio() =>
        new(_storefronts, _cardapioItens, _fileStorage, _enviarUseCase);

    private EasyStock.Domain.Entities.Storefront.Storefront? _vitrine;

    private EasyStock.Domain.Entities.Storefront.Storefront Vitrine =>
        _vitrine ??= EasyStock.Domain.Entities.Storefront.Storefront.Criar(_empresaId, "casa-da-baba", "Casa da Baba", 0m);

    /// <summary>Chave como o upload grava: <c>cardapios/{empresa}/{vitrine}/{prato}/</c> (#2027 só lê foto da vitrine).</summary>
    private string ChaveDaVitrine(string arquivo) => $"cardapios/{_empresaId}/{Vitrine.Id}/i/{arquivo}";

    private EasyStock.Domain.Entities.Storefront.CardapioItem ItemComGaleria(params string[] chaves)
    {
        var storefront = Vitrine;
        _storefronts.GetByEmpresaAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(storefront);
        var item = EasyStock.Domain.Entities.Storefront.CardapioItem.CriarAvulso(storefront.Id, "Lasanha", 50m);
        foreach (var chave in chaves) item.AdicionarFotoGaleria(HostAntigo + chave);
        _cardapioItens.GetByIdAndScopeAsync(storefront.Id, item.Id, _empresaId, Arg.Any<CancellationToken>()).Returns(item);
        return item;
    }

    [Fact]
    public async Task ImagemCardapioEnviaAFotoDaGaleriaConvertidaSemONavegadorBaixar()
    {
        var conversa = ConversaComClienteAgora();
        var item = ItemComGaleria(ChaveDaVitrine("capa.webp"), ChaveDaVitrine("angulo.webp"));
        _fileStorage.ExistsAsync(ChaveDaVitrine("angulo.webp"), Arg.Any<CancellationToken>()).Returns(true);
        _fileStorage.DownloadAsync(ChaveDaVitrine("angulo.webp"), Arg.Any<CancellationToken>()).Returns(WebpDaGaleria);
        _imageProcessor.Optimize(WebpDaGaleria, "image/webp", 1920, 85, true).Returns((JpegConvertido, "image/jpeg", ".jpg"));
        _fileStorage.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StoredFileResult("atendimento/x/foto.jpg", "https://app.easystok.online/files/atendimento/x/foto.jpg", "image/jpeg", 7));
        _canal.EnviarImagemAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns("wamid.foto1");

        var result = await _controller.EnviarImagemCardapio(
            conversa.Id, new EnviarImagemCardapioBody(item.Id, 1, "Lasanha\n600 g"), ImagemCardapio(), default);

        Dados<MensagemAtendimentoResult>(result).Should().NotBeNull();
        await _fileStorage.Received(1).UploadAsync(
            Arg.Is<FileUploadRequest>(r => r.Content == JpegConvertido && r.ContentType == "image/jpeg"
                && r.BucketPath == $"atendimento/{_empresaId}/{conversa.Id}"),
            Arg.Any<CancellationToken>());
        await _canal.Received(1).EnviarImagemAsync(
            WaId, "https://app.easystok.online/files/atendimento/x/foto.jpg", "Lasanha\n600 g", Arg.Any<CancellationToken>());
        _repositorio.Mensagens.Should().ContainSingle(m => m.Direcao == DirecaoMensagem.Saida
            && m.Autor == AutorMensagem.Dona && m.TipoConteudo == TipoConteudoMensagem.Imagem
            && m.MidiaChave == "atendimento/x/foto.jpg" && m.ExternoId == "wamid.foto1" && m.Texto == "Lasanha\n600 g");
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
    }

    [Fact]
    public async Task ImagemCardapioSemGaleriaUsaACapaNoIndiceZero()
    {
        var conversa = ConversaComClienteAgora();
        var item = ItemComGaleria();
        item.AtualizarMetadata(fotoUrl: HostAntigo + ChaveDaVitrine("capa.webp"));
        _fileStorage.ExistsAsync(ChaveDaVitrine("capa.webp"), Arg.Any<CancellationToken>()).Returns(true);
        _fileStorage.DownloadAsync(ChaveDaVitrine("capa.webp"), Arg.Any<CancellationToken>()).Returns(WebpDaGaleria);
        _imageProcessor.Optimize(WebpDaGaleria, "image/webp", 1920, 85, true).Returns((JpegConvertido, "image/jpeg", ".jpg"));
        _fileStorage.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StoredFileResult("atendimento/x/capa.jpg", "https://app.easystok.online/files/atendimento/x/capa.jpg", "image/jpeg", 7));
        _canal.EnviarImagemAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns("wamid.capa");

        var result = await _controller.EnviarImagemCardapio(
            conversa.Id, new EnviarImagemCardapioBody(item.Id, 0, null), ImagemCardapio(), default);

        result.Should().BeOfType<OkObjectResult>();
        await _canal.Received(1).EnviarImagemAsync(
            WaId, "https://app.easystok.online/files/atendimento/x/capa.jpg", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ImagemCardapioDeItemInexistenteOuDeOutraEmpresa404()
    {
        var conversa = ConversaComClienteAgora();
        ItemComGaleria(ChaveDaVitrine("capa.webp"));

        var result = await _controller.EnviarImagemCardapio(
            conversa.Id, new EnviarImagemCardapioBody(Guid.NewGuid(), 0, null), ImagemCardapio(), default);

        result.Should().BeOfType<NotFoundObjectResult>();
        await _canal.DidNotReceiveWithAnyArgs().EnviarImagemAsync(default!, default!, default, default);
        _repositorio.Mensagens.Should().NotContain(m => m.Direcao == DirecaoMensagem.Saida);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task ImagemCardapioComIndiceForaDaGaleria400(int indice)
    {
        var conversa = ConversaComClienteAgora();
        var item = ItemComGaleria(ChaveDaVitrine("capa.webp"));

        var result = await _controller.EnviarImagemCardapio(
            conversa.Id, new EnviarImagemCardapioBody(item.Id, indice, null), ImagemCardapio(), default);

        result.Should().BeOfType<BadRequestObjectResult>();
        await _fileStorage.DidNotReceiveWithAnyArgs().DownloadAsync(default!, default);
        await _canal.DidNotReceiveWithAnyArgs().EnviarImagemAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task ImagemCardapioComArquivoFaltandoNoStorage404()
    {
        var conversa = ConversaComClienteAgora();
        var item = ItemComGaleria(ChaveDaVitrine("sumiu.webp"));
        _fileStorage.ExistsAsync(ChaveDaVitrine("sumiu.webp"), Arg.Any<CancellationToken>()).Returns(false);

        var result = await _controller.EnviarImagemCardapio(
            conversa.Id, new EnviarImagemCardapioBody(item.Id, 0, null), ImagemCardapio(), default);

        result.Should().BeOfType<NotFoundObjectResult>();
        await _canal.DidNotReceiveWithAnyArgs().EnviarImagemAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task ImagemCardapioSemPermissaoDeAtender403()
    {
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(false);
        var conversa = ConversaComClienteAgora();
        var item = ItemComGaleria(ChaveDaVitrine("capa.webp"));

        var result = await _controller.EnviarImagemCardapio(
            conversa.Id, new EnviarImagemCardapioBody(item.Id, 0, null), ImagemCardapio(), default);

        result.Should().BeOfType<ForbidResult>();
        await _fileStorage.DidNotReceiveWithAnyArgs().DownloadAsync(default!, default);
    }

    /// <summary>Repositório em memória: basta para os use cases e para o turno do agente.</summary>
    private sealed class ConversaRepositoryEmMemoria : IConversaRepository
    {
        public List<Conversa> Conversas { get; } = [];
        public List<Mensagem> Mensagens { get; } = [];

        public Task<Guid?> ObterIdPorPedidoAsync(Guid empresaId, Guid pedidoId, CancellationToken ct = default) =>
            Task.FromResult(Conversas.FirstOrDefault(c => c.EmpresaId == empresaId && c.PedidoEmAndamentoId == pedidoId)?.Id);

        public Task TravarContatoAsync(Guid empresaId, string contato, CancellationToken ct = default) => Task.CompletedTask;

        public Task<Conversa?> ObterAbertaPorClienteNoCanalAsync(Guid empresaId, Guid clienteId, CanalConversa canal, CancellationToken ct = default) =>
            Task.FromResult(Conversas.FirstOrDefault(c => c.EmpresaId == empresaId && c.ClienteId == clienteId && c.Canal == canal && c.EstaAberta));

        public Task<Conversa?> ObterPorIdAsync(Guid empresaId, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Conversas.FirstOrDefault(c => c.EmpresaId == empresaId && c.Id == id));

        public Task<Conversa?> ObterPorIdComLockAsync(Guid empresaId, Guid id, CancellationToken ct = default) =>
            ObterPorIdAsync(empresaId, id, ct);

        public Task<Guid?> TravarParaPedidoAsync(Guid empresaId, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Conversas.FirstOrDefault(c => c.EmpresaId == empresaId && c.Id == id)?.PedidoEmAndamentoId);

        public Task<SituacaoConversa?> ObterSituacaoAsync(Guid empresaId, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Conversas.FirstOrDefault(c => c.EmpresaId == empresaId && c.Id == id)?.Situacao);

        public Task<Conversa?> ObterUltimaEncerradaPorContatoAsync(Guid empresaId, CanalConversa canal, string contatoIdExterno, CancellationToken ct = default)
        {
            var contato = Conversa.NormalizarContato(canal, contatoIdExterno);
            return Task.FromResult(Conversas.Where(c =>
                    c.EmpresaId == empresaId && c.Canal == canal && c.ContatoIdExterno == contato && !c.EstaAberta)
                .OrderByDescending(c => c.EncerradaEm).FirstOrDefault());
        }

        public Task<Conversa?> ObterAbertaPorContatoAsync(Guid empresaId, CanalConversa canal, string contatoIdExterno, CancellationToken ct = default)
        {
            var contato = Conversa.NormalizarContato(canal, contatoIdExterno);
            return Task.FromResult(Conversas.FirstOrDefault(c =>
                c.EmpresaId == empresaId && c.Canal == canal && c.ContatoIdExterno == contato && c.EstaAberta));
        }

        public Task<int> ContarRespostasDoAgenteDesdeAsync(Guid empresaId, Guid conversaId, DateTime desde, CancellationToken ct = default) =>
            Task.FromResult(Mensagens.Count(m => m.EmpresaId == empresaId && m.ConversaId == conversaId
                && m.Direcao == DirecaoMensagem.Saida && m.Autor == AutorMensagem.Agente && m.EnviadaEm >= desde));

        public async Task<ConversaComMensagens?> ObterComMensagensAsync(Guid empresaId, Guid id, int ultimasN, CancellationToken ct = default)
        {
            var conversa = await ObterPorIdAsync(empresaId, id, ct);
            return conversa is null
                ? null
                : new ConversaComMensagens(conversa, Mensagens.Where(m => m.ConversaId == id).OrderBy(m => m.EnviadaEm).TakeLast(ultimasN).ToList());
        }

        public Task<IReadOnlyList<Conversa>> ListarAsync(Guid empresaId, SituacaoConversa? situacao, int pagina, int tamanhoPagina, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Conversa>>(Conversas.Where(c => c.EmpresaId == empresaId).ToList());

        public Task<IReadOnlyList<ConversaInboxItem>> ListarInboxAsync(
            Guid empresaId, SituacaoConversa? situacao, string? busca, FiltroResponsavel? responsavel, int pagina, int tamanhoPagina, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ConversaInboxItem>>(Conversas
                .Where(c => c.EmpresaId == empresaId && (situacao is null || c.Situacao == situacao))
                .Where(c => responsavel is null || c.AssumidaPorUsuarioId == responsavel.UsuarioId)
                .Where(c => busca is null || (c.ContatoNome ?? "").Contains(busca, StringComparison.OrdinalIgnoreCase) || c.ContatoIdExterno.Contains(busca))
                .Select(c => ConversaInboxItem.De(c, Mensagens.Where(m => m.ConversaId == c.Id).OrderBy(m => m.EnviadaEm).LastOrDefault()?.Texto))
                .ToList());

        public Task<IReadOnlyList<Mensagem>> ListarMensagensAsync(
            Guid empresaId, Guid conversaId, DateTime? antesDe, int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Mensagem>>(Mensagens
                .Where(m => m.EmpresaId == empresaId && m.ConversaId == conversaId && (antesDe is null || m.EnviadaEm < antesDe))
                .OrderBy(m => m.EnviadaEm).TakeLast(limite).ToList());

        public Task<IReadOnlyList<Mensagem>> ListarMensagensDepoisAsync(
            Guid empresaId, Guid conversaId, DateTime? depoisDe, int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Mensagem>>(Mensagens
                .Where(m => m.EmpresaId == empresaId && m.ConversaId == conversaId && (depoisDe is null || m.EnviadaEm > depoisDe))
                .OrderBy(m => m.EnviadaEm).Take(limite).ToList());

        public Task<IReadOnlyList<Conversa>> ListarPorClienteAsync(Guid empresaId, Guid clienteId, int max = 5, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Conversa>>(Conversas.Where(c => c.EmpresaId == empresaId && c.ClienteId == clienteId).ToList());

        public Task<Mensagem?> ObterMensagemPorExternoIdAsync(Guid empresaId, string externoId, CancellationToken ct = default) =>
            Task.FromResult(Mensagens.FirstOrDefault(m => m.EmpresaId == empresaId && m.ExternoId == externoId));

        public Task<Mensagem?> ObterMensagemAsync(Guid empresaId, Guid conversaId, Guid mensagemId, CancellationToken ct = default) =>
            Task.FromResult(Mensagens.FirstOrDefault(m => m.EmpresaId == empresaId && m.ConversaId == conversaId && m.Id == mensagemId));

        public Task<Mensagem?> ObterMensagemComLockAsync(Guid empresaId, Guid conversaId, Guid mensagemId, CancellationToken ct = default) =>
            ObterMensagemAsync(empresaId, conversaId, mensagemId, ct);

        public Task<IReadOnlyList<Mensagem>> ListarReenviosVencidosComLockAsync(DateTime agora, int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Mensagem>>(Mensagens.Where(m => m.ProximoReenvioEm <= agora).Take(limite).ToList());

        public Task<IReadOnlyList<Mensagem>> ListarIntencoesModeloSemDesfechoComLockAsync(DateTime gravadaAntesDe, int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Mensagem>>(Mensagens
                .Where(m => m.Status == StatusMensagem.Pendente && m.ModeloJson != null && m.EnviadaEm < gravadaAntesDe).Take(limite).ToList());

        public Task<IReadOnlyList<Mensagem>> ListarMidiasPendentesComLockAsync(DateTime agora, int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Mensagem>>(Mensagens.Where(m => m.ProximaTentativaMidiaEm <= agora && m.MidiaChave == null).Take(limite).ToList());

        public Task<bool> ExisteAguardandoClienteAsync(
            Guid empresaId, CanalConversa canal, string contatoIdExterno, Guid? clienteId, DateTime desde, CancellationToken ct = default) =>
            Task.FromResult(Mensagens.Any(m => m.EmpresaId == empresaId && m.AguardaClienteDesde > desde));

        public Task<IReadOnlyList<Mensagem>> ListarAguardandoComRespostaComLockAsync(int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Mensagem>>([]);

        public Task<ConversasAguardando> ContarAguardandoAtendimentoAsync(Guid empresaId, CancellationToken ct = default) =>
            Task.FromResult(new ConversasAguardando(0, null));

        public Task<IReadOnlyList<ConversaVencida>> ListarVencidasParaEncerrarAsync(DateTime semMensagemDesde, int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ConversaVencida>>([]);

        public Task<bool> TemPedidoEmAndamentoAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default) => Task.FromResult(false);

        public Task<IReadOnlyList<MensagemNaoEntregue>> ListarNaoEntreguesAsync(Guid empresaId, int limite, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MensagemNaoEntregue>>(Mensagens
                .Where(m => m.EmpresaId == empresaId && m.Direcao == DirecaoMensagem.Saida && m.Status == StatusMensagem.Falhou)
                .OrderByDescending(m => m.EnviadaEm).Take(limite)
                .Select(m => new MensagemNaoEntregue(Conversas.First(c => c.Id == m.ConversaId), m)).ToList());

        public Task AddAsync(Conversa conversa, CancellationToken ct = default)
        {
            Conversas.Add(conversa);
            return Task.CompletedTask;
        }

        public Task AddMensagemAsync(Mensagem mensagem, CancellationToken ct = default)
        {
            Mensagens.Add(mensagem);
            return Task.CompletedTask;
        }
    }
}
