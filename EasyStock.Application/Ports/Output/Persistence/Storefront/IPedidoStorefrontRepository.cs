namespace EasyStock.Application.Ports.Output.Persistence.Storefront;

/// <summary>
/// Repo especializado para operações de Pedido no contexto Storefront (ADR-0014).
/// Diferente do <see cref="IPedidoRepository"/> (ERP, escopo por empresaId), este
/// não filtra por tenant — necessário para o background service que varre todos os
/// pedidos <c>AguardandoPagamento</c> expirados.
/// </summary>
public interface IPedidoStorefrontRepository
{
    Task<Pedido?> GetByIdAsync(Guid pedidoId, CancellationToken ct = default);

    /// <summary>
    /// Igual ao <see cref="GetByIdAsync"/> mas com <c>Include(p =&gt; p.Itens)</c>,
    /// <c>Pagamentos</c> e <c>Eventos</c>. Usado pelo caminho guest (#684) que
    /// precisa mostrar a sacola completa no acompanhamento sem login. Sem
    /// filtro por cliente — caller (controller) ja validou posse via token
    /// assinado.
    /// </summary>
    Task<Pedido?> GetByIdComItensAsync(Guid pedidoId, CancellationToken ct = default);

    /// <summary>
    /// Carrega o pedido com <c>SELECT FOR UPDATE</c> (lock pessimista — ADR-0014).
    /// DEVE ser chamado dentro de <see cref="IUnitOfWork.ExecuteInTransactionAsync"/>:
    /// fora de transação explícita o lock é descartado e a corrida fica aberta.
    ///
    /// <para>
    /// Garante que dois agentes Baba não aprovem/recusem o mesmo pedido
    /// simultaneamente. O segundo aguarda commit/rollback do primeiro antes
    /// de ler o registro — o use case então detecta o status novo e devolve 409.
    /// </para>
    /// <para>
    /// #1265-9: a empresa vai no <c>WHERE</c>: pedido de outra empresa não é travado nem lido. Não há sobrecarga só pelo
    /// id: todo chamador trava pela empresa.
    /// </para>
    /// </summary>
    Task<Pedido?> GetForUpdateAsync(Guid empresaId, Guid pedidoId, CancellationToken ct = default);

    Task AddAsync(Pedido pedido, CancellationToken ct = default);

    Task UpdateAsync(Pedido pedido, CancellationToken ct = default);

    Task AddItemAsync(PedidoItem item, CancellationToken ct = default);

    /// <summary>
    /// Adiciona um <see cref="PedidoEvento"/> de audit trail (status_changed,
    /// aprovado_storefront, recusado_storefront, etc.) na MESMA transação ativa.
    /// </summary>
    Task AddEventoAsync(PedidoEvento evento, CancellationToken ct = default);

    /// <summary>
    /// Retorna pedidos do checkout com status <c>aguardando_pagamento</c> ou <c>rascunho</c> (#1623-a), sem cobrança, E
    /// <c>criado_em &lt; criadoAntesDe</c> (pedidos abandonados).
    /// Limite <paramref name="maxBatch"/> evita processar lote gigante num único sweep.
    /// </summary>
    Task<IReadOnlyList<Pedido>> GetAbandonadosNoCheckoutAsync(
        DateTime criadoAntesDe,
        int maxBatch = 50,
        CancellationToken ct = default);

    /// <summary>
    /// Lista os pedidos storefront do cliente autenticado dentro do tenant
    /// (<paramref name="empresaId"/>), ordenados por <c>CriadoEm DESC</c>.
    /// Inclui <see cref="Pedido.Itens"/> via eager-load para o use case montar
    /// os DTOs sem N+1.
    ///
    /// <para>
    /// Filtros aplicados: <c>EmpresaId = @empresaId</c>, <c>ClienteId = @clienteId</c>,
    /// <c>Origem = "storefront"</c>, <c>Status != "rascunho"</c>
    /// (pedido em rascunho ainda não é visível pro cliente).
    /// </para>
    ///
    /// <para>
    /// <strong>Limit:</strong> caller responsável pelo clamp prévio (ver
    /// <c>ListarPedidosClienteUseCase</c> que aplica clamp [1, 50] default 20).
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Pedido>> ListarPorClienteAsync(
        Guid empresaId,
        Guid clienteId,
        int limit,
        CancellationToken ct = default);

    /// <summary>
    /// Carrega UM pedido storefront do cliente autenticado, com <see cref="Pedido.Itens"/>
    /// eager-loaded. Mesmo filtro de posse do <see cref="ListarPorClienteAsync"/>:
    /// <c>Id = @pedidoId</c>, <c>EmpresaId = @empresaId</c>, <c>ClienteId = @clienteId</c>,
    /// <c>Origem = "storefront"</c>, <c>Status != "rascunho"</c>.
    ///
    /// <para>
    /// Retorna <c>null</c> se o pedido não existe OU não pertence ao cliente — o controller
    /// devolve 404 nos dois casos (anti-enumeração: não revela pedido de outro cliente).
    /// </para>
    /// </summary>
    Task<Pedido?> ObterDoClienteAsync(
        Guid empresaId,
        Guid clienteId,
        Guid pedidoId,
        CancellationToken ct = default);

    /// <summary>
    /// #3545: a loja tem pedido não cancelado com <paramref name="chave"/> no desconto de primeiro pedido? A empresa vai no
    /// <c>WHERE</c>; o tenant da loja precisa estar na conexão (RLS).
    /// </summary>
    Task<bool> ExisteDescontoPrimeiroPedidoAsync(Guid empresaId, string chave, CancellationToken ct = default);

    /// <summary>
    /// Varredura do <c>PedidoAtrasoJob</c> (S21), cross-tenant: pedidos <c>aguardando</c> com
    /// <c>InicioPrevistoEm &lt; agora</c> e atraso ainda não notificado, mais antigos primeiro. Devolve só
    /// ids para o chamador ligar o tenant antes de tocar no pedido.
    /// </summary>
    Task<IReadOnlyList<PedidoAtrasoCandidato>> ListarAtrasoNaoNotificadoAsync(
        DateTime agoraUtc,
        int maximo,
        CancellationToken ct = default);
}

/// <summary>Pedido que passou do início previsto sem notificação de atraso (S21).</summary>
public sealed record PedidoAtrasoCandidato(Guid PedidoId, Guid EmpresaId);
