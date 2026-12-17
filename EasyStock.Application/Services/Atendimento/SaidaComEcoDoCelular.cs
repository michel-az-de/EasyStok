using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3778: o canal devolve o eco do próprio envio pelo webhook, e ele pode chegar antes de a saída ser gravada. Chamar já sob a
/// trava da conversa, dentro da transação: a linha do eco recebe os dados do console em vez de o índice único recusar a saída.
/// <para>
/// Ordem das travas, a única fonte desta regra: contato, conversa, mensagem. O reenvio trava a mensagem primeiro, por desenho
/// (#1786), e segue com contato e conversa; o modelo (<c>EnviarModeloConversaUseCase</c>) também trava a mensagem antes de
/// <see cref="UnirComEcoAsync"/>. Nenhuma trava de conversa dura durante a chamada ao WhatsApp: a conversa só é travada depois do
/// envio. A conversa onde o eco caiu (#3838) é travada por último, depois da conversa da saída. O webhook do eco também trava o
/// contato antes da conversa (e relê a aberta sob a trava), então todo caminho com duas conversas segura o contato antes.
/// </para>
/// <para>
/// #3838: se o eco abriu (ou usou) outra conversa e a linha dele sai de lá, essa conversa é encerrada quando ficou sem
/// nenhuma mensagem, na mesma transação. Encerra em vez de apagar: preserva as chaves, a auditoria e os vínculos, e some da fila.
/// As conversas encerradas vão para <c>encerradas</c>, para quem commita publicar <see cref="EventosOperacao.ConversaAtualizada"/>.
/// </para>
/// </summary>
public static class SaidaComEcoDoCelular
{
    /// <returns>A mensagem que fica no histórico: a do eco, se ele chegou antes, ou a própria saída.</returns>
    public static async Task<Mensagem> AdicionarAsync(
        this IConversaRepository conversas, Mensagem saida, CancellationToken ct, ICollection<Guid>? encerradas = null)
    {
        if (saida.ExternoId is { } externoId
            && await conversas.ObterMensagemPorExternoIdAsync(saida.EmpresaId, externoId, ct) is { } eco)
        {
            var conversaDoEco = eco.ConversaId;
            eco.CompletarComEnvioDoConsole(saida);
            await conversas.EncerrarSeVaziaAsync(eco, conversaDoEco, saida.ConversaId, saida.EnviadaEm, encerradas, ct);
            return eco;
        }

        await conversas.AddMensagemAsync(saida, ct);
        return saida;
    }

    /// <summary>
    /// #3815: grava as saídas de um envio já feito. A transação trava a conversa depois do envio, nunca durante, e cada saída
    /// completa a linha do eco que já chegou. <paramref name="antesDoCommit"/> leva o que precisa ir no mesmo commit.
    /// <paramref name="eventos"/>, se dado, avisa o console das conversas que o eco deixou vazias (#3838); todo chamador o passa. Chamar fora de transação aberta.
    /// </summary>
    public static Task GravarSaidasAposEnvioAsync(
        this IUnitOfWork unitOfWork, IConversaRepository conversas, Conversa conversa, IReadOnlyList<Mensagem> saidas, DateTime agora,
        CancellationToken ct, Func<CancellationToken, Task>? antesDoCommit = null, IOperacaoEventPublisher? eventos = null) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var encerradas = new List<Guid>();
            await conversas.TravarContatoAsync(conversa.EmpresaId, conversa.ContatoIdExterno, token);
            var travada = await conversas.ObterPorIdComLockAsync(conversa.EmpresaId, conversa.Id, token) ?? conversa;
            foreach (var saida in saidas) await conversas.AdicionarAsync(saida, token, encerradas);
            // Encerrada no meio do envio: a mensagem entra no histórico e a conversa continua encerrada (#1792).
            if (travada.EstaAberta) travada.RegistrarSaida(agora);
            if (antesDoCommit is not null) await antesDoCommit(token);
            await unitOfWork.CommitAsync();
            if (eventos is not null) await eventos.AvisarEncerradasAsync(conversa.EmpresaId, encerradas, token);
            return true;
        }, ct);

    /// <summary>#3838: depois do commit, o console tira da lista as conversas que o eco deixou vazias e foram encerradas.</summary>
    public static async Task AvisarEncerradasAsync(
        this IOperacaoEventPublisher eventos, Guid empresaId, IEnumerable<Guid> encerradas, CancellationToken ct)
    {
        foreach (var id in encerradas)
            await eventos.PublicarAsync(EventosOperacao.ConversaAtualizada, empresaId, new ConversaAtualizadaOperacao(id), ct);
    }

    /// <summary>
    /// #3815: a linha da saída já existe (modelo, reenvio) e acaba de receber o <see cref="Mensagem.ExternoId"/>. Se o eco chegou
    /// antes, a linha dele sai e a da saída leva o status de entrega, para o índice único <c>(EmpresaId, ExternoId)</c> aceitar o id.
    /// Chamar sob a transação, depois do envio, com o id já posto na saída. <paramref name="conversaDoEcoId"/> é a conversa onde o
    /// webhook grava o eco (a aberta do contato, que no reenvio pode não ser a da mensagem): é ela que se trava, para o webhook e
    /// esta união se serializarem, e o contato se trava antes, porque sem conversa aberta o webhook abre uma nova sob essa trava.
    /// A conversa que o eco ocupava e ficou vazia é encerrada (#3838).
    /// </summary>
    public static async Task UnirComEcoAsync(
        this IConversaRepository conversas, Mensagem saida, string contato, Guid conversaDoEcoId, CancellationToken ct,
        ICollection<Guid>? encerradas = null)
    {
        if (saida.ExternoId is not { } externoId) return;
        await conversas.TravarContatoAsync(saida.EmpresaId, contato, ct);
        await conversas.ObterPorIdComLockAsync(saida.EmpresaId, conversaDoEcoId, ct);
        if (await conversas.ObterMensagemPorExternoIdAsync(saida.EmpresaId, externoId, ct) is { } eco && eco.Id != saida.Id)
        {
            saida.AdotarStatusDoEco(eco);
            await conversas.RemoverMensagemAsync(eco, ct);
            await conversas.EncerrarSeVaziaAsync(eco, eco.ConversaId, saida.ConversaId, saida.EnviadaEm, encerradas, ct);
        }
    }

    /// <summary>Encerra a conversa onde o eco estava quando ela não é a da saída e a linha dele era a única mensagem.</summary>
    private static async Task EncerrarSeVaziaAsync(
        this IConversaRepository conversas, Mensagem eco, Guid conversaDoEcoId, Guid conversaDaSaidaId, DateTime agora,
        ICollection<Guid>? encerradas, CancellationToken ct)
    {
        if (conversaDoEcoId == conversaDaSaidaId) return;
        var origem = await conversas.ObterPorIdComLockAsync(eco.EmpresaId, conversaDoEcoId, ct);
        if (origem is null || !origem.EstaAberta) return;
        if (await conversas.ExisteOutraMensagemAsync(eco.EmpresaId, conversaDoEcoId, eco.Id, ct)) return;
        origem.Encerrar(agora);
        encerradas?.Add(conversaDoEcoId);
    }
}
