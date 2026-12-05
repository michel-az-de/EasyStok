using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Webhook;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Inbox;

/// <param name="UsuarioNome">Nome de quem agiu, para as notas internas que a dona lê no fio (#1474: nunca o id).</param>
public sealed record AcaoConversaCommand(Guid EmpresaId, Guid UsuarioId, Guid ConversaId, string? UsuarioNome = null, bool Confirmada = false,
    bool DespedidaNoConsole = false)
{
    /// <summary>Nome para a nota; sem nome, "a equipe" (o id não diz nada a quem lê).</summary>
    public string QuemAgiu => string.IsNullOrWhiteSpace(UsuarioNome) ? "a equipe" : UsuarioNome.Trim();
}

/// <summary>
/// Ações da dona sobre a conversa (S07): assumir sem escrever, devolver ao agente (D4: a retomada é
/// decisão dela, nunca por tempo), encerrar e marcar como lida. Cada ação confirma sozinha.
/// Encerrar enfileira <see cref="ConversaEncerradaEvent"/> no outbox do mesmo commit (S42, ADR-0030).
/// </summary>
public sealed class GerenciarConversaAtendimentoUseCase(
    IConversaRepository conversaRepository, IUnitOfWork unitOfWork, IPublicadorEventoIntegracao? publicador = null,
    IQueueService? fila = null, ResolvedorCanal? resolvedorCanal = null,
    ILogger<GerenciarConversaAtendimentoUseCase>? logger = null, IClienteRepository? clientes = null,
    IAtendenteRepository? atendentes = null)
{
    public const string PrefixoLiberacao = "atendimento automático retomado por ";

    public Task<ConversaSituacaoResult> AssumirAsync(AcaoConversaCommand command, CancellationToken ct = default) =>
        ExecutarAsync(command, async (conversa, agora) =>
        {
            await GuardaAtribuicaoConversa.GarantirAsync(atendentes, conversa, command.UsuarioId, command.Confirmada, ct);
            conversa.Assumir(agora, command.UsuarioId);
        }, ct);

    /// <summary>Volta a <see cref="SituacaoConversa.Automatica"/> e deixa nota interna com quem liberou.</summary>
    public async Task<ConversaSituacaoResult> LiberarAutomaticoAsync(AcaoConversaCommand command, CancellationToken ct = default)
    {
        var retomou = false;
        var resultado = await ExecutarAsync(command, async (conversa, agora) =>
        {
            retomou = conversa.Situacao != SituacaoConversa.Automatica;
            conversa.LiberarAutomatico();
            // #2249: devolver ao robô também devolve a pessoa encaminhada à responsável.
            if (clientes is not null && conversa.ClienteId is { } clienteId
                && await clientes.GetByIdAsync(command.EmpresaId, clienteId) is { AtendimentoAutomaticoPausado: true } cliente)
                cliente.RetomarAtendimentoAutomatico(agora);
            await conversaRepository.AddMensagemAsync(
                Mensagem.Saida(command.EmpresaId, conversa.Id, AutorMensagem.Sistema, agora,
                    TipoConteudoMensagem.Texto, PrefixoLiberacao + command.QuemAgiu),
                ct);
        }, ct);
        // A entrada pendente já pode estar na conversa quando a atendente devolve à IA.
        if (retomou && fila is not null)
            await fila.EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, new ProcessarTurnoAgenteJob(command.EmpresaId, command.ConversaId));
        return resultado;
    }

    public const string PrefixoLiberacaoForaDeArea = "entrega fora da área liberada por ";

    /// <summary>
    /// S14: a dona libera a entrega fora da área. Grava <c>foraDeAreaLiberado=true</c> e o motivo no contexto
    /// da conversa (o próximo <c>criar_pedido</c> marca o pedido para aprovação, S12) e deixa nota interna.
    /// </summary>
    public Task<ConversaSituacaoResult> LiberarForaDeAreaAsync(AcaoConversaCommand command, string? motivo, CancellationToken ct = default) =>
        ExecutarAsync(command, (conversa, agora) =>
        {
            var motivoLimpo = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
            ContextoConversaJson.Gravar(conversa, ContextoConversaJson.ForaDeAreaLiberado, true);
            ContextoConversaJson.Gravar(conversa, ContextoConversaJson.ForaDeAreaMotivo, motivoLimpo);
            var texto = PrefixoLiberacaoForaDeArea + command.QuemAgiu + (motivoLimpo is null ? "" : $": {motivoLimpo}");
            if (texto.Length > Mensagem.TextoTamanhoMaximo) texto = texto[..Mensagem.TextoTamanhoMaximo];
            return conversaRepository.AddMensagemAsync(
                Mensagem.Saida(command.EmpresaId, conversa.Id, AutorMensagem.Sistema, agora, TipoConteudoMensagem.Texto, texto),
                ct);
        }, ct);

    /// <summary>
    /// Sem reabertura explícita, a próxima mensagem do contato abre outra conversa Automatica (S05). Idempotente também no
    /// evento: conversa já encerrada não publica de novo (a automática de encerramento sairia 2x, #1292).
    /// #1786: lida sob trava, como na reabertura. Dois encerramentos ao mesmo tempo publicam o evento uma vez só.
    /// </summary>
    public Task<ConversaSituacaoResult> EncerrarAsync(AcaoConversaCommand command, CancellationToken ct = default) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var conversa = await conversaRepository.ObterPorIdComLockAsync(command.EmpresaId, command.ConversaId, token)
                ?? throw new ConversaNaoEncontradaException(command.ConversaId);
            if (!conversa.EstaAberta) return ConversaSituacaoResult.De(conversa);

            conversa.Encerrar(DateTime.UtcNow);
            if (publicador is not null)
                await publicador.PublicarAsync(command.EmpresaId, ConversaEncerradaEvent.TipoEvento, "Conversa", conversa.Id,
                    new ConversaEncerradaEvent(conversa.Id, conversa.ClienteId, command.DespedidaNoConsole), ct: token);
            await unitOfWork.CommitAsync();
            return ConversaSituacaoResult.De(conversa);
        }, ct);

    /// <summary>Quantas mensagens recentes procurar pela última entrada com id externo, para o "lida" no canal.</summary>
    public const int MensagensParaLidaNoCanal = 20;

    /// <summary>
    /// #1765-6: é a atendente abrindo a conversa que lê. Havendo não lidas, o canal recebe o "lida" da última entrada
    /// (a Meta dá como lidas as anteriores junto) depois do commit, em melhor esforço: falha do canal só vai ao log.
    /// </summary>
    public async Task<ConversaSituacaoResult> MarcarLidaAsync(AcaoConversaCommand command, CancellationToken ct = default)
    {
        string? ultimaEntrada = null;
        var canal = CanalConversa.WhatsApp;
        var resultado = await ExecutarAsync(command, async (conversa, _) =>
        {
            // Lida sob a trava da conversa: entrada que chegar depois do commit segue não lida aqui e no canal.
            if (conversa.NaoLidas > 0 && resolvedorCanal is not null)
            {
                canal = conversa.Canal;
                var mensagens = await conversaRepository.ListarMensagensAsync(
                    command.EmpresaId, command.ConversaId, null, MensagensParaLidaNoCanal, ct);
                ultimaEntrada = mensagens.LastOrDefault(m => m.Direcao == DirecaoMensagem.Entrada
                    && !string.IsNullOrEmpty(m.ExternoId))?.ExternoId;
            }
            conversa.MarcarLida();
        }, ct);

        if (ultimaEntrada is not null)
            await AvisarLidaNoCanalAsync(command, canal, ultimaEntrada, ct);
        return resultado;
    }

    private async Task AvisarLidaNoCanalAsync(AcaoConversaCommand command, CanalConversa canal, string externoId, CancellationToken ct)
    {
        try
        {
            await resolvedorCanal!.Obter(canal).MarcarComoLidaAsync(externoId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger?.LogWarning(ex, "Atendimento: falha ao marcar como lida no canal a conversa {ConversaId} (melhor esforço).",
                command.ConversaId);
        }
    }

    /// <summary>
    /// #1792: a ação parte da linha travada e relida. Sem a trava, uma entrada gravada sobre a leitura velha desfazia o
    /// marcar como lida, e assumir sobre uma conversa já encerrada em outra aba a reabria.
    /// </summary>
    private Task<ConversaSituacaoResult> ExecutarAsync(
        AcaoConversaCommand command, Func<Conversa, DateTime, Task> acao, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var conversa = await conversaRepository.ObterPorIdComLockAsync(command.EmpresaId, command.ConversaId, token)
                ?? throw new ConversaNaoEncontradaException(command.ConversaId);

            await acao(conversa, DateTime.UtcNow);
            await unitOfWork.CommitAsync();
            return ConversaSituacaoResult.De(conversa);
        }, ct);
}
