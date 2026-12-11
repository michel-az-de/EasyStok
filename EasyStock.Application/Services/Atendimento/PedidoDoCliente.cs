using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3721: o pedido que a guarda lê são as entradas do cliente das últimas 24 h (no máximo as 10 mais recentes). Evento
/// dito antes de uma fala do Assistente continua valendo: "me passa a data" não zera o pedido. Apagadas, áudio sem
/// transcrição e mensagens de sistema não entram.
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

        var partes = mensagens
            .Where(m => m.Autor == AutorMensagem.Cliente && m.ApagadaEm is null && m.EnviadaEm >= corte)
            .Where(m => m.TipoConteudo != TipoConteudoMensagem.Audio || !string.IsNullOrWhiteSpace(m.Transcricao))
            .Select(GeracaoAgenteAtendimento.TextoDoCliente)
            .Where(texto => !string.IsNullOrWhiteSpace(texto))
            .TakeLast(MaximoDeEntradas)
            .ToList();
        return partes.Count == 0 ? null : string.Join(" ", partes.Select(texto => texto.Trim()));
    }
}
