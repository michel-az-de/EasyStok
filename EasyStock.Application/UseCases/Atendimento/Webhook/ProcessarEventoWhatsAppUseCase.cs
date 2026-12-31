using EasyStock.Application.Seguranca;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Auth;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Atendimento.Webhook;

/// <summary>
/// Processa um payload já validado (assinatura conferida pelo controller) do webhook da Meta:
/// resolve o tenant por <c>phone_number_id</c>, persiste mensagens e status com idempotência por
/// <c>wamid</c>, e enfileira o que roda fora da requisição (mídia). Cada mensagem é
/// isolada: uma falha descarta só o que ela deixou rastreado e não impede as demais.
/// </summary>
public sealed class ProcessarEventoWhatsAppUseCase(
    IEmpresaRepository empresaRepository,
    ITenantFeatureFlagRepository featureFlagRepository,
    IConfiguracaoAtendimentoRepository configuracaoAtendimentoRepository,
    IConversaRepository conversaRepository,
    IWebhookRecebidoRepository webhookRecebidoRepository,
    IQueueService queueService,
    IOperacaoEventPublisher eventPublisher,
    ITenantContextAccessor tenantContext,
    IUnitOfWork unitOfWork,
    IdentificarClientePorTelefoneUseCase identificarCliente,
    OptOutPorPalavra optOut,
    IEscaladorConversa escalador,
    TimeProvider relogio,
    ILogger<ProcessarEventoWhatsAppUseCase> logger,
    IPublicadorEventoIntegracao? publicadorEventos = null,
    IPedidoRepository? pedidos = null,
    PerfilClienteWhatsApp? perfilCliente = null,
    INotificadorService? notificador = null,
    Ports.Output.Observability.IOperationalMetrics? metricas = null,
    LembreteDeLojaFechada? lembreteLojaFechada = null,
    IContatoDaEquipeAvisada? contatoDaEquipe = null)
{
    public const string Provedor = "meta_whatsapp";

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
    /// #1417 (coexistência): a loja respondeu pelo app WhatsApp Business do celular. Grava a linha como fala da Dona na
    /// conversa do cliente e move a janela (<c>UltimaMensagemEm</c>). Situação, responsável e motivo da escalada não mudam aqui.
    /// Nada automático sai daqui: sem saudação, sem marcar como lida e sem job de mídia. Idempotente pelo wamid, inclusive para o eco de mensagem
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
        Conversa conversa = null!;
        Mensagem mensagem = null!;
        try
        {
            var existente = await conversaRepository.ObterAbertaPorContatoAsync(empresaId, CanalConversa.WhatsApp, eco.Para, ct);
            var reabrir = false;
            if (existente is not null)
            {
                // #3778: o console grava a saída sob esta trava; o wamid é conferido de novo com ela, porque o eco do
                // próprio envio pode ter chegado entre o retorno do canal e o registro do console.
                // #3838: o contato é travado antes da conversa, como em quem encerra conversa vazia; sob a trava a aberta é
                // relida. Se a conversa lida fechou no meio e nenhuma outra abriu, o eco segue o caminho da conversa nova.
                var gravada = await unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
                {
                    await conversaRepository.TravarContatoAsync(empresaId, eco.Para, token);
                    var aberta = await conversaRepository.ObterAbertaPorContatoAsync(empresaId, CanalConversa.WhatsApp, eco.Para, token);
                    if (aberta is null)
                    {
                        reabrir = true;
                        return null;
                    }

                    conversa = aberta;
                    var travada = await conversaRepository.ObterPorIdComLockAsync(empresaId, aberta.Id, token) ?? aberta;
                    if (await conversaRepository.ObterMensagemPorExternoIdAsync(empresaId, eco.Wamid, token) is not null)
                        return null;
                    var nova = MontarEco(travada, eco, enviadaEm);
                    await conversaRepository.AddMensagemAsync(nova, token);
                    await unitOfWork.CommitAsync();
                    return nova;
                }, ct);
                if (reabrir) existente = null;
                else if (gravada is null)
                {
                    WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.Eco, null, entrada.PhoneNumberId);
                    return true;
                }
                else mensagem = gravada;
            }

            if (existente is null)
            {
                // #2915: só abrir ou reabrir conversa exige cadastro. Só leitura: sem cadastro, nada é criado nem identificado.
                var cadastro = await identificarCliente.ConsultarAsync(empresaId, eco.Para, ct);
                if (cadastro is null)
                {
                    WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.EcoSemCliente, null, entrada.PhoneNumberId);
                    logger.LogInformation("Webhook WhatsApp: eco de número sem cliente cadastrado descartado, telefone {Telefone}.",
                        TrocaDeContatoService.MascararTelefone(eco.Para));
                    return true;
                }

                conversa = Conversa.Abrir(empresaId, eco.Para, enviadaEm,
                    entrada.Contatos.FirstOrDefault(c => c.WaId == eco.Para)?.Nome);
                // Com cadastro, a conversa nasce com o cliente; compartilhado ou recusado fica para conferência.
                if (cadastro.Cliente is { } cliente) conversa.VincularCliente(cliente.Id);
                else conversa.ExigirConferenciaCliente();
                var nova = conversa;
                // #3815: o reenvio e o modelo de retomada travam o contato antes de unir o id ao eco; esta conversa nova nasce
                // sob a mesma trava e com o wamid conferido de novo, senão os dois inseririam o mesmo id.
                // #3838: sob a trava a conversa aberta também é relida; se outra abriu no meio (reabertura), o eco entra nela.
                var gravadaNova = await unitOfWork.ExecuteInTransactionSemRetryAsync<(Conversa, Mensagem)?>(async token =>
                {
                    await conversaRepository.TravarContatoAsync(empresaId, eco.Para, token);
                    if (await conversaRepository.ObterMensagemPorExternoIdAsync(empresaId, eco.Wamid, token) is not null)
                        return null;
                    var surgiu = await conversaRepository.ObterAbertaPorContatoAsync(empresaId, CanalConversa.WhatsApp, eco.Para, token);
                    if (surgiu is not null)
                    {
                        surgiu = await conversaRepository.ObterPorIdComLockAsync(empresaId, surgiu.Id, token) ?? surgiu;
                        var noExistente = MontarEco(surgiu, eco, enviadaEm);
                        await conversaRepository.AddMensagemAsync(noExistente, token);
                        await unitOfWork.CommitAsync();
                        return (surgiu, noExistente);
                    }
                    await conversaRepository.AddAsync(nova, token);
                    var criada = MontarEco(nova, eco, enviadaEm);
                    await conversaRepository.AddMensagemAsync(criada, token);
                    await unitOfWork.CommitAsync();
                    return (nova, criada);
                }, ct);
                if (gravadaNova is null)
                {
                    WebhookSemEfeito.Registrar(logger, metricas, WebhookSemEfeito.Eco, null, entrada.PhoneNumberId);
                    return true;
                }
                (conversa, mensagem) = gravadaNova.Value;
            }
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

    private static Mensagem MontarEco(Conversa conversa, EcoWhatsApp eco, DateTime enviadaEm)
    {
        // Encerrada antes da trava: a mensagem saiu e fica no histórico, e a conversa segue encerrada (#1792).
        // #2915: reação e evento de sistema do celular são só registro; não assumem a conversa nem zeram a espera do cliente.
        if (conversa.EstaAberta && !SoDeRegistro(eco.Tipo, eco.TextoCorpo, eco.MidiaId))
        {
            conversa.Assumir(enviadaEm);
            conversa.RegistrarSaida(enviadaEm);
        }

        return Mensagem.Saida(conversa.EmpresaId, conversa.Id, AutorMensagem.Dona, enviadaEm,
            MapearTipoConteudo(eco.Tipo), TextoDoEco(eco), eco.Wamid);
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
        IdentificacaoCliente? identificacao;
        bool pediuParaSair;
        try
        {
            // #1792: a conversa fica travada até o commit; outro webhook ou o marcar-lida não grava não lidas velhas por cima.
            (conversa, mensagemEntidade, identificacao, pediuParaSair) = await unitOfWork.ExecuteInTransactionSemRetryAsync(
                token => GravarEntradaAsync(empresaId, entrada, msg, enviadaEm, token), ct);
            // #2280: gravada a entrada, nada mais depende da requisição. A Meta desiste em poucos segundos e a reentrega
            // acha a mensagem e não refaz os efeitos: com o token dela, o job de mídia se perdia.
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

        await DispararEfeitosAposGravarAsync(empresaId, conversa, mensagemEntidade, msg, pediuParaSair, CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Conversa nova no WhatsApp da loja: com a loja fechada nasce o lembrete interno da abertura (#3683) e a equipe inscrita
    /// recebe o aviso "Atendimento precisa de atenção", uma vez por conversa, no outbox do commit da mensagem. Quem é da equipe
    /// inscrita não gera aviso: a resposta dela ao aviso não pode virar outro (#2211). Os dois são opcionais: falha vai ao
    /// log e não derruba a gravação da mensagem do cliente.
    /// </summary>
    private async Task AvisarEquipeDeConversaNovaAsync(Guid empresaId, Conversa conversa, string? nomePerfil, CancellationToken ct)
    {
        try
        {
            var fechada = lembreteLojaFechada is not null
                && await lembreteLojaFechada.RegistrarAsync(empresaId, conversa, relogio.GetUtcNow().UtcDateTime, ct);
            if (notificador is null) return;
            if (contatoDaEquipe is not null && await contatoDaEquipe.EhInscritoAsync(empresaId, conversa.ContatoIdExterno, ct)) return;
            await new PublicadorAvisoEquipe(notificador).AtencaoNoAtendimentoAsync(empresaId, conversa.Id, nomePerfil,
                fechada ? "escreveu com a loja fechada; retome na abertura" : "conversa nova no WhatsApp", ct,
                chave: $"aviso-equipe-conversa-nova:{conversa.Id:N}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Webhook WhatsApp: conversa {ConversaId} nova, aviso à equipe falhou.", conversa.Id);
        }
    }

    /// <summary>S24: identidade pendente ou cliente bloqueado não abre aviso nem recebe o opt-out.</summary>
    private static bool ContatoBarrado(IdentificacaoCliente? identificacao) =>
        identificacao?.IdentidadePendente == true
        || identificacao?.Cliente is { Bloqueado: true };

    /// <summary>
    /// #2928: ponto único que monta a origem do anúncio Click-to-WhatsApp. Sem <c>referral</c>, null (a conversa não perde a anterior).
    /// O <c>ctwa_clid</c> fica DESLIGADO (null): a política de privacidade do site ainda não registra a base legal para
    /// guardá-lo (spec, riscos). Para ligar, depois de atualizar a política, troque o null por <c>r.CtwaClid</c>.
    /// </summary>
    private static OrigemAnuncio? OrigemDoAnuncio(MensagemRecebidaWhatsApp msg) =>
        msg.Referral is { } r ? OrigemAnuncio.DoAnuncioWhatsApp(r.SourceId, r.Headline, ctwaClid: null, msg.Timestamp) : null;

    /// <summary>
    /// S38: "SAIR" revoga o marketing do canal (conformidade) no commit da entrada: gravada depois, a revogação se perdia numa
    /// falha, porque a reentrega pula a mensagem já gravada (#4146). Não vale para vínculo em revisão, contato barrado nem
    /// entrada só de registro (reação, sem suporte, sistema).
    /// </summary>
    private async Task<bool> RevogarSePediuParaSairAsync(
        Guid empresaId, Conversa conversa, string? texto, MensagemRecebidaWhatsApp msg, IdentificacaoCliente? identificacao, CancellationToken ct) =>
        !conversa.VinculoEmRevisao && !ContatoBarrado(identificacao) && !EntradaSoDeRegistro(msg)
        && await optOut.RevogarAsync(empresaId, conversa, texto, relogio.GetUtcNow().UtcDateTime, ct);

    private async Task<(Conversa, Mensagem, IdentificacaoCliente?, bool)> GravarEntradaAsync(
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

        conversa.RegistrarEntrada(enviadaEm, contaComoNaoLida: !EntradaSoDeRegistro(msg));
        conversa.RegistrarOrigemAnuncio(OrigemDoAnuncio(msg));
        if (existenteConversa is null)
            await conversaRepository.AddAsync(conversa, ct);

        var botaoId = msg.BotaoRespostaId ?? msg.BotaoPayload;
        var texto = msg.Tipo is "interactive" or "button" ? null : CortarNoLimite(msg.TextoCorpo);

        // #2992: o cliente desistiu do pedido da conversa. A equipe é avisada uma vez e a cobrança daquele pedido para.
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
            mensagemEntidade.AguardarMidia(msg.MidiaId, relogio.GetUtcNow().UtcDateTime); // #1397: pendência durável
        await conversaRepository.AddMensagemAsync(mensagemEntidade, ct);

        // #3900: a fala do cliente avisa a assistente pelo outbox, no mesmo commit da mensagem. Só agenda; reação e tipo
        // sem suporte são só registro. Duplicata e status nem chegam aqui.
        if (publicadorEventos is not null && !EntradaSoDeRegistro(msg))
            await publicadorEventos.PublicarAsync(empresaId, MensagemRecebidaAssistenteEvent.TipoEvento, "Conversa", conversa.Id,
                new MensagemRecebidaAssistenteEvent(empresaId, conversa.Id, mensagemEntidade.Id), ct: ct);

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

        // S24: cliente bloqueado: a conversa nasce com a
        // dona (Assumir + nota interna + aviso). O evento entra no outbox deste mesmo commit (ADR-0030).
        if (identificacao?.IdentidadePendente == true)
            await escalador.EscalarAsync(empresaId, conversa,
                "Telefone compartilhado: confira a pessoa e escolha o cadastro antes de continuar.", relogio.GetUtcNow().UtcDateTime, ct);
        else if (identificacao?.Cliente is { Bloqueado: true })
            await escalador.EscalarAsync(empresaId, conversa, EscalarConversaUseCase.MotivoClienteBloqueado(identificacao.Cliente), relogio.GetUtcNow().UtcDateTime, ct);

        // S42: conversa nova vira o aviso "Contato novo" à equipe (#1807) pelo outbox deste mesmo commit.
        // Cliente bloqueado não gera o aviso (S24), nem entrada só de registro (reação, tipo sem suporte; issue 1285).
        if (existenteConversa is null && !ContatoBarrado(identificacao) && !EntradaSoDeRegistro(msg))
        {
            if (publicadorEventos is not null)
                await publicadorEventos.PublicarAsync(empresaId, ConversaAbertaEvent.TipoEvento, "Conversa", conversa.Id,
                    new ConversaAbertaEvent(conversa.Id, conversa.ClienteId), ct: ct);
            await AvisarEquipeDeConversaNovaAsync(empresaId, conversa, nomePerfil, ct);
        }

        await AtualizarUltimaMensagemRecebidaAsync(empresaId, enviadaEm);

        var pediuParaSair = await RevogarSePediuParaSairAsync(empresaId, conversa, mensagemEntidade.Texto, msg, identificacao, ct);
        await unitOfWork.CommitAsync();
        return (conversa, mensagemEntidade, identificacao, pediuParaSair);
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
        bool pediuParaSair, CancellationToken ct)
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

            if (pediuParaSair) // S38: a revogação já foi gravada com a entrada; falta confirmar ao cliente.
                await optOut.ConfirmarAsync(empresaId, conversa, relogio.GetUtcNow().UtcDateTime, ct);

            await eventPublisher.PublicarAsync("conversa.mensagem_recebida", empresaId,
                new { conversaId = conversa.Id, mensagemId = mensagem.Id }, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Webhook WhatsApp: mensagem {Rastro} gravada, mas falhou o que vem depois (mídia, foto, opt-out, SSE).", RastroWamid.De(msg.Wamid));
            // #1787: o opt-out pela metade não pode entrar no commit da próxima mensagem do lote.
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
                ClassificadorFalhaEnvio.ClassificarCodigoMeta(status.ErroCodigo), relogio.GetUtcNow().UtcDateTime);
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

    private async Task AtualizarUltimaMensagemRecebidaAsync(Guid empresaId, DateTime agora)
    {
        var configuracao = await configuracaoAtendimentoRepository.GetByEmpresaIdAsync(empresaId);
        var nova = configuracao is null;
        configuracao ??= ConfiguracaoAtendimento.CriarPadrao(empresaId);
        configuracao.RegistrarMensagemRecebida(agora);

        if (nova)
            await configuracaoAtendimentoRepository.AddAsync(configuracao);
        else
            await configuracaoAtendimentoRepository.UpdateAsync(configuracao);
    }

    /// <summary>
    /// Entrada gravada só para a dona ver, que não pede resposta (#2915): reação, evento de sistema e tipo sem suporte
    /// sem texto nem mídia. Um vcard ou uma lista do cliente com conteúdo é mensagem normal.
    /// </summary>
    private static bool EntradaSoDeRegistro(MensagemRecebidaWhatsApp msg) =>
        SoDeRegistro(msg.Tipo, msg.TextoCorpo, msg.MidiaId);

    private static bool SoDeRegistro(string tipo, string? texto, string? midiaId) =>
        tipo is "reaction" or "system"
        || (tipo == "unsupported" && string.IsNullOrWhiteSpace(texto) && midiaId is null);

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
