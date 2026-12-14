using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services;

/// <summary>
/// Onda 3 — sincronização de vendas mobile com o ERP.
///
/// Quando um <see cref="Order"/> mobile transiciona pra status
/// <c>"entregue"</c>, este service cria uma <c>Venda</c> + <c>ItemVenda</c>s
/// no ERP. Vendas aparecem no Analytics, dashboards, e podem virar NF
/// no fluxo padrão do ERP.
///
/// Estratégia:
///   - Idempotência via <see cref="Order.ErpVendaId"/>: se já tem Venda,
///     não cria de novo (re-envio de mutation é seguro).
///   - Só consolida a Venda quando todos os itens têm produto vinculado ao ERP.
///     Até lá, o recebimento integral continua no PedidoPagamento; relatórios só de Venda aguardam os vínculos.
///   - ValorTotal vem da somatória dos PrecoTotal — agregação automática.
///   - Canal=<see cref="CanalVenda.Outro"/> + Observacoes="Mobile" pra
///     filtros futuros.
///
/// FAIL-SAFE: qualquer exceção é loggada mas NÃO propaga. Sync do app
/// continua offline-first; Order no banco fica sem ErpVendaId e gestor
/// pode forçar reconciliação depois.
/// </summary>
public class MobileSaleSyncService(
    EasyStockDbContext db,
    ILogger<MobileSaleSyncService> log)
{
    private readonly EasyStockDbContext _db = db;
    private readonly ILogger<MobileSaleSyncService> _log = log;

    /// <summary>
    /// #2083: os itens que a Venda do pedido entregue leva. O pedido que nasceu no console vende os itens do
    /// próprio Pedido (1,5 kg a R$ 30 dá R$ 45), porque o espelho do aparelho guarda a quantidade inteira (#2707).
    /// O pedido que nasceu no aparelho vende o espelho, como sempre.
    /// </summary>
    public async Task<List<DTOs.OrderItemDto>> ItensDaVendaAsync(Order order, CancellationToken ct = default)
    {
        if (order.ErpPedidoId is not { } pedidoId
            || !await SyncMutationDispatcher.PedidoNasceuNoErpAsync(_db, order.EmpresaId, pedidoId))
            return order.Items.Select(i => new DTOs.OrderItemDto(
                i.ProductId ?? "", i.Name, i.Emoji, i.Unit, i.Qty, i.UnitPrice)).ToList();

        var itens = (await _db.Set<EasyStock.Domain.Entities.PedidoItem>().IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.PedidoId == pedidoId)
                .ToListAsync(ct))
            .Where(i => !i.EhLinhaDeFrete)
            .ToList();
        var produtoIds = itens.Where(i => i.ProdutoId.HasValue).Select(i => i.ProdutoId).Distinct().ToList();
        var espelhos = await _db.Set<Product>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.EmpresaId == order.EmpresaId && produtoIds.Contains(p.ErpProductId))
            .Select(p => new { p.Id, ErpProductId = p.ErpProductId!.Value })
            .ToListAsync(ct);
        // O pull leva o item com o id do produto do ERP; o espelho com esse id ganha, senão o primeiro vinculado.
        var espelhoDoProduto = espelhos.GroupBy(p => p.ErpProductId).ToDictionary(g => g.Key, g => g
            .OrderBy(p => p.Id == g.Key.ToString() ? 0 : 1).ThenBy(p => p.Id, StringComparer.Ordinal).First().Id);

        // Item sem espelho vai com produto vazio: a Venda não nasce pela metade (#2049).
        return itens.Select(i => new DTOs.OrderItemDto(
            i.ProdutoId is { } produtoId && espelhoDoProduto.TryGetValue(produtoId, out var espelhoId) ? espelhoId : "",
            i.Nome, i.Emoji, i.Unidade, i.Quantidade, i.PrecoUnitario)).ToList();
    }

    /// <summary>
    /// Cria Venda + ItemVenda no ERP a partir de um Order mobile entregue.
    /// Idempotente: se já tem ErpVendaId, retorna sem fazer nada.
    /// </summary>
    public async Task<bool> CreateVendaForDeliveredOrderAsync(
        Order order,
        IList<DTOs.OrderItemDto> items,
        CancellationToken ct = default)
    {
        try
        {
            if (order.ErpVendaId.HasValue) return false; // idempotente
            if (order.EmpresaId == null) return false;
            if (items == null || items.Count == 0) return false;

            // Resolve mobile_products pra cada item — só os linkados viram ItemVenda.
            // IgnoreQueryFilters: backfill/endpoint mobile não tem JWT, então o
            // Global Query Filter tenant zeraria (CurrentTenantId=Guid.Empty).
            // Filtragem manual por EmpresaId já garante o isolamento.
            var mobileIds = items.Select(i => i.ProductId).Distinct().ToList();
            var products = await _db.Set<Product>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.EmpresaId == order.EmpresaId && mobileIds.Contains(p.Id))
                .Join(_db.Set<Produto>().IgnoreQueryFilters().Where(p => p.EmpresaId == order.EmpresaId),
                    p => p.ErpProductId, p => (Guid?)p.Id, (mobile, _) => mobile)
                .ToListAsync(ct);

            var linkedItems = items
                .Select(i => new
                {
                    Item = i,
                    Product = products.FirstOrDefault(p => p.Id == i.ProductId)
                })
                .Where(x => x.Product?.ErpProductId != null)
                .ToList();

            // #2049: uma Venda parcial excluiria o pagamento integral do Caixa (Pedido.VendaId).
            // O estoque dos itens vinculados continua pela esteira própria; não se fabrica item para o avulso.
            if (linkedItems.Count != items.Count)
            {
                _log.LogInformation(
                    "Onda 3: pedido {OrderId} entregue com item sem vínculo ERP. Venda não consolidada; recebimento permanece no pedido até todos os itens terem vínculo.",
                    order.Id);
                return false;
            }

            // #1621: a venda entra no caixa no lugar do pagamento do pedido; sincronizada depois do fechamento do
            // dia do aparelho, vale o instante do registro, como o pagamento e o lançamento (#2030).
            // #950: pedido já recebido por inteiro (ex.: entregue com item sem vínculo e consolidado depois) leva o
            // instante do recebimento, senão o dinheiro sairia do dia em que entrou e apareceria no da consolidação.
            var dataVenda = await InstanteDoRecebimentoIntegralAsync(order, ct)
                ?? await InstanteNoCaixa.DoRegistroAsync(_db, order.EmpresaId.Value, order.UpdatedAt, order.LojaId);

            // Cria a Venda
            var vendaId = Guid.NewGuid();
            var venda = Venda.Criar(
                id: vendaId,
                empresaId: order.EmpresaId.Value,
                canal: CanalVenda.Outro,
                natureza: NaturezaMovimentacaoEstoque.Venda,
                dataVenda: dataVenda,
                dataEnvio: null,
                numeroNotaFiscal: null,
                observacoes: $"Mobile · pedido #{order.Id.Substring(Math.Max(0, order.Id.Length - 8))} · {order.ClientSnapshotName}",
                criadoEm: DateTime.UtcNow,
                // #1630-1: a mesma forma que o PedidoPagamento do pedido recebe (OrderLinker, #1493).
                formaPagamentoPrincipal: FormaPagamentoMobile.ParaErp(order.Metodo));
            venda.LojaId = order.LojaId;
            _db.Add(venda);

            // Pra criar ItemVenda precisa de ItemEstoqueId. Localiza por Produto+Loja.
            // Se não tem ItemEstoque, item vai pro log e segue (sem item, sem ERP stock match).
            foreach (var li in linkedItems)
            {
                var produtoId = li.Product!.ErpProductId!.Value;
                // IgnoreQueryFilters: vide comentario no SELECT de products acima.
                var itemEstoque = await _db.Set<ItemEstoque>().IgnoreQueryFilters().AsNoTracking()
                    .Where(ie => ie.EmpresaId == order.EmpresaId &&
                                 ie.ProdutoId == produtoId &&
                                 (ie.LojaId == null || ie.LojaId == order.LojaId))
                    .FirstOrDefaultAsync(ct);

                if (itemEstoque == null)
                {
                    // F8-I: auto-cria ItemEstoque com qtd=0 pra produtos vendidos
                    // sem entrada previa (ad-hoc). Sem isso a Venda nasce vazia
                    // e perde-se rastreabilidade. Saldo negativo é a verdade —
                    // produto vendido sem entrada registrada.
                    var produto = await _db.Set<Produto>().IgnoreQueryFilters().AsNoTracking()
                        .FirstOrDefaultAsync(p => p.Id == produtoId && p.EmpresaId == order.EmpresaId, ct);
                    if (produto == null)
                    {
                        _log.LogWarning(
                            "Onda 3: produto {ErpId} nao existe — ItemVenda não criado. Pedido {OrderId}",
                            produtoId, order.Id);
                        continue;
                    }

                    var custoUnit = produto.CustoReferencia ?? Dinheiro.Zero;
                    var novoItem = ItemEstoque.CriarParaEntrada(
                        id: Guid.NewGuid(),
                        empresaId: order.EmpresaId.Value,
                        produto: produto,
                        variacao: null,
                        quantidade: Quantidade.Zero,
                        custoUnitario: custoUnit,
                        precoVendaSugerido: produto.PrecoReferencia,
                        dataEntrada: DateTime.UtcNow,
                        codigoInterno: $"AUTO-{Guid.NewGuid().ToString("N").Substring(0, 8)}",
                        codigoLote: null,
                        codigoMarketplace: null,
                        variacaoDescricao: null,
                        cor: null,
                        tamanho: null,
                        descricaoAnuncio: null,
                        dimensoesReais: null,
                        fornecedorNome: null,
                        validade: null,
                        observacoes: $"Auto-criado pela Onda 3 — produto vendido (pedido mobile {order.Id}) sem entrada previa de estoque",
                        criadoEm: DateTime.UtcNow);
                    if (order.LojaId.HasValue) novoItem.LojaId = order.LojaId;
                    _db.Add(novoItem);
                    itemEstoque = novoItem;
                    _log.LogInformation(
                        "Onda 3: ItemEstoque auto-criado (qtd=0) pra produto {ErpId} (mobile {MobileId}) loja {LojaId} pedido {OrderId}",
                        produtoId, li.Product.Id, order.LojaId, order.Id);
                }

                var itemVenda = new ItemVenda
                {
                    Id = Guid.NewGuid(),
                    VendaId = vendaId,
                    ItemEstoqueId = itemEstoque.Id,
                    ProdutoId = produtoId,
                    ProdutoVariacaoId = itemEstoque.ProdutoVariacaoId,
                    DescricaoSnapshot = li.Item.Name,
                    Quantidade = Quantidade.From(li.Item.Qty),
                    PrecoUnitario = Dinheiro.FromDecimal(li.Item.UnitPrice),
                    PrecoTotal = Dinheiro.FromDecimal(li.Item.UnitPrice * li.Item.Qty),
                    CriadoEm = DateTime.UtcNow
                };
                venda.AdicionarItem(itemVenda);
                _db.Add(itemVenda);
            }

            order.ErpVendaId = vendaId;

            // F9-D: auditoria — registra criacao da Venda em venda_alteracoes.
            // AlteradoPorUserId nullable; usa LastOperatorName do mobile como nome.
            _db.Add(new VendaAlteracao
            {
                Id = Guid.NewGuid(),
                VendaId = vendaId,
                AlteradoPorUserId = null,
                AlteradoPorNome = string.IsNullOrWhiteSpace(order.LastOperatorName) ? "Sync mobile" : order.LastOperatorName,
                Campo = "criada",
                ValorAntigo = null,
                ValorNovo = $"Pedido mobile #{order.Id.Substring(Math.Max(0, order.Id.Length - 8))} entregue. ItensCount={venda.ItensVenda?.Count ?? 0}; Total={venda.ValorTotal.Valor}",
                AlteradoEm = DateTime.UtcNow,
                Origem = "mobile"
            });

            _log.LogInformation(
                "Onda 3: Venda {VendaId} criada pra pedido mobile {OrderId} ({ItemsCount} itens, total {Total})",
                vendaId, order.Id, venda.ItensVenda?.Count ?? 0, venda.ValorTotal.Valor);
            return true;
        }
        catch (Exception ex)
        {
            _log.LogError(ex,
                "Onda 3: falha ao criar Venda pro pedido {OrderId}. Sync continua, ErpVendaId fica null.",
                order.Id);
            return false;
        }
    }

    /// <summary>
    /// #950: a Venda entra no caixa no lugar dos recebimentos do pedido (<c>Pedido.VendaId</c>). Quando eles já
    /// cobrem o total, ela carrega o instante do último, e o dinheiro fica no dia em que entrou. Recebimento
    /// parcial devolve null: a Venda segue no instante da entrega.
    /// </summary>
    private async Task<DateTime?> InstanteDoRecebimentoIntegralAsync(Order order, CancellationToken ct)
    {
        if (order.ErpPedidoId is not { } pedidoId) return null;
        var total = await _db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == pedidoId && p.EmpresaId == order.EmpresaId)
            .Select(p => p.Total)
            .FirstOrDefaultAsync(ct);
        if (total is null || total.Valor <= 0) return null;
        var recebimentos = await _db.Set<PedidoPagamento>().IgnoreQueryFilters().AsNoTracking()
            .Where(pg => pg.PedidoId == pedidoId)
            .Select(pg => new { pg.Valor, pg.PagoEm })
            .ToListAsync(ct);
        if (recebimentos.Count == 0 || recebimentos.Sum(r => r.Valor) < total.Valor) return null;
        return recebimentos.Max(r => r.PagoEm);
    }

    /// <summary>
    /// Cancelamento de pedido entregue: registra observação na Venda
    /// existente e leva o valor dela ao estorno do estoque, que abate o caixa do dia do cancelamento
    /// (<see cref="VincularSaidasEstornadasAsync"/>). Não deleta — preserva audit trail. A devolução ao
    /// estoque já é tratada pelo MobileStockReconciler (Onda 2.2) ou pela esteira do ERP.
    /// </summary>
    public async Task<bool> CancelVendaForOrderAsync(Order order, CancellationToken ct = default)
    {
        try
        {
            if (!order.ErpVendaId.HasValue) return false;

            // IgnoreQueryFilters: endpoint mobile sem JWT (CurrentTenantId=Empty).
            var venda = await _db.Set<Venda>().IgnoreQueryFilters().Include(v => v.ItensVenda)
                .FirstOrDefaultAsync(v => v.Id == order.ErpVendaId, ct);
            if (venda == null) return false;
            // #1543: o vinculo chama de novo a cada reenvio do pedido cancelado; a marca entra uma vez.
            if (venda.Observacoes?.StartsWith("[CANCELADO no mobile", StringComparison.Ordinal) == true) return false;

            var prefix = "[CANCELADO no mobile em " + DateTime.UtcNow.ToString("dd/MM HH:mm") + "] ";
            venda.Observacoes = prefix + (venda.Observacoes ?? "");
            await VincularSaidasEstornadasAsync(venda, order, ct);

            _log.LogInformation(
                "Onda 3: Venda {VendaId} marcada como cancelada (pedido mobile {OrderId})",
                venda.Id, order.Id);
            return true;
        }
        catch (Exception ex)
        {
            _log.LogError(ex,
                "Onda 3: falha ao cancelar Venda do pedido {OrderId}. Sync continua.",
                order.Id);
            return false;
        }
    }

    /// <summary>
    /// pwa-mobile-1: o caixa só abate o estorno de saída que carrega <c>VendaId</c> (e com o valor de venda). A baixa do
    /// pedido do aparelho nasce sem Venda e com o custo; a da esteira do ERP, sem Venda. Ao cancelar, as saídas que este
    /// cancelamento estornou passam a levar a Venda e o valor dela, repartido entre os produtos pelo que cada um vendeu
    /// e, dentro do produto, pela quantidade de cada lote: a soma estornada é o <c>Venda.ValorTotal</c>. Só entra
    /// saída estornada depois da Venda (ciclo anterior de baixa e devolução não conta) e ainda sem Venda; sem saída,
    /// nada abate. Dia de caixa já fechado não muda: o abatimento cai no dia do estorno.
    /// </summary>
    private async Task VincularSaidasEstornadasAsync(Venda venda, Order order, CancellationToken ct)
    {
        var pedidoDoErp = order.ErpPedidoId is { } id ? $"{id}:" : null;
        // O estorno pode ser deste mesmo lote do sync, ainda sem commit: o EstornadaEm é lido do que está rastreado.
        var saidas = (await _db.Set<MovimentacaoEstoque>().IgnoreQueryFilters()
                .Where(m => m.EmpresaId == venda.EmpresaId && m.VendaId == null
                            && m.Tipo == TipoMovimentacaoEstoque.Saida && m.Natureza == NaturezaMovimentacaoEstoque.Venda
                            && m.DocumentoReferencia != null
                            && (m.DocumentoReferencia == order.Id
                                || (pedidoDoErp != null && m.DocumentoReferencia.StartsWith(pedidoDoErp))))
                .ToListAsync(ct))
            .Where(m => m.EstornadaEm >= venda.CriadoEm)
            .ToList();
        var porProduto = saidas.GroupBy(s => s.ProdutoId)
            .Select(g => (Saidas: g.ToList(), Vendido: venda.ItensVenda.Where(i => i.ProdutoId == g.Key).Sum(i => i.PrecoTotal.Valor),
                NaVenda: venda.ItensVenda.Any(i => i.ProdutoId == g.Key)))
            .Where(g => g.NaVenda)
            .ToList();
        if (porProduto.Count == 0)
        {
            _log.LogWarning("Venda {VendaId} cancelada sem saída de estoque estornada: o caixa não abate o valor dela (pedido mobile {OrderId}).",
                venda.Id, order.Id);
            return;
        }

        var totaisDosProdutos = Repartir(venda.ValorTotal.Valor, porProduto.Select(g => g.Vendido).ToList());
        for (var i = 0; i < porProduto.Count; i++)
        {
            var doProduto = porProduto[i].Saidas;
            var totaisDasSaidas = Repartir(totaisDosProdutos[i], doProduto.Select(s => s.Quantidade.Value).ToList());
            for (var j = 0; j < doProduto.Count; j++)
            {
                doProduto[j].VendaId = venda.Id;
                doProduto[j].ValorTotal = Dinheiro.FromDecimal(totaisDasSaidas[j]);
            }
        }
    }

    /// <summary>Reparte <paramref name="total"/> pelos <paramref name="pesos"/> sem perder centavo: o último leva o resíduo.</summary>
    private static List<decimal> Repartir(decimal total, IReadOnlyList<decimal> pesos)
    {
        var soma = pesos.Sum();
        var partes = new List<decimal>(pesos.Count);
        var acumulado = 0m;
        for (var i = 0; i < pesos.Count - 1; i++)
        {
            var parte = soma == 0m ? 0m : Math.Min(Math.Round(total * pesos[i] / soma, 2, MidpointRounding.AwayFromZero), total - acumulado);
            partes.Add(parte);
            acumulado += parte;
        }
        partes.Add(total - acumulado);
        return partes;
    }
}
