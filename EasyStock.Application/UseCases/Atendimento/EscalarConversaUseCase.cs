using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Notifications;

namespace EasyStock.Application.UseCases.Atendimento;

/// <summary>
/// Escalada para a dona (S07, US-013): <see cref="Conversa.Escalar"/> (o agente cala, RN-04, e o motivo
/// fica na conversa para o resumo da inbox, #1238),
/// <c>Mensagem(Sistema, motivo)</c> interna (sem <c>wamid</c>, nunca enviada ao cliente), evento
/// <see cref="TipoEventoNotificacao.ConversaEscalada"/> e SSE <c>conversa.escalada</c>.
///
/// <para>
/// O evento vai para o outbox na mesma unidade de trabalho de quem chama (ADR-0030): não há commit
/// aqui. Sem usuário alvo no payload, o Push sai para todas as <c>WebPushSubscription</c> ativas da
/// empresa (destinatário <c>empresa:{id}</c>, resolvido pelo <c>WebPushCanal</c>): a dona é avisada
/// em todos os dispositivos.
/// </para>
///
/// <para>
/// O SSE é dica para o console recarregar a conversa; hoje é no-op (S18). Sai antes do commit do
/// chamador: quando S18 ligar o broker, o console relê o estado, então um aviso adiantado é inofensivo.
/// </para>
/// </summary>
public sealed class EscalarConversaUseCase(
    IConversaRepository conversaRepository,
    INotificadorService notificador,
    IOperacaoEventPublisher eventPublisher,
    IContatoDaEquipeAvisada? equipe = null,
    ITurnoAgenteRepository? turnos = null,
    IEventoNotificacaoRepository? eventos = null) : IEscaladorConversa
{
    public const string PrefixoMotivo = "escalado para a dona: ";
    public const string EventoSse = "conversa.escalada";

    /// <summary>S24: motivo interno da escalada de cliente bloqueado (nunca vai ao cliente).</summary>
    public static string MotivoClienteBloqueado(EasyStock.Domain.Entities.Cliente cliente) =>
        string.IsNullOrWhiteSpace(cliente.MotivoBloqueio)
            ? "cliente bloqueado"
            : $"cliente bloqueado: {cliente.MotivoBloqueio}";

    /// <summary>#2249: motivo interno da conversa de quem foi encaminhado à responsável (nunca vai ao contato).</summary>
    public static string MotivoContatoPausado(EasyStock.Domain.Entities.Cliente cliente) =>
        (string.IsNullOrWhiteSpace(cliente.MotivoPausaAtendimento)
            ? "contato encaminhado à responsável"
            : $"contato encaminhado à responsável ({cliente.MotivoPausaAtendimento})")
        + "; o robô volta quando a equipe devolver a conversa";

    /// <summary>#3682: a janela fixa do aviso repetido (conversa e categoria): o mesmo aviso sai uma vez a cada 10 minutos.</summary>
    public static readonly TimeSpan JanelaDoAviso = TimeSpan.FromMinutes(10);
    public const string PrefixoAviso = "aviso à equipe: ";

    // Scoped: uma instância por turno, então vale como memória da unidade de trabalho.
    private readonly HashSet<string> _chavesEnfileiradas = new(StringComparer.Ordinal);

    public async Task EscalarAsync(Guid empresaId, Conversa conversa, string motivo, DateTime agora, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(conversa);
        if (!conversa.EstaAberta) return;

        var motivoLimpo = Limpar(motivo);
        conversa.Escalar(agora, motivoLimpo);
        await NotificarAsync(empresaId, conversa, PrefixoMotivo, motivoLimpo, agora, chave: null, ct);
    }

    public async Task AvisarAsync(
        Guid empresaId, Conversa conversa, string motivo, DateTime agora, CancellationToken ct = default, string? categoria = null)
    {
        ArgumentNullException.ThrowIfNull(conversa);
        if (!conversa.EstaAberta) return;

        var motivoLimpo = Limpar(motivo);
        var chave = ChaveDoAviso(conversa.Id, categoria ?? motivoLimpo, agora);
        // A mesma conversa e categoria na mesma janela: um aviso só, no Push e no WhatsApp da equipe.
        // O evento só estagiado não aparece na consulta: a chave já enfileirada nesta unidade de trabalho também vale.
        if (_chavesEnfileiradas.Contains(chave)) return;
        if (eventos is not null && await eventos.ExisteCorrelacaoAsync(empresaId, chave, ct)) return;
        _chavesEnfileiradas.Add(chave);


        await NotificarAsync(empresaId, conversa, PrefixoAviso, motivoLimpo, agora, chave, ct);
    }

    public async Task AvisarOuPararAsync(
        Guid empresaId, Conversa conversa, string motivo, DateTime agora, CancellationToken ct = default, string? categoria = null)
    {
        ArgumentNullException.ThrowIfNull(conversa);
        // O turno corrente ainda não foi gravado: o primeiro da lista é o anterior (Escalou ou Erro, a falha do modelo). Sem o repositório, só avisa.
        var anterior = turnos is null ? null
            : (await turnos.ListarAsync(empresaId, new FiltroTurnosAgente(conversa.Id, null, 1, 1), ct)).Itens.FirstOrDefault();
        if (anterior?.Desfecho is DesfechoTurnoAgente.Escalou or DesfechoTurnoAgente.Erro)
            await EscalarAsync(empresaId, conversa, motivo, agora, ct);
        else
            await AvisarAsync(empresaId, conversa, motivo, agora, ct, categoria);
    }

    private static string Limpar(string motivo) => string.IsNullOrWhiteSpace(motivo) ? "sem motivo informado" : motivo.Trim();

    private static string ChaveDoAviso(Guid conversaId, string categoria, DateTime agora) =>
        $"av:{conversaId:N}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(categoria)))[..8]}:{agora.Ticks / JanelaDoAviso.Ticks}";

    /// <summary>Nota interna, Push, WhatsApp da equipe e SSE: o que a escalada e o aviso têm em comum. A situação da conversa é de quem chama.</summary>
    private async Task NotificarAsync(
        Guid empresaId, Conversa conversa, string prefixo, string motivoLimpo, DateTime agora, string? chave, CancellationToken ct)
    {
        var texto = prefixo + motivoLimpo;
        if (texto.Length > Mensagem.TextoTamanhoMaximo) texto = texto[..Mensagem.TextoTamanhoMaximo];

        await conversaRepository.AddMensagemAsync(
            Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Sistema, agora, TipoConteudoMensagem.Texto, texto),
            ct);

        var cliente = conversa.ContatoNome ?? conversa.ContatoIdExterno;
        var payload = JsonSerializer.Serialize(new
        {
            conversaId = conversa.Id.ToString(),
            cliente,
            motivo = motivoLimpo,
            // #1807: o Push mostra só o primeiro nome (nunca o telefone nem o motivo) com a tag do console.
            nome = NomesDeContato.PrimeiroNome(conversa.ContatoNome, AvisoEquipeNoAparelho.NomeSemContato),
            tag = AvisoEquipeNoAparelho.Tag(AvisoEquipeNoAparelho.TagPassouParaVoce, conversa.Id),
        });
        await notificador.EnfileirarEventoAsync(TipoEventoNotificacao.ConversaEscalada, empresaId, payload, conversa.Id, ct, chave);
        // #2211: o WhatsApp da equipe inscrita. A conversa da própria pessoa avisada não gera aviso (laço).
        if (equipe is null || !await equipe.EhInscritoAsync(empresaId, conversa.ContatoIdExterno, ct))
            await new PublicadorAvisoEquipe(notificador).AtencaoNoAtendimentoAsync(
                empresaId, conversa.Id, cliente, motivoLimpo, ct, chave is null ? null : chave + ":eq");

        await eventPublisher.PublicarAsync(EventoSse, empresaId,
            new { conversaId = conversa.Id, cliente, motivo = motivoLimpo }, ct);
    }
}
