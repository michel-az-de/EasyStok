namespace EasyStock.Application.UseCases.Pedidos;

/// <summary>DTO de retorno de Use cases de Pedido (Onda P2).</summary>
public sealed record PedidoResult(
    Guid Id,
    Guid EmpresaId,
    Guid? LojaId,
    Guid? ClienteId,
    string? ClienteNome,
    string? ClienteApt,
    string? ClienteTelefone,
    string Status,
    decimal Total,
    decimal TotalPago,
    string? Observacoes,
    string? Origem,
    string? MobileOrderId,
    Guid? VendaId,
    int ItensCount,
    DateTime CriadoEm,
    DateTime AlteradoEm,
    DateTime? EntreguEm,
    DateTime? CanceladoEm,
    DateTime? AgendadoParaEm = null,
    // #1641-1: número do dia (S53); nulo até o pedido entrar na fila ou ser pago.
    int? NumeroDoDia = null,
    // #2478: dia de produção a que o número pertence (encomenda feita num dia, numerada para outro).
    DateOnly? DataNumero = null,
    // #2813: o que falta receber pela regra do domínio (zero no quitado do histórico). A tela lê daqui e não refaz total menos pago.
    decimal? AReceber = null,
    // E4 L1 (#3076): endereço de entrega (ou nulo na retirada); o detalhe mostra no cabeçalho.
    string? EnderecoEntrega = null,
    // #3294: só a lista de Pedidos de Cadastros preenche (ListarPedidosUseCase): os 3 primeiros itens, a ordem da
    // compra do cliente (1 = primeira; nulo sem cliente ou fora da regra de compra), desde quando está na situação e
    // se passou da hora marcada (RegraDeAtraso).
    IReadOnlyList<PedidoItemNaLista>? ItensResumo = null,
    int? CompraDoCliente = null,
    DateTime? SituacaoDesde = null,
    bool? Atrasado = null,
    int? ItensSemFrete = null,
    // #3545: desconto de primeiro pedido em reais (0 sem desconto); o Total já sai líquido.
    decimal Desconto = 0m,
    // #3611: só a lista com sinais preenche; se cancelar exige a gerência, pela regra do CancelarPedidoUseCase.
    bool? ExigeGerenciaParaCancelar = null,
    // #3800: só o cancelamento preenche: o que o operador ainda precisa fazer (ex.: estornar o valor recebido na conta).
    IReadOnlyList<string>? Avisos = null
);

public sealed record PedidoItemNaLista(string Nome, decimal Quantidade, string? Unidade);

public sealed record PedidoDetalheResult(
    PedidoResult Pedido,
    IReadOnlyList<PedidoItemResult> Itens,
    IReadOnlyList<PedidoEventoResult> Eventos,
    IReadOnlyList<PedidoPagamentoResult> Pagamentos
);

public sealed record PedidoItemResult(
    Guid Id, Guid PedidoId, Guid? ProdutoId,
    string Nome, string? Emoji, string? Unidade,
    decimal Quantidade, decimal PrecoUnitario, decimal Subtotal,
    string? Observacao, DateTime CriadoEm
);

public sealed record PedidoEventoResult(
    Guid Id, Guid PedidoId, string Tipo,
    string? StatusAntigo, string? StatusNovo,
    string? Detalhes, Guid? UsuarioId, string? UsuarioNome,
    string? Origem, DateTime OcorridoEm
);

public sealed record PedidoPagamentoResult(
    Guid Id, Guid PedidoId, string Metodo, decimal Valor,
    string? Referencia, string? Observacao,
    DateTime PagoEm, Guid? RegistradoPorUserId, string? RegistradoPorNome
);
