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
}
