using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3721: o pedido que a guarda lê são as entradas do cliente desde a última fala humana da empresa ou a última
/// escalada/devolução da conversa, nas últimas 24 h e no máximo as 10 mais recentes. Falas do Assistente não zeram:
/// "me passa a data" não apaga o evento dito antes. Apagadas, áudio sem transcrição e mensagens de sistema não entram.
/// </summary>
public static class PedidoDoCliente
{
    private static readonly TimeSpan Janela = TimeSpan.FromHours(24);
    private const int MaximoDeEntradas = 10;

    /// <param name="historico">Mensagens em ordem cronológica.</param>
    /// <returns>Texto das entradas do cliente juntas, ou <c>null</c> quando não há nenhuma no período.</returns>
    public static string? Montar(IEnumerable<Mensagem> historico)
    {
        var mensagens = historico.ToList();
        if (mensagens.Count == 0) return null;
        var corte = mensagens.Max(m => m.EnviadaEm) - Janela;
        var desde = mensagens.FindLastIndex(EhFronteira) + 1;

        var partes = mensagens.Skip(desde)
            .Where(m => m.Autor == AutorMensagem.Cliente && m.ApagadaEm is null && m.EnviadaEm >= corte)
            .Where(m => m.TipoConteudo != TipoConteudoMensagem.Audio || !string.IsNullOrWhiteSpace(m.Transcricao))
            .Select(GeracaoAgenteAtendimento.TextoDoCliente)
            .Where(texto => !string.IsNullOrWhiteSpace(texto))
            .TakeLast(MaximoDeEntradas)
            .ToList();
        return partes.Count == 0 ? null : string.Join(" ", partes.Select(texto => texto.Trim()));
    }

    /// <summary>Fala humana da empresa, escalada à dona ou devolução ao robô: o pedido anterior já foi respondido.</summary>
    private static bool EhFronteira(Mensagem m) =>
        m.Autor.EhHumanoDaEmpresa()
        || (m.Autor == AutorMensagem.Sistema && m.Texto is { } texto
            && (texto.StartsWith(EscalarConversaUseCase.PrefixoMotivo, StringComparison.Ordinal)
                || texto.StartsWith(GerenciarConversaAtendimentoUseCase.PrefixoLiberacao, StringComparison.Ordinal)));
}
