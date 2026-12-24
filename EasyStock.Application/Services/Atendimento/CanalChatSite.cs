using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Canal do chat do site (S36). Não há provedor externo: a mensagem de saída gravada pelo use case é o
/// que o visitante recebe, lida do banco pelo stream da sessão. O adaptador só devolve um id externo,
/// e é esse id que separa o que foi enviado ao visitante das notas internas do sistema (sem id).
/// </summary>
public sealed class CanalChatSite : ICanalMensageria, ICanalComAudio
{
    public const string PrefixoIdExterno = "chatsite:";

    public CanalConversa Canal => CanalConversa.ChatSite;

    public Task<string> EnviarTextoAsync(string contatoIdExterno, string texto, CancellationToken ct = default) =>
        Task.FromResult(PrefixoIdExterno + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// #1448: como o texto, a foto é a mensagem gravada; o visitante busca o arquivo pela sessão
    /// (<c>GET api/public/chat/{slug}/mensagens/{id}/midia</c>). Quem segura o envio hoje é
    /// <see cref="Domain.ValueObjects.CapacidadesCanal"/> (<c>AceitaImagem</c> desligado até o widget do
    /// site desenhar imagem).
    /// </summary>
    public Task<string> EnviarImagemAsync(string contatoIdExterno, string urlPublica, string? legenda = null, CancellationToken ct = default) =>
        Task.FromResult(PrefixoIdExterno + Guid.NewGuid().ToString("N"));

    /// <summary>#4076: como a foto, o áudio é a mensagem gravada; o visitante toca o arquivo pela sessão.</summary>
    public Task<string> EnviarAudioAsync(string contatoIdExterno, string urlPublica, bool notaDeVoz, CancellationToken ct = default) =>
        Task.FromResult(PrefixoIdExterno + Guid.NewGuid().ToString("N"));

    public Task<string> EnviarBotoesAsync(
        string contatoIdExterno, string corpo, IReadOnlyList<(string Id, string Titulo)> botoes, CancellationToken ct = default) =>
        throw new NotSupportedException("O chat do site só aceita texto e áudio.");

    public Task<string> EnviarModeloAsync(
        string contatoIdExterno, string nome, string idioma, IReadOnlyList<string> parametros, CancellationToken ct = default) =>
        throw new NotSupportedException("O chat do site não tem modelo: não há janela.");

    /// <summary>Leitura é do próprio console; nada a avisar a um provedor.</summary>
    public Task MarcarComoLidaAsync(string idMensagemExterna, CancellationToken ct = default) => Task.CompletedTask;
}
