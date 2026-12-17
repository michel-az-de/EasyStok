using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3778: o canal devolve o eco do próprio envio pelo webhook, e ele pode chegar antes de a saída ser gravada. Chamar já sob a
/// trava da conversa, dentro da transação: a linha do eco recebe os dados do console em vez de o índice único recusar a saída.
/// </summary>
public static class SaidaComEcoDoCelular
{
    /// <returns>A mensagem que fica no histórico: a do eco, se ele chegou antes, ou a própria saída.</returns>
    public static async Task<Mensagem> AdicionarAsync(this IConversaRepository conversas, Mensagem saida, CancellationToken ct)
    {
        if (saida.ExternoId is { } externoId
            && await conversas.ObterMensagemPorExternoIdAsync(saida.EmpresaId, externoId, ct) is { } eco)
        {
            eco.CompletarComEnvioDoConsole(saida);
            return eco;
        }

        await conversas.AddMensagemAsync(saida, ct);
        return saida;
    }

    /// <summary>
    /// #3815: grava as saídas de um envio já feito. A transação trava a conversa depois do envio, nunca durante (ordem das
    /// travas: contato, conversa, mensagem), e cada saída completa a linha do eco que já chegou. <paramref name="antesDoCommit"/>
    /// leva o que precisa ir no mesmo commit (a marca de "já enviado", por exemplo). Chamar fora de transação aberta.
    /// </summary>
    public static Task GravarSaidasAposEnvioAsync(
        this IUnitOfWork unitOfWork, IConversaRepository conversas, Conversa conversa, IReadOnlyList<Mensagem> saidas, DateTime agora,
        CancellationToken ct, Func<CancellationToken, Task>? antesDoCommit = null) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var travada = await conversas.ObterPorIdComLockAsync(conversa.EmpresaId, conversa.Id, token) ?? conversa;
            foreach (var saida in saidas) await conversas.AdicionarAsync(saida, token);
            // Encerrada no meio do envio: a mensagem entra no histórico e a conversa continua encerrada (#1792).
            if (travada.EstaAberta) travada.RegistrarSaida(agora);
            if (antesDoCommit is not null) await antesDoCommit(token);
            await unitOfWork.CommitAsync();
            return true;
        }, ct);

    /// <summary>
    /// #3815: a linha da saída já existe (modelo, reenvio) e acaba de receber o <see cref="Mensagem.ExternoId"/>. Se o eco chegou
    /// antes, a linha dele sai e a da saída leva o status de entrega, para o índice único <c>(EmpresaId, ExternoId)</c> aceitar o id.
    /// Chamar sob a transação, depois do envio, com o id já posto na saída. <paramref name="conversaDoEcoId"/> é a conversa onde o
    /// webhook grava o eco (a aberta do contato, que no reenvio pode não ser a da mensagem): é ela que se trava, para o webhook e
    /// esta união se serializarem. O contato também se trava, antes da conversa: sem conversa aberta, o webhook abre uma nova para o eco sob a trava do
    /// contato. A trava da mensagem vem antes, por desenho (#1786): nestes dois caminhos a ordem é mensagem, contato, conversa.
    /// </summary>
    public static async Task UnirComEcoAsync(
        this IConversaRepository conversas, Mensagem saida, string contato, Guid conversaDoEcoId, CancellationToken ct)
    {
        if (saida.ExternoId is not { } externoId) return;
        await conversas.TravarContatoAsync(saida.EmpresaId, contato, ct);
        await conversas.ObterPorIdComLockAsync(saida.EmpresaId, conversaDoEcoId, ct);
        if (await conversas.ObterMensagemPorExternoIdAsync(saida.EmpresaId, externoId, ct) is { } eco && eco.Id != saida.Id)
        {
            saida.AdotarStatusDoEco(eco);
            await conversas.RemoverMensagemAsync(eco, ct);
        }
    }
}
