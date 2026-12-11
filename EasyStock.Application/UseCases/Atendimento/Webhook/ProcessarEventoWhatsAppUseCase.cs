using EasyStock.Application.Seguranca;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Storefront;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Atendimento.Webhook;

/// <summary>
/// Processa um payload já validado (assinatura conferida pelo controller) do webhook da Meta:
/// resolve o tenant por <c>phone_number_id</c>, persiste mensagens e status com idempotência por
/// <c>wamid</c>, e enfileira o que roda fora da requisição (agente, mídia). Cada mensagem é
/// isolada: uma falha descarta só o que ela deixou rastreado e não impede as demais.
/// </summary>
public sealed class ProcessarEventoWhatsAppUseCase(
    IEmpresaRepository empresaRepository,
    ITenantFeatureFlagRepository featureFlagRepository,
    IConfiguracaoAtendimentoRepository configuracaoAtendimentoRepository,
    IConversaRepository conversaRepository,
    IWebhookRecebidoRepository webhookRecebidoRepository,
    IWhatsAppCloudClient cloudClient,
    IQueueService queueService,
    IOperacaoEventPublisher eventPublisher,
    ITenantContextAccessor tenantContext,
    IUnitOfWork unitOfWork,
    IdentificarClientePorTelefoneUseCase identificarCliente,
    SaudacaoAtendimento saudacao,
    RoteadorAcoesBotao roteadorAcoes,
    OptOutPorPalavra optOut,
    IEscaladorConversa escalador,
    IExpedienteLojaRepository expedientes,
    TimeProvider relogio,
    ILogger<ProcessarEventoWhatsAppUseCase> logger,
    IPublicadorEventoIntegracao? publicadorEventos = null,
    Ports.Output.Ai.ITranscritorAudio? transcritor = null,
    IPedidoRepository? pedidos = null,
    IRegraAutomaticaRepository? regrasAutomaticas = null,
    PerfilClienteWhatsApp? perfilCliente = null,
    RespostaSemIa? respostaSemIa = null,
    INotificadorService? notificador = null,
    Ports.Output.Observability.IOperationalMetrics? metricas = null,
    // #3683: a primeira entrada com a loja fechada reivindica o lembrete da abertura e avisa a equipe. Sem ele, não avisa.
    ILembreteRepository? lembretes = null)
{
    public const string Provedor = "meta_whatsapp";

    /// <summary>Tipos gravados para a dona ver, mas que não pedem resposta: o agente não responde a um emoji.</summary>
    private static readonly HashSet<string> TiposSemTurnoDoAgente = new(StringComparer.Ordinal) { "reaction", "unsupported", "system" };

    /// <returns>
    /// <c>false</c> quando alguma mensagem falhou por motivo que um reenvio pode resolver (ex.: dois
    /// POSTs concorrentes da 1ª mensagem de um contato violando o índice da conversa aberta). O
    /// controller responde não-200 e a Meta reenvia; o que já foi gravado é pulado pelo wamid.
    /// </returns>
    public async Task<bool> ExecuteAsync(string rawBody, CancellationToken ct = default)
    {
        EventoWhatsApp evento;
        try
        {
            evento = WebhookWhatsAppParser.Parse(rawBody);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: payload não é JSON válido, ignorado.");
            return true;
        }

        var completo = true;
        foreach (var entrada in evento.Entradas)
            completo &= await ProcessarEntradaAsync(entrada, ct);
        return completo;
    }

    public async Task<bool> ExecuteNormalizadoAsync(EventoWhatsApp evento, Guid empresaId, CancellationToken ct = default)
    {
        if (empresaId == Guid.Empty) throw new ArgumentException("Empresa obrigatória.", nameof(empresaId));
        var completo = true;
        foreach (var entrada in evento.Entradas)
            completo &= await ProcessarEntradaAsync(entrada, ct, empresaId);
        return completo;
    }

    private async Task<bool> ProcessarEntradaAsync(EntradaWhatsApp entrada, CancellationToken ct, Guid? empresaId = null)
    {
        var empresa = empresaId is { } id ? await empresaRepository.GetByIdAsync(id)
            : string.IsNullOrWhiteSpace(entrada.PhoneNumberId)
            ? null
            : await empresaRepository.GetByWhatsAppPhoneNumberIdAsync(entrada.PhoneNumberId, ct);

        if (empresa is null)
        {
            logger.LogWarning("Webhook WhatsApp: phone_number_id desconhecido ({PhoneNumberId}).", entrada.PhoneNumberId);
            await RegistrarFalhaDeEntradaAsync(entrada, "empresa_desconhecida", ct);
            return true;
        }

        tenantContext.SetCurrentTenant(empresa.Id);

        var flagsAtivas = await featureFlagRepository.ListarAtivasAsync(empresa.Id, ct);
        if (!flagsAtivas.Contains(FeatureCatalogo.ModuloAtendimento, StringComparer.OrdinalIgnoreCase))
        {
            WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.ModuloDesligado, null, entrada.PhoneNumberId);
            await RegistrarFalhaDeEntradaAsync(entrada, "modulo_desligado", ct);
            return true;
        }

        var completo = true;
        foreach (var mensagem in entrada.Mensagens)
            completo &= await ProcessarMensagemAsync(empresa.Id, entrada, mensagem, ct);

        foreach (var status in entrada.Statuses)
            await ProcessarStatusAsync(empresa.Id, status, ct);

        foreach (var eco in entrada.Ecos)
            completo &= await ProcessarEcoAsync(empresa.Id, entrada, eco, ct);

        return completo;
    }

    /// <summary>
    /// #1417 (coexistência): a loja respondeu pelo app WhatsApp Business do celular. Vira <c>Mensagem(Saida, Dona)</c> na
    /// conversa do cliente e a conversa fica assumida, como quando a dona escreve pelo console (RN-04): o agente não
    /// responde por cima. Nada automático sai daqui: sem saudação, sem marcar como lida, sem turno do agente e sem job de
    /// mídia (que enfileira o agente depois da transcrição). Idempotente pelo wamid, inclusive para o eco de mensagem
    /// que o próprio EasyStok enviou.
    /// </summary>
    private async Task<bool> ProcessarEcoAsync(Guid empresaId, EntradaWhatsApp entrada, EcoWhatsApp eco, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(eco.Wamid) || string.IsNullOrWhiteSpace(eco.Para))
        {
            logger.LogWarning("Webhook WhatsApp: eco do app sem wamid ou sem destino, ignorado.");
            return true;
        }

        if (await conversaRepository.ObterMensagemPorExternoIdAsync(empresaId, eco.Wamid, ct) is not null)
        {
            WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.Eco, null, entrada.PhoneNumberId);
            return true;
        }

        var enviadaEm = eco.Timestamp.UtcDateTime;
        Conversa conversa;
        Mensagem mensagem;
        try
        {
            var existente = await conversaRepository.ObterAbertaPorContatoAsync(empresaId, CanalConversa.WhatsApp, eco.Para, ct);
            conversa = existente ?? Conversa.Abrir(empresaId, eco.Para, enviadaEm,
                entrada.Contatos.FirstOrDefault(c => c.WaId == eco.Para)?.Nome);
            if (existente is null)
            {
                // A loja puxou a conversa pelo celular: identifica (ou cria o lead) como na 1ª mensagem do cliente.
                var identificacao = await identificarCliente.ExecuteAsync(
                    new IdentificarClientePorTelefoneInput(empresaId, conversa.ContatoIdExterno, conversa.ContatoNome,
                        HonrarDecisaoDaEquipe: true), ct);
                if (identificacao.Cliente is { } cliente) conversa.VincularCliente(cliente.Id);
                else conversa.ExigirConferenciaCliente();
                await conversaRepository.AddAsync(conversa, ct);
            }

            conversa.Assumir(enviadaEm);
            conversa.RegistrarSaida(enviadaEm);
            mensagem = Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Dona, enviadaEm,
                MapearTipoConteudo(eco.Tipo), TextoDoEco(eco), eco.Wamid);
            await conversaRepository.AddMensagemAsync(mensagem, ct);
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Webhook WhatsApp: falha gravando o eco do app rastro={Rastro}.", RastroWamid.De(eco.Wamid));
            unitOfWork.DescartarAlteracoesPendentes();
            // Mesmo critério das mensagens: regra de domínio não passa num reenvio; concorrência e banco passam.
            if (ex is not RegraDeDominioVioladaException) return false;
            WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.ErroDominio, null, entrada.PhoneNumberId);
            return true;
        }

        try
        {
            // O console atualiza a conversa por este evento, venha a mensagem de qual lado vier.
            await eventPublisher.PublicarAsync("conversa.mensagem_recebida", empresaId,
                new { conversaId = conversa.Id, mensagemId = mensagem.Id }, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: eco {Rastro} gravado, aviso ao console falhou.", RastroWamid.De(eco.Wamid));
        }

        return true;
    }

    /// <summary>Mídia do eco não é baixada (#1417): fica o tipo e um aviso, como no Instagram e no Messenger.</summary>
    private static string? TextoDoEco(EcoWhatsApp eco) =>
        !string.IsNullOrWhiteSpace(eco.TextoCorpo) ? CortarNoLimite(eco.TextoCorpo)
        : eco.Tipo == "text" ? null
        : $"[{eco.Tipo} enviado pelo app do celular; abra no app para ver]";

    /// <summary>
    /// #1615: o WhatsApp entrega texto maior que o limite da mensagem. Sem o corte a regra do domínio
    /// estourava, o webhook respondia 200 e a mensagem do cliente sumia sem aviso.
    /// </summary>
    private static string? CortarNoLimite(string? texto)
    {
        var limpo = texto?.Trim();
        if (limpo is not { Length: > Mensagem.TextoTamanhoMaximo }) return limpo;

        // Não corta um emoji ao meio: a metade solta de um par não grava no banco.
        var corte = Mensagem.TextoTamanhoMaximo - 1;
        if (char.IsHighSurrogate(limpo[corte - 1])) corte--;
        return limpo[..corte] + "…";
    }

    private async Task<bool> ProcessarMensagemAsync(Guid empresaId, EntradaWhatsApp entrada, MensagemRecebidaWhatsApp msg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(msg.Wamid))
        {
            logger.LogWarning("Webhook WhatsApp: mensagem sem wamid, ignorada.");
            return true;
        }

        var registro = await webhookRecebidoRepository.TryRegistrarAsync(Provedor, msg.Wamid, ComputeSha256(msg.Wamid), ct);
        if (registro is null)
        {
            var existente = await webhookRecebidoRepository.ObterAsync(Provedor, msg.Wamid, ct);
            if (existente is { Sucesso: true })
            {
                // #3117: sem o wamid, que na ponte WPPConnect carrega o telefone do cliente (#2590).
                WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.Duplicata, null, entrada.PhoneNumberId);
                return true;
            }
            registro = existente;
        }

        // Reentrega de um wamid já gravado (1ª tentativa em voo, ou marcada como falha depois do
        // commit): inserir de novo violaria o índice único (EmpresaId, ExternoId) em todo retry.
        if (await conversaRepository.ObterMensagemPorExternoIdAsync(empresaId, msg.Wamid, ct) is not null)
        {
            if (registro is not null)
                await webhookRecebidoRepository.MarcarProcessadoAsync(registro.Id, sucesso: true, ct: ct);
            WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.Duplicata, null, entrada.PhoneNumberId);
            return true;
        }

        // O instante é o do envio do cliente, não o do processamento: a Meta reentrega com atraso e
        // a janela de 24 h conta da mensagem dele.
        var enviadaEm = msg.Timestamp.UtcDateTime;
        Conversa conversa;
        Mensagem mensagemEntidade;
        ConfiguracaoAtendimento configuracao;
        IdentificacaoCliente? identificacao;
        try
        {
            // #1792: a conversa fica travada até o commit; outro webhook ou o marcar-lida não grava não lidas velhas por cima.
            (conversa, mensagemEntidade, configuracao, identificacao) = await unitOfWork.ExecuteInTransactionSemRetryAsync(
                token => GravarEntradaAsync(empresaId, entrada, msg, enviadaEm, token), ct);
            // #2280: gravada a entrada, nada mais depende da requisição. A Meta desiste em poucos segundos e a reentrega
            // acha a mensagem e não refaz os efeitos: com o token dela, o turno do agente se perdia.
            await webhookRecebidoRepository.MarcarProcessadoAsync(registro!.Id, sucesso: true, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Webhook WhatsApp: falha processando mensagem rastro={Rastro}.", RastroWamid.De(msg.Wamid));

            // O que ficou rastreado reenviaria os mesmos inserts no próximo commit do lote.
            unitOfWork.DescartarAlteracoesPendentes();
            if (registro is not null)
                await webhookRecebidoRepository.MarcarProcessadoAsync(registro.Id, sucesso: false, ex.Message, CancellationToken.None);

            // Regra de domínio (ex.: wa_id inválido) não passa num reenvio: pedir retry travaria o
            // payload por dias. O resto (concorrência, banco) passa.
            if (ex is not RegraDeDominioVioladaException) return false;
            WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.ErroDominio, null, entrada.PhoneNumberId);
            return true;
        }

        await DispararEfeitosAposGravarAsync(empresaId, conversa, mensagemEntidade, msg, configuracao, identificacao, CancellationToken.None);
        return true;
    }

    /// <summary>S24 e #2249: bloqueado ou encaminhado à responsável não recebe nada automático.</summary>
    private static bool SemAutomatico(IdentificacaoCliente? identificacao) =>
        identificacao?.IdentidadePendente == true
        || identificacao?.Cliente is { Bloqueado: true } or { AtendimentoAutomaticoPausado: true };

    /// <summary>
    /// #2928: ponto único que monta a origem do anúncio Click-to-WhatsApp. Sem <c>referral</c>, null (a conversa não perde a anterior).
    /// O <c>ctwa_clid</c> fica DESLIGADO (null): a política de privacidade do site ainda não registra a base legal para
    /// guardá-lo (spec, riscos). Para ligar, depois de atualizar a política, troque o null por <c>r.CtwaClid</c>.
    /// </summary>
    private static OrigemAnuncio? OrigemDoAnuncio(MensagemRecebidaWhatsApp msg) =>
        msg.Referral is { } r ? OrigemAnuncio.DoAnuncioWhatsApp(r.SourceId, r.Headline, ctwaClid: null, msg.Timestamp) : null;

    private async Task<(Conversa, Mensagem, ConfiguracaoAtendimento, IdentificacaoCliente?)> GravarEntradaAsync(
        Guid empresaId, EntradaWhatsApp entrada, MensagemRecebidaWhatsApp msg, DateTime enviadaEm, CancellationToken ct)
    {
        IdentificacaoCliente? identificacao = null;
        var existenteConversa = await conversaRepository.ObterAbertaPorContatoComLockAsync(empresaId, CanalConversa.WhatsApp, msg.De, ct)
            ?? await ReabrirSePedidoEmAndamentoAsync(empresaId, msg.De, enviadaEm, ct);
        var nomePerfil = entrada.Contatos.FirstOrDefault(c => c.WaId == msg.De)?.Nome;
        var conversa = existenteConversa ?? Conversa.Abrir(empresaId, msg.De, enviadaEm, nomePerfil);
        // #1332: responder no wa_id que escreveu, não na grafia antiga com/sem o nono dígito.
        existenteConversa?.AtualizarContatoWhatsApp(msg.De);

        if (existenteConversa is null)
        {
            // S05: identifica (ou cria o lead) na mesma transação que abre a conversa.
            identificacao = await identificarCliente.ExecuteAsync(
                new IdentificarClientePorTelefoneInput(empresaId, conversa.ContatoIdExterno, nomePerfil, HonrarDecisaoDaEquipe: true), ct);
            if (identificacao.Cliente is { } cliente) conversa.VincularCliente(cliente.Id);
            else conversa.ExigirConferenciaCliente();
        }

        conversa.RegistrarEntrada(enviadaEm);
        conversa.RegistrarOrigemAnuncio(OrigemDoAnuncio(msg));
        if (existenteConversa is null)
            await conversaRepository.AddAsync(conversa, ct);

        var botaoId = msg.BotaoRespostaId ?? msg.BotaoPayload;
        var texto = msg.Tipo is "interactive" or "button" ? null : CortarNoLimite(msg.TextoCorpo);

        // #2992: o cliente desistiu do pedido que a equipe atende. A equipe é avisada uma vez e a cobrança daquele pedido para.
        if (existenteConversa is not null && pedidos is not null && notificador is not null
            && conversa.PedidoEmAndamentoId is { } pedidoDaConversa
            && DetectorDesistenciaPedido.EhDesistencia(texto)
            && await pedidos.GetByIdAsync(empresaId, pedidoDaConversa) is { StatusEnum: StatusPedido.AguardandoPagamento }
            && conversa.MarcarClienteDesistiuDoPedido(pedidoDaConversa))
        {
            // O aviso não pode derrubar a gravação da mensagem do cliente: a marca segue e a cobrança para mesmo assim.
            try
            {
                await new PublicadorAvisoEquipe(notificador).AtencaoNoAtendimentoAsync(empresaId, conversa.Id, nomePerfil,
                    "O cliente desistiu do pedido: confira e decida o acerto com ele", ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Webhook WhatsApp: desistência marcada na conversa {ConversaId}, aviso à equipe falhou.", conversa.Id);
            }
        }
        // Resposta de lista ou de fluxo não traz o id do botão: fica o registro, sem o tipo Botao.
        var tipoConteudo = MapearTipoConteudo(msg.Tipo);
        if (tipoConteudo == TipoConteudoMensagem.Botao && string.IsNullOrWhiteSpace(botaoId))
            tipoConteudo = TipoConteudoMensagem.Outro;

        var mensagemEntidade = Mensagem.Entrada(empresaId, conversa.Id, enviadaEm, tipoConteudo, texto, msg.Wamid, botaoId);
        if (msg.MidiaId is not null)
            mensagemEntidade.AguardarMidia(msg.MidiaId, DateTime.UtcNow); // #1397: pendência durável
        await conversaRepository.AddMensagemAsync(mensagemEntidade, ct);

        // #2155: nome do perfil, e-mail e localização entram no cadastro no mesmo commit da mensagem.
        // Dado opcional do perfil nunca derruba a mensagem do cliente.
        if (perfilCliente is not null)
        {
            try
            {
                await perfilCliente.AplicarAsync(empresaId, conversa.ClienteId, identificacao?.Cliente, nomePerfil, msg,
                    mensagemEntidade.Id, relogio.GetUtcNow().UtcDateTime, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Webhook WhatsApp: perfil do cliente não foi completado pela mensagem {Rastro}.", RastroWamid.De(msg.Wamid));
            }
        }

        // S24: cliente bloqueado não é saudado nem atendido pelo agente; a conversa nasce com a
        // dona (Assumir + nota interna + aviso). O evento entra no outbox deste mesmo commit (ADR-0030).
        if (identificacao?.IdentidadePendente == true)
            await escalador.EscalarAsync(empresaId, conversa,
                "Telefone compartilhado: confira a pessoa e escolha o cadastro antes de continuar.", DateTime.UtcNow, ct);
        else if (identificacao?.Cliente is { Bloqueado: true })
            await escalador.EscalarAsync(empresaId, conversa, EscalarConversaUseCase.MotivoClienteBloqueado(identificacao.Cliente), DateTime.UtcNow, ct);
        // #2249: quem foi encaminhado à responsável também nasce com a equipe, sem saudação de cliente.
        else if (identificacao?.Cliente is { AtendimentoAutomaticoPausado: true })
            await escalador.EscalarAsync(empresaId, conversa, EscalarConversaUseCase.MotivoContatoPausado(identificacao.Cliente), DateTime.UtcNow, ct);

        // S42: conversa nova dispara a automática de entrada (primeiro contato, fora do horário ou loja
        // fechada) pelo outbox deste mesmo commit. Cliente bloqueado não recebe nada automático (S24),
        // nem entrada que o agente não vai responder (botão "acao:", reação; issue 1285).
        if (existenteConversa is null && !SemAutomatico(identificacao)
            && !SemRespostaAutomatica(msg.Tipo, botaoId) && publicadorEventos is not null)
            await publicadorEventos.PublicarAsync(empresaId, ConversaAbertaEvent.TipoEvento, "Conversa", conversa.Id,
                new ConversaAbertaEvent(conversa.Id, conversa.ClienteId), ct: ct);

        // #3683: o aviso de expediente ao cliente sai pelo outbox acima (ou pela saudação); aqui nasce o lembrete do período e a
        // equipe é avisada, no mesmo commit. Mesmas condições do aviso: conversa nova, sem escalada do webhook, entrada que o
        // Assistente responderia. O turno que vem em seguida acha o lembrete e não repete nada.
        if (existenteConversa is null && lembretes is not null && identificacao is not null && !SemAutomatico(identificacao)
            && !SemRespostaAutomatica(msg.Tipo, botaoId))
            await new AvisoDeLojaFechada(lembretes, expedientes, escalador, unitOfWork)
                .ReivindicarAsync(empresaId, conversa, relogio.GetUtcNow().UtcDateTime, comitar: false, ct);

        var configuracao = await AtualizarUltimaMensagemRecebidaAsync(empresaId, enviadaEm);

        await unitOfWork.CommitAsync();
        return (conversa, mensagemEntidade, configuracao, identificacao);
    }

    /// <summary>
    /// #1765-5: o cliente escreveu depois do encerramento e o pedido daquele atendimento ainda está em andamento.
    /// A conversa anterior volta (como em <see cref="Inbox.ReabrirConversaUseCase"/>: fila humana, sem renovar a
    /// janela do canal) em vez de nascer outra sem o pedido. Relida sob trava: outro evento pode ter reaberto antes.
    /// </summary>
    private async Task<Conversa?> ReabrirSePedidoEmAndamentoAsync(Guid empresaId, string contato, DateTime agora, CancellationToken ct)
    {
        if (pedidos is null) return null;
        var encerrada = await conversaRepository.ObterUltimaEncerradaPorContatoAsync(empresaId, CanalConversa.WhatsApp, contato, ct);
        if (encerrada?.PedidoEmAndamentoId is not { } pedidoId) return null;
        var pedido = await pedidos.GetByIdAsync(empresaId, pedidoId);
        if (pedido is null || pedido.EmpresaId != empresaId || pedido.EstaFinalizado) return null;

        var travada = await conversaRepository.ObterPorIdComLockAsync(empresaId, encerrada.Id, ct);
        if (travada is null) return null;
        if (travada.EstaAberta) return travada;
        travada.Reabrir(agora);
        logger.LogInformation("Webhook WhatsApp: conversa {ConversaId} reaberta pela entrada do cliente; pedido {PedidoId} em andamento.",
            travada.Id, pedidoId);
        return travada;
    }

    /// <summary>
    /// Depois do commit, nada aqui pode pedir reenvio: a mensagem já está gravada e o reenvio seria
    /// pulado pelo wamid. Falha é logada.
    /// </summary>
    private async Task DispararEfeitosAposGravarAsync(
        Guid empresaId, Conversa conversa, Mensagem mensagem, MensagemRecebidaWhatsApp msg,
        ConfiguracaoAtendimento configuracao, IdentificacaoCliente? identificacao, CancellationToken ct)
    {
        // #1765-6: o "lida" não sai daqui. Gravar não é ler; o console marca ao abrir a conversa (marcar-lida).
        try
        {
            if (msg.MidiaId is not null)
            {
                await queueService.EnqueueAsync(FilaAtendimentoNomes.MidiaWhatsApp,
                    new ArmazenarMidiaWhatsAppJob(empresaId, conversa.Id, msg.Wamid, msg.MidiaId));
            }

            // #2155: a foto do perfil é buscada fora da requisição. #2838: em toda mensagem de cliente, não só na
            // conversa nova; o job decide se troca e a janela dele segura a ponte.
            if (perfilCliente is not null && conversa.ClienteId is { } clienteDaConversa)
            {
                await queueService.EnqueueAsync(FilaAtendimentoNomes.FotoPerfilWhatsApp,
                    new ColetarFotoPerfilWhatsAppJob(empresaId, clienteDaConversa, conversa.ContatoIdExterno));
            }

            // S24: conversa de cliente bloqueado já nasceu com a dona; nada automático responde.
            if (conversa.VinculoEmRevisao || SemAutomatico(identificacao))
            {
                await eventPublisher.PublicarAsync("conversa.mensagem_recebida", empresaId,
                    new { conversaId = conversa.Id, mensagemId = mensagem.Id }, ct);
                return;
            }

            // RN-01: a saudação sai antes do agente, sem LLM, para caber nos 5 s. Sem agente para cumprir
            // o "já te respondo" (botão "acao:", reação), não há saudação (issue 1285). #2004: com a automática da
            // situação ligada, é ela que fala (a saudação direta e a automática eram duas mensagens para a mesma entrada).
            // #2885: saudação solta em conversa nova dispensa o modelo; então a saudação sai sem a frase de espera. Só vale
            // quando a saudação direta saiu de fato: se o envio falha, ou se quem fala é a automática de entrada (que pode
            // não sair e cair na saudação de reserva, com a promessa de resposta), o turno do modelo segue como antes.
            var conversaNova = identificacao is not null && !SemRespostaAutomatica(msg.Tipo, mensagem.BotaoId);
            var automaticaFala = conversaNova && await AutomaticaDeEntradaFalaNoLugarDaSaudacaoAsync(empresaId, ct);
            var dispensaModelo = conversaNova && !automaticaFala
                && await SaudacaoSoltaDispensaOModeloAsync(empresaId, conversa, mensagem, ct);
            // #3449: "oi, manda o cardápio" também dispensa o modelo quando é só o pedido e o cardápio sai; a saudação sai sem a frase de espera.
            var pedidoDeCardapioPuro = conversaNova && !automaticaFala && mensagem.TipoConteudo == TipoConteudoMensagem.Texto
                && ClassificadorDeMensagemCurta.Classificar(mensagem.Texto) == TipoMensagemCurta.PedidoDeCardapio
                && await PedidoDeCardapioPodeSairAsync(empresaId, conversa, mensagem, ct);
            if (identificacao is not null && conversaNova && !automaticaFala)
                dispensaModelo &= await EnviarSaudacaoAsync(empresaId, conversa, configuracao, identificacao, dispensaModelo || pedidoDeCardapioPuro, ct);

            if (EhAcaoDeBotao(mensagem.BotaoId))
            {
                // S06: "acao:<nome>:<payload>" é resolvido sem LLM; o turno do agente não é enfileirado.
                await ExecutarAcaoDeBotaoAsync(empresaId, conversa, mensagem.BotaoId!, ct);
            }
            else if (TiposSemTurnoDoAgente.Contains(msg.Tipo))
            {
                // Reação, mensagem sem suporte ou de sistema: fica gravada para a dona; o agente não responde.
            }
            else if (MidiaQueOAgenteNaoLe(msg.Tipo, msg.TextoCorpo))
            {
                // #2869: figurinha e vídeo sem legenda ficam gravados para a dona; o agente não vê o conteúdo e não responde.
            }
            else if (!string.IsNullOrWhiteSpace(msg.MidiaId)
                && ProcessarMidiaWhatsAppJobUseCase.AguardaTranscricao(mensagem.TipoConteudo, transcritor?.Disponivel == true))
            {
                // #1406: o turno sai do job de mídia depois da transcrição; daqui o agente leria "[áudio recebido]".
            }
            else if (await optOut.TentarAsync(empresaId, conversa, mensagem.Texto, DateTime.UtcNow, ct))
            {
                // S38: "SAIR" revogou o marketing do canal e já confirmou; o agente não responde.
            }
            else if (!automaticaFala && await PedidoDeCardapioDispensaOModeloAsync(empresaId, conversa, mensagem, ct))
            {
                // #3449 (S77): só o pedido de cardápio; a comanda saiu com o link e o modelo não é chamado.
            }
            else if (dispensaModelo && await SaudacaoRegistradaSemIaAsync(empresaId, conversa, mensagem, ct))
            {
                // #2885: a saudação já respondeu a conversa nova; o modelo não é chamado.
            }
            else if (identificacao is null && await RegraDeSaudacaoSoltaRespondeuAsync(empresaId, conversa, mensagem, ct))
            {
                // #2885: saudação solta em conversa parada respondida pela regra automática; o modelo não é chamado.
            }
            else
            {
                await queueService.EnqueueAsync(FilaAtendimentoNomes.TurnoAgente,
                    new ProcessarTurnoAgenteJob(empresaId, conversa.Id));
            }

            await eventPublisher.PublicarAsync("conversa.mensagem_recebida", empresaId,
                new { conversaId = conversa.Id, mensagemId = mensagem.Id }, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Webhook WhatsApp: mensagem {Rastro} gravada, mas falhou ao enfileirar o que vem depois.", RastroWamid.De(msg.Wamid));
            // #1787: o opt-out pela metade não pode entrar no commit da próxima mensagem do lote.
            unitOfWork.DescartarAlteracoesPendentes();
        }
    }

    /// <summary>
    /// Roda a ação do botão e confirma. Falha aqui não derruba o webhook: a mensagem já foi gravada
    /// e a dona a vê no console.
    /// </summary>
    private async Task ExecutarAcaoDeBotaoAsync(Guid empresaId, Conversa conversa, string botaoId, CancellationToken ct)
    {
        try
        {
            if (await roteadorAcoes.ExecutarAsync(empresaId, conversa, botaoId, DateTime.UtcNow, ct))
                await unitOfWork.CommitAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Webhook WhatsApp: falha executando ação de botão na conversa {ConversaId}.", conversa.Id);
            unitOfWork.DescartarAlteracoesPendentes();
        }
    }

    private async Task ProcessarStatusAsync(Guid empresaId, StatusRecebidoWhatsApp status, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(status.Wamid)) return;

        var mensagem = await conversaRepository.ObterMensagemPorExternoIdAsync(empresaId, status.Wamid, ct);
        if (mensagem is null)
        {
            logger.LogInformation("Webhook WhatsApp: status para wamid desconhecido ({Rastro}), ignorado.", RastroWamid.De(status.Wamid));
            return;
        }

        // #2746: o provedor pode mandar status para o id de uma mensagem RECEBIDA; o domínio só aceita status de
        // entrega na saída, e a exceção derrubaria o webhook (500, reenvio e perda do resto do lote).
        if (mensagem.Direcao != DirecaoMensagem.Saida)
        {
            logger.LogInformation("Webhook WhatsApp: status para mensagem que não é de saída ({Rastro}), ignorado.", RastroWamid.De(status.Wamid));
            return;
        }

        var novoStatus = MapearStatus(status.Status);
        if (novoStatus is null) return;

        // #1787: "failed" reentregue pela Meta não conta outra tentativa nem reagenda o reenvio. A falha incerta
        // (sem resposta do canal) ainda aceita o veredito da Meta, que pode agendar o reenvio.
        if (novoStatus == StatusMensagem.Falhou && mensagem.Status == StatusMensagem.Falhou
            && mensagem.UltimaFalhaEnvio != TipoFalhaEnvio.Incerta)
            return;

        // #1396: falha temporária da Meta agenda o reenvio automático (S57); permanente ou sem código, não.
        // #1765-11: grava o código; o título da Meta, em inglês, fica no log.
        if (novoStatus == StatusMensagem.Falhou)
        {
            logger.LogWarning("Webhook WhatsApp: a Meta não entregou {Rastro} (código {Codigo}: {Titulo}).",
                RastroWamid.De(status.Wamid), status.ErroCodigo, status.ErroMensagem);
            mensagem.RegistrarFalhaEnvio(ClassificadorFalhaEnvio.MotivoCodigoMeta(status.ErroCodigo),
                ClassificadorFalhaEnvio.ClassificarCodigoMeta(status.ErroCodigo), DateTime.UtcNow);
        }
        else
            mensagem.AtualizarStatusEntrega(novoStatus.Value);
        await unitOfWork.CommitAsync();
    }

    private async Task RegistrarFalhaDeEntradaAsync(EntradaWhatsApp entrada, string erro, CancellationToken ct)
    {
        var hash = ComputeSha256(entrada.RawJson);
        var registro = await webhookRecebidoRepository.TryRegistrarAsync(Provedor, hash, hash, ct);
        if (registro is not null)
            await webhookRecebidoRepository.MarcarProcessadoAsync(registro.Id, sucesso: false, erro, ct);
    }

    /// <summary>
    /// Envia a saudação e grava como <c>Mensagem(Saida, Sistema)</c>. Falha aqui nunca derruba o
    /// processamento: a mensagem de entrada já foi confirmada e o agente ainda precisa ser enfileirado.
    /// </summary>
    /// <returns><c>true</c> só quando a saudação saiu pelo canal e ficou gravada.</returns>
    private async Task<bool> EnviarSaudacaoAsync(
        Guid empresaId, Conversa conversa, ConfiguracaoAtendimento configuracao, IdentificacaoCliente identificacao,
        bool semFraseEspera, CancellationToken ct)
    {
        try
        {
            var texto = await MontarPrimeiraRespostaAsync(empresaId, configuracao, identificacao, semFraseEspera, ct);

            // #2072: a saída fica marcada na conversa antes da rede. A saudação de reserva do outbox (#2004) só sai em
            // conversa sem saída depois da entrada, e o envio pode demorar (a ponte do WAHA "digita" antes): sem a marca,
            // o cliente novo recebia as duas saudações.
            conversa.RegistrarSaida(DateTime.UtcNow);
            await unitOfWork.CommitAsync();

            Mensagem saida;
            var enviada = false;
            try
            {
                var envio = await cloudClient.EnviarTextoAsync(conversa.ContatoIdExterno, texto, ct: ct);
                saida = Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Sistema, DateTime.UtcNow,
                    TipoConteudoMensagem.Texto, texto, envio.Wamid);
                enviada = true;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Webhook WhatsApp: falha ao enviar a saudação da conversa {ConversaId}.", conversa.Id);
                saida = Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Sistema, DateTime.UtcNow,
                    TipoConteudoMensagem.Texto, texto);
                saida.RegistrarFalhaEnvio(ClassificadorFalhaEnvio.Motivo(ex), ClassificadorFalhaEnvio.Classificar(ex), saida.EnviadaEm);
            }

            conversa.RegistrarSaida(saida.EnviadaEm);
            await conversaRepository.AddMensagemAsync(saida, ct);
            await unitOfWork.CommitAsync();
            return enviada;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Webhook WhatsApp: falha registrando a saudação da conversa {ConversaId}.", conversa.Id);
            // Não deixa o insert pendente contaminar o commit da próxima mensagem do lote.
            unitOfWork.DescartarAlteracoesPendentes();
            return false;
        }
    }

    /// <summary>
    /// #2885: a saudação solta que abriu a conversa dispensa o turno do modelo? Falha ao consultar nunca tira a saudação
    /// nem o turno do cliente: na dúvida, o fluxo segue como antes.
    /// </summary>
    private async Task<bool> SaudacaoSoltaDispensaOModeloAsync(
        Guid empresaId, Conversa conversa, Mensagem mensagem, CancellationToken ct)
    {
        if (respostaSemIa is null) return false;
        try
        {
            return await respostaSemIa.PodeDispensarOModeloAsync(empresaId, conversa, mensagem, DateTime.UtcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: falha ao decidir a saudação sem IA da conversa {ConversaId}; o modelo assume.", conversa.Id);
            return false;
        }
    }

    /// <summary>
    /// #3449 (S77): o pedido de cardápio sai pelo código. Fora do expediente ou com a loja fechada na mão, não sai e o turno
    /// do modelo segue como hoje. Falha aqui devolve <c>false</c>: o modelo assume.
    /// </summary>
    private async Task<bool> PedidoDeCardapioDispensaOModeloAsync(Guid empresaId, Conversa conversa, Mensagem mensagem, CancellationToken ct)
    {
        if (respostaSemIa is null) return false;
        try
        {
            var agora = relogio.GetUtcNow().UtcDateTime;
            if (!await ExpedienteAbertoParaCardapioAsync(empresaId, agora, ct)) return false;
            return await respostaSemIa.TentarPedidoDeCardapioAsync(empresaId, conversa, mensagem, agora, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: falha no pedido de cardápio da conversa {ConversaId}; o modelo assume.", conversa.Id);
            unitOfWork.DescartarAlteracoesPendentes();
            return false;
        }
    }

    /// <summary>
    /// #3449: o cardápio sai agora (expediente e portões do Assistente)? Só então a saudação que o pedido dispensa deixa
    /// a frase de espera de fora. Falha aqui devolve <c>false</c>: a frase fica e o modelo assume.
    /// </summary>
    private async Task<bool> PedidoDeCardapioPodeSairAsync(Guid empresaId, Conversa conversa, Mensagem mensagem, CancellationToken ct)
    {
        if (respostaSemIa is null) return false;
        try
        {
            var agora = relogio.GetUtcNow().UtcDateTime;
            return await ExpedienteAbertoParaCardapioAsync(empresaId, agora, ct)
                && await respostaSemIa.PedidoDeCardapioPodeSairAsync(empresaId, conversa, mensagem, agora, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: falha ao checar o pedido de cardápio da conversa {ConversaId}; o modelo assume.", conversa.Id);
            return false;
        }
    }

    private async Task<bool> ExpedienteAbertoParaCardapioAsync(Guid empresaId, DateTime agora, CancellationToken ct)
    {
        var expediente = await expedientes.GetByEmpresaIdAsync(empresaId, ct) ?? ExpedienteLoja.CriarPadrao(empresaId);
        return expediente.EstaAberta(agora) && expediente.ControleManual != ControleManualLoja.ForcarFechada;
    }

    /// <summary>
    /// #2885: marca como tratada a entrada que a saudação já respondeu. Se o registro falha, devolve <c>false</c> e o turno
    /// do modelo é enfileirado, para a entrada não ficar pendente sem ninguém para respondê-la.
    /// </summary>
    private async Task<bool> SaudacaoRegistradaSemIaAsync(
        Guid empresaId, Conversa conversa, Mensagem mensagem, CancellationToken ct)
    {
        try
        {
            await respostaSemIa!.RegistrarSemRespostaPropriaAsync(empresaId, conversa, mensagem, DateTime.UtcNow, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: falha ao registrar a saudação sem IA da conversa {ConversaId}; o modelo assume.", conversa.Id);
            unitOfWork.DescartarAlteracoesPendentes();
            return false;
        }
    }

    /// <summary>
    /// #2885: a regra "Saudação solta" respondeu a conversa parada? Falha no meio devolve <c>false</c> e o turno do modelo é
    /// enfileirado: resposta em dobro é melhor que cliente sem resposta.
    /// </summary>
    private async Task<bool> RegraDeSaudacaoSoltaRespondeuAsync(
        Guid empresaId, Conversa conversa, Mensagem mensagem, CancellationToken ct)
    {
        if (respostaSemIa is null) return false;
        try
        {
            return await respostaSemIa.TentarAsync(empresaId, conversa, mensagem, DateTime.UtcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: falha na resposta sem IA da conversa {ConversaId}; o modelo assume.", conversa.Id);
            unitOfWork.DescartarAlteracoesPendentes();
            return false;
        }
    }

    /// <summary>
    /// #2004: a conversa nova já publicou <c>conversa.aberta</c>, que dispara a automática de primeira entrada (primeiro
    /// contato, fora do horário ou loja fechada, a que vale agora) pelo outbox. Com essa regra ligada a dona escolheu o que
    /// o cliente lê, e a saudação direta (ou o aviso do expediente) cairia como segunda mensagem. Sem outbox, sem regra ou
    /// com falha ao consultar, a saudação sai aqui. Se a automática ligada não sair (variável sem valor, falha do canal, situação
    /// que mudou), o <see cref="Automacoes.DispararAutomacaoUseCase.DispararPrimeiraEntradaAsync"/> manda a saudação no lugar.
    /// </summary>
    private async Task<bool> AutomaticaDeEntradaFalaNoLugarDaSaudacaoAsync(Guid empresaId, CancellationToken ct)
    {
        if (publicadorEventos is null || regrasAutomaticas is null) return false;
        try
        {
            var expediente = await expedientes.GetByEmpresaIdAsync(empresaId, ct) ?? ExpedienteLoja.CriarPadrao(empresaId);
            var agora = relogio.GetUtcNow().UtcDateTime;
            var gatilho = RegraAutomatica.GatilhoDaPrimeiraEntrada(
                expediente.EstaAberta(agora), expediente.ControleManual == ControleManualLoja.ForcarFechada);
            var regra = await regrasAutomaticas.ObterPorGatilhoAsync(empresaId, gatilho, ct)
                ?? RegraAutomatica.Padrao(empresaId, gatilho, agora);
            return regra is { Ligada: true };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: não consegui ler a automática de primeira entrada; a saudação sai.");
            return false;
        }
    }

    /// <summary>
    /// #1474: com a loja fora do horário ou fechada na mão, o aviso do expediente vai no lugar da saudação, cuja
    /// frase de espera ("já te ajudo") prometeria uma resposta que não vem. Sem registro, vale o expediente padrão.
    /// </summary>
    private async Task<string> MontarPrimeiraRespostaAsync(
        Guid empresaId, ConfiguracaoAtendimento configuracao, IdentificacaoCliente identificacao, bool semFraseEspera,
        CancellationToken ct)
    {
        var expediente = await expedientes.GetByEmpresaIdAsync(empresaId, ct) ?? ExpedienteLoja.CriarPadrao(empresaId);
        return expediente.MensagemParaCliente(relogio.GetUtcNow().UtcDateTime)
            ?? await saudacao.MontarAsync(empresaId, configuracao, identificacao, semFraseEspera, ct);
    }

    private async Task<ConfiguracaoAtendimento> AtualizarUltimaMensagemRecebidaAsync(Guid empresaId, DateTime agora)
    {
        var configuracao = await configuracaoAtendimentoRepository.GetByEmpresaIdAsync(empresaId);
        var nova = configuracao is null;
        configuracao ??= ConfiguracaoAtendimento.CriarPadrao(empresaId);
        configuracao.RegistrarMensagemRecebida(agora);

        if (nova)
            await configuracaoAtendimentoRepository.AddAsync(configuracao);
        else
            await configuracaoAtendimentoRepository.UpdateAsync(configuracao);

        return configuracao;
    }

    private static bool EhAcaoDeBotao(string? botaoId) =>
        botaoId is not null && botaoId.StartsWith("acao:", StringComparison.Ordinal);

    private static bool SemRespostaAutomatica(string tipo, string? botaoId) =>
        EhAcaoDeBotao(botaoId) || TiposSemTurnoDoAgente.Contains(tipo);

    private static bool MidiaQueOAgenteNaoLe(string tipo, string? legenda) =>
        tipo == "sticker" || (tipo == "video" && string.IsNullOrWhiteSpace(legenda));

    private static TipoConteudoMensagem MapearTipoConteudo(string tipo) => tipo switch
    {
        "text" => TipoConteudoMensagem.Texto,
        "image" => TipoConteudoMensagem.Imagem,
        "audio" => TipoConteudoMensagem.Audio,
        "document" => TipoConteudoMensagem.Documento,
        "location" => TipoConteudoMensagem.Localizacao,
        "interactive" or "button" => TipoConteudoMensagem.Botao,
        _ => TipoConteudoMensagem.Outro
    };

    private static StatusMensagem? MapearStatus(string status) => status switch
    {
        "sent" => StatusMensagem.Enviada,
        "delivered" => StatusMensagem.Entregue,
        "read" => StatusMensagem.Lida,
        "failed" => StatusMensagem.Falhou,
        _ => null
    };

    private static string ComputeSha256(string valor)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(valor ?? ""));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
