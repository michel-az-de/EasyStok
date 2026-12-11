using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3721: o texto do cliente desde a última fala da equipe ou do Assistente, que a guarda lê para saber se o pedido é de
/// evento. Áudio entra pela transcrição; áudio sem transcrição (marcador entre colchetes) não entra.
/// </summary>
public static class PedidoDoCliente
{
    /// <param name="historico">Mensagens em ordem cronológica.</param>
    /// <returns>Texto das mensagens do cliente juntas, ou <c>null</c> quando o cliente não falou desde a última fala da equipe.</returns>
    public static string? Montar(IEnumerable<Mensagem> historico)
    {
        var partes = new List<string>();
        foreach (var mensagem in historico)
        {
            if (mensagem.Autor != AutorMensagem.Cliente)
            {
                if (mensagem.Status != StatusMensagem.Falhou) partes.Clear();
                continue;
            }
            var texto = string.IsNullOrWhiteSpace(mensagem.Transcricao) ? mensagem.Texto : mensagem.Transcricao;
            if (string.IsNullOrWhiteSpace(texto) || texto.TrimStart().StartsWith('[')) continue;
            partes.Add(texto.Trim());
        }
        return partes.Count == 0 ? null : string.Join(" ", partes);
    }
}
