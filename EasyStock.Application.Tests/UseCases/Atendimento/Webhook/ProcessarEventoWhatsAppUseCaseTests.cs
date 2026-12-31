using EasyStock.Domain.Sales;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Webhook;
using EasyStock.Domain.ValueObjects;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Application.Seguranca;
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
    private readonly ILembreteRepository _lembretes = Substitute.For<ILembreteRepository>();
    private readonly EasyStock.Application.Services.Notifications.IContatoDaEquipeAvisada _equipe =
        Substitute.For<EasyStock.Application.Services.Notifications.IContatoDaEquipeAvisada>();
    private readonly IPedidoRepository _pedidoRepository = Substitute.For<IPedidoRepository>();
    // 12:00 em São Paulo: dentro do expediente padrão (08–22 h); quem testa loja fechada muda o relógio.
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 10, 8, 15, 0, 0, TimeSpan.Zero));
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly ProcessarEventoWhatsAppUseCase _useCase;

    public ProcessarEventoWhatsAppUseCaseTests()
    {
        // Antes de construir: o ResolvedorCanal indexa os adaptadores pelo Canal no construtor.
        _canalWhatsApp.Canal.Returns(CanalConversa.WhatsApp);
        _unitOfWork.SetupExecuteInTransactionSemRetry<(Conversa, Mensagem, bool)>();
        _unitOfWork.SetupExecuteInTransactionSemRetry<Mensagem?>();
        _unitOfWork.SetupExecuteInTransactionSemRetry<(Conversa, Mensagem)?>();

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
        _queueService.ReceivedCalls().Should().BeEmpty("sem atendimento automático, a entrada não enfileira nada");
    }

    private ProcessarEventoWhatsAppUseCase CriarUseCase(PerfilClienteWhatsApp? perfil = null,
        ILogger<ProcessarEventoWhatsAppUseCase>? logger = null) =>
        new ProcessarEventoWhatsAppUseCase(
            _empresaRepository, _featureFlagRepository, _configuracaoRepository, _conversaRepository,
            _webhookRecebidoRepository, _queueService, _eventPublisher, _tenantContext,
            _unitOfWork,
            new IdentificarClientePorTelefoneUseCase(
                _clienteRepository, _clienteStorefrontRepository,
                _vinculos, NullLogger<IdentificarClientePorTelefoneUseCase>.Instance),
            new OptOutPorPalavra(_consentimentoRepository, _conversaRepository, new ResolvedorCanal([_canalWhatsApp]),
                _unitOfWork, NullLogger<OptOutPorPalavra>.Instance),
            new EscalarConversaUseCase(_conversaRepository, _notificador, _eventPublisher),
            _relogio,
            logger ?? NullLogger<ProcessarEventoWhatsAppUseCase>.Instance,
            _publicadorEventos,
            _pedidoRepository,
            perfil,
            _notificador,
            lembreteLojaFechada: new LembreteDeLojaFechada(_lembretes, _expedientes),
            contatoDaEquipe: _equipe);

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

    /// <summary>#2885: a janela de 24 h lê o relógio real (DateTime.UtcNow); o payload padrão é de 2023.</summary>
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

    /// <summary>#2915: reação que a loja fez pelo celular sobre a mensagem <paramref name="alvo"/>.</summary>
    private static string PayloadEcoReacao(string wamid, string alvo) => """
        {"entry":[{"changes":[{"field":"smb_message_echoes","value":{
            "messaging_product":"whatsapp",
            "metadata":{"display_phone_number":"551192703281","phone_number_id":"__PHONE__"},
            "message_echoes":[{"from":"551192703281","to":"__WAID__","id":"__WAMID__","timestamp":"1700000100","type":"reaction","reaction":{"message_id":"__ALVO__","emoji":"x"}}]
        }}]}]}
        """
        .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", ContatoWaId)
        .Replace("__WAMID__", wamid).Replace("__ALVO__", alvo);

    /// <summary>#2915: o eco só grava para telefone com cadastro; este helper deixa o telefone do contato cadastrado.</summary>
    private Cliente ComClienteCadastrado()
    {
        var cliente = Cliente.Criar(_empresaId, "Cliente cadastrado");
        _clienteRepository.FindByTelefoneAsync(_empresaId, Arg.Any<string>()).Returns(cliente);
        return cliente;
    }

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
        ComClienteCadastrado();
        var conversa = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5));
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(conversa);

        var completo = await _useCase.ExecuteAsync(PayloadEco("wamid.eco1", "Já separo o seu bolo"));

        completo.Should().BeTrue();
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Saida && m.Autor == AutorMensagem.Dona
                && m.ExternoId == "wamid.eco1" && m.Texto == "Já separo o seu bolo" && m.Status == StatusMensagem.Enviada),
            Arg.Any<CancellationToken>());
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        conversa.AssumidaPorUsuarioId.Should().BeNull("a loja respondeu pelo celular: ninguém do console assume por isso");
        conversa.NaoLidas.Should().Be(0);
        await _unitOfWork.Received(1).CommitAsync();
        _queueService.ReceivedCalls().Should().BeEmpty("sem atendimento automático, a entrada não enfileira nada");
        await _cloudClient.DidNotReceiveWithAnyArgs().MarcarComoLidaAsync(default!, default);
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task EcoDeReacaoGravaALinhaSemAssumirNemMexerNaEspera()
    {
        ComClienteCadastrado();
        // #2915: reação feita pelo celular da loja é registro; não assume a conversa nem zera a espera do cliente.
        // O eco de PayloadEcoReacao traz timestamp 1700000100: a entrada vem antes dele, senão a saída não moveria nada.
        var cliente = DateTime.UnixEpoch.AddSeconds(1700000000);
        var conversa = Conversa.Abrir(_empresaId, ContatoWaId, cliente.AddMinutes(-5));
        conversa.RegistrarEntrada(cliente);
        var ultimaAntes = conversa.UltimaMensagemEm;
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(conversa);

        var completo = await _useCase.ExecuteAsync(PayloadEcoReacao("wamid.eco-reacao", "wamid.cliente1"));

        completo.Should().BeTrue();
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Saida && m.Autor == AutorMensagem.Dona
                && m.ExternoId == "wamid.eco-reacao"),
            Arg.Any<CancellationToken>());
        conversa.Situacao.Should().Be(SituacaoConversa.Assumida);
        conversa.UltimaMensagemEm.Should().Be(ultimaAntes);
        conversa.AguardaResposta.Should().BeTrue("a reação da loja não responde o cliente");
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
    public async Task EcoDeEnvioQueOConsoleGravouAntesDaTravaNaoGrava()
    {
        ComClienteCadastrado();
        // #3778: o console gravou a saída entre a 1ª conferência do wamid e a trava da conversa.
        var conversa = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5));
        var doConsole = Mensagem.Saida(_empresaId, conversa.Id, AutorMensagem.Atendente, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", "wamid.eco9");
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(conversa);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, "wamid.eco9", Arg.Any<CancellationToken>())
            .Returns((Mensagem?)null, doConsole);

        var completo = await _useCase.ExecuteAsync(PayloadEco("wamid.eco9", "Oi"));

        completo.Should().BeTrue();
        await _conversaRepository.Received(1).ObterPorIdComLockAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>());
        await _conversaRepository.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
        await _unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task EcoDeConversaEncerradaAntesDaTravaFicaNoHistoricoSemReabrir()
    {
        ComClienteCadastrado();
        var conversa = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5));
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(conversa);
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>())
            .Returns(_ => { conversa.Encerrar(DateTime.UtcNow); return conversa; });

        var completo = await _useCase.ExecuteAsync(PayloadEco("wamid.eco10", "Oi"));

        completo.Should().BeTrue();
        conversa.EstaAberta.Should().BeFalse();
        await _conversaRepository.Received(1).AddMensagemAsync(Arg.Is<Mensagem>(m => m.ExternoId == "wamid.eco10"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EcoSemConversaAbertaAbreAConversaJaComADona()
    {
        var cliente = ComClienteCadastrado();
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadEco("wamid.eco3", "Bom dia! Seu pedido saiu."));

        aberta.Should().NotBeNull();
        aberta!.ContatoIdExterno.Should().Be(ContatoWaId);
        aberta.Situacao.Should().Be(SituacaoConversa.Assumida);
        aberta.UltimaMensagemEntradaEm.Should().BeNull();
        aberta.ClienteId.Should().Be(cliente.Id, "o cliente cadastrado do telefone fica vinculado à conversa aberta pelo eco");
        _queueService.ReceivedCalls().Should().BeEmpty("sem atendimento automático, a entrada não enfileira nada");
        await _publicadorEventos.DidNotReceiveWithAnyArgs().PublicarAsync<ConversaAbertaEvent>(
            default, default!, default!, default, default!, default, default, default, default);
    }

    /// <summary>#2915: eco de número sem cadastro é descartado: nada é criado e o motivo vai ao log, com o telefone mascarado.</summary>
    [Fact]
    public async Task EcoDeNumeroSemCadastroEDescartadoSemCriarNada()
    {
        var logger = new LoggerQueGuarda();

        var completo = await CriarUseCase(logger: logger).ExecuteAsync(PayloadEco("wamid.eco-sem-cadastro", "Oi"));

        completo.Should().BeTrue();
        await _clienteRepository.DidNotReceiveWithAnyArgs().AddAsync(default!);
        await _conversaRepository.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _conversaRepository.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
        await _unitOfWork.DidNotReceive().CommitAsync();
        logger.Linhas.Should().ContainSingle(l => l.Contains(WebhookSemEfeito.EcoSemCliente));
        logger.Linhas.Should().NotContain(l => l.Contains(ContatoWaId), "o telefone completo nunca vai ao log");
    }

    /// <summary>#2915: conversa já aberta grava o eco mesmo sem cadastro para o telefone; o descarte vale só para abrir conversa nova.</summary>
    [Fact]
    public async Task EcoEmConversaAbertaSemCadastroGravaAFalaDaDona()
    {
        var conversa = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5));
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(conversa);

        var completo = await _useCase.ExecuteAsync(PayloadEco("wamid.eco-aberta-sem-cadastro", "Seu pedido saiu"));

        completo.Should().BeTrue();
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Saida && m.Autor == AutorMensagem.Dona
                && m.ExternoId == "wamid.eco-aberta-sem-cadastro"),
            Arg.Any<CancellationToken>());
        await _conversaRepository.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    /// <summary>#2915: o contato que fala depois de um eco descartado abre a conversa como qualquer entrada.</summary>
    [Fact]
    public async Task PrimeiraMensagemDoClienteDepoisDeEcoDescartadoAbreAConversa()
    {
        await _useCase.ExecuteAsync(PayloadEco("wamid.eco-antes", "Oi"));
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        (await _useCase.ExecuteAsync(PayloadTexto("wamid.entrada-depois", "Oi, tudo bem?"))).Should().BeTrue();

        aberta.Should().NotBeNull();
        aberta!.ContatoIdExterno.Should().Be(ContatoWaId);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Entrada && m.ExternoId == "wamid.entrada-depois"),
            Arg.Any<CancellationToken>());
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

    private static string PayloadAudio(string wamid, string mediaId) =>
        PayloadImagem(wamid, mediaId).Replace("\"type\":\"image\",\"image\"", "\"type\":\"audio\",\"audio\"")
            .Replace("image/jpeg", "audio/ogg");

    [Fact]
    public async Task ImagemRecebida_PrazoDaMidiaSaiDoRelogioInjetado()
    {
        Mensagem? gravada = null;
        await _conversaRepository.AddMensagemAsync(Arg.Do<Mensagem>(m => gravada = m), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadImagem("wamid.relogio1", "media-1"));

        gravada!.ProximaTentativaMidiaEm.Should().Be(_relogio.GetUtcNow().UtcDateTime + Mensagem.PrazoFilaMidia);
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
    public async Task TextoRecebido_GravaIncrementaNaoLidasEmiteSseENaoEnfileiraNada()
    {
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        (await _useCase.ExecuteAsync(PayloadTexto("wamid.regressao-texto", "Oi, tem lasanha?"))).Should().BeTrue();

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Entrada && m.Autor == AutorMensagem.Cliente
                && m.TipoConteudo == TipoConteudoMensagem.Texto && m.Texto == "Oi, tem lasanha?"),
            Arg.Any<CancellationToken>());
        aberta.Should().NotBeNull();
        aberta!.NaoLidas.Should().Be(1);
        aberta.Situacao.Should().Be(SituacaoConversa.Assumida, "a conversa nasce com a equipe, sem atendimento automático");
        await _eventPublisher.Received(1).PublicarAsync("conversa.mensagem_recebida", _empresaId, Arg.Any<object>(), Arg.Any<CancellationToken>());
        _queueService.ReceivedCalls().Should().BeEmpty("nada de job nem de resposta automática");
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task AudioRecebido_SoArmazenaAMidia_SemTranscricaoNemTurno()
    {
        await _useCase.ExecuteAsync(PayloadAudio("wamid.regressao-audio", "media-audio"));

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.TipoConteudo == TipoConteudoMensagem.Audio && m.Transcricao == null), Arg.Any<CancellationToken>());
        await _queueService.Received(1).EnqueueAsync(
            FilaAtendimentoNomes.MidiaWhatsApp, Arg.Is<ArmazenarMidiaWhatsAppJob>(j => j.Wamid == "wamid.regressao-audio"));
        _queueService.ReceivedCalls().Should().HaveCount(1, "só o job de mídia; ninguém transcreve nem responde o áudio");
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
        _queueService.ReceivedCalls().Should().BeEmpty("sem atendimento automático, a entrada não enfileira nada");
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
    /// #2992: o cliente diz que não quer mais o pedido que aguarda pagamento. A equipe é avisada uma vez e a conversa
    /// guarda a desistência, que é o que para o link novo daquele pedido.
    /// </summary>
    [Theory]
    [InlineData("não quero mais o pedido", 1)]
    [InlineData("pode mandar o pedido hoje", 0)]
    public async Task DesistenciaNaConversaAvisaAEquipeUmaVez(string texto, int avisos)
    {
        var pedido = Pedido.Criar(_empresaId, origem: "whatsapp");
        pedido.Status = StatusPedidoMapper.AguardandoPagamento;
        _pedidoRepository.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);
        var aberta = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddHours(-2), "Ana", Guid.NewGuid());
        aberta.DefinirPedidoEmAndamento(pedido.Id);
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.DevolverAberta(aberta);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.desiste1", texto));
        await _useCase.ExecuteAsync(PayloadTexto("wamid.desiste2", texto));

        aberta.ClienteDesistiuDoPedido(pedido.Id).Should().Be(avisos == 1);
        await _notificador.Received(avisos).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento, _empresaId,
            Arg.Is<string>(p => p.Contains("O cliente desistiu do pedido") && p.Contains(aberta.Id.ToString())),
            aberta.Id, Arg.Any<CancellationToken>(), Arg.Any<string?>());
        await _conversaRepository.Received(2).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.ConversaId == aberta.Id && m.Direcao == DirecaoMensagem.Entrada), Arg.Any<CancellationToken>());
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
        ComClienteCadastrado();
        // #3609
        var logger = new LoggerQueGuarda();
        _unitOfWork.CommitAsync().Returns<int>(_ => throw new InvalidOperationException("falha"));

        await CriarUseCase(logger: logger).ExecuteAsync(PayloadEco(WamidComContato, "oi"));

        AfirmarSoORastro(logger, "falha gravando o eco");
    }

    [Fact]
    public async Task FalhaNoAvisoDoEcoAoConsoleNaoLevaOWamidAoLog()
    {
        ComClienteCadastrado();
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
        _queueService.ReceivedCalls().Should().BeEmpty("sem atendimento automático, a entrada não enfileira nada");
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
    public async Task SairDeClienteIdentificadoRevogaMarketingEConfirmaPeloCanal()
    {
        // S38: "sair" revoga o marketing do WhatsApp e confirma pelo canal.
        var clienteId = Guid.NewGuid();
        var aberta = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5), "Fulano");
        aberta.VincularCliente(clienteId);
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.DevolverAberta(aberta);
        _consentimentoRepository.ListarDoClienteAsync(_empresaId, clienteId, Arg.Any<CancellationToken>())
            .Returns(new List<ConsentimentoContato>());
        bool? saiuNoCommitDaEntrada = null;
        _unitOfWork.When(u => u.CommitAsync()).Do(_ => saiuNoCommitDaEntrada ??=
            _consentimentoRepository.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IConsentimentoContatoRepository.AddAsync)));

        await _useCase.ExecuteAsync(PayloadTexto("wamid.sair", "Sair"));

        saiuNoCommitDaEntrada.Should().BeTrue("gravada depois, a saída se perde numa falha: a reentrega pula a mensagem já gravada (#4146)");
        await _consentimentoRepository.Received(1).AddAsync(
            Arg.Is<ConsentimentoContato>(c => c.Canal == CanalConversa.WhatsApp
                && c.Finalidade == FinalidadeContato.Marketing && c.Situacao == SituacaoConsentimento.Revogado),
            Arg.Any<CancellationToken>());
        await _canalWhatsApp.Received(1).EnviarTextoAsync(ContatoWaId, OptOutPorPalavra.Confirmacao, Arg.Any<CancellationToken>());
        _queueService.ReceivedCalls().Should().BeEmpty("sem atendimento automático, a entrada não enfileira nada");
    }

    /// <summary>#4146: sem a revogação gravada, a entrada volta inteira e o cliente não lê "Pronto!".</summary>
    [Fact]
    public async Task SairComFalhaAoRevogarPedeReenvioENaoConfirma()
    {
        var aberta = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddMinutes(-5), "Fulano");
        aberta.VincularCliente(Guid.NewGuid());
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.DevolverAberta(aberta);
        _consentimentoRepository.ListarDoClienteAsync(default, default, default)
            .ReturnsForAnyArgs<IReadOnlyList<ConsentimentoContato>>(_ => throw new TimeoutException("Banco fora do ar."));

        (await _useCase.ExecuteAsync(PayloadTexto("wamid.sair.falha", "Sair"))).Should().BeFalse();

        await _canalWhatsApp.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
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
        // Issue 1285: o LLM respondia a um emoji. Fica gravado para a dona ver, sem saudação ("já te respondo") que nada viria cumprir.
        await _useCase.ExecuteAsync(PayloadTipo($"wamid.{tipo}", tipo, conteudoJson));

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Entrada && m.TipoConteudo == TipoConteudoMensagem.Outro),
            Arg.Any<CancellationToken>());
        _queueService.ReceivedCalls().Should().BeEmpty("sem atendimento automático, a entrada não enfileira nada");
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Theory]
    [InlineData("reaction", "\"reaction\":{\"message_id\":\"wamid.saida\",\"emoji\":\"x\"}")]
    [InlineData("unsupported", "\"errors\":[{\"code\":131051,\"title\":\"Message type unknown\"}]")]
    [InlineData("system", "\"system\":{\"body\":\"Cliente trocou de número\",\"type\":\"user_changed_number\"}")]
    public async Task EntradaSoDeRegistroNaoSomaEmNaoLidas(string tipo, string conteudoJson)
    {
        // #2915: evento vazio do tipo Outro contava como não lida e a conversa parecia pedir resposta.
        Conversa? conversa = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversa = c), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadTipo($"wamid.nao-lida-{tipo}", tipo, conteudoJson));

        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Entrada && m.TipoConteudo == TipoConteudoMensagem.Outro), Arg.Any<CancellationToken>());
        conversa!.NaoLidas.Should().Be(0);
    }

    [Fact]
    public async Task EntradaVcardDoClienteContaComoNaoLida()
    {
        // #2915: o vcard do cliente é mensagem real (não registro): soma em não lidas, liga a espera e avisa o assistente.
        Conversa? conversa = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversa = c), Arg.Any<CancellationToken>());

        await ExecutarWppAsync("wpp-vcard", "vcard", "\"body\":\"BEGIN:VCARD\\nFN:Fulano\\nEND:VCARD\"");

        conversa!.NaoLidas.Should().Be(1);
        conversa.AguardaResposta.Should().BeTrue();
        await _publicadorEventos.Received(1).PublicarAsync(_empresaId, MensagemRecebidaAssistenteEvent.TipoEvento, "Conversa",
            Arg.Any<Guid>(), Arg.Any<MensagemRecebidaAssistenteEvent>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<Guid?>(),
            Arg.Any<CancellationToken>());
    }

    /// <summary>#2915: payload do WPPConnect passa pelo parser e entra pelo caminho normalizado da ponte.</summary>
    private async Task ExecutarWppAsync(string id, string tipo, string campos)
    {
        var raw = $"{{\"event\":\"onmessage\",\"session\":\"{CredencialWppConnect.NomeSessao(_empresaId)}\",\"id\":\"{id}\",\"from\":\"{ContatoWaId}@c.us\",\"type\":\"{tipo}\",{campos},\"t\":{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}}";
        var empresa = Empresa.Criar("Casa da Baba", "11111111000191");
        empresa.Id = _empresaId;
        _empresaRepository.GetByIdAsync(_empresaId).Returns(empresa);
        await _useCase.ExecuteNormalizadoAsync(WppConnectWebhookParser.Parse(raw), _empresaId);
    }

    /// <summary>#2915: aviso de sistema da ponte com body é só registro; não soma em não lidas nem liga a espera.</summary>
    [Theory]
    [InlineData("notification_template", "\"body\":\"Aviso do WhatsApp\"")]
    [InlineData("call_log", "\"body\":\"Chamada perdida\"")]
    public async Task AvisoDeSistemaWppComBodyEhSoRegistro(string tipo, string campos)
    {
        Conversa? conversa = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversa = c), Arg.Any<CancellationToken>());

        await ExecutarWppAsync("wpp-" + tipo, tipo, campos);

        conversa!.NaoLidas.Should().Be(0);
        conversa.AguardaResposta.Should().BeFalse("o SLA lê AguardaResposta: aviso de sistema não o liga");
        await _publicadorEventos.DidNotReceiveWithAnyArgs().PublicarAsync<MensagemRecebidaAssistenteEvent>(
            default, default!, default!, default, default!, default, default, default, default);
    }

    /// <summary>#2915: enquete e resposta de lista do cliente têm texto, então contam como fala.</summary>
    [Theory]
    [InlineData("poll_creation", "\"body\":\"\",\"pollName\":\"Qual sabor?\"")]
    [InlineData("list_response", "\"body\":\"Opção B\"")]
    public async Task EnqueteEListaDoClienteContamComoFala(string tipo, string campos)
    {
        Conversa? conversa = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversa = c), Arg.Any<CancellationToken>());

        await ExecutarWppAsync("wpp-" + tipo, tipo, campos);

        conversa!.NaoLidas.Should().Be(1);
        conversa.AguardaResposta.Should().BeTrue();
    }

    /// <summary>
    /// #2915 (item 4 da revisão): o eco numa conversa escalada mantém o motivo e não atribui a ninguém; a gravação do
    /// envio automático completa a mesma linha como Sistema, sem repetir nem avisar o assistente.
    /// </summary>
    [Fact]
    public async Task EcoEGravacaoDoSistemaNaConversaEscaladaCompletamAMesmaLinha()
    {
        ComClienteCadastrado();
        var t0 = DateTime.UtcNow.AddMinutes(-10);
        var conversa = Conversa.Abrir(_empresaId, ContatoWaId, t0);
        conversa.RegistrarEntrada(t0.AddMinutes(1));
        conversa.Escalar(t0.AddMinutes(2), "Cliente pediu atendente");
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(conversa);
        Mensagem? eco = null;
        await _conversaRepository.AddMensagemAsync(Arg.Do<Mensagem>(m => eco = m), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadEco("wamid.eco-sistema", "Seu pedido saiu"));
        eco!.Autor.Should().Be(AutorMensagem.Dona, "o eco do celular entra como fala da Dona antes da gravação do envio");
        _conversaRepository.ObterMensagemPorExternoIdAsync(_empresaId, "wamid.eco-sistema", Arg.Any<CancellationToken>()).Returns(eco);
        await _conversaRepository.AdicionarAsync(
            Mensagem.Saida(_empresaId, conversa.Id, AutorMensagem.Sistema, DateTime.UtcNow, TipoConteudoMensagem.Texto,
                "Seu pedido saiu", "wamid.eco-sistema"), default);

        eco.Autor.Should().Be(AutorMensagem.Sistema);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Saida && m.ExternoId == "wamid.eco-sistema"), Arg.Any<CancellationToken>());
        conversa.AssumidaPorUsuarioId.Should().BeNull();
        conversa.MotivoEscalada.Should().Be("Cliente pediu atendente");
        await _publicadorEventos.DidNotReceiveWithAnyArgs().PublicarAsync<MensagemRecebidaAssistenteEvent>(
            default, default!, default!, default, default!, default, default, default, default);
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
    public async Task FalaDoClientePublicaOEventoDaAssistenteUmaVezPorMensagemGravada()
    {
        await _useCase.ExecuteAsync(PayloadTexto("wamid.assist-1", "Oi"));

        await _publicadorEventos.Received(1).PublicarAsync(
            _empresaId, MensagemRecebidaAssistenteEvent.TipoEvento, "Conversa", Arg.Any<Guid>(),
            Arg.Is<MensagemRecebidaAssistenteEvent>(e => e.EmpresaId == _empresaId && e.ConversaId != Guid.Empty && e.MensagemId != Guid.Empty),
            Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WamidDuplicadoNaoPublicaOEventoDaAssistente()
    {
        var wamid = "wamid.assist-dup";
        var jaProcessado = WebhookRecebido.Criar("meta_whatsapp", wamid, "hash");
        jaProcessado.MarcarProcessado(sucesso: true);
        _webhookRecebidoRepository
            .TryRegistrarAsync("meta_whatsapp", wamid, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((WebhookRecebido?)null);
        _webhookRecebidoRepository.ObterAsync("meta_whatsapp", wamid, Arg.Any<CancellationToken>()).Returns(jaProcessado);

        await _useCase.ExecuteAsync(PayloadTexto(wamid, "Oi de novo"));

        await _publicadorEventos.DidNotReceiveWithAnyArgs().PublicarAsync<MensagemRecebidaAssistenteEvent>(
            default, default!, default!, default, default!, default, default, default, default);
    }

    [Fact]
    public async Task ReacaoNaoPublicaOEventoDaAssistente()
    {
        await _useCase.ExecuteAsync(PayloadTipo("wamid.assist-reacao", "reaction",
            "\"reaction\":{\"message_id\":\"wamid.saida\",\"emoji\":\"x\"}"));

        await _publicadorEventos.DidNotReceiveWithAnyArgs().PublicarAsync<MensagemRecebidaAssistenteEvent>(
            default, default!, default!, default, default!, default, default, default, default);
    }

    [Fact]
    public async Task EcoDoAppNaoPublicaOEventoDaAssistente()
    {
        await _useCase.ExecuteAsync(PayloadEco("wamid.assist-eco", "Bom dia!"));

        await _publicadorEventos.DidNotReceiveWithAnyArgs().PublicarAsync<MensagemRecebidaAssistenteEvent>(
            default, default!, default!, default, default!, default, default, default, default);
    }

    private const string MotivoConversaNova = "conversa nova no WhatsApp";
    private const string MotivoLojaFechada = "escreveu com a loja fechada; retome na abertura";

    private Task AvisosDaConversaNova(int vezes, string trechoDoMotivo) =>
        _notificador.Received(vezes).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento, _empresaId,
            Arg.Is<string>(p => p.Contains(trechoDoMotivo)), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<string?>());

    [Fact]
    public async Task ConversaNovaAvisaAEquipeUmaVezSemLembreteComALojaAberta()
    {
        await _useCase.ExecuteAsync(PayloadTexto("wamid.aviso1", "Oi"));

        await AvisosDaConversaNova(1, MotivoConversaNova);
        await _notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento, _empresaId,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(),
            Arg.Is<string?>(chave => chave != null && chave.Contains("conversa-nova")));
        await _lembretes.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task ConversaNovaComALojaFechadaCriaOLembreteEAvisaUmaVezComOMotivoDaAbertura()
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 1, 30, 0, TimeSpan.Zero)); // 22:30 em São Paulo
        Conversa? aberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => aberta = c), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadTexto("wamid.fechada1", "Oi"));

        await _lembretes.Received(1).AddAsync(
            Arg.Is<Lembrete>(l => l.Tipo == TipoLembrete.LojaFechadaRetomar && l.ConversaId == aberta!.Id
                && l.Texto == "Fulano escreveu com a loja fechada; retome na abertura"),
            Arg.Any<CancellationToken>());
        await AvisosDaConversaNova(1, MotivoLojaFechada);
        await AvisosDaConversaNova(0, MotivoConversaNova);
    }

    [Fact]
    public async Task ConversaNovaComTelefoneCompartilhadoSoTemOAvisoDaPropriaEscalada()
    {
        _clienteRepository.TemTelefoneCompartilhadoAsync(_empresaId, Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(true);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.aviso-escalada", "Sou Ana"));

        await AvisosDaConversaNova(0, MotivoConversaNova);
        await AvisosDaConversaNova(1, "Telefone compartilhado");
    }

    [Theory]
    [InlineData("reaction", "\"reaction\":{\"message_id\":\"wamid.saida\",\"emoji\":\"x\"}")]
    [InlineData("system", "\"system\":{\"body\":\"Cliente trocou de número\",\"type\":\"user_changed_number\"}")]
    public async Task EntradaSoDeRegistroNaoAvisaNemCriaLembrete(string tipo, string conteudoJson)
    {
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 1, 30, 0, TimeSpan.Zero));

        await _useCase.ExecuteAsync(PayloadTipo($"wamid.registro-{tipo}", tipo, conteudoJson));

        _notificador.ReceivedCalls().Should().BeEmpty();
        await _lembretes.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task ContatoDaEquipeInscritaNoAvisoNaoGeraOutroAviso()
    {
        // A equipe responde ao aviso pelo WhatsApp da loja: sem esta trava, a resposta viraria outro aviso (laço).
        _equipe.EhInscritoAsync(_empresaId, ContatoWaId, Arg.Any<CancellationToken>()).Returns(true);

        await _useCase.ExecuteAsync(PayloadTexto("wamid.equipe1", "ok, vi"));

        _notificador.ReceivedCalls().Should().BeEmpty();
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Direcao == DirecaoMensagem.Entrada), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConversaQueJaExisteNaoGeraAvisoDeConversaNova()
    {
        var aberta = Conversa.Abrir(_empresaId, ContatoWaId, DateTime.UtcNow.AddHours(-1), "Ana", Guid.NewGuid());
        _conversaRepository.ObterAbertaPorContatoAsync(_empresaId, CanalConversa.WhatsApp, ContatoWaId, Arg.Any<CancellationToken>())
            .Returns(aberta);
        _conversaRepository.DevolverAberta(aberta);
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 1, 30, 0, TimeSpan.Zero));

        await _useCase.ExecuteAsync(PayloadTexto("wamid.existente1", "Oi de novo"));

        _notificador.ReceivedCalls().Should().BeEmpty();
        await _lembretes.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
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

    // S24: cliente bloqueado: a conversa nasce com a equipe, com nota interna e o aviso da escalada. Sem o aviso de
    // "contato novo" e, com a loja fechada, sem o lembrete de retomada.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrimeiraMensagemDeClienteBloqueadoSoEscala_SemAvisoDeContatoNovoNemLembrete(bool lojaFechada)
    {
        if (lojaFechada) _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 9, 1, 30, 0, TimeSpan.Zero)); // 22:30 em São Paulo
        var bloqueado = ClienteEntity.Criar(_empresaId, "Maria Silva");
        bloqueado.Bloquear("golpe do Pix", DateTime.UtcNow.AddDays(-1));
        _clienteStorefrontRepository
            .GetByTelefoneHashAsync(_empresaId, ClienteOtp.CalcularTelefoneHash("+" + ContatoWaId), Arg.Any<CancellationToken>())
            .Returns(bloqueado);
        Conversa? conversaAberta = null;
        await _conversaRepository.AddAsync(Arg.Do<Conversa>(c => conversaAberta = c), Arg.Any<CancellationToken>());

        await _useCase.ExecuteAsync(PayloadTexto("wamid.bloqueado", "Oi"));

        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
        conversaAberta!.Situacao.Should().Be(SituacaoConversa.Assumida);
        await _conversaRepository.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.ExternoId == null
                                  && m.Texto!.Contains("cliente bloqueado: golpe do Pix")),
            Arg.Any<CancellationToken>());
        await _notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.ConversaEscalada, _empresaId,
            Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>());
        await AvisosDaConversaNova(0, MotivoConversaNova);
        await AvisosDaConversaNova(0, MotivoLojaFechada);
        await _lembretes.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _unitOfWork.Received(1).CommitAsync();
    }

    // #2280: a Meta desiste da requisição enquanto a entrada grava. A reentrega acha a mensagem e não refaz os efeitos,
    // então o "processado" e o aviso ao console não podem depender do token da requisição.
    [Fact]
    public async Task RequisicaoCanceladaDepoisDeGravarAindaMarcaProcessadoEAvisaOConsole()
    {
        using var requisicao = new CancellationTokenSource();
        _conversaRepository.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>())
            .Returns(_ => { requisicao.Cancel(); return Task.CompletedTask; });
        _webhookRecebidoRepository.MarcarProcessadoAsync(Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ci => { ci.ArgAt<CancellationToken>(3).ThrowIfCancellationRequested(); return Task.CompletedTask; });
        _eventPublisher.PublicarAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<object>(), Arg.Any<CancellationToken>())
            .Returns(ci => { ci.ArgAt<CancellationToken>(3).ThrowIfCancellationRequested(); return Task.CompletedTask; });

        await _useCase.ExecuteAsync(PayloadTexto("wamid.cancelada1", "Oi, tudo bem?"), requisicao.Token);

        await _webhookRecebidoRepository.Received(1).MarcarProcessadoAsync(
            Arg.Any<Guid>(), sucesso: true, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        // O catch dos efeitos engole a exceção do publicador; só o token recebido prova que ele não veio cancelado.
        await _eventPublisher.Received(1).PublicarAsync("conversa.mensagem_recebida", _empresaId, Arg.Any<object>(),
            Arg.Is<CancellationToken>(t => !t.IsCancellationRequested));
    }

    [Fact]
    public async Task PrimeiraMensagemDeDesconhecidoCriaOLeadSemResponderAoCliente()
    {
        await _useCase.ExecuteAsync(PayloadTexto("wamid.lead", "Oi"));

        await _clienteRepository.Received(1).AddAsync(Arg.Is<ClienteEntity>(c => c.Nome == "Fulano" && c.OrderCount == 0));
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }
}