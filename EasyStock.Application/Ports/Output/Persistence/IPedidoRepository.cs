namespace EasyStock.Application.Ports.Output.Persistence
{
    public interface IPedidoRepository
    {
        // ── Pedido raiz ───────────────────────────────────────────
        Task<Pedido?> GetByIdAsync(Guid empresaId, Guid id);

        /// <summary>
        /// Vários pedidos da empresa em uma consulta (#1564), sem itens nem pagamentos. Somente leitura.
        /// Id que não existe ou é de outra empresa não vem na lista.
        /// </summary>
        Task<IReadOnlyList<Pedido>> ListarPorIdsAsync(Guid empresaId, IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

        /// <summary>Carrega pedido com itens, eventos e pagamentos — pra tela de detalhe.</summary>
        Task<Pedido?> GetByIdWithDetailsAsync(Guid empresaId, Guid id);

        Task<Pedido?> FindByMobileOrderIdAsync(Guid empresaId, string mobileOrderId);

        Task<(IEnumerable<Pedido> items, int total)> GetByEmpresaAsync(
            Guid empresaId,
            int page,
            int pageSize,
            string? status = null,
            Guid? clienteId = null,
            DateTime? desde = null,
            DateTime? ate = null,
            string? search = null,
            string? sort = "criadoem",
            string? order = "desc",
            DateTime? entregaDesde = null,
            DateTime? entregaAte = null);

        Task AddAsync(Pedido pedido);
        Task UpdateAsync(Pedido pedido);

        // ── Sub-recursos (1:N) ────────────────────────────────────
        // Remocao de item/pagamento e feita via grafo rastreado (pedido.Itens.Remove /
        // pedido.Pagamentos.Remove) nos use cases, para o DELETE participar do mesmo
        // SaveChanges do recalculo/evento (#768). Nao ha Remove*Async no port.
        Task AddItemAsync(PedidoItem item);
        Task AddEventoAsync(PedidoEvento evento);
        Task<IEnumerable<PedidoEvento>> GetEventosAsync(Guid pedidoId, int max = 200);
        Task TravarAsync(Guid empresaId, Guid pedidoId, CancellationToken ct = default);
        Task AddPagamentoAsync(PedidoPagamento pagamento);
        Task<IReadOnlyList<PedidoEstornoManual>> ListarEstornosManuaisAsync(Guid empresaId, Guid pedidoId, CancellationToken ct = default);
        Task AdicionarEstornoManualAsync(PedidoEstornoManual estorno);
        Task<bool> TemEstornoOnlineAsync(Guid empresaId, Guid pagamentoId, CancellationToken ct = default);
        Task<bool> ExisteEventoAsync(Guid empresaId, Guid pedidoId, string tipo, CancellationToken ct = default);
        Task<bool> ExisteEventoComOrigemAsync(Guid empresaId, Guid pedidoId, string tipo, string origem, CancellationToken ct = default);

        /// <summary>
        /// Verifica se existe pedido aberto (status aguardando/preparando/pronto)
        /// referenciando o produto. Usado pra bloquear inativação que orfanaria
        /// itens em produção/preparação.
        /// </summary>
        Task<bool> ExistemPedidosAbertosComProdutoAsync(Guid empresaId, Guid produtoId);

        /// <summary>
        /// M2.5 (#1502): porções dos pedidos agendados antes de <paramref name="antesDeUtc"/> que ainda vão
        /// consumir estoque (<see cref="PedidoStateMachine.DemandaAConsumir"/>), somadas por prato.
        /// </summary>
        Task<IReadOnlyList<DemandaDePedido>> GetDemandaAgendadaAsync(Guid empresaId, DateTime antesDeUtc, CancellationToken ct = default);

        /// <summary>
        /// #3892: os pedidos do celular (<c>Order</c>) ligados ao pedido, rastreados: pelo <c>ErpPedidoId</c> ou pelo
        /// <paramref name="mobileOrderId"/> do pedido, ou o eco ainda sem vínculo, cujo id é o do próprio pedido (#3895). Só da empresa.
        /// </summary>
        Task<IReadOnlyList<Domain.Entities.Mobile.Order>> GetOrdersDoCelularAsync(Guid empresaId, Guid pedidoId, string? mobileOrderId, CancellationToken ct = default);

        /// <summary>#3746: o que o deck mostra da fila de pedidos, só agregados e sem dado de cliente.</summary>
        Task<PulsoDePedidos> ObterPulsoAsync(Guid empresaId, DateTime agoraUtc, CancellationToken ct = default);
    }

    /// <summary>Porções pedidas de um prato (pelo item do cardápio e/ou pelo produto do estoque).</summary>
    public sealed record DemandaDePedido(Guid? CardapioItemId, Guid? ProdutoId, decimal Quantidade);

    /// <summary>#3746: menor hora marcada futura entre os pedidos abertos já aceitos (nulo se não há) e quantos desses pedidos já aceitos estão atrasados (pré-operacional não conta).</summary>
    public sealed record PulsoDePedidos(DateTime? ProximoAgendadoEm, int Atrasados);
}
