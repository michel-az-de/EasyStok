namespace EasyStock.Application.UseCases.Caixa;

/// <summary>DTOs de retorno do módulo Caixa (Onda P3).</summary>
public sealed record MovimentoCaixaResult(
    Guid Id,
    Guid EmpresaId,
    Guid? LojaId,
    string Tipo,
    decimal Valor,
    string? Descricao,
    string? Metodo,
    string? Categoria,
    string? Referencia,
    DateTime DataMovimento,
    Guid? RegistradoPorUserId,
    string? RegistradoPorNome,
    string? Origem,
    DateTime? EstornadoEm,
    Guid? EstornadoPorUserId,
    string? EstornadoPorNome,
    string? MotivoEstorno,
    DateTime CriadoEm,
    bool Ativo
);

public sealed record FechamentoCaixaResult(
    Guid Id,
    Guid EmpresaId,
    Guid? LojaId,
    DateOnly Data,
    decimal SaldoInicial,
    decimal TotalVendas,
    decimal TotalPagamentosPedidos,
    decimal TotalEntradasExtras,
    decimal TotalSaidasExtras,
    decimal SaldoFinal,
    Guid? FechadoPorUserId,
    string? FechadoPorNome,
    string? Observacoes,
    DateTime FechadoEm,
    /// <summary>
    /// #1776-11: dinheiro físico que ficou na gaveta ao fechar (abertura + entradas e vendas em dinheiro − saídas em
    /// dinheiro), pela conta de <see cref="GavetaCaixa"/>. Nulo quando a listagem não recalculou o dia.
    /// </summary>
    decimal? DinheiroNaGaveta = null,
    /// <summary>#2084 (B3): o que a gerente contou ao fechar. Nulo nos fechamentos antigos.</summary>
    decimal? ValorContado = null,
    /// <summary>#2084 (D1): o dinheiro que o sistema esperava na gaveta no dia do fechamento (dia da abertura).</summary>
    decimal? DinheiroEsperado = null,
    /// <summary>#2084 (D1): caixa esquecido; o dinheiro de hoje que já estava na gaveta contada e fica no caixa de hoje.</summary>
    decimal? DinheiroEntrouDepois = null,
    /// <summary>#2084 (B4): dinheiro recebido no mesmo dia depois de fechar. Já somado em <see cref="DinheiroNaGaveta"/>.</summary>
    decimal DinheiroPosFechamento = 0m,
    /// <summary>
    /// #2507: a sessão fechada tinha lançamentos em dias intermediários que não entraram neste fechamento (o mesmo
    /// caso do aviso gravado em <see cref="Observacoes"/>). É o sinal que a tela usa para avisar; o texto é só para
    /// leitura.
    /// </summary>
    bool LancamentosForaDoFechamento = false,
    /// <summary>#4146: só na resposta de fechar. O caixa já estava fechado quando o pedido chegou, e nada foi gravado.</summary>
    bool JaEstavaFechado = false
);

/// <summary>
/// Linha de venda ou pagamento de pedido que COMPÕE o saldo do caixa mas NÃO é um
/// <see cref="MovimentoCaixaResult"/> (vendas vivem na tabela Vendas; pagamentos em
/// PedidoPagamento). Exibida na lista "Movimentos do dia" para reconciliar (BUG-5):
/// soma das linhas visíveis (movimentos + estas) == saldo esperado.
/// </summary>
/// <param name="PedidoNumeroDoDia">#2082 B16: só no pagamento de pedido. Número do pedido no dia de produção (o que a
/// cozinha fala); nulo enquanto o pedido não foi numerado.</param>
/// <param name="ClienteNome">#2082 B16: só no pagamento de pedido. Nome do cliente no pedido.</param>
/// <param name="RegistradoPorNome">#2082 B16: só no pagamento de pedido. Quem registrou o recebimento: "Mercado Pago"
/// no que o provedor confirmou, o nome da pessoa na baixa manual.</param>
public sealed record CaixaLinhaExtraResult(
    DateTime Hora,
    string Tipo,        // "venda" | "pagamento" | "estorno" (venda estornada, valor negativo)
    decimal Valor,
    string? Descricao,
    string? Metodo,
    string Origem,      // "Venda" | "Pedido"
    int? PedidoNumeroDoDia = null,
    string? ClienteNome = null,
    string? RegistradoPorNome = null);

/// <summary>Resumo consolidado do caixa de um dia (mesmo se ainda não fechado).</summary>
/// <param name="AberturaPendenteCrossDay">True quando o dia consultado é hoje, não teve
/// abertura própria, mas há uma sessão aberta de um dia anterior (abertura sem fechamento).
/// Nesse caso os totais agregam a sessão desde <paramref name="AbertoDesde"/> (issue #596).</param>
/// <param name="AbertoDesde">Data civil (BRT) da abertura quando a sessão é cross-day; null caso contrário.</param>
/// <param name="LinhasExtras">Vendas e pagamentos de pedido do período como linhas, para a
/// lista "Movimentos do dia" reconciliar com o saldo (BUG-5).</param>
/// <param name="PosFechamento">#1630-2: no dia fechado, os totais e o saldo são os do fechamento; isto é
/// o que mudou depois de fechar (recálculo ao vivo menos o saldo fechado). Zero no dia aberto.</param>
/// <param name="AberturaAConfirmar">#2084 (B1): o caixa abriu sozinho no primeiro pagamento em dinheiro, com a
/// gaveta herdada do último fechamento, e a gerente ainda não conferiu. A abertura manual (POST /api/caixa/abrir)
/// confirma com o valor contado.</param>
/// <param name="DinheiroEsperadoNoFechamento">#2084 (D1): só no caixa esquecido (<paramref name="AberturaPendenteCrossDay"/>).
/// O dinheiro esperado na gaveta no dia da abertura, que é o que o fechamento retrata (ADR-0034).</param>
/// <param name="DinheiroEntrouDepois">#2084 (D1): só no caixa esquecido. O dinheiro que entrou hoje sob a sessão:
/// está na gaveta, mas fica no caixa de hoje e não é diferença a justificar.</param>
/// <param name="DinheiroPosFechamento">#2084 (B4): no dia fechado, o dinheiro que entrou depois de fechar. Vai
/// para a gaveta sugerida na abertura seguinte.</param>
/// <param name="PagoNoIfood">F1.6 (#3862): o que o cliente pagou no iFood na janela do dia (valor bruto, sem taxa nem baixa do repasse). Informativo: o pagamento
/// do iFood não entra na gaveta nem no <paramref name="SaldoEsperado"/>.</param>
public sealed record CaixaDiaResult(
    DateOnly Data,
    Guid EmpresaId,
    Guid? LojaId,
    decimal SaldoInicial,
    decimal TotalVendas,
    decimal TotalPagamentosPedidos,
    decimal TotalEntradasExtras,
    decimal TotalSaidasExtras,
    decimal SaldoEsperado,
    bool Aberto,
    bool Fechado,
    FechamentoCaixaResult? Fechamento,
    IReadOnlyList<MovimentoCaixaResult> Movimentos,
    bool AberturaPendenteCrossDay = false,
    DateOnly? AbertoDesde = null,
    IReadOnlyList<CaixaLinhaExtraResult>? LinhasExtras = null,
    decimal PosFechamento = 0m,
    bool AberturaAConfirmar = false,
    decimal? DinheiroEsperadoNoFechamento = null,
    decimal? DinheiroEntrouDepois = null,
    decimal DinheiroPosFechamento = 0m,
    decimal PagoNoIfood = 0m
);
