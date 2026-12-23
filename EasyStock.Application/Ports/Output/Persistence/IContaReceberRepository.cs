using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.Ports.Output.Persistence;

public interface IContaReceberRepository
{
    Task AddAsync(ContaReceber conta, CancellationToken ct = default);
    Task UpdateAsync(ContaReceber conta, CancellationToken ct = default);

    Task<ContaReceber?> GetByIdAsync(Guid empresaId, Guid id, CancellationToken ct = default);
    Task<ContaReceber?> GetByIdWithDetailsAsync(Guid empresaId, Guid id, CancellationToken ct = default);

    Task<ContaReceber?> GetByOrigemAsync(Guid empresaId, OrigemContaFinanceira origem, Guid origemRefId, CancellationToken ct = default);
    /// <summary>
    /// #3802: quanto a conta gerada do pedido (Origem Pedido, OrigemRefId = pedido) ja recebeu por baixa propria: a soma
    /// do <c>ValorPago</c> das parcelas nao canceladas, so pagamento confirmado (estorno ja sai). Leitura sem rastreio, so da empresa.
    /// </summary>
    Task<decimal> RecebidoDaContaDoPedidoAsync(Guid empresaId, Guid pedidoId, CancellationToken ct = default);

    /// <summary>#3802: o mesmo recebido para uma pagina de pedidos, uma consulta so (pedido sem conta fica fora do dicionario).</summary>
    Task<Dictionary<Guid, decimal>> RecebidoDasContasDosPedidosAsync(Guid empresaId, IReadOnlyCollection<Guid> pedidoIds, CancellationToken ct = default);

    Task<ContaReceber?> GetByDocumentoReferenciaAsync(Guid empresaId, string documentoReferencia, CancellationToken ct = default);

    Task<(IReadOnlyList<ContaReceber> Itens, int Total)> ListarAsync(
        Guid empresaId,
        StatusContaFinanceira? status = null,
        Guid? clienteId = null,
        Guid? categoriaId = null,
        Guid? centroCustoId = null,
        DateTime? vencimentoDe = null,
        DateTime? vencimentoAte = null,
        string? busca = null,
        int page = 1,
        int pageSize = 20,
        string? sort = "datavencimento",
        string? order = "asc",
        CancellationToken ct = default);

    Task<ParcelaReceber?> GetParcelaAsync(Guid empresaId, Guid parcelaId, CancellationToken ct = default);
    Task<ParcelaReceber?> GetParcelaWithContaAsync(Guid empresaId, Guid parcelaId, CancellationToken ct = default);

    /// <summary>
    /// Relê do banco a conta, as parcelas e os pagamentos já carregados. Chamar atrás da trava do caixa, dentro da
    /// transação: quem esperou a trava enxerga o recebimento que o outro clique gravou, igual ao lado Pagar (#3759).
    /// </summary>
    Task RecarregarContaAsync(ContaReceber conta, CancellationToken ct = default);

    /// <summary>Webhook usa essa busca cross-tenant via UNIQUE em <c>EfiTxid</c>.</summary>
    Task<ParcelaReceber?> GetParcelaByEfiTxidAsync(string txid, CancellationToken ct = default);

    Task AddEventoAsync(ContaFinanceiraEvento evento, CancellationToken ct = default);

    /// <summary>
    /// Diz se a conta tem um evento do tipo cuja descricao contem <paramref name="trecho"/> gravado depois do ultimo evento do
    /// mesmo tipo com a descricao exata <paramref name="marcoDescricao"/> (ou em qualquer data, se nao ha marco). #3834/#3881:
    /// o aviso de valor a mais nao se repete para o mesmo excedente, mas um excedente novo, depois da devolucao, avisa de novo.
    /// </summary>
    Task<bool> ExisteEventoAposMarcoAsync(Guid empresaId, Guid contaId, TipoEventoContaFinanceira tipo, string trecho,
        string marcoDescricao, CancellationToken ct = default);
    Task AddAlteracaoAsync(ContaReceberAlteracao alteracao, CancellationToken ct = default);

    Task<IReadOnlyList<ParcelaReceber>> ListarParcelasParaJobVencimentoAsync(
        DateTime hojeUtc, CancellationToken ct = default);

    /// <summary>Lista parcelas com Pix ativo pendente de reconciliacao.</summary>
    Task<IReadOnlyList<ParcelaReceber>> ListarParcelasComPixAtivoAsync(
        DateTime hojeUtc, CancellationToken ct = default);

    Task<IReadOnlyDictionary<StatusContaFinanceira, decimal>> SomarPorStatusAsync(
        Guid empresaId, DateTime de, DateTime ate, CancellationToken ct = default);
}
