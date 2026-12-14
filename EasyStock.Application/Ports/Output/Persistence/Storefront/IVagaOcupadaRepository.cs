using EasyStock.Domain.Entities.Storefront;

namespace EasyStock.Application.Ports.Output.Persistence.Storefront;

/// <summary>
/// Repo de <see cref="VagaOcupada"/>. <see cref="OcuparAsync"/> faz INSERT atômico
/// condicionado a COUNT(*) &lt; capacidade da janela (ADR-0014 §Solução 1) — lança
/// <see cref="EasyStock.Domain.Exceptions.Storefront.JanelaSemVagasException"/> se 0 rows.
/// </summary>
public interface IVagaOcupadaRepository
{
    Task<VagaOcupada?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// INSERT atômico: cria <see cref="VagaOcupada"/> se ainda houver capacidade,
    /// senão lança <see cref="EasyStock.Domain.Exceptions.Storefront.JanelaSemVagasException"/>.
    /// Retorna a entity criada.
    /// </summary>
    Task<VagaOcupada> OcuparAsync(
        Guid janelaEntregaId,
        DateOnly dataEntrega,
        Guid pedidoId,
        CancellationToken ct = default);

    // empresaId: a empresa do pedido, tirada de quem chama (pedido, janela ou comando), nunca do tenant corrente,
    // que no aparelho e nas rotinas de fundo é vazio. Vazia lança ArgumentException: falha alto em vez de achar
    // "nenhuma vaga" e deixar a janela parecer livre. Ocupar e Contar amarram pela empresa da janela.
    /// <summary>
    /// Marca como liberada (idempotente — ADR-0014 §Solução 3). No-op se não encontrar
    /// vaga ativa pro pedido. Retorna true se liberou nesta chamada.
    /// </summary>
    Task<bool> LiberarPorPedidoAsync(Guid empresaId, Guid pedidoId, string motivo, CancellationToken ct = default);

    /// <summary>
    /// Sem vaga ativa no pedido, reativa a liberada mais recente com <paramref name="motivoLiberacao"/>.
    /// Como em <see cref="LiberarPorPedidoAsync"/>, só marca: quem chama salva. Retorna true se reativou.
    /// </summary>
    Task<bool> ReativarPorPedidoAsync(Guid empresaId, Guid pedidoId, string motivoLiberacao, CancellationToken ct = default);

    /// <summary>
    /// Conta as vagas que ocupam (vagas não liberadas e de pedido que ainda não foi entregue, #2003) agrupadas por (janelaId, data) para
    /// um conjunto de janelas num período. Retorna apenas combinações com COUNT ≥ 1 —
    /// ausentes têm contagem implícita de zero. Anti-N+1: uma query para o período
    /// inteiro (TASK-EZ-AGEND-001).
    /// </summary>
    Task<IReadOnlyDictionary<(Guid JanelaId, DateOnly Data), int>> ContarPorJanelaPeriodoAsync(
        IReadOnlyList<Guid> janelaIds,
        DateOnly dataInicio,
        DateOnly dataFim,
        CancellationToken ct = default);

    /// <summary>
    /// Lookup em batch: carrega vagas (ativas OU liberadas — qualquer estado)
    /// associadas a um conjunto de PedidoIds, com a <see cref="JanelaEntrega"/>
    /// eager-loaded. Anti-N+1 para listagem de pedidos do cliente
    /// (<c>ListarPedidosClienteUseCase</c>).
    ///
    /// <para>
    /// Convenção: 1 pedido tem no máximo 1 vaga viva (UNIQUE pedido_id WHERE liberado_em IS NULL).
    /// Se o pedido foi cancelado e a vaga liberada, a tupla pode estar ausente.
    /// </para>
    /// </summary>
    Task<IReadOnlyDictionary<Guid, (VagaOcupada Vaga, JanelaEntrega Janela)>> GetByPedidoIdsAsync(
        Guid empresaId,
        IReadOnlyCollection<Guid> pedidoIds,
        CancellationToken ct = default);
}
