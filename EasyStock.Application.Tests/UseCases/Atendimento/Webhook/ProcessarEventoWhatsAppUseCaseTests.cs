using EasyStock.Domain.Sales;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.Services.Atendimento;
using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.AcoesBotao;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Webhook;
using EasyStock.Domain.ValueObjects;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Application.Seguranca;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ClienteEntity = EasyStock.Domain.Entities.Cliente;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Webhook;

public class ProcessarEventoWhatsAppUseCaseTests
{
    private const string PhoneNumberId = "PHONE123";
    private const string ContatoWaId = "5511999998888";

    private readonly IEmpresaRepository _empresaRepository = Substitute.For<IEmpresaRepository>();
    private readonly ITenantFeatureFlagRepository _featureFlagRepository = Substitute.For<ITenantFeatureFlagRepository>();
    private readonly IConfiguracaoAtendimentoRepository _configuracaoRepository = Substitute.For<IConfiguracaoAtendimentoRepository>();
    private readonly IConversaRepository _conversaRepository = Substitute.For<IConversaRepository>();
    private readonly IWebhookRecebidoRepository _webhookRecebidoRepository = Substitute.For<IWebhookRecebidoRepository>();
    private readonly IWhatsAppCloudClient _cloudClient = Substitute.For<IWhatsAppCloudClient>();
    private readonly IQueueService _queueService = Substitute.For<IQueueService>();
    private readonly IOperacaoEventPublisher _eventPublisher = Substitute.For<IOperacaoEventPublisher>();
    private readonly ITenantContextAccessor _tenantContext = Substitute.For<ITenantContextAccessor>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly IClienteRepository _clienteRepository = Substitute.For<IClienteRepository>();
    private readonly IClienteStorefrontRepository _clienteStorefrontRepository = Substitute.For<IClienteStorefrontRepository>();
    private readonly IStorefrontRepository _storefrontRepository = Substitute.For<IStorefrontRepository>();
    private readonly IConsentimentoContatoRepository _consentimentoRepository = Substitute.For<IConsentimentoContatoRepository>();
    private readonly ICanalMensageria _canalWhatsApp = Substitute.For<ICanalMensageria>();
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();
    private readonly IPublicadorEventoIntegracao _publicadorEventos = Substitute.For<IPublicadorEventoIntegracao>();
    private readonly IExpedienteLojaRepository _expedientes = Substitute.For<IExpedienteLojaRepository>();
    private readonly IPedidoRepository _pedidoRepository = Substitute.For<IPedidoRepository>();
    private readonly IRegraAutomaticaRepository _regrasAutomaticas = Substitute.For<IRegraAutomaticaRepository>();
    // 12:00 em São Paulo: dentro do expediente padrão (08–22 h); quem testa loja fechada muda o relógio.
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 10, 8, 15, 0, 0, TimeSpan.Zero));
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly ProcessarEventoWhatsAppUseCase _useCase;

    public ProcessarEventoWhatsAppUseCaseTests()
    {
        // Antes de construir: o ResolvedorCanal indexa os adaptadores pelo Canal no construtor.
        _canalWhatsApp.Canal.Returns(CanalConversa.WhatsApp);
        _unitOfWork.SetupExecuteInTransactionSemRetry<(Conversa, Mensagem, ConfiguracaoAtendimento, IdentificacaoCliente?)>();

        _useCase = CriarUseCase();
        ConfigurarCenario();
    }

    private readonly EasyStock.Application.Ports.Output.Persistence.Atendimento.IVinculoClienteConversaRepository _vinculos =
        Substitute.For<EasyStock.Application.Ports.Output.Persistence.Atendimento.IVinculoClienteConversaRepository>();

    [Fact]
    public async Task ConversaNovaSegueAPessoaQueAEquipeEscolheuParaOTelefone()
    {
        var escolhida = Cliente.Criar(_empresaId, "Pessoa certa");
        var hashes = NormalizadorTelefone.CandidatosDeWaId(ContatoWaId).Select(ClienteOtp.CalcularTelefoneHash).ToArray();
        _vinculos.ObterDecisaoAtivaAsync(_empresaId, Arg.Is<IReadOnlyList<string>>(h => h.SequenceEqual(hashes)), Arg.Any<CancellationToken>())
            .Returns(EasyStock.Domain.Entities.Atendimento.DecisaoVinculoTelefone.Escolher(_empresaId, hashes[0], escolhida.Id, Guid.NewGuid(),
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow));
        _clienteRepository.GetByIdAsync(_empresaId, escolhida.Id).Returns(escolhida);
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        (await _useCase.ExecuteAsync(PayloadTexto("wamid.decisao1", "Oi"))).Should().BeTrue();

        aberta!.ClienteId.Should().Be(escolhida.Id);
        await _clienteRepository.DidNotReceiveWithAnyArgs().AddAsync(default!);
    }

    [Fact]
    public async Task TelefoneCompartilhadoPreservaMensagensSemVincularOuDispararAgente()
    {
        _clienteRepository.TemTelefoneCompartilhadoAsync(_empresaId, Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(true);
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        (await _useCase.ExecuteAsync(PayloadTexto("wamid.compartilhado1", "Sou Ana"))).Should().BeTrue();

        aberta.Should().NotBeNull();
        aberta!.ClienteId.Should().BeNull();
        aberta.VinculoEmRevisao.Should().BeTrue();
        aberta.Situacao.Should().Be(SituacaoConversa.Assumida);
        var conversaId = aberta.Id;
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp,
            ContatoWaId, Arg.Any<CancellationToken>()).Returns(aberta);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, aberta.Id, Arg.Any<CancellationToken>()).Returns(aberta);
        (await _useCase.ExecuteAsync(PayloadTexto("wamid.compartilhado2", "Quero pedir"))).Should().BeTrue();

        await _conversaRepository.Received(2).AddMensagemAsync(Arg.Is<Mensagem>(m =>
            m.Direcao == DirecaoMensagem.Entrada && m.ConversaId == conversaId), Arg.Any<CancellationToken>());
        await _conversaRepository.Received(1).AddAsync(Arg.Any<Conversa>(), Arg.Any<CancellationToken>());
        await _clienteRepository.DidNotReceiveWithAnyArgs().AddAsync(default!);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    private ProcessarEventoWhatsAppUseCase CriarUseCase(EasyStock.Application.Ports.Output.Ai.ITranscritorAudio? transcritor = null,
        PerfilClienteWhatsApp? perfil = null, RespostaSemIa? respostaSemIa = null,
        ILogger<ProcessarEventoWhatsAppUseCase>? logger = null, ILembreteRepository? lembretes = null) =>
        new ProcessarEventoWhatsAppUseCase(
            _empresaRepository, _featureFlagRepository, _configuracaoRepository, _conversaRepository,
            _webhookRecebidoRepository, _cloudClient, _queueService, _eventPublisher, _tenantContext,
            _unitOfWork,
            new IdentificarClientePorTelefoneUseCase(
                _clienteRepository, _clienteStorefrontRepository,
                _vinculos, NullLogger<IdentificarClientePorTelefoneUseCase>.Instance),
            new SaudacaoAtendimento(_storefrontRepository, new ConfigurationBuilder().Build()),
            new RoteadorAcoesBotao(
                [new ConfirmarEnderecoAcaoBotao(new EscalarConversaUseCase(_conversaRepository, Substitute.For<INotificadorService>(), Substitute.For<IOperacaoEventPublisher>()), ConfirmacaoEnderecoFake.Nova(), _conversaRepository)],
                NullLogger<RoteadorAcoesBotao>.Instance),
            new OptOutPorPalavra(_consentimentoRepository, _conversaRepository, new ResolvedorCanal([_canalWhatsApp]),
                _unitOfWork, NullLogger<OptOutPorPalavra>.Instance),
            new EscalarConversaUseCase(_conversaRepository, _notificador, _eventPublisher),
            _expedientes,
            _relogio,
            logger ?? NullLogger<ProcessarEventoWhatsAppUseCase>.Instance,
            _publicadorEventos,
            transcritor,
            _pedidoRepository,
            _regrasAutomaticas,
            perfil,
            respostaSemIa,
            _notificador,
            lembretes: lembretes);

    private void ConfigurarCenario()
    {

        _cloudClient.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.saida"));

        var empresa = Empresa.Criar("Casa da Baba", "11111111000191");
        empresa.Id = _empresaId;
        _empresaRepository.GetByWhatsAppPhoneNumberIdAsync(PhoneNumberId, Arg.Any<CancellationToken>()).Returns(empresa);
        _featureFlagRepository.ListarAtivasAsync(_empresaId, Arg.Any<CancellationToken>())
            .Returns(new[] { FeatureCatalogo.ModuloAtendimento });
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns((ConfiguracaoAtendimento?)null);
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns((Conversa?)null);

        // Idempotência: primeira vez sempre registra com sucesso.
        _webhookRecebidoRepository
            .TryRegistrarAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => WebhookRecebido.Criar("meta_whatsapp", callInfo.ArgAt<string>(1), callInfo.ArgAt<string>(2)));
    }

    /// <summary>#2885: a janela de 24 h do Assistente lê o relógio real (DateTime.UtcNow); o payload padrão é de 2023.</summary>
    private static string PayloadTextoAgora(string wamid, string texto) =>
        PayloadTexto(wamid, texto).Replace("\"timestamp\":\"1700000000\"", $"\"timestamp\":\"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\"");

    private static string PayloadTexto(string wamid, string texto) => """
        {"entry":[{"changes":[{"value":{
            "metadata":{"phone_number_id":"__PHONE__"},
            "contacts":[{"profile":{"name":"Fulano"},"wa_id":"__WAID__"}],
            "messages":[{"from":"__WAID__","id":"__WAMID__","timestamp":"1700000000","type":"text","text":{"body":"__TEXTO__"}}]
        }}]}]}
        """
        .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId)
        .Replace("__WAMID__", wamid).Replace("__TEXTO__", texto);

    private static string PayloadImagem(string wamid, string mediaId) => """
        {"entry":[{"changes":[{"value":{
            "metadata":{"phone_number_id":"__PHONE__"},
            "contacts":[{"profile":{"name":"Fulano"},"wa_id":"__WAID__"}],
            "messages":[{"from":"__WAID__","id":"__WAMID__","timestamp":"1700000000","type":"image","image":{"id":"__MEDIA__","mime_type":"image/jpeg"}}]
        }}]}]}
        """
        .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId)
        .Replace("__WAMID__", wamid).Replace("__MEDIA__", mediaId);

    private static string PayloadBotaoAcao(string wamid, string botaoId) => """
        {"entry":[{"changes":[{"value":{
            "metadata":{"phone_number_id":"__PHONE__"},
            "contacts":[{"profile":{"name":"Fulano"},"wa_id":"__WAID__"}],
            "messages":[{"from":"__WAID__","id":"__WAMID__","timestamp":"1700000000","type":"interactive","interactive":{"type":"button_reply","button_reply":{"id":"__BOTAO__","title":"Confirmar"}}}]
        }}]}]}
        """
        .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId)
        .Replace("__WAMID__", wamid).Replace("__BOTAO__", botaoId);

    private static string PayloadStatus(string wamid, string status) => """
        {"entry":[{"changes":[{"value":{
            "metadata":{"phone_number_id":"__PHONE__"},
            "statuses":[{"id":"__WAMID__","status":"__STATUS__","recipient_id":"__WAID__"}]
        }}]}]}
        """
        .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId)
        .Replace("__WAMID__", wamid).Replace("__STATUS__", status);

    /// <summary>#1417: o que a loja respondeu pelo app WhatsApp Business do celular (coexistência).</summary>
    private static string PayloadEco(string wamid, string texto) => """
        {"entry":[{"changes":[{"field":"smb_message_echoes","value":{
            "messaging_product":"whatsapp",
            "metadata":{"display_phone_number":"551192703281","phone_number_id":"__PHONE__"},
            "message_echoes":[{"from":"551192703281","to":"__WAID__","id":"__WAMID__","timestamp":"1700000100","type":"text","text":{"body":"__TEXTO__"}}]
        }}]}]}
        """
        .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId)
        .Replace("__WAMID__", wamid).Replace("__TEXTO__", texto);

    // #1765-6: gravar a entrada não é ler. O "lida" vai à Meta quando a atendente abre a conversa (marcar-lida do console).
    // #2928 S2
    private static string PayloadComReferral(string wamid, string? sourceId, string? headline, string? ctwaClid)
    {
        var referral = sourceId is null && headline is null && ctwaClid is null
            ? ""
            : $$"""
                ,"referral":{"source_url":"https://fb.me/x","source_id":"{{sourceId}}","source_type":"ad","headline":"{{headline}}","ctwa_clid":"{{ctwaClid}}"}
                """;
        return PayloadTexto(wamid, "Oi, vi o anuncio").Replace("\"text\":{\"body\":\"Oi, vi o anuncio\"}", "\"text\":{\"body\":\"Oi, vi o anuncio\"}" + referral);
    }

    [Fact]
    public async Task MensagemDeAnuncioGravaAOrigemNaConversaNova()
    {
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        (await _useCase.ExecuteAsync(PayloadComReferral("wamid.ad1", "AD-1", "Bolo de pote", "CLID-1"))).Should().BeTrue();

        var origem = aberta!.OrigemAnuncio;
        origem.Should().NotBeNull();
        origem!.Plataforma.Should().Be(OrigemAnuncio.PlataformaMeta);
        origem.Via.Should().Be(OrigemAnuncio.ViaAnuncioWhatsApp);
        origem.IdAnuncio.Should().Be("AD-1");
        origem.TituloAnuncio.Should().Be("Bolo de pote");
        // ctwa_clid desligado: a política de privacidade do site (privacidade.html:80) ainda não registra a base legal (spec, riscos).
        origem.TipoIdClique.Should().BeNull();
        origem.IdClique.Should().BeNull();
        origem.CapturadaEm.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1700000000));
    }

    [Fact]
    public async Task MensagemSemAnuncioDeixaAConversaSemOrigem()
    {
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        (await _useCase.ExecuteAsync(PayloadTexto("wamid.semad", "Oi"))).Should().BeTrue();

        aberta!.OrigemAnuncio.Should().BeNull();
    }

    [Fact]
    public async Task SegundoAnuncioSubstituiOPrimeiro()
    {
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());
        (await _useCase.ExecuteAsync(PayloadComReferral("wamid.ad2", "AD-1", "Primeiro", "CLID-1"))).Should().BeTrue();
        _conversaRepository.ObterAbertaPorContatoComLockAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, aberta!.Id, Arg.Any<CancellationToken>()).Returns(aberta);

        (await _useCase.ExecuteAsync(PayloadComReferral("wamid.ad3", "AD-2", "Segundo", "CLID-2"))).Should().BeTrue();
        aberta.OrigemAnuncio!.IdAnuncio.Should().Be("AD-2");
        aberta.OrigemAnuncio.TituloAnuncio.Should().Be("Segundo");

        (await _useCase.ExecuteAsync(PayloadTexto("wamid.semad2", "Outra"))).Should().BeTrue();
        aberta.OrigemAnuncio!.IdAnuncio.Should().Be("AD-2", "mensagem sem referral não apaga a origem");
    }

    [Fact]
    public async Task EntradaDoClienteNaoMarcaLidaNaMeta()
    {
        var completo = await _useCase.ExecuteAsync(PayloadTexto("wamid.lida1", "tem nhoque?"));

        completo.Should().BeTrue();
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Entrada && m.ExternoId == "wamid.lida1"), Arg.Any<CancellationToken>());
        await _cloudClient.DidNotReceiveWithAnyArgs().MarcarComoLidaAsync(default!, default);
    }

    [Fact]
    public async Task EcoDoAppViraSaidaDaDonaEAssumeSemDispararOAgente()
    {
        var conversa = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5));
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(conversa);

        var completo = await _useCase.ExecuteAsync(PayloadEco("wamid.eco1", "Já separo o seu bolo"));

        completo.Should().BeTrue();
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Saida && m.Autor == AutorMensagem.Dona
                && m.ExternoId == "wamid.eco1" && m.Texto == "Já separo o seu bolo" && m.Status == StatusMensagem.Enviada),
            Arg.Any<CancellationToken>());
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida, "a loja respondeu pelo celular: o agente não fala por cima");
        conversa.NaoLidas.Should().Be(0);
        await _unitOfWork.Received(1).CommitAsync();
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _cloudClient.DidNotReceiveWithAnyArgs().MarcarComoLidaAsync(default!, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task EcoDuplicadoEIgnorado()
    {
        var existente = Mensagem.Saida(_empresaId, Guid.NewGuid(), AutorMensagem.Dona, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", "wamid.eco2");
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, "wamid.eco2", Arg.Any<CancellationToken>()).Returns(existente);

        var completo = await _useCase.ExecuteAsync(PayloadEco("wamid.eco2", "Oi"));

        completo.Should().BeTrue();
        await _conversaRepository.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task EcoSemConversaAbertaAbreAConversaJaComADona()
    {
        await _useCase.ExecuteAsync(PayloadEco("wamid.eco3", "Bom dia! Seu pedido saiu."));

        await _conversaRepository.Received(1).AddAsync(
            Arg.Is<Conversa>(c => c.ContatoIdExterno == ContatoWaId && c.Situacao == SituacaoConversa.Assumida
                && c.UltimaMensagemEntradaEm == null),
            Arg.Any<CancellationToken>());
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _publicadorEventos.DidNotReceiveWithAnyArgs().PublicarAsync<ConversaAbertaEvent>(
            default, default!, default!, default, default!, default, default, default, default);
    }

    /// <summary>
    /// #1765-5: o cliente escreve depois do encerramento com o pedido ainda em andamento. A conversa anterior volta
    /// (como em <c>ReabrirConversaUseCase</c>), em vez de nascer outra sem o pedido.
    /// </summary>
    [Fact]
    public async Task EntradaDepoisDoEncerramentoComPedidoEmAndamentoReabreAConversa()
    {
        var pedido = Pedido.Criar(_empresaId, origem: "whatsapp");
        pedido.Status = StatusPedidoMapper.Preparando;
        var encerrada = ConversaEncerradaComPedido(pedido.Id);
        _pedidoRepository.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.reabre1", "Mudou o horário?"));

        await _conversaRepository.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        encerrada.EstaAberta.Should().BeTrue();
        encerrada.PedidoEmAndamentoId.Should().Be(pedido.Id);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.ConversaId == encerrada.Id && m.Texto == "Mudou o horário?"), Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task EntradaDepoisDoEncerramentoComPedidoEntregueAbreOutraConversa()
    {
        var pedido = Pedido.Criar(_empresaId, origem: "whatsapp");
        pedido.Status = StatusPedidoMapper.Entregue;
        var encerrada = ConversaEncerradaComPedido(pedido.Id);
        _pedidoRepository.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.reabre2", "Oi de novo"));

        await _conversaRepository.Received(1).AddAsync(Arg.Any<Conversa>(), Arg.Any<CancellationToken>());
        encerrada.EstaAberta.Should().BeFalse();
    }

    private Conversa ConversaEncerradaComPedido(Guid pedidoId)
    {
        var encerrada = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddHours(-3), "Fulano");
        encerrada.RegistrarEntrada(DateTime.UtcNow.AddHours(-3));
        encerrada.DefinirPedidoEmAndamento(pedidoId);
        encerrada.Encerrar(DateTime.UtcNow.AddHours(-1));
        _conversaRepository.ObterUltimaEncerradaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(encerrada);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, encerrada.Id, Arg.Any<CancellationToken>()).Returns(encerrada);
        return encerrada;
    }

    [Fact]
    public async Task TextoEnfileiraAgente()
    {
        await _useCase.ExecuteAsync(PayloadTexto("wamid.texto1", "Oi, tudo bem?"));

        await _conversaRepository.Received(1).AddAsync(Arg.Any<Conversa>(), Arg.Any<CancellationToken>());
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.TipoConteudo == TipoConteudoMensagem.Texto && m.Texto == "Oi, tudo bem?"),
            Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(
            FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: true, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequisicaoCanceladaDepoisDeGravarAindaEnfileiraOAgente()
    {
        // #2280: a Meta desiste da requisição enquanto a entrada grava. A reentrega acha a mensagem e não refaz os
        // efeitos, então o turno do agente, o "processado" e o aviso ao console não podem depender do token da requisição.
        using var requisicao = new CancellationTokenSource();
        _conversaRepository.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>())
            .Returns(_ => { requisicao.Cancel(); return Task.CompletedTask; });
        _webhookRecebidoRepository.MarcarProcessadoAsync(Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ci => { ci.ArgAt<CancellationToken>(3).ThrowIfCancellationRequested(); return Task.CompletedTask; });
        _eventPublisher.PublicarAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<object>(), Arg.Any<CancellationToken>())
            .Returns(ci => { ci.ArgAt<CancellationToken>(3).ThrowIfCancellationRequested(); return Task.CompletedTask; });

        await _useCase.ExecuteAsync(PayloadTexto("wamid.cancelada1", "Oi, tudo bem?"), requisicao.Token);

        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: true, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        // O catch dos efeitos engole a exceção do publicador; só o token recebido prova que ele não veio cancelado.
        await _eventPublisher.Received(1).PublicarAsync("conversa.mensagem_recebida", _empresaId, Arg.Any<object>(),
            Arg.Is<CancellationToken>(t => !t.IsCancellationRequested));
    }

    [Fact]
    public async Task TextoAcimaDoLimiteEGravadoCortado()
    {
        // #1615: o texto longo estourava a regra do domínio, o webhook respondia 200 e a mensagem sumia.
        await _useCase.ExecuteAsync(PayloadTexto("wamid.longo1", new string('a', Mensagem.TextoTamanhoMaximo + 500)));

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Texto!.Length == Mensagem.TextoTamanhoMaximo && m.Texto.EndsWith('…')),
            Arg.Any<CancellationToken>());
        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: true, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InterativoSemBotaoEGravadoComoOutro()
    {
        // #1615: resposta de lista não traz button_reply; sem o id, "Botao" estourava a regra e a mensagem sumia.
        var payload = PayloadBotaoAcao("wamid.lista1", "x")
            .Replace("\"type\":\"button_reply\",\"button_reply\":{\"id\":\"x\",\"title\":\"Confirmar\"}",
                     "\"type\":\"nfm_reply\",\"nfm_reply\":{\"name\":\"flow\"}");

        await _useCase.ExecuteAsync(payload);

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.TipoConteudo == TipoConteudoMensagem.Outro && m.ExternoId == "wamid.lista1"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BotaoAcaoNaoChamaAgente()
    {
        await _useCase.ExecuteAsync(PayloadBotaoAcao("wamid.botao1", "acao:confirmar_endereco:123"));

        await _queueService.DidNotReceiveWithAnyArgs().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, default(ProcessarTurnoAgenteJob)!);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.BotaoId == "acao:confirmar_endereco:123"), Arg.Any<CancellationToken>());
        // S06: o roteador resolveu a ação (stub que escala até a S14) sem enfileirar o agente.
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.Texto!.Contains("confirmou o endereço 123")),
            Arg.Any<CancellationToken>());
    }

    private static string PayloadAudio(string wamid, string mediaId) =>
        PayloadImagem(wamid, mediaId).Replace("\"type\":\"image\",\"image\"", "\"type\":\"audio\",\"audio\"")
            .Replace("image/jpeg", "audio/ogg");

    [Fact]
    public async Task AudioComTranscritor_NaoEnfileiraTurnoNoWebhook()
    {
        // #1406: o turno sai do job de midia depois da transcricao, senao o agente responde ao "[audio recebido]".
        var transcritor = Substitute.For<EasyStock.Application.Ports.Output.Ai.ITranscritorAudio>();
        transcritor.Disponivel.Returns(true);

        await CriarUseCase(transcritor).ExecuteAsync(PayloadAudio("wamid.audio1", "media-a"));

        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.MidiaWhatsApp, Arg.Any<ArmazenarMidiaWhatsAppJob>());
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    [Fact]
    public async Task AudioSemTranscritor_EnfileiraTurnoNoWebhook()
    {
        var transcritor = Substitute.For<EasyStock.Application.Ports.Output.Ai.ITranscritorAudio>();
        transcritor.Disponivel.Returns(false);

        await CriarUseCase(transcritor).ExecuteAsync(PayloadAudio("wamid.audio2", "media-b"));

        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    [Fact]
    public async Task ImagemArmazena()
    {
        await _useCase.ExecuteAsync(PayloadImagem("wamid.imagem1", "media-1"));

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.TipoConteudo == TipoConteudoMensagem.Imagem), Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(
            FilaAtendimentoNomes.MidiaWhatsApp,
            Arg.Is<ArmazenarMidiaWhatsAppJob>(j => j.Wamid == "wamid.imagem1" && j.MediaId == "media-1"));
    }

    [Fact]
    public async Task WamidDuplicadoNaoReprocessa()
    {
        var wamid = "wamid.dup1";
        var jaProcessado = WebhookRecebido.Criar("meta_whatsapp", wamid, "hash");
        jaProcessado.MarcarProcessado(sucesso: true);

        _webhookRecebidoRepository
            .TryRegistrarAsync("meta_whatsapp", wamid, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WebhookRecebido?)null);
        _webhookRecebidoRepository.ObterAsync("meta_whatsapp", wamid, Arg.Any<CancellationToken>())
            .Returns(jaProcessado);

        await _useCase.ExecuteAsync(PayloadTexto(wamid, "Oi de novo"));

        await _conversaRepository.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
        await _queueService.DidNotReceiveWithAnyArgs().EnqueueAsync(default!, default(ProcessarTurnoAgenteJob)!);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("failed")]
    public async Task StatusParaMensagemRecebidaDoClienteEIgnoradoSemDerrubarOWebhook(string status)
    {
        // #2746: o provedor pode mandar status para o id de uma mensagem de ENTRADA; o domínio só aceita Saida.
        const string wamid = "wamid.entrada-com-status";
        var mensagem = Mensagem.Entrada(_empresaId, Guid.NewGuid(), DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", wamid);
        var statusAntes = mensagem.Status;
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, wamid, Arg.Any<CancellationToken>()).Returns(mensagem);

        var acao = () => _useCase.ExecuteAsync(PayloadStatus(wamid, status));

        await acao.Should().NotThrowAsync();
        mensagem.Status.Should().Be(statusAntes);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task StatusAtualizaMensagem()
    {
        var wamid = "wamid.status1";
        var mensagem = Mensagem.Saida(_empresaId, Guid.NewGuid(), AutorMensagem.Agente, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", wamid);
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, wamid, Arg.Any<CancellationToken>()).Returns(mensagem);

        await _useCase.ExecuteAsync(PayloadStatus(wamid, "read"));

        mensagem.Status.Should().Be(StatusMensagem.Lida);
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task StatusFalhouGravaErro()
    {
        var wamid = "wamid.status2";
        var mensagem = Mensagem.Saida(_empresaId, Guid.NewGuid(), AutorMensagem.Agente, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", wamid);
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, wamid, Arg.Any<CancellationToken>()).Returns(mensagem);

        var payload = """
            {"entry":[{"changes":[{"value":{
                "metadata":{"phone_number_id":"__PHONE__"},
                "statuses":[{"id":"__WAMID__","status":"failed","recipient_id":"__WAID__","errors":[{"title":"Message undeliverable"}]}]
            }}]}]}
            """
            .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId).Replace("__WAMID__", wamid);

        await _useCase.ExecuteAsync(payload);

        mensagem.Status.Should().Be(StatusMensagem.Falhou);
        mensagem.Erro.Should().Be("Falha no canal (sem código da Meta).", "#1765-11: o título em inglês fica só no log");
        mensagem.ProximoReenvioEm.Should().BeNull("sem código da Meta não há como saber se é temporária");
    }

    [Theory]
    [InlineData(131000, true)]
    [InlineData(130429, true)]
    [InlineData(131016, true)]
    [InlineData(133004, true)]
    [InlineData(131030, false)]
    [InlineData(131026, false)]
    [InlineData(131047, false)]
    [InlineData(131051, false)]
    public async Task StatusFalhouAgendaReenvioSoQuandoTemporario(int codigo, bool agenda)
    {
        var wamid = "wamid.falha" + codigo;
        var mensagem = Mensagem.Saida(_empresaId, Guid.NewGuid(), AutorMensagem.Dona, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", wamid);
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, wamid, Arg.Any<CancellationToken>()).Returns(mensagem);

        var payload = """
            {"entry":[{"changes":[{"value":{
                "metadata":{"phone_number_id":"__PHONE__"},
                "statuses":[{"id":"__WAMID__","status":"failed","recipient_id":"__WAID__","errors":[{"code":__COD__,"title":"Re-engagement message"}]}]
            }}]}]}
            """
            .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId).Replace("__WAMID__", wamid)
            .Replace("__COD__", codigo.ToString());

        await _useCase.ExecuteAsync(payload);

        mensagem.Status.Should().Be(StatusMensagem.Falhou);
        mensagem.Erro.Should().Be($"Falha no canal (código Meta {codigo}).");
        (mensagem.ProximoReenvioEm is not null).Should().Be(agenda);
    }

    [Fact]
    public async Task PhoneNumberIdDesconhecidoRegistraFalha()
    {
        _empresaRepository.GetByWhatsAppPhoneNumberIdAsync("PHONE-DESCONHECIDO", Arg.Any<CancellationToken>())
            .Returns((Empresa?)null);

        var payload = """
            {"entry":[{"changes":[{"value":{
                "metadata":{"phone_number_id":"PHONE-DESCONHECIDO"},
                "messages":[{"from":"5511999998888","id":"wamid.x","timestamp":"1700000000","type":"text","text":{"body":"oi"}}]
            }}]}]}
            """;

        await _useCase.ExecuteAsync(payload);

        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: false, "empresa_desconhecida", Arg.Any<CancellationToken>());
        await _conversaRepository.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
    }

    [Fact]
    public async Task PrimeiraMensagemSaudaAntesDoAgente()
    {
        var existente = ClienteEntity.Criar(_empresaId, "Maria Silva");
        _clienteStorefrontRepository
            .GetByTelefoneHashAsync(_empresaId, ClienteOtp.CalcularTelefoneHash("+" + ContatoWaId), Arg.Any<CancellationToken>())
            .Returns(existente);

        var ordem = new List<string>();
        var relogio = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? saudacaoEm = null;
        string? textoSaudacao = null;
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                saudacaoEm ??= relogio.Elapsed;
                textoSaudacao = ci.ArgAt<string>(1);
                ordem.Add("saudacao");
                return new EnvioWhatsAppResult("wamid.saudacao");
            });
        await _queueService.EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Do<ProcessarTurnoAgenteJob>(_ => ordem.Add("agente")));
        Conversa? conversaAberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversaAberta = c), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadTexto("wamid.primeira", "Oi"));

        ordem.Should().Equal("saudacao", "agente");
        saudacaoEm.Should().NotBeNull().And.BeLessThan(TimeSpan.FromSeconds(5));
        textoSaudacao.Should().Contain("Maria").And.NotContain("/cardapio"); // #2544 (D1): o link não vai na saudação
        conversaAberta!.ClienteId.Should().Be(existente.Id);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Saida && m.Autor == AutorMensagem.Sistema
                                  && m.ExternoId == "wamid.saudacao" && m.Texto == textoSaudacao),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaudacaoMarcaASaidaNaConversaAntesDeChamarOCanal()
    {
        // #2072: a saudação de reserva do outbox (#2004) só sai se a conversa não tem saída depois da entrada. O envio
        // pode demorar (na ponte do WAHA há "digitando" antes); sem a marca gravada antes da rede, o cliente novo
        // recebia duas saudações.
        Conversa? conversaAberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversaAberta = c), Arg.Any<CancellationToken>());
        var commitsComSaida = 0;
        _unitOfWork.When(u => u.CommitAsync()).Do(_ =>
        {
            if (conversaAberta is { } c && c.UltimaMensagemEm > c.UltimaMensagemEntradaEm) commitsComSaida++;
        });
        bool? saidaGravadaAntesDoEnvio = null;
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                saidaGravadaAntesDoEnvio ??= commitsComSaida > 0;
                return new EnvioWhatsAppResult("wamid.saudacao");
            });

        await _useCase.ExecuteAsync(PayloadTexto("wamid.primeira", "Oi"));

        saidaGravadaAntesDoEnvio.Should().BeTrue();
    }

    [Fact]
    public async Task PrimeiraMensagemDeClienteBloqueadoEscalaSemSaudacaoNemAgente()
    {
        var bloqueado = ClienteEntity.Criar(_empresaId, "Maria Silva");
        bloqueado.Bloquear("golpe do Pix", DateTime.UtcNow.AddDays(-1));
        _clienteStorefrontRepository
            .GetByTelefoneHashAsync(_empresaId, ClienteOtp.CalcularTelefoneHash("+" + ContatoWaId), Arg.Any<CancellationToken>())
            .Returns(bloqueado);
        Conversa? conversaAberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversaAberta = c), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadTexto("wamid.bloqueado", "Oi"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        conversaAberta!.Situacao.Should().Be(SituacaoConversa.Assumida);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.ExternoId == null
                                  && m.Texto!.Contains("cliente bloqueado: golpe do Pix")),
            Arg.Any<CancellationToken>());
        await _notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.ConversaEscalada, _empresaId,
            Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task ConversaNovaDePessoaEncaminhadaNasceComAEquipeSemSaudacaoNemAgente()
    {
        // #2249: depois de encaminhada à responsável, a pessoa não recebe saudação de cliente nem o cardápio.
        var pausado = ClienteEntity.Criar(_empresaId, "Joao Fornecedor");
        pausado.PausarAtendimentoAutomatico("orçamento de embalagens", DateTime.UtcNow.AddDays(-1));
        _clienteStorefrontRepository
            .GetByTelefoneHashAsync(_empresaId, ClienteOtp.CalcularTelefoneHash("+" + ContatoWaId), Arg.Any<CancellationToken>())
            .Returns(pausado);
        Conversa? conversaAberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversaAberta = c), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadTexto("wamid.pausado", "Oi, alguma novidade?"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        conversaAberta!.Situacao.Should().Be(SituacaoConversa.Assumida);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.Texto!.Contains("orçamento de embalagens")),
            Arg.Any<CancellationToken>());
        await _notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.ConversaEscalada, _empresaId,
            Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PrimeiraMensagemDeDesconhecidoSaudaPrimeiroContatoECriaLead()
    {
        string? textoSaudacao = null;
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Do<string>(t => textoSaudacao = t), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.saudacao"));

        await _useCase.ExecuteAsync(PayloadTexto("wamid.lead", "Oi"));

        await _clienteRepository.Received(1).AddAsync(Arg.Is<ClienteEntity>(c => c.Nome == "Fulano" && c.OrderCount == 0));
        textoSaudacao.Should().StartWith(ConfiguracaoAtendimento.CriarPadrao(_empresaId).SaudacaoPrimeiroContato.Split('{')[0]);
    }

    [Fact]
    public async Task PrimeiraMensagemForaDoHorarioMandaOAvisoDoExpedienteNoLugarDaSaudacao()
    {
        // #1474 B3: 00:00 em São Paulo, expediente das 08 às 22 h. A frase de espera ("já te ajudo") prometeria
        // uma resposta que não vem; sai o aviso do expediente, com {abre} preenchido.
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 3, 0, 0, TimeSpan.Zero));
        var expediente = ExpedienteLoja.CriarPadrao(_empresaId);
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(expediente);
        string? enviado = null;
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Do<string>(t => enviado = t), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.expediente"));

        await _useCase.ExecuteAsync(PayloadTexto("wamid.madrugada", "Oi"));

        enviado.Should().Be(expediente.MensagemParaCliente(_relogio.GetUtcNow().UtcDateTime))
            .And.Contain("hoje às 08:00")
            .And.NotContain(ConfiguracaoAtendimento.CriarPadrao(_empresaId).FraseEspera);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.ExternoId == "wamid.expediente" && m.Texto == enviado),
            Arg.Any<CancellationToken>());
    }

    // #3683: loja fechada às 00:00 de São Paulo. O aviso ao cliente já sai pela saudação; aqui nasce o lembrete e a equipe é avisada.
    private (ProcessarEventoWhatsAppUseCase UseCase, EasyStock.Application.Tests.UseCases.Atendimento.Lembretes.LembreteRepositoryEmMemoria Lembretes)
        CenarioLojaFechada()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 3, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        var lembretes = new EasyStock.Application.Tests.UseCases.Atendimento.Lembretes.LembreteRepositoryEmMemoria();
        return (CriarUseCase(lembretes: lembretes), lembretes);
    }

    [Fact]
    public async Task PrimeiraEntradaComLojaFechada_CriaOLembreteDaAbertura_AvisaAEquipeUmaVez_ESoUmAvisoAoCliente()
    {
        var (useCase, lembretes) = CenarioLojaFechada();
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        await useCase.ExecuteAsync(PayloadTexto("wamid.fechada-lembrete", "Oi"));

        var lembrete = lembretes.Todos.Should().ContainSingle().Subject;
        lembrete.Tipo.Should().Be(EasyStock.Domain.Enums.Atendimento.TipoLembrete.LojaFechadaRetomar);
        lembrete.ConversaId.Should().Be(aberta!.Id);
        lembrete.VenceEm.Should().Be(new DateTime(2026, 10, 9, 11, 0, 0, DateTimeKind.Utc), "08:00 em São Paulo");
        await _notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.ConversaEscalada, _empresaId,
            Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>());
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.Texto!.StartsWith(EscalarConversaUseCase.PrefixoAviso)),
            Arg.Any<CancellationToken>());
        // O webhook não envia um segundo aviso ao cliente: só a saudação (aviso de expediente) sai.
        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PrimeiraEntradaComLojaAberta_NaoCriaLembreteNemAvisaAEquipe()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        var lembretes = new EasyStock.Application.Tests.UseCases.Atendimento.Lembretes.LembreteRepositoryEmMemoria();

        await CriarUseCase(lembretes: lembretes).ExecuteAsync(PayloadTexto("wamid.aberta-sem-lembrete", "Oi"));

        lembretes.Todos.Should().BeEmpty();
        await _notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default, default);
    }

    [Fact]
    public async Task ClienteBloqueadoComLojaFechada_SoEscala_SemLembreteNemSegundoAviso()
    {
        var (useCase, lembretes) = CenarioLojaFechada();
        var bloqueado = ClienteEntity.Criar(_empresaId, "Maria Silva");
        bloqueado.Bloquear("golpe do Pix", DateTime.UtcNow.AddDays(-1));
        _clienteStorefrontRepository
            .GetByTelefoneHashAsync(_empresaId, ClienteOtp.CalcularTelefoneHash("+" + ContatoWaId), Arg.Any<CancellationToken>())
            .Returns(bloqueado);

        await useCase.ExecuteAsync(PayloadTexto("wamid.bloqueado-fechada", "Oi"));

        lembretes.Todos.Should().BeEmpty();
        await _notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.ConversaEscalada, _empresaId,
            Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }

    [Fact]
    public async Task ConversaQueJaExiste_ComLojaFechada_NaoReivindicaNoWebhook()
    {
        var (useCase, lembretes) = CenarioLojaFechada();
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());
        await useCase.ExecuteAsync(PayloadTexto("wamid.fechada-1", "Oi"));
        _conversaRepository.ObterAbertaPorContatoComLockAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, aberta!.Id, Arg.Any<CancellationToken>()).Returns(aberta);
        _notificador.ClearReceivedCalls();

        await useCase.ExecuteAsync(PayloadTexto("wamid.fechada-2", "Ainda aí?"));

        lembretes.Todos.Should().ContainSingle("o da primeira entrada; a segunda mensagem é do turno");
        await _notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default, default);
    }

    [Fact]
    public async Task PrimeiraMensagemComALojaFechadaNaMaoMandaOAvisoDeLojaFechada()
    {
        var expediente = ExpedienteLoja.CriarPadrao(_empresaId);
        expediente.DefinirControle(EasyStock.Domain.Enums.Storefront.ControleManualLoja.ForcarFechada, null, DateTime.UtcNow);
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(expediente);
        string? enviado = null;
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Do<string>(t => enviado = t), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.fechada"));

        await _useCase.ExecuteAsync(PayloadTexto("wamid.fechada-na-mao", "Oi"));

        enviado.Should().Be(expediente.MensagemLojaFechada);
    }

    [Fact]
    public async Task PrimeiraMensagemComALojaAbertaMandaASaudacao()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        string? enviado = null;
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Do<string>(t => enviado = t), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.saudacao"));

        await _useCase.ExecuteAsync(PayloadTexto("wamid.meio-dia", "Oi"));

        var padrao = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        enviado.Should().StartWith("Olá, ").And.Contain("Seja bem-vindo! Em que posso te ajudar?")
            .And.NotContain("/cardapio")
            .And.NotContain(padrao.FraseEspera);
    }

    // ── #2004 atendimento-01: a automática de primeira entrada e a saudação direta não saem as duas ──────────

    private void LigarAutomatica(GatilhoAutomacao gatilho) =>
        _regrasAutomaticas.ObterPorGatilhoAsync(_empresaId, gatilho, Arg.Any<CancellationToken>())
            .Returns(RegraAutomatica.Criar(_empresaId, gatilho, "Texto da dona.", ligada: true, DateTime.UtcNow));

    [Fact]
    public async Task ForaDoHorarioComAutomaticaLigada_OAvisoDoExpedienteNaoSaiDuasVezes()
    {
        // 00:00 em São Paulo: sem a correção o cliente lia o aviso do expediente aqui e, em até 30 s, o da automática.
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 3, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        LigarAutomatica(GatilhoAutomacao.ForaDoHorario);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.dupla-fora", "Oi"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _publicadorEventos.Received(1).PublicarAsync(_empresaId, ConversaAbertaEvent.TipoEvento, "Conversa",
            Arg.Any<Guid>(), Arg.Any<ConversaAbertaEvent>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    [Fact]
    public async Task LojaFechadaNaMaoComAutomaticaLigada_OAvisoDeLojaFechadaNaoSaiDuasVezes()
    {
        var expediente = ExpedienteLoja.CriarPadrao(_empresaId);
        expediente.DefinirControle(EasyStock.Domain.Enums.Storefront.ControleManualLoja.ForcarFechada, null, DateTime.UtcNow);
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(expediente);
        LigarAutomatica(GatilhoAutomacao.LojaFechada);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.dupla-fechada", "Oi"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task LojaAbertaComPrimeiroContatoLigado_ASaudacaoNaoSaiDuasVezes()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        LigarAutomatica(GatilhoAutomacao.PrimeiroContato);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.dupla-aberta", "Oi"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task AutomaticaDeOutraSituacaoLigada_ASaudacaoSaiNormalmente()
    {
        // Só vale a regra da situação de agora: loja aberta usa o primeiro contato, não o fora do horário.
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        LigarAutomatica(GatilhoAutomacao.ForaDoHorario);
        LigarAutomatica(GatilhoAutomacao.LojaFechada);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.outra-regra", "Oi"));

        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SemPublicadorDeEventos_ASaudacaoSaiMesmoComAutomaticaLigada()
    {
        // Sem o outbox a automática não dispara; a saudação não pode ceder a quem não vai falar.
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        LigarAutomatica(GatilhoAutomacao.PrimeiroContato);
        var semOutbox = new ProcessarEventoWhatsAppUseCase(
            _empresaRepository, _featureFlagRepository, _configuracaoRepository, _conversaRepository,
            _webhookRecebidoRepository, _cloudClient, _queueService, _eventPublisher, _tenantContext, _unitOfWork,
            new IdentificarClientePorTelefoneUseCase(_clienteRepository, _clienteStorefrontRepository,
                _vinculos, NullLogger<IdentificarClientePorTelefoneUseCase>.Instance),
            new SaudacaoAtendimento(_storefrontRepository, new ConfigurationBuilder().Build()),
            new RoteadorAcoesBotao([], NullLogger<RoteadorAcoesBotao>.Instance),
            new OptOutPorPalavra(_consentimentoRepository, _conversaRepository, new ResolvedorCanal([_canalWhatsApp]),
                _unitOfWork, NullLogger<OptOutPorPalavra>.Instance),
            new EscalarConversaUseCase(_conversaRepository, _notificador, _eventPublisher),
            _expedientes, _relogio, NullLogger<ProcessarEventoWhatsAppUseCase>.Instance,
            publicadorEventos: null, transcritor: null, pedidos: _pedidoRepository, regrasAutomaticas: _regrasAutomaticas);

        await semOutbox.ExecuteAsync(PayloadTexto("wamid.sem-outbox", "Oi"));

        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConversaAbertaNaoRepeteSaudacao()
    {
        var aberta = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5), "Fulano");
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.DevolverAberta(aberta);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.segunda", "Quero um bolo"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _clienteRepository.DidNotReceiveWithAnyArgs().AddAsync(default!);
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    /// <summary>
    /// #1408: a loja chamou o cliente por modelo (conversa aberta pela loja, assumida, sem entrada). A resposta dele cai
    /// nesta conversa, abre a janela de 24 h, não dispara saudação e a conversa segue com a atendente.
    /// </summary>
    [Fact]
    public async Task RespostaAoModeloDaLojaCaiNaConversaIniciadaPelaLoja()
    {
        var iniciada = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddHours(-30), "Ana", Guid.NewGuid());
        iniciada.Assumir(DateTime.UtcNow.AddHours(-30), Guid.NewGuid());
        iniciada.RegistrarSaida(DateTime.UtcNow.AddHours(-30));
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(iniciada);
        _conversaRepository.DevolverAberta(iniciada);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.resposta", "Oi, quero sim"));

        await _conversaRepository.DidNotReceive().AddAsync(Arg.Any<Conversa>(), Arg.Any<CancellationToken>());
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.ConversaId == iniciada.Id && m.Direcao == DirecaoMensagem.Entrada), Arg.Any<CancellationToken>());
        // A janela conta do instante da Meta no payload (UsaInstanteDaMetaNaMensagemENaJanela).
        var resposta = DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime;
        iniciada.UltimaMensagemEntradaEm.Should().Be(resposta);
        iniciada.DentroDaJanela(resposta.AddHours(1)).Should().BeTrue("a resposta abre a janela de 24 h para texto livre");
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        iniciada.Situacao.Should().Be(SituacaoConversa.Assumida, "segue com a atendente que chamou");
    }

    /// <summary>
    /// #2992: na conversa assumida, o cliente diz que não quer mais o pedido que aguarda pagamento. A equipe é avisada
    /// uma vez e a conversa guarda a desistência, que é o que para o lembrete e o link novo daquele pedido.
    /// </summary>
    [Theory]
    [InlineData("não quero mais o pedido", 1)]
    [InlineData("pode mandar o pedido hoje", 0)]
    public async Task DesistenciaNaConversaAssumidaAvisaAEquipeUmaVez(string texto, int avisos)
    {
        var pedido = Pedido.Criar(_empresaId, origem: "whatsapp");
        pedido.Status = StatusPedidoMapper.AguardandoPagamento;
        _pedidoRepository.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);
        var assumida = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddHours(-2), "Ana", Guid.NewGuid());
        assumida.DefinirPedidoEmAndamento(pedido.Id);
        assumida.Assumir(DateTime.UtcNow.AddHours(-1), Guid.NewGuid());
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(assumida);
        _conversaRepository.DevolverAberta(assumida);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.desiste1", texto));
        await _useCase.ExecuteAsync(PayloadTexto("wamid.desiste2", texto));

        assumida.ClienteDesistiuDoPedido(pedido.Id).Should().Be(avisos == 1);
        await _notificador.Received(avisos).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento, _empresaId,
            Arg.Is<string>(p => p.Contains("O cliente desistiu do pedido") && p.Contains(assumida.Id.ToString())),
            assumida.Id, Arg.Any<CancellationToken>(), Arg.Any<string?>());
        await _conversaRepository.Received(2).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.ConversaId == assumida.Id && m.Direcao == DirecaoMensagem.Entrada), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FalhaNaSaudacaoNaoImpedeAgente()
    {
        _cloudClient.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<EnvioWhatsAppResult>(_ => throw new HttpRequestException("meta fora"));

        await _useCase.ExecuteAsync(PayloadTexto("wamid.falha", "Oi"));

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.Status == StatusMensagem.Falhou),
            Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _webhookRecebidoRepository.DidNotReceive().MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: false, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UsaInstanteDaMetaNaMensagemENaJanela()
    {
        // A Meta reentrega com atraso (API fora do ar): a janela de 24 h conta do envio do cliente,
        // não do processamento — senão o console manda texto livre que a Meta recusa (131047).
        var enviadaPeloCliente = DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime;
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadTexto("wamid.atrasada", "Oi"));

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.EnviadaEm == enviadaPeloCliente), Arg.Any<CancellationToken>());
        aberta!.UltimaMensagemEntradaEm.Should().Be(enviadaPeloCliente);
    }

    [Fact]
    public async Task FalhaAoGravarMensagemNaoLevaOWamidAoLog()
    {
        // #3607: o wamid carrega o contato; o log da falha leva só o rastro (o mesmo sha256 de webhook_recebido).
        const string wamid = "wamid.5511999998888_falha";
        var logger = new LoggerQueGuarda();
        _unitOfWork.CommitAsync().Returns<int>(_ => throw new InvalidOperationException("falha"));

        (await CriarUseCase(logger: logger).ExecuteAsync(PayloadTexto(wamid, "oi"))).Should().BeFalse();

        logger.Linhas.Should().ContainSingle(l => l.Contains("falha processando"))
            .Which.Should().NotContain(ContatoWaId).And.Contain(RastroWamid.De(wamid));
    }

    private const string WamidComContato = "wamid.551132654321_x";

    private static void AfirmarSoORastro(LoggerQueGuarda logger, string frase, string wamid = WamidComContato)
    {
        logger.Linhas.Should().ContainSingle(l => l.Contains(frase)).Which
            .Should().NotContain(wamid).And.NotContain("551132654321").And.Contain(RastroWamid.De(wamid));
    }

    [Fact]
    public async Task FalhaAoGravarEcoNaoLevaOWamidAoLog()
    {
        // #3609
        var logger = new LoggerQueGuarda();
        _unitOfWork.CommitAsync().Returns<int>(_ => throw new InvalidOperationException("falha"));

        await CriarUseCase(logger: logger).ExecuteAsync(PayloadEco(WamidComContato, "oi"));

        AfirmarSoORastro(logger, "falha gravando o eco");
    }

    [Fact]
    public async Task FalhaNoAvisoDoEcoAoConsoleNaoLevaOWamidAoLog()
    {
        var logger = new LoggerQueGuarda();
        _eventPublisher.PublicarAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<object>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("console fora"));

        await CriarUseCase(logger: logger).ExecuteAsync(PayloadEco(WamidComContato, "oi"));

        AfirmarSoORastro(logger, "aviso ao console falhou");
    }

    [Fact]
    public async Task FalhaNoPerfilDoClienteNaoLevaOWamidAoLog()
    {
        var logger = new LoggerQueGuarda();
        var crm = Substitute.For<IClienteCrmRepository>();
        crm.AdicionarNotaAsync(Arg.Any<ClienteNota>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("crm fora"));
        var useCase = CriarUseCase(perfil: new PerfilClienteWhatsApp(_clienteRepository, crm), logger: logger);

        await useCase.ExecuteAsync(PayloadTipo(WamidComContato, "location",
            "\"location\":{\"latitude\":-25.4284,\"longitude\":-49.2733,\"name\":\"Prédio azul\"}"));

        AfirmarSoORastro(logger, "perfil do cliente não foi completado");
    }

    [Fact]
    public async Task FalhaAoEnfileirarDepoisDaMensagemNaoLevaOWamidAoLog()
    {
        var logger = new LoggerQueGuarda();
        _queueService.EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>())
            .Returns<Task>(_ => throw new InvalidOperationException("fila fora"));

        await CriarUseCase(logger: logger).ExecuteAsync(PayloadTexto(WamidComContato, "quero pedir"));

        AfirmarSoORastro(logger, "falhou ao enfileirar");
    }

    [Fact]
    public async Task StatusDeWamidDesconhecidoNaoLevaOWamidAoLog()
    {
        var logger = new LoggerQueGuarda();

        await CriarUseCase(logger: logger).ExecuteAsync(PayloadStatus(WamidComContato, "read"));

        AfirmarSoORastro(logger, "wamid desconhecido");
    }

    [Fact]
    public async Task StatusDeMensagemQueNaoESaidaNaoLevaOWamidAoLog()
    {
        var logger = new LoggerQueGuarda();
        var mensagem = Mensagem.Entrada(_empresaId, Guid.NewGuid(), DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", WamidComContato);
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, WamidComContato, Arg.Any<CancellationToken>()).Returns(mensagem);

        await CriarUseCase(logger: logger).ExecuteAsync(PayloadStatus(WamidComContato, "read"));

        AfirmarSoORastro(logger, "não é de saída");
    }

    private sealed class LoggerQueGuarda : ILogger<ProcessarEventoWhatsAppUseCase>
    {
        public List<string> Linhas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Linhas.Add(formatter(state, exception) + " | " + string.Join(" | ",
                (state as IEnumerable<KeyValuePair<string, object?>>)?.Select(kv => $"{kv.Key}={kv.Value}") ?? []));
    }

    [Fact]
    public async Task FalhaDePersistenciaDescartaAlteracoesEPedeReenvio()
    {
        // Ex.: dois POSTs concorrentes da 1ª mensagem de um contato novo — o segundo viola o índice
        // único da conversa aberta. Sem reenvio da Meta a mensagem se perderia.
        _unitOfWork.CommitAsync().Returns<int>(_ => throw new InvalidOperationException("23505 unique_violation"));

        var completo = await _useCase.ExecuteAsync(PayloadTexto("wamid.corrida", "quero pedir"));

        completo.Should().BeFalse();
        _unitOfWork.Received(1).DescartarAlteracoesPendentes();
        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: false, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FalhaNaPrimeiraMensagemNaoImpedeAsDemaisDoPayload()
    {
        var chamadas = 0;
        _unitOfWork.CommitAsync().Returns<int>(_ => ++chamadas == 1 ? throw new InvalidOperationException("falha") : 1);
        var payload = """
            {"entry":[{"changes":[{"value":{
                "metadata":{"phone_number_id":"__PHONE__"},
                "contacts":[{"profile":{"name":"Fulano"},"wa_id":"__WAID__"}],
                "messages":[
                  {"from":"__WAID__","id":"wamid.a","timestamp":"1700000000","type":"text","text":{"body":"um"}},
                  {"from":"__WAID__","id":"wamid.b","timestamp":"1700000001","type":"text","text":{"body":"dois"}}]
            }}]}]}
            """.Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId);

        var completo = await _useCase.ExecuteAsync(payload);

        completo.Should().BeFalse();
        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: true, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MensagemJaGravadaNaoDuplicaEMarcaSucesso()
    {
        // Reentrega de um wamid cuja mensagem já foi gravada (1ª tentativa em voo ou marcada como
        // falha depois do commit): não insere de novo — senão viola o índice único para sempre.
        var wamid = "wamid.jagravada";
        var registroEmVoo = WebhookRecebido.Criar("meta_whatsapp", wamid, "hash");
        _webhookRecebidoRepository
            .TryRegistrarAsync("meta_whatsapp", wamid, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WebhookRecebido?)null);
        _webhookRecebidoRepository.ObterAsync("meta_whatsapp", wamid, Arg.Any<CancellationToken>())
            .Returns(registroEmVoo);
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, wamid, Arg.Any<CancellationToken>())
            .Returns(Mensagem.Entrada(_empresaId, Guid.NewGuid(), DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", wamid));

        var completo = await _useCase.ExecuteAsync(PayloadTexto(wamid, "Oi"));

        completo.Should().BeTrue();
        await _conversaRepository.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
        await _queueService.DidNotReceiveWithAnyArgs().EnqueueAsync(default!, default(ProcessarTurnoAgenteJob)!);
        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            registroEmVoo.Id, sucesso: true, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RegraDeDominioVioladaNaoPedeReenvio()
    {
        // wa_id inválido nunca vai passar: pedir reenvio travaria o payload por 7 dias de retry.
        var payload = """
            {"entry":[{"changes":[{"value":{
                "metadata":{"phone_number_id":"__PHONE__"},
                "messages":[{"from":"123","id":"wamid.curto","timestamp":"1700000000","type":"text","text":{"body":"oi"}}]
            }}]}]}
            """.Replace("__PHONE__", PhoneNumberId);

        var completo = await _useCase.ExecuteAsync(payload);

        completo.Should().BeTrue();
        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: false, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SairDeClienteIdentificadoRevogaMarketingENaoAcionaAgente()
    {
        // S38: "sair" revoga o marketing do WhatsApp, confirma pelo canal e o agente não responde.
        var clienteId = Guid.NewGuid();
        var aberta = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5), "Fulano");
        aberta.VincularCliente(clienteId);
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.DevolverAberta(aberta);
        _consentimentoRepository.ListarDoClienteAsync(_empresaId, clienteId, Arg.Any<CancellationToken>())
            .Returns(new List<ConsentimentoContato>());

        await _useCase.ExecuteAsync(PayloadTexto("wamid.sair", "Sair"));

        await _consentimentoRepository.Received(1).AddAsync(
            Arg.Is<ConsentimentoContato>(c => c.Canal == CanalConversa.WhatsApp
                && c.Finalidade == FinalidadeContato.Marketing && c.Situacao == SituacaoConsentimento.Revogado),
            Arg.Any<CancellationToken>());
        await _canalWhatsApp.Received(1).EnviarTextoAsync(ContatoWaId, OptOutPorPalavra.Confirmacao, Arg.Any<CancellationToken>());
        await _queueService.DidNotReceiveWithAnyArgs().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, default(ProcessarTurnoAgenteJob)!);
    }

    [Fact]
    public async Task ConversaAbertaDeLeadProvisorioGanhaONomeDoPerfil()
    {
        // #2155: antes o nome do perfil só valia na conversa nova; o lead ficava "Cliente WhatsApp" para sempre.
        var lead = ClienteEntity.Criar(_empresaId, IdentificarClientePorTelefoneUseCase.NomePadraoLead);
        var aberta = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5));
        aberta.VincularCliente(lead.Id);
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.DevolverAberta(aberta);
        _clienteRepository.GetByIdAsync(_empresaId, lead.Id).Returns(lead);
        var useCase = CriarUseCase(perfil: new PerfilClienteWhatsApp(_clienteRepository, Substitute.For<IClienteCrmRepository>()));

        await useCase.ExecuteAsync(PayloadTexto("wamid.nome", "meu email é fulano@exemplo.com"));

        lead.Nome.Should().Be("Fulano");
        lead.Email.Should().Be("fulano@exemplo.com");
        await _unitOfWork.Received().CommitAsync();
        // #2838: conversa aberta também busca a foto; antes só a conversa nova buscava, e quem já conversava ficava sem.
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.FotoPerfilWhatsApp,
            Arg.Is<ColetarFotoPerfilWhatsAppJob>(j => j.EmpresaId == _empresaId && j.ClienteId == lead.Id && j.Contato == ContatoWaId));
    }

    [Fact]
    public async Task ConversaNovaDeClienteSemFotoBuscaAFotoDoPerfil()
    {
        var useCase = CriarUseCase(perfil: new PerfilClienteWhatsApp(_clienteRepository, Substitute.For<IClienteCrmRepository>()));

        await useCase.ExecuteAsync(PayloadTexto("wamid.foto", "oi"));

        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.FotoPerfilWhatsApp,
            Arg.Is<ColetarFotoPerfilWhatsAppJob>(j => j.EmpresaId == _empresaId && j.Contato == ContatoWaId && j.ClienteId != Guid.Empty));
    }

    [Fact]
    public async Task LocalizacaoDoClienteViraNotaNoPerfil()
    {
        var crm = Substitute.For<IClienteCrmRepository>();
        var useCase = CriarUseCase(perfil: new PerfilClienteWhatsApp(_clienteRepository, crm));

        await useCase.ExecuteAsync(PayloadTipo("wamid.local", "location",
            "\"location\":{\"latitude\":-25.4284,\"longitude\":-49.2733,\"name\":\"Prédio azul\"}"));

        await crm.Received(1).AdicionarNotaAsync(
            Arg.Is<ClienteNota>(n => n.Texto.Contains("maps?q=-25.4284,-49.2733") && n.Autor == "whatsapp"), Arg.Any<CancellationToken>());
    }

    private static string PayloadTipo(string wamid, string tipo, string conteudoJson) => """
        {"entry":[{"changes":[{"value":{
            "metadata":{"phone_number_id":"__PHONE__"},
            "contacts":[{"profile":{"name":"Fulano"},"wa_id":"__WAID__"}],
            "messages":[{"from":"__WAID__","id":"__WAMID__","timestamp":"1700000000","type":"__TIPO__",__CONTEUDO__}]
        }}]}]}
        """
        .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId)
        .Replace("__WAMID__", wamid).Replace("__TIPO__", tipo).Replace("__CONTEUDO__", conteudoJson);

    [Theory]
    [InlineData("reaction", "\"reaction\":{\"message_id\":\"wamid.saida\",\"emoji\":\"\ud83d\udc4d\"}")]
    [InlineData("unsupported", "\"errors\":[{\"code\":131051,\"title\":\"Message type unknown\"}]")]
    [InlineData("system", "\"system\":{\"body\":\"Cliente trocou de número\",\"type\":\"user_changed_number\"}")]
    public async Task ReacaoSemSuporteOuSistemaGravaSemAcionarAgente(string tipo, string conteudoJson)
    {
        // Issue 1285: o LLM respondia a um emoji. Fica gravado para a dona ver, sem turno do agente
        // e sem saudação ("já te respondo") que nada viria cumprir.
        await _useCase.ExecuteAsync(PayloadTipo($"wamid.{tipo}", tipo, conteudoJson));

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Entrada && m.TipoConteudo == TipoConteudoMensagem.Outro),
            Arg.Any<CancellationToken>());
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    // #2869: figurinha e vídeo sem legenda não trazem nada que o agente leia; o turno seria respondido no escuro.
    [Fact]
    public async Task FigurinhaNaoEnfileiraTurnoDoAgente()
    {
        await _useCase.ExecuteAsync(PayloadTipo("wamid.figurinha", "sticker",
            "\"sticker\":{\"id\":\"media-figurinha\",\"mime_type\":\"image/webp\"}"));

        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    [Fact]
    public async Task VideoSemLegendaNaoEnfileiraTurnoDoAgente()
    {
        await _useCase.ExecuteAsync(PayloadTipo("wamid.video", "video",
            "\"video\":{\"id\":\"media-video\",\"mime_type\":\"video/mp4\"}"));

        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    [Fact]
    public async Task VideoComLegendaEnfileiraTurnoDoAgente()
    {
        await _useCase.ExecuteAsync(PayloadTipo("wamid.video.legenda", "video",
            "\"video\":{\"id\":\"media-video\",\"mime_type\":\"video/mp4\",\"caption\":\"olha o defeito\"}"));

        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    [Fact]
    public async Task ConversaNovaAbertaPorBotaoAcaoNaoSaudaNemPublicaConversaAberta()
    {
        // Issue 1285: botão "acao:" de template (ex.: avaliação) numa conversa nova saía com a
        // saudação "já te respondo" e a automática de entrada, mas o agente nunca era enfileirado.
        await _useCase.ExecuteAsync(PayloadBotaoAcao("wamid.botao-novo", "acao:confirmar_endereco:123"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _publicadorEventos.DidNotReceiveWithAnyArgs().PublicarAsync<ConversaAbertaEvent>(
            default, default!, default!, default, default!, default, default, default, default);
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    [Fact]
    public async Task ConversaNovaPorTextoPublicaConversaAberta()
    {
        await _useCase.ExecuteAsync(PayloadTexto("wamid.texto-novo", "Oi"));

        await _publicadorEventos.Received(1).PublicarAsync(
            _empresaId, ConversaAbertaEvent.TipoEvento, "Conversa", Arg.Any<Guid>(), Arg.Any<ConversaAbertaEvent>(),
            Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StatusFalhouReentregueNaoGastaOutraTentativa()
    {
        // #1787: a Meta reentrega o mesmo "failed"; a segunda cópia não conta tentativa nem reagenda o reenvio.
        const string wamid = "wamid.falha-dupla";
        var mensagem = Mensagem.Saida(_empresaId, Guid.NewGuid(), AutorMensagem.Dona, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", wamid);
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, wamid, Arg.Any<CancellationToken>()).Returns(mensagem);
        var payload = """
            {"entry":[{"changes":[{"value":{
                "metadata":{"phone_number_id":"__PHONE__"},
                "statuses":[{"id":"__WAMID__","status":"failed","recipient_id":"__WAID__","errors":[{"code":131000,"title":"Falha da Meta"}]}]
            }}]}]}
            """
            .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId).Replace("__WAMID__", wamid);

        await _useCase.ExecuteAsync(payload);
        var agendado = mensagem.ProximoReenvioEm;
        await _useCase.ExecuteAsync(payload);

        mensagem.TentativasEnvio.Should().Be(1);
        mensagem.ProximoReenvioEm.Should().Be(agendado);
    }

    [Fact]
    public async Task FalhaNaAcaoDeBotaoDescartaAlteracoesPendentes()
    {
        // #1787: a ação pela metade não pode entrar no commit da próxima mensagem do lote.
        _conversaRepository.AddMensagemAsync(Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("banco caiu"));

        await _useCase.ExecuteAsync(PayloadBotaoAcao("wamid.botao-falha", "acao:confirmar_endereco:123"));

        _unitOfWork.Received().DescartarAlteracoesPendentes();
    }

    // ── #2885 (S75): saudação solta sem modelo ─────────────────────────────────────────────────────────────

    private readonly EasyStock.Application.Ports.Output.Persistence.Atendimento.ITurnoAgenteRepository _turnos =
        Substitute.For<EasyStock.Application.Ports.Output.Persistence.Atendimento.ITurnoAgenteRepository>();
    private readonly List<Mensagem> _historicoSemIa = [];

    private RespostaSemIa CriarRespostaSemIa()
    {
        // Assistente ligado na loja: com ele desligado a loja barra e nenhuma saudação dispensa o modelo.
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        configuracao.Ativo = true;
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(configuracao);
        var llm =Substitute.For<EasyStock.Application.Ports.Output.Ai.IAgenteLlmClient>();
        llm.Disponivel.Returns(true); llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        return new RespostaSemIa(_regrasAutomaticas, _configuracaoRepository, _conversaRepository, _clienteRepository, _turnos,
            llm, new ResolvedorCanal([_canalWhatsApp]), _unitOfWork, NullLogger<RespostaSemIa>.Instance,
            Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions()), null,
            new EnvioCardapioConversaService(_storefrontRepository,
                new LinkCardapioConversaService(new LinkCardapioConversaServiceTests.RepositorioEmMemoria(),
                    new SaudacaoAtendimento(_storefrontRepository, new ConfigurationBuilder().Build())),
                _cloudClient, _conversaRepository));
    }

    /// <summary>#3449 (S77): mensagem mista grava o cardápio como Sistema, para a entrada seguir pendente ao modelo.</summary>
    [Fact]
    public async Task PedidoDeCardapioEmMensagemMistaGravaSistemaEAEntradaFicaPendente()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa())
            .ExecuteAsync(PayloadTextoAgora("wamid.cardapio-autor", "oi, manda o cardápio e quanto é a entrega?"));

        await _conversaRepository.Received(1).AddMensagemAsync(Arg.Is<Mensagem>(m =>
            m.Direcao == DirecaoMensagem.Saida && m.Autor == AutorMensagem.Sistema && (m.Texto ?? "").Contains("Escolha os itens")),
            Arg.Any<CancellationToken>());
        await _conversaRepository.DidNotReceive().AddMensagemAsync(Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Agente),
            Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    /// <summary>#3449 (S77): com o Assistente desligado na loja, o pedido não manda o cardápio e o modelo segue.</summary>
    [Fact]
    public async Task PedidoDeCardapioComAssistenteDesligadoNaoManda()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        var respostaSemIa = CriarRespostaSemIa();
        var desligado = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        desligado.Ativo = false;
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(desligado);

        await CriarUseCase(respostaSemIa: respostaSemIa).ExecuteAsync(PayloadTextoAgora("wamid.cardapio-desligado", "manda o cardápio"));

        await _cloudClient.DidNotReceive().EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    /// <summary>#3449 (S77): conversa assumida pela equipe não recebe o cardápio automático.</summary>
    [Fact]
    public async Task PedidoDeCardapioEmConversaAssumidaPelaEquipeNaoManda()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        var assumida = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddHours(-2), "Ana", Guid.NewGuid());
        assumida.Assumir(DateTime.UtcNow.AddHours(-1), Guid.NewGuid());
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(assumida);
        _conversaRepository.DevolverAberta(assumida);

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.cardapio-humano", "manda o cardápio"));

        await _cloudClient.DidNotReceive().EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>#3449 (S77): "sair" é opt-out, não pedido de cardápio; quem revoga o marketing não recebe o cardápio automático.</summary>
    [Fact]
    public async Task SairNaoDisparaOCardapio()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.cardapio-sair", "sair"));

        await _cloudClient.DidNotReceive().EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>#2004: com a automática de primeiro contato ligada, ela fala no lugar do cardápio; o modelo segue.</summary>
    [Fact]
    public async Task PedidoDeCardapioComAAutomaticaDePrimeiroContatoCedeAELaEOModeloSegue()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        LigarAutomatica(GatilhoAutomacao.PrimeiroContato);

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.cardapio-automatica", "manda o cardápio"));

        await _cloudClient.DidNotReceive().EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    /// <summary>#3449 (S77): falha ao enviar o cardápio não é gravada como enviada; a mensagem segue para o modelo.</summary>
    [Fact]
    public async Task FalhaAoEnviarOCardapioNaoGravaEnvioESegueParaOModelo()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<EnvioWhatsAppResult>(_ => throw new InvalidOperationException("canal fora do ar"));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.cardapio-falha", "manda o cardápio"));

        await _conversaRepository.DidNotReceive().AddMensagemAsync(Arg.Is<Mensagem>(m => (m.Texto ?? "").Contains("Escolha os itens")),
            Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    /// <summary>#3449 (S77): com o Assistente desligado o cardápio não sai; a saudação mantém a frase de espera.</summary>
    [Fact]
    public async Task PedidoDeCardapioComAssistenteDesligadoMantemFraseDeEsperaNaSaudacao()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        var respostaSemIa = CriarRespostaSemIa();
        var desligado = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        desligado.Ativo = false;
        desligado.FraseEspera = "Já te respondo com calma.";
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(desligado);

        await CriarUseCase(respostaSemIa: respostaSemIa).ExecuteAsync(PayloadTextoAgora("wamid.cardapio-desligado-oi", "oi, manda o cardápio"));

        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Já te respondo com calma.")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.DidNotReceive().EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>#3449 (S77): "oi, manda o cardápio" dispensa o modelo, então a saudação sai sem a frase de espera.</summary>
    [Fact]
    public async Task PrimeiroContatoComOiEPedidoDeCardapioSaiSemFraseDeEspera()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        _clienteStorefrontRepository
            .GetByTelefoneHashAsync(_empresaId, ClienteOtp.CalcularTelefoneHash("+" + ContatoWaId), Arg.Any<CancellationToken>())
            .Returns(ClienteEntity.Criar(_empresaId, "Maria Silva"));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa())
            .ExecuteAsync(PayloadTextoAgora("wamid.cardapio-oi", "oi, manda o cardápio"));

        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Maria") && !t.Contains(ConfiguracaoAtendimento.FraseEsperaPadrao)),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    /// <summary>#3449 (S77): o pedido de cardápio sai pelo código com o link; dentro do expediente, sem o modelo quando é só o pedido.</summary>
    [Fact]
    public async Task PedidoDeCardapioSoMandaAComandaEDispensaOModelo()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.cardapio-so", "manda o cardápio"));

        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    /// <summary>#3449 (S77): pedido misto manda o cardápio e segue para o modelo.</summary>
    [Fact]
    public async Task PedidoDeCardapioEmMensagemMistaManda_MasSegueParaOModelo()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 15, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa())
            .ExecuteAsync(PayloadTextoAgora("wamid.cardapio-misto", "oi, manda o cardápio e quanto é a entrega?"));

        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    /// <summary>#3449 (S77): fora do expediente o cardápio não sai; o turno do modelo segue como hoje.</summary>
    [Fact]
    public async Task PedidoDeCardapioForaDoExpedienteNaoManda()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 3, 0, 0, TimeSpan.Zero));
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.cardapio-madrugada", "manda o cardápio"));

        await _cloudClient.DidNotReceive().EnviarTextoAsync(ContatoWaId, Arg.Is<string>(t => t.Contains("Escolha os itens")),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }

    [Fact]
    public async Task ConversaNovaComOiEAutomaticaDesligada_SaudacaoSemFraseDeEsperaESemModelo()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        var padrao = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        string? enviado = null;
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Do<string>(t => enviado = t), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.saudacao-sem-ia"));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.sem-ia-off", "Oi"));

        enviado.Should().StartWith("Olá, ").And.Contain("Seja bem-vindo! Em que posso te ajudar?").And.NotContain(padrao.FraseEspera);
        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _turnos.Received(1).AddAsync(Arg.Is<TurnoAgente>(t => t.Desfecho == DesfechoTurnoAgente.SemIa), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConversaNovaComOiEAutomaticaLigada_TurnoVaiParaOAgenteSemRegistroSemIa()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        LigarAutomatica(GatilhoAutomacao.PrimeiroContato);

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.sem-ia-on", "Oi"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _turnos.DidNotReceive().AddAsync(Arg.Any<TurnoAgente>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConversaNovaComPerguntaDeVerdade_SegueParaOAgenteComAFraseDeEspera()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        var padrao = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        string? enviado = null;
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Do<string>(t => enviado = t), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.saudacao-pedido"));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.sem-ia-pedido", "Oi, quero 2 bolos"));

        enviado.Should().NotContain(padrao.FraseEspera);
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _turnos.DidNotReceive().AddAsync(Arg.Any<TurnoAgente>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConversaParadaComOiERegraLigada_RespondeSemModeloENaoEnfileiraOAgente()
    {
        var conversa = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddHours(-1), "Ana Souza");
        conversa.RegistrarEntrada(DateTime.UtcNow.AddMinutes(-5));
        _historicoSemIa.Clear();
        _conversaRepository.ObterAbertaPorContatoComLockAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(conversa);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        _conversaRepository.AddMensagemAsync(Arg.Do<Mensagem>(m => _historicoSemIa.Add(m)), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        _conversaRepository.ObterComMensagensAsync(_empresaId, conversa.Id, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ConversaComMensagens(conversa, _historicoSemIa.ToList()));
        _regrasAutomaticas.ObterPorGatilhoAsync(_empresaId, GatilhoAutomacao.SaudacaoSolta, Arg.Any<CancellationToken>())
            .Returns(RegraAutomatica.Criar(_empresaId, GatilhoAutomacao.SaudacaoSolta, "Oi! Como posso te ajudar?", ligada: true, DateTime.UtcNow));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.parada-oi", "Oi"));

        await _canalWhatsApp.Received(1).EnviarTextoAsync(ContatoWaId, "Oi! Como posso te ajudar?", Arg.Any<CancellationToken>());
        await _queueService.DidNotReceive().EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _turnos.Received(1).AddAsync(Arg.Is<TurnoAgente>(t => t.Desfecho == DesfechoTurnoAgente.SemIa), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConversaNovaComOiEAutomaticaDesligadaEEnvioFalha_TurnoVaiParaOAgenteSemRegistroSemIa()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<Task<EnvioWhatsAppResult>>(_ => throw new HttpRequestException("canal indisponível"));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.sem-ia-falha", "Oi"));

        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
        await _turnos.DidNotReceive().AddAsync(Arg.Any<TurnoAgente>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConversaNovaComOiEFalhaAoDecidirOModelo_SaudacaoSaiEOTurnoVaiParaOAgente()
    {
        _expedientes.GetByEmpresaIdAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(_empresaId));
        _cloudClient.EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EnvioWhatsAppResult("wamid.saudacao-decisao"));
        _conversaRepository.ContarRespostasDoAgenteDesdeAsync(_empresaId, Arg.Any<Guid>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns<Task<int>>(_ => throw new InvalidOperationException("banco caiu"));

        await CriarUseCase(respostaSemIa: CriarRespostaSemIa()).ExecuteAsync(PayloadTextoAgora("wamid.sem-ia-decisao", "Oi"));

        await _cloudClient.Received(1).EnviarTextoAsync(ContatoWaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, Arg.Any<ProcessarTurnoAgenteJob>());
    }
}
