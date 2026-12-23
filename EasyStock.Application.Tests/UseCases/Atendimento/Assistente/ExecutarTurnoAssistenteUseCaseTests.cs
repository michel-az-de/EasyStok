using System.Reflection;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Assistente;
using EasyStock.Application.Tests.Services.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Application.UseCases.Storefront.Menu;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Exceptions.Storefront;
using Microsoft.Extensions.Time.Testing;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Assistente;

public class ExecutarTurnoAssistenteUseCaseTests
{
    private static readonly DateTime Agora = new(2026, 12, 21, 13, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid ItemId = new("00000000-0000-0000-0000-000000000001");

    private readonly IEstadoAssistenteConversaRepository _estados = Substitute.For<IEstadoAssistenteConversaRepository>();
    private readonly ITenantFeatureFlagRepository _flags = Substitute.For<ITenantFeatureFlagRepository>();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly IConfiguracaoAtendimentoRepository _config = Substitute.For<IConfiguracaoAtendimentoRepository>();
    private readonly IClienteRepository _clientes = Substitute.For<IClienteRepository>();
    private readonly IConsultasAssistente _consultas = Substitute.For<IConsultasAssistente>();
    private readonly IEscaladorConversa _escalador = Substitute.For<IEscaladorConversa>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _tempo = new(new DateTimeOffset(Agora));
    private readonly EstadoAssistenteConversa _estado;
    private Conversa _conversa;
    private List<Mensagem> _mensagens = [];

    public ExecutarTurnoAssistenteUseCaseTests()
    {
        _conversa = Conversa.Abrir(Empresa, "5511999990000", Agora.AddMinutes(-10), "Ana");
        _estado = EstadoAssistenteConversa.Criar(Empresa, _conversa.Id, Agora.AddMinutes(-10));
        _estado.AgendarTurno(Agora.AddSeconds(-1), Agora.AddMinutes(-1));
        _flags.ListarAtivasAsync(Empresa, Arg.Any<CancellationToken>()).Returns([FeatureCatalogo.AssistenteSombra]);
        _config.GetOrDefaultAsync(Empresa).Returns(ConfiguracaoAtendimento.CriarPadrao(Empresa));
        _consultas.CardapioAsync(Empresa, Arg.Any<CancellationToken>()).Returns(Cardapio());
        _consultas.ValidarEnderecoAsync(Arg.Any<ValidarEnderecoInput>(), Arg.Any<CancellationToken>()).Returns(
            new ValidarEnderecoResult(true, new EnderecoNormalizado("01310100", "Av Paulista", "100", null, null, null, null, null), 15m, 40, null, null));
        _estados.ObterAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_estado);
        _conversas.ObterPorIdAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_conversa);
        MensagemDoCliente("Oi, quero lasanha");
        ConversaListaMensagens();
    }

    private static CardapioDaComandaResult Cardapio() => new(
        [new CardapioItemPublicoDto(ItemId, "Lasanha", null, 10000, null, null, null, 0, true, null, "un", "paraServir", null)],
        "Casa Teste", "casa-teste", new Dictionary<Guid, IReadOnlyList<PorcaoDaComanda>>());

    private void ConversaListaMensagens() =>
        _conversas.ListarMensagensAsync(Empresa, _conversa.Id, null, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(_ => _mensagens);

    private void MensagemDoCliente(string texto, int minutosAtras = 1) =>
        _mensagens = [Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-minutosAtras), TipoConteudoMensagem.Texto, texto)];

    private ExecutarTurnoAssistenteUseCase Montar(IAgenteLlmClient llm) => new(
        _estados, _flags, _conversas, _config, _clientes, _consultas, llm, new LacoAssistente(llm),
        new FabricaFerramentasAssistenteSombra(_consultas, _escalador), _escalador, _uow, _tempo);

    private Task<ResultadoTurnoDaConversa> Rodar(IAgenteLlmClient llm) =>
        Montar(llm).ExecuteAsync(Empresa, _conversa.Id, CancellationToken.None);

    private static RespostaLlm Diz(string texto) => new("end_turn", [new BlocoTextoLlm(texto)], 10, 5);

    private static RespostaLlm Usa(string nome, string entrada = "{}") =>
        new(RespostaLlm.StopToolUse, [new BlocoUsoFerramentaLlm("tu-1", nome, JsonDocument.Parse(entrada).RootElement.Clone())], 10, 5);

    private static LlmRoteirizadoDeTeste Sem() => new(_ => throw new InvalidOperationException("O modelo não devia ser chamado."));

    private void TurnoConcluidoSemRascunho()
    {
        _estado.TurnoDevidoEm.Should().BeNull();
        _estado.RascunhoTexto.Should().BeNull();
        _uow.Received().CommitAsync();
    }

    // ---- portões ----

    [Fact]
    public async Task SemEstado_Ignora()
    {
        _estados.ObterAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns((EstadoAssistenteConversa?)null);
        var r = await Rodar(Sem());
        r.Desfecho.Should().Be(DesfechoTurno.Ignorado);
    }

    [Fact]
    public async Task SemTurnoDevido_Ignora()
    {
        _estado.ConcluirTurno(Agora);
        var llm = Sem();
        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        llm.Enviadas.Should().BeEmpty();
    }

    [Fact]
    public async Task FlagDesligada_ConcluiSemChamarOModelo()
    {
        _flags.ListarAtivasAsync(Empresa, Arg.Any<CancellationToken>()).Returns(["outra.coisa"]);
        var llm = Sem();
        var r = await Rodar(llm);
        r.Desfecho.Should().Be(DesfechoTurno.Ignorado);
        llm.Enviadas.Should().BeEmpty();
        TurnoConcluidoSemRascunho();
    }

    [Fact]
    public async Task ConversaInexistente_Conclui()
    {
        _conversas.ObterPorIdAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns((Conversa?)null);
        (await Rodar(Sem())).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        TurnoConcluidoSemRascunho();
    }

    [Fact]
    public async Task ConversaDeOutraEmpresa_EIgnorada()
    {
        var alheia = Conversa.Abrir(Guid.NewGuid(), "5511999990000", Agora.AddMinutes(-10), "Ana");
        _conversas.ObterPorIdAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(alheia);
        var llm = Sem();
        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        llm.Enviadas.Should().BeEmpty();
        TurnoConcluidoSemRascunho();
    }

    [Fact]
    public async Task ConversaEncerrada_Ignora()
    {
        _conversa.Encerrar(Agora);
        (await Rodar(Sem())).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        TurnoConcluidoSemRascunho();
    }

    [Fact]
    public async Task CanalQueNaoEhWhatsApp_Ignora()
    {
        _conversa = Conversa.Abrir(Empresa, "visitante-1", Agora.AddMinutes(-10), "Ana", canal: CanalConversa.ChatSite);
        _conversas.ObterPorIdAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_conversa);
        _estados.ObterAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_estado);
        var llm = Sem();
        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        llm.Enviadas.Should().BeEmpty();
    }

    [Fact]
    public async Task ConversaAssumidaPorPessoaDaEquipe_RedigeORascunho()
    {
        var pessoa = Guid.NewGuid();
        _conversa.Assumir(Agora, pessoa);
        var llm = new LlmRoteirizadoDeTeste(Diz("Tem lasanha sim!"));

        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Rascunho);

        _estado.RascunhoTexto.Should().Be("Tem lasanha sim!");
        _conversa.AssumidaPorUsuarioId.Should().Be(pessoa);
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    // ---- conversa assumida: a assistente nunca escala (Escalar tira o responsável e avisa a equipe) ----

    private Guid Assumida()
    {
        var pessoa = Guid.NewGuid();
        _conversa.Assumir(Agora, pessoa);
        return pessoa;
    }

    private async Task NadaEscalouNemMexeuNaConversa(Guid pessoa)
    {
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
        _conversa.AssumidaPorUsuarioId.Should().Be(pessoa);
        _estado.HumanoChamadoEm.Should().BeNull();
        TurnoConcluidoSemRascunho();
    }

    [Fact]
    public async Task ConversaAssumida_MidiaSemTexto_ConcluiSemEscalar()
    {
        var pessoa = Assumida();
        _mensagens = [Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-3), TipoConteudoMensagem.Imagem)];

        (await Rodar(Sem())).Desfecho.Should().Be(DesfechoTurno.Ignorado);

        await NadaEscalouNemMexeuNaConversa(pessoa);
    }

    [Fact]
    public async Task ConversaAssumida_ModeloIndisponivel_ConcluiSemEscalar()
    {
        var pessoa = Assumida();
        var llm = Substitute.For<IAgenteLlmClient>();
        llm.DisponivelAsync(Empresa, Arg.Any<CancellationToken>()).Returns(false);

        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);

        await NadaEscalouNemMexeuNaConversa(pessoa);
    }

    [Fact]
    public async Task ConversaAssumida_ValorSemOrigem_ConcluiSemEscalarESemRascunho()
    {
        var pessoa = Assumida();

        await Rodar(new LlmRoteirizadoDeTeste(Diz("A lasanha sai por R$ 7,77.")));

        await NadaEscalouNemMexeuNaConversa(pessoa);
    }

    [Fact]
    public async Task ConversaAssumida_FalhaTecnicaDoModelo_ConcluiSemEscalar()
    {
        var pessoa = Assumida();

        await Rodar(new LlmRoteirizadoDeTeste(_ => throw new HttpRequestException("503")));

        await NadaEscalouNemMexeuNaConversa(pessoa);
    }

    [Fact]
    public async Task ConversaAssumida_ChamarHumano_NaoEscalaEMantemORascunho()
    {
        var pessoa = Assumida();
        var llm = new LlmRoteirizadoDeTeste(
            Usa(FerramentasAssistente.ChamarHumano, """{"motivo":"desconto"}"""),
            Diz("Já te respondemos por aqui."));

        var r = await Rodar(llm);

        r.Desfecho.Should().Be(DesfechoTurno.Rascunho);
        _estado.RascunhoTexto.Should().Be("Já te respondemos por aqui.");
        _estado.HumanoChamadoEm.Should().BeNull();
        _conversa.AssumidaPorUsuarioId.Should().Be(pessoa);
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    // ---- retomada pelo histórico ----

    private void Escalada(DateTime em) => _estado.MarcarHumanoChamado(em);

    [Fact]
    public async Task EquipeRespondeDepoisDaEscalada_ClienteFalaDeNovo_AssistenteRetomaERedige()
    {
        Escalada(Agora.AddMinutes(-5));
        _mensagens =
        [
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-6), TipoConteudoMensagem.Texto, "Quero desconto"),
            Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Atendente, Agora.AddMinutes(-3), TipoConteudoMensagem.Texto, "Posso fazer 5%"),
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto, "Fechado, e a lasanha?")
        ];

        var r = await Rodar(new LlmRoteirizadoDeTeste(Diz("A lasanha tem sim!")));

        r.Desfecho.Should().Be(DesfechoTurno.Rascunho);
        _estado.HumanoChamadoEm.Should().BeNull();
        _estado.RascunhoTexto.Should().Be("A lasanha tem sim!");
    }

    [Fact]
    public async Task EscaladaSemRespostaDaEquipe_ContinuaSemRedigir()
    {
        Escalada(Agora.AddMinutes(-5));
        _mensagens =
        [
            Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Atendente, Agora.AddMinutes(-8), TipoConteudoMensagem.Texto, "Resposta antiga, antes da escalada"),
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto, "Alguém aí?")
        ];
        var llm = Sem();

        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);

        llm.Enviadas.Should().BeEmpty();
        _estado.HumanoChamadoEm.Should().Be(Agora.AddMinutes(-5));
    }

    [Fact]
    public async Task NotaDeSistemaDepoisDaEscalada_NaoRetoma()
    {
        Escalada(Agora.AddMinutes(-5));
        _mensagens =
        [
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-6), TipoConteudoMensagem.Texto, "Quero desconto"),
            Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Sistema, Agora.AddMinutes(-4), TipoConteudoMensagem.Texto, "Escalada para a equipe"),
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto, "Alguém aí?")
        ];
        var llm = Sem();

        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);

        llm.Enviadas.Should().BeEmpty();
        _estado.HumanoChamadoEm.Should().NotBeNull();
    }

    [Fact]
    public async Task MensagemProgramadaDepoisDaEscalada_NaoRetoma()
    {
        Escalada(Agora.AddMinutes(-5));
        var programada = Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Dona, Agora.AddMinutes(-3), TipoConteudoMensagem.Texto, "Bom dia!");
        programada.MarcarComoProgramada();
        _mensagens = [programada, Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto, "Oi")];
        var llm = Sem();

        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        llm.Enviadas.Should().BeEmpty();
    }

    /// <summary>
    /// LIMITE CONHECIDO: recibo, aviso de cobrança e eco do celular são gravados com autor Dona, sem campo que os separe de uma
    /// resposta humana (só <c>Programada</c> separa a mensagem programada). Depois da escalada, um deles retoma a assistente.
    /// Este teste fixa o comportamento atual; distinguir exigiria campo novo (migração).
    /// </summary>
    [Fact]
    public async Task SaidaAutomaticaComAutorDona_DepoisDaEscalada_RetomaPorFaltaDeCampoQueADistinga()
    {
        Escalada(Agora.AddMinutes(-5));
        _mensagens =
        [
            Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Dona, Agora.AddMinutes(-3), TipoConteudoMensagem.Documento, null),
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto, "Recebi, obrigado")
        ];

        (await Rodar(new LlmRoteirizadoDeTeste(Diz("De nada!")))).Desfecho.Should().Be(DesfechoTurno.Rascunho);
        _estado.HumanoChamadoEm.Should().BeNull();
    }

    // ---- RascunhoEm e ciclo ----

    [Fact]
    public async Task RascunhoEm_EOInstanteDoInicioDoTurno_NaoODaGravacao()
    {
        var llm = new LlmRoteirizadoDeTeste(_ =>
        {
            _tempo.Advance(TimeSpan.FromSeconds(45));
            return Diz("Claro!");
        });

        await Rodar(llm);

        _tempo.GetUtcNow().UtcDateTime.Should().Be(Agora.AddSeconds(45));
        _estado.RascunhoEm.Should().Be(Agora);
    }

    [Fact]
    public async Task Ciclo_ClienteFala_RascunhoDonaEnvia_ClienteFalaDeNovo_RascunhoNovo()
    {
        var primeira = await Rodar(new LlmRoteirizadoDeTeste(Diz("Tem lasanha sim.")));
        primeira.Desfecho.Should().Be(DesfechoTurno.Rascunho);
        _estado.RascunhoTexto.Should().Be("Tem lasanha sim.");

        _tempo.Advance(TimeSpan.FromMinutes(2));
        var pessoa = Guid.NewGuid();
        _conversa.Assumir(_tempo.GetUtcNow().UtcDateTime, pessoa);
        _mensagens.Add(Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Dona, Agora.AddMinutes(1), TipoConteudoMensagem.Texto, "Tem sim! Quantas?"));
        _mensagens.Add(Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(2), TipoConteudoMensagem.Texto, "Duas, por favor"));
        _estado.AgendarTurno(Agora.AddMinutes(2), Agora.AddMinutes(2));
        var depois = _tempo.GetUtcNow().UtcDateTime;

        var segunda = await Rodar(new LlmRoteirizadoDeTeste(Diz("Anotado, duas lasanhas.")));

        segunda.Desfecho.Should().Be(DesfechoTurno.Rascunho);
        _estado.RascunhoTexto.Should().Be("Anotado, duas lasanhas.");
        _estado.RascunhoEm.Should().Be(depois);
        _conversa.AssumidaPorUsuarioId.Should().Be(pessoa);
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task EstadoQueNaoPodeResponder_Ignora()
    {
        _estado.MarcarHumanoChamado(Agora.AddMinutes(-2));
        var llm = Sem();
        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        llm.Enviadas.Should().BeEmpty();
    }

    [Fact]
    public async Task TerceiroRascunhoSeguido_BloqueiaOQuarto()
    {
        var llm = new LlmRoteirizadoDeTeste(_ => Diz("Claro!"));
        for (var i = 0; i < EstadoAssistenteConversa.TetoDeRespostasSeguidas; i++)
        {
            _estado.AdiarTurno(Agora.AddSeconds(-1), Agora);
            (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Rascunho);
        }

        _estado.RespostasSeguidas.Should().Be(3);
        _estado.AdiarTurno(Agora.AddSeconds(-1), Agora);
        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        llm.Enviadas.Should().HaveCount(3);
    }

    [Fact]
    public async Task UltimaMensagemDaEquipe_Ignora()
    {
        _mensagens.Add(Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Atendente, Agora.AddSeconds(-30), TipoConteudoMensagem.Texto, "Já te respondo"));
        var llm = Sem();
        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Ignorado);
        llm.Enviadas.Should().BeEmpty();
    }

    // ---- mídia ----

    [Fact]
    public async Task AudioRecenteSemTranscricao_ReagendaSemZerarRespostasSeguidas()
    {
        _estado.GuardarRascunho("antes", Agora.AddMinutes(-5));
        _mensagens = [Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddSeconds(-30), TipoConteudoMensagem.Audio)];
        var llm = Sem();

        var r = await Rodar(llm);

        r.Desfecho.Should().Be(DesfechoTurno.Reagendado);
        _estado.TurnoDevidoEm.Should().Be(Agora.AddSeconds(20));
        _estado.RespostasSeguidas.Should().Be(1);
        llm.Enviadas.Should().BeEmpty();
        await _uow.Received().CommitAsync();
    }

    [Fact]
    public async Task ImagemSemLegendaHaMaisDeDoisMinutos_ChamaAPessoa()
    {
        _mensagens = [Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-3), TipoConteudoMensagem.Imagem)];
        var llm = Sem();

        var r = await Rodar(llm);

        r.Desfecho.Should().Be(DesfechoTurno.HumanoChamado);
        await _escalador.Received(1).EscalarAsync(Empresa, _conversa, Arg.Is<string>(m => m.Contains("mídia que não consegui ler")), Agora, Arg.Any<CancellationToken>());
        _estado.HumanoChamadoEm.Should().Be(Agora);
        llm.Enviadas.Should().BeEmpty();
        TurnoConcluidoSemRascunho();
    }

    [Fact]
    public async Task AudioComTranscricao_ContaComoTexto()
    {
        var audio = Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddSeconds(-30), TipoConteudoMensagem.Audio);
        audio.RegistrarTranscricao("quero duas lasanhas");
        _mensagens = [audio];
        var llm = new LlmRoteirizadoDeTeste(Diz("Anotado!"));

        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Rascunho);
        TextoDe(llm.Enviadas[0].Requisicao.Mensagens[0]).Should().Be("quero duas lasanhas");
    }

    // ---- histórico e contexto ----

    private static string TextoDe(MensagemLlm m) => string.Join("\n", m.Conteudo.OfType<BlocoTextoLlm>().Select(b => b.Texto));

    [Fact]
    public async Task Historico_FundePapeisIgnoraNotaInternaEComecaPeloPrimeiroUser()
    {
        _mensagens =
        [
            Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Dona, Agora.AddMinutes(-9), TipoConteudoMensagem.Texto, "Bom dia, da casa"),
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-8), TipoConteudoMensagem.Texto, "oi"),
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-7), TipoConteudoMensagem.Texto, "tem lasanha?"),
            Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Sistema, Agora.AddMinutes(-6), TipoConteudoMensagem.Texto, "nota interna"),
            Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Atendente, Agora.AddMinutes(-5), TipoConteudoMensagem.Texto, "Tem sim"),
            Mensagem.Saida(Empresa, _conversa.Id, AutorMensagem.Agente, Agora.AddMinutes(-4), TipoConteudoMensagem.Texto, "Quantas?"),
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-3), TipoConteudoMensagem.Imagem, "foto do pedido"),
            Mensagem.Entrada(Empresa, _conversa.Id, Agora.AddMinutes(-1), TipoConteudoMensagem.Texto, "duas")
        ];
        var llm = new LlmRoteirizadoDeTeste(Diz("Pronto"));

        await Rodar(llm);

        var enviadas = llm.Enviadas[0].Requisicao.Mensagens;
        enviadas.Select(m => m.Papel).Should().Equal("user", "assistant", "user");
        TextoDe(enviadas[0]).Should().Be("oi\ntem lasanha?");
        TextoDe(enviadas[1]).Should().Be("Tem sim\nQuantas?");
        TextoDe(enviadas[2]).Should().Be("foto do pedido\nduas");
        enviadas.Should().NotContain(m => TextoDe(m).Contains("nota interna") || TextoDe(m).Contains("Bom dia"));
        await _conversas.Received().ListarMensagensAsync(Empresa, _conversa.Id, null, 30, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EmpresaEnviadaAoModelo_EDoTurno_ESystemTrazLojaECardapio()
    {
        var llm = new LlmRoteirizadoDeTeste(Diz("Oi!"));

        await Rodar(llm);

        var requisicao = llm.Enviadas[0].Requisicao;
        requisicao.EmpresaId.Should().Be(Empresa);
        requisicao.System.Should().Contain("Casa Teste").And.Contain("Lasanha").And.Contain("R$ 100,00");
    }

    [Fact]
    public async Task ClienteDaConversa_EntraNaFichaSemValoresEmReais()
    {
        var cliente = Cliente.Criar(Empresa, "Ana Souza");
        _conversa = Conversa.Abrir(Empresa, "5511999990000", Agora.AddMinutes(-10), "Ana", cliente.Id);
        _conversas.ObterPorIdAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_conversa);
        _estados.ObterAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_estado);
        ConversaListaMensagens();
        _clientes.GetByIdWithDetailsAsync(Empresa, cliente.Id).Returns(cliente);
        _consultas.UltimosPedidosAsync(Empresa, cliente.Id, Arg.Any<CancellationToken>())
            .Returns([new PedidoRecenteAssistente(Guid.NewGuid(), "entregue", 321m, Agora.AddDays(-10), null, 2)]);
        var llm = new LlmRoteirizadoDeTeste(Diz("Oi, Ana!"));

        await Rodar(llm);

        var system = llm.Enviadas[0].Requisicao.System;
        system.Should().Contain("Ana Souza").And.Contain("entregue").And.NotContain("321,00");
    }

    [Fact]
    public async Task FichaOmiteOTotal_MesmoComIdDoCardapioContendo321()
    {
        _consultas.CardapioAsync(Empresa, Arg.Any<CancellationToken>()).Returns(new CardapioDaComandaResult(
            [new CardapioItemPublicoDto(Guid.Parse("00000321-0000-0000-0000-000000000000"), "Lasanha", null, 10000, null, null, null, 0, true, null, "un", "paraServir", null)],
            "Casa Teste", "casa-teste", new Dictionary<Guid, IReadOnlyList<PorcaoDaComanda>>()));
        var cliente = Cliente.Criar(Empresa, "Ana Souza");
        _conversa = Conversa.Abrir(Empresa, "5511999990000", Agora.AddMinutes(-10), "Ana", cliente.Id);
        _conversas.ObterPorIdAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_conversa);
        _estados.ObterAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_estado);
        ConversaListaMensagens();
        _clientes.GetByIdWithDetailsAsync(Empresa, cliente.Id).Returns(cliente);
        _consultas.UltimosPedidosAsync(Empresa, cliente.Id, Arg.Any<CancellationToken>())
            .Returns([new PedidoRecenteAssistente(Guid.NewGuid(), "entregue", 321m, Agora.AddDays(-10), null, 2)]);
        var llm = new LlmRoteirizadoDeTeste(Diz("Oi, Ana!"));

        await Rodar(llm);

        var system = llm.Enviadas[0].Requisicao.System;
        system.Should().Contain("00000321").And.NotContain("321,00").And.NotContain("R$ 321");
    }

    [Fact]
    public async Task PropostasEmAbertoDoEstado_EntramNoPrompt()
    {
        _estado.RegistrarProposta("""{"id":"proposta-1","total":215.0}""", Agora);
        var llm = new LlmRoteirizadoDeTeste(Diz("Oi!"));

        await Rodar(llm);

        llm.Enviadas[0].Requisicao.System.Should().Contain("proposta-1");
    }

    // ---- desfechos ----

    [Fact]
    public async Task RespostaComum_ViraRascunhoESomaRespostasSeguidas()
    {
        var r = await Rodar(new LlmRoteirizadoDeTeste(Diz("Oi! Sou a Baba, assistente virtual.")));

        r.Desfecho.Should().Be(DesfechoTurno.Rascunho);
        _estado.RascunhoTexto.Should().Be("Oi! Sou a Baba, assistente virtual.");
        _estado.RespostasSeguidas.Should().Be(1);
        _estado.TurnoDevidoEm.Should().BeNull();
        await _uow.Received().CommitAsync();
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task ValorInventado_DescartaEscalaEMarcaPessoaChamada()
    {
        var r = await Rodar(new LlmRoteirizadoDeTeste(Diz("A lasanha sai por R$ 77,00.")));

        r.Desfecho.Should().Be(DesfechoTurno.HumanoChamado);
        _estado.RascunhoTexto.Should().BeNull();
        _estado.HumanoChamadoEm.Should().Be(Agora);
        await _escalador.Received(1).EscalarAsync(Empresa, _conversa, Arg.Is<string>(m => m.Contains("valor sem origem")), Agora, Arg.Any<CancellationToken>());
        await _uow.Received().CommitAsync();
    }

    [Fact]
    public async Task ValorDoCardapio_Passa()
    {
        var r = await Rodar(new LlmRoteirizadoDeTeste(Diz("A lasanha sai por R$ 100,00.")));
        r.Desfecho.Should().Be(DesfechoTurno.Rascunho);
    }

    [Fact]
    public async Task ValorVindoDeFerramentaDoTurno_Passa()
    {
        var llm = new LlmRoteirizadoDeTeste(
            Usa(FerramentasAssistente.VerificarEntrega, """{"endereco":"Av Paulista 100, CEP 01310-100"}"""),
            Diz("O frete é R$ 15,00."));

        var r = await Rodar(llm);

        r.Desfecho.Should().Be(DesfechoTurno.Rascunho);
        _estado.RascunhoTexto.Should().Be("O frete é R$ 15,00.");
    }

    [Fact]
    public async Task ValorDePropostaJaGravada_Passa()
    {
        _estado.RegistrarProposta("""{"id":"proposta-1","total":215.0}""", Agora);
        var r = await Rodar(new LlmRoteirizadoDeTeste(Diz("O total combinado é R$ 215,00.")));
        r.Desfecho.Should().Be(DesfechoTurno.Rascunho);
    }

    [Fact]
    public async Task FalhaDoProvedor_EscalaSemRascunhoESemTextoTecnico()
    {
        var llm = new LlmRoteirizadoDeTeste(_ => throw new HttpRequestException("503 segredo-tecnico"));

        var r = await Rodar(llm);

        r.Desfecho.Should().Be(DesfechoTurno.Falha);
        _estado.RascunhoTexto.Should().BeNull();
        _estado.HumanoChamadoEm.Should().Be(Agora);
        await _escalador.Received(1).EscalarAsync(Empresa, _conversa,
            Arg.Is<string>(m => m == "Assistente: não consegui responder"), Agora, Arg.Any<CancellationToken>());
        await _uow.Received().CommitAsync();
    }

    [Fact]
    public async Task ProvedorIndisponivel_FalhaSemChamarOLaco()
    {
        var llm = Substitute.For<IAgenteLlmClient>();
        llm.DisponivelAsync(Empresa, Arg.Any<CancellationToken>()).Returns(false);

        var r = await Rodar(llm);

        r.Desfecho.Should().Be(DesfechoTurno.Falha);
        await llm.DidNotReceiveWithAnyArgs().EnviarAsync(default!, default);
        _estado.RascunhoTexto.Should().BeNull();
        await _escalador.Received(1).EscalarAsync(Empresa, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SemVitrineAtiva_Falha()
    {
        _consultas.CardapioAsync(Empresa, Arg.Any<CancellationToken>()).Returns<CardapioDaComandaResult>(_ => throw new StorefrontNaoEncontradoException());
        var llm = Sem();

        (await Rodar(llm)).Desfecho.Should().Be(DesfechoTurno.Falha);
        llm.Enviadas.Should().BeEmpty();
        _estado.HumanoChamadoEm.Should().NotBeNull();
    }

    [Fact]
    public async Task Silencio_NaoGravaRascunho()
    {
        var r = await Rodar(new LlmRoteirizadoDeTeste(Usa(FerramentasAssistente.FicarEmSilencio)));

        r.Desfecho.Should().Be(DesfechoTurno.Silencio);
        TurnoConcluidoSemRascunho();
        _estado.RespostasSeguidas.Should().Be(0);
    }

    [Fact]
    public async Task ModeloQueSoChamouFerramentaEParou_VaiParaSilencio()
    {
        var r = await Rodar(new LlmRoteirizadoDeTeste(new RespostaLlm("end_turn", [], 1, 1)));
        r.Desfecho.Should().Be(DesfechoTurno.Silencio);
        TurnoConcluidoSemRascunho();
    }

    [Fact]
    public async Task ChamarHumanoNoTurno_DaHumanoChamadoMasMantemORascunho()
    {
        var llm = new LlmRoteirizadoDeTeste(
            Usa(FerramentasAssistente.ChamarHumano, """{"motivo":"desconto"}"""),
            Diz("Já chamei a equipe, ela responde em breve."));

        var r = await Rodar(llm);

        r.Desfecho.Should().Be(DesfechoTurno.HumanoChamado);
        _estado.RascunhoTexto.Should().Be("Já chamei a equipe, ela responde em breve.");
        _estado.HumanoChamadoEm.Should().NotBeNull();
        await _escalador.Received(1).EscalarAsync(Empresa, _conversa, Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    // ---- regra de ouro ----

    [Fact]
    public void UseCase_NaoDependeDeCanalNemDeUseCasesQueGravamPedidoOuCobranca()
    {
        var proibidos = new[]
        {
            "ICanalMensageria", "EnviarMensagemConsoleUseCase", "CriarPedidoAtendimentoUseCase", "GerarPedidoConversaUseCase",
            "GerarCobrancaPedidoUseCase", "CancelarPedidoUseCase", "AvisoCobrancaConversa", "CobrancaPixConversa"
        };
        var tipos = typeof(ExecutarTurnoAssistenteUseCase).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(ExecutarTurnoAssistenteUseCase).Namespace);

        var parametros = tipos.SelectMany(t => t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            .SelectMany(c => c.GetParameters()).Select(p => p.ParameterType.Name).ToList();

        parametros.Should().NotBeEmpty();
        parametros.Should().NotIntersectWith(proibidos);
    }
}
