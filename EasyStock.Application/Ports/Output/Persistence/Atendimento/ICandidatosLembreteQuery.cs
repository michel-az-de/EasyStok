using EasyStock.Domain.Entities.Storefront;

namespace EasyStock.Application.Ports.Output.Persistence.Atendimento;

/// <summary>Pedido parado em <c>AguardandoPagamento</c> (S43).</summary>
public sealed record PedidoSemBaixa(Guid EmpresaId, Guid PedidoId, string? ClienteNome, Guid? ConversaId);

/// <param name="PreparoIniciado">
/// O pedido já está em preparo, pronto ou a caminho (#1550): o marco de início previsto deixou de valer.
/// </param>
public sealed record PedidoAgendadoLembrete(
    Guid EmpresaId, Guid PedidoId, string? ClienteNome, DateTime EntregaEm, DateTime? InicioPrevistoEm,
    Guid? ConversaId, ExpedienteLoja? Expediente, bool PreparoIniciado = false);

/// <summary>
/// Conversa assumida, ou automática esperando há menos de uma semana (#1622-4: o turno do agente roda em memória e
/// se perde num deploy), cuja última mensagem que conta (nota interna do sistema não conta) é do cliente (S43). <see cref="MensagemEntradaId"/> é a referência do lembrete: se o cliente escrever de
/// novo depois de respondido, é outro fato e outro lembrete.
/// <see cref="EntradaEm"/> é quando o cliente falou; <see cref="SlaRespostaMinutos"/> é o prazo da loja
/// (<c>ConfiguracaoAtendimento</c>, #1427), nulo quando a loja ainda não gravou configuração.
/// </summary>
public sealed record ConversaSemResposta(
    Guid EmpresaId, Guid ConversaId, Guid MensagemEntradaId, string? ContatoNome, Guid? AssumidaPorUsuarioId,
    DateTime? EntradaEm = null, int? SlaRespostaMinutos = null, ExpedienteLoja? Expediente = null);

/// <summary>Lembrete automático preso a uma conversa e o instante em que nasceu (#3683).</summary>
public sealed record LembreteDeConversa(Guid EmpresaId, Guid LembreteId, Guid ConversaId, DateTime CriadoEm, DateTime VenceEm, DateTime? AvisadoEm);

/// <summary>
/// Consultas cross-tenant que alimentam o avaliador de lembretes (S43). Rodam com bypass de RLS
/// ligado pelo host. Trazem tudo o que atende à condição, sem página: a resolução sozinha do
/// avaliador depende de a lista estar completa.
/// </summary>
public interface ICandidatosLembreteQuery
{
    Task<IReadOnlyList<PedidoAgendadoLembrete>> ListarPedidosAgendadosAsync(CancellationToken ct = default);

    /// <summary>Pedidos em <c>AguardandoPagamento</c> sem alteração desde <paramref name="paradoDesdeAntesDe"/>.</summary>
    Task<IReadOnlyList<PedidoSemBaixa>> ListarPedidosSemBaixaAsync(DateTime paradoDesdeAntesDe, CancellationToken ct = default);

    /// <summary>
    /// Conversas abertas (assumidas, ou automáticas da última semana) com o cliente esperando desde antes de
    /// <paramref name="entradaAntesDe"/>, com o
    /// SLA de cada loja. O corte fino por loja é do avaliador.
    /// </summary>
    Task<IReadOnlyList<ConversaSemResposta>> ListarConversasSemRespostaAsync(DateTime entradaAntesDe, CancellationToken ct = default);

    /// <summary>
    /// #3683: dos lembretes dados, os que a equipe já retomou: a conversa foi encerrada depois de o lembrete vencer e ser avisado à equipe (ou não existe mais na empresa) ou
    /// tem mensagem de saída de dona ou atendente enviada depois do <see cref="LembreteDeConversa.CriadoEm"/>. Fala do
    /// Assistente, mensagem automática, envio que falhou ou ainda pendente, mensagem programada ou apagada e encerramento anterior ao vencimento (o Assistente encerra de madrugada) não contam. Devolve os <see cref="LembreteDeConversa.LembreteId"/>.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> ListarLembretesRetomadosAsync(
        IReadOnlyCollection<LembreteDeConversa> lembretes, CancellationToken ct = default);
}
