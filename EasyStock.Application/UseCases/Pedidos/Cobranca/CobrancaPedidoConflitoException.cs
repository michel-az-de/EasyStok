namespace EasyStock.Application.UseCases.Pedidos.Cobranca;

/// <summary>
/// Operação de cobrança recusada pelo estado do pedido (409). <see cref="Codigo"/> é o contrato de fio:
/// <c>pedido_ja_pago</c>, <c>use_estorno</c>, <c>preparo_iniciado</c>, <c>pedido_finalizado</c>,
/// <c>sem_pagamento</c>, <c>forma_na_entrega</c>, <c>forma_pix_direto</c>, <c>pendente_mudou</c>.
/// </summary>
public sealed class CobrancaPedidoConflitoException(string codigo, string mensagem, decimal? aReceber = null) : Exception(mensagem)
{
    public const string PedidoJaPago = "pedido_ja_pago";
    /// <summary>#4169: o que falta receber mudou desde que a tela de quem registra foi aberta; nada foi gravado.</summary>
    public const string PendenteMudou = "pendente_mudou";
    public const string UseEstorno = "use_estorno";
    public const string PreparoIniciado = "preparo_iniciado";
    public const string PedidoFinalizado = "pedido_finalizado";
    public const string SemPagamento = "sem_pagamento";
    public const string FormaNaEntrega = "forma_na_entrega";
    /// <summary>#2684: o pedido está combinado para o Pix na chave da loja; link do Mercado Pago só trocando a forma.</summary>
    public const string FormaPixDireto = "forma_pix_direto";
    /// <summary>#1724-5: o pedido já tem valor recebido; itens mudam pela comanda (que confere a devolução), não pelo DELETE.</summary>
    public const string ValorRecebido = "valor_recebido";
    /// <summary>Pix dinâmico do site: o pedido não está aguardando pagamento ou não tem cobrança online vigente.</summary>
    public const string SemPix = "sem_pix";

    public string Codigo { get; } = codigo;

    /// <summary>Quanto falta receber agora, quando a recusa é por causa desse valor (#4169).</summary>
    public decimal? AReceber { get; } = aReceber;
}

/// <summary>Pedido inexistente ou de outro tenant (404, sem oráculo de existência).</summary>
public sealed class CobrancaPedidoNaoEncontradoException(Guid pedidoId)
    : Exception($"Pedido {pedidoId} não encontrado.")
{
    public Guid PedidoId { get; } = pedidoId;
}
