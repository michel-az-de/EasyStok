using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Programadas;

public sealed record MensagemReservada(Guid EmpresaId, Guid Id);

/// <summary>
/// S39, passo 1 do disparo (cross-tenant, o host liga o bypass de RLS): pega as agendadas vencidas
/// com <c>FOR UPDATE SKIP LOCKED</c> e as passa para <c>Enviando</c> na mesma transação. Dois
/// disparadores nunca pegam a mesma mensagem.
/// </summary>
public sealed class ReservarMensagensProgramadasUseCase(
    IMensagemProgramadaRepository repository, IUnitOfWork unitOfWork, TimeProvider relogio)
{
    public Task<IReadOnlyList<MensagemReservada>> ExecuteAsync(int limite, CancellationToken ct = default) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync<IReadOnlyList<MensagemReservada>>(async token =>
        {
            var agora = relogio.GetUtcNow().UtcDateTime;
            var vencidas = await repository.ListarVencidasComLockAsync(agora, limite, token);
            foreach (var mensagem in vencidas)
                mensagem.Reservar(agora);
            await unitOfWork.CommitAsync();
            return vencidas.Select(m => new MensagemReservada(m.EmpresaId, m.Id)).ToList();
        }, ct);
}

/// <summary>
/// #4144 (cross-tenant, o host liga o bypass de RLS): se o processo cai no meio do envio, a mensagem ficaria em
/// <c>Enviando</c> para sempre. Passado o prazo, vira falha. Nunca reenvia: ninguém sabe se ela saiu.
/// </summary>
public sealed class EncerrarProgramadasSemDesfechoUseCase(
    IMensagemProgramadaRepository repository, IUnitOfWork unitOfWork, TimeProvider relogio)
{
    public const string MotivoEnvioIncerto =
        "O envio foi interrompido e a mensagem pode ter saído. Confira com o cliente antes de programar de novo.";

    private static readonly TimeSpan PrazoSemDesfecho = TimeSpan.FromMinutes(10);

    public Task<int> ExecuteAsync(int limite, CancellationToken ct = default) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var agora = relogio.GetUtcNow().UtcDateTime;
            var presas = await repository.ListarEnviandoSemDesfechoComLockAsync(agora - PrazoSemDesfecho, limite, token);
            foreach (var mensagem in presas)
                mensagem.RegistrarFalha(MotivoEnvioIncerto, agora);
            if (presas.Count > 0)
                await unitOfWork.CommitAsync();
            return presas.Count;
        }, ct);
}

/// <summary>
/// S39, passo 2 (escopo com o tenant da mensagem): confere de novo destino, janela e consentimento,
/// envia pela porta do canal (S34/S37) e grava o resultado. Com conversa aberta, a saída entra no
/// histórico com o selo <see cref="Mensagem.Programada"/>. Nunca lança: falha vira <c>Falhou</c>.
/// </summary>
public sealed class DispararMensagemProgramadaUseCase(
    IMensagemProgramadaRepository repository,
    IClienteRepository clientes,
    IConversaRepository conversas,
    PoliticaEnvioCliente politica,
    ResolvedorCanal canais,
    IOperacaoEventPublisher publisher,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    ILogger<DispararMensagemProgramadaUseCase> logger,
    ICatalogoModelosAtendimento? catalogo = null)
{
    public async Task ExecuteAsync(Guid empresaId, Guid id, CancellationToken ct = default)
    {
        var mensagem = await repository.ObterAsync(empresaId, id, ct);
        if (mensagem is null || mensagem.Situacao != SituacaoMensagemProgramada.Enviando) return;

        var agora = relogio.GetUtcNow().UtcDateTime;
        Conversa? conversa = null;
        try
        {
            var cliente = await clientes.GetByIdAsync(empresaId, mensagem.ClienteId)
                ?? throw new RegraDeDominioVioladaException("Cliente não existe mais.");
            if (cliente.Bloqueado)
                throw new RegraDeDominioVioladaException("Cliente bloqueado: mensagem programada não enviada.");
            conversa = await DestinoMensagemProgramada.ConversaAsync(conversas, empresaId, cliente, mensagem.Canal, mensagem.ConversaId, ct);
            var contato = DestinoMensagemProgramada.Contato(cliente, mensagem.Canal, conversa);

            // A janela pode ter vencido desde o agendamento; o cliente pode ter dito SAIR.
            mensagem.GarantirPodeSairPor(conversa, agora);
            if (!await politica.PodeEnviarAsync(empresaId, mensagem.ClienteId, mensagem.Canal, mensagem.Finalidade, ct))
                throw new RegraDeDominioVioladaException("O cliente revogou o consentimento neste canal.");

            // #3205: defesa para a programada com modelo que ficou agendada antes de a empresa passar à ponte web. A programada
            // não guarda a origem (o agendamento já recusa a local), então quem decide aqui é a ponte da empresa.
            if (mensagem.Modelo is not null && catalogo is not null && await catalogo.UsaModelosLocaisAsync(empresaId, ct))
                throw new RegraDeDominioVioladaException(AgendarMensagemProgramadaUseCase.ModeloLocalNaoProgramavel);

            var canal = canais.Obter(mensagem.Canal);
            var idExterno = mensagem.Modelo is { } modelo
                ? await canal.EnviarModeloAsync(contato, modelo.Nome, modelo.Idioma, modelo.Parametros, ct)
                : await canal.EnviarTextoAsync(contato, mensagem.Texto!, ct);

            mensagem.RegistrarEnvio(idExterno, agora);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // #1787: o timeout do HttpClient também é OperationCanceledException; só o desligamento relança.
            logger.LogWarning(ex, "Mensagem programada {Id} não saiu.", id);
            // #1765-11: o código estável (o console traduz); o texto do provedor, em inglês e com host, fica só no log.
            var motivo = ClassificadorFalhaEnvio.Motivo(ex);
            // #2285: só a falha em que sabidamente nada saiu (Temporaria) tenta de novo, com recuo. Timeout, 5xx e erro
            // desconhecido são Incerta (a mensagem pode ter chegado, #1292/#1915): reenviar duplicaria, fica Falhou.
            if (ClassificadorFalhaEnvio.Classificar(ex) == TipoFalhaEnvio.Temporaria)
                mensagem.ReagendarPorFalhaTransitoria(motivo, agora, agora + RecuoEntreTentativas(mensagem.Tentativas));
            else
                mensagem.RegistrarFalha(motivo, agora);
        }

        // #2280: o desfecho é gravado antes do histórico, e o histórico fica fora dele. A mensagem já chegou ao cliente: falhar
        // no histórico não a rebaixa para "Falhou", senão a dona reenviaria e o cliente receberia duas vezes.
        await unitOfWork.CommitAsync();
        if (mensagem.Situacao == SituacaoMensagemProgramada.Enviada && conversa is not null)
        {
            try
            {
                await RegistrarNoHistoricoAsync(empresaId, conversa, mensagem, mensagem.IdExterno, agora, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Mensagem programada {Id} saiu, mas não entrou no histórico da conversa {ConversaId}.", id, conversa.Id);
                // O desfecho já foi gravado; o que sobrou pendente é a linha do histórico que não entrou.
                unitOfWork.DescartarAlteracoesPendentes();
            }
        }

        // Reagendada para nova tentativa: ainda não há desfecho a publicar.
        if (mensagem.Situacao == SituacaoMensagemProgramada.Agendada) return;

        await publisher.PublicarAsync(
            mensagem.Situacao == SituacaoMensagemProgramada.Enviada ? "mensagem_programada.enviada" : "mensagem_programada.falhou",
            empresaId, new { id = mensagem.Id, clienteId = mensagem.ClienteId, conversaId = conversa?.Id, erro = mensagem.Erro }, ct);
    }

    /// <summary>Recuo crescente entre as tentativas: 1 min depois da primeira, 5 min depois da segunda.</summary>
    private static TimeSpan RecuoEntreTentativas(int tentativasFeitas) =>
        tentativasFeitas <= 1 ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(5);

    private async Task RegistrarNoHistoricoAsync(
        Guid empresaId, Conversa conversa, MensagemProgramada mensagem, string? idExterno, DateTime agora, CancellationToken ct)
    {
        var texto = mensagem.Texto ?? $"[modelo {mensagem.ModeloNome}]";
        var saida = Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Dona, agora, TipoConteudoMensagem.Texto, texto, idExterno);
        saida.MarcarComoProgramada();
        // #3815: depois do envio, com a conversa travada; o eco que chegou antes completa a linha e ela segue como programada.
        await unitOfWork.GravarSaidasAposEnvioAsync(conversas, conversa, [saida], agora, ct, eventos: publisher);
    }
}
