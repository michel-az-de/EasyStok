using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Common;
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
            // Idempotente, salvo a Venda cancelada de verdade (CanceladaEm): o pedido entregue de novo ganha uma Venda
            // nova e a cancelada fica de trilha. A cancelada no legado (só a marca) o caixa nunca abateu: reaproveita a
            // mesma Venda, com a marca neutralizada, para um cancelamento futuro abater uma vez só.
            Venda? anterior = null;
            Guid? vendaOrigemId = null;
            if (order.ErpVendaId is { } ligada)
            {
                anterior = await _db.Set<Venda>().IgnoreQueryFilters().FirstOrDefaultAsync(v => v.Id == ligada, ct);
                if (anterior is null) return false;
                if (anterior.CanceladaEm == null)
                {
                    if (CanceladaNoLegado(anterior))
                        anterior.Observacoes = $"[REENTREGUE no mobile em {HorarioBrasil.Agora():dd/MM HH:mm}] {anterior.Observacoes}";
                    return false;
                }
                // #3794: a reentrega guarda a raiz (a Venda em que o pedido do ERP e os recebimentos estão ligados),
                // porque Order.ErpVendaId passa para a Venda nova e a cancelada perderia o vínculo. Pedido sem Venda
                // (backfill) não tem raiz: nenhum recebimento está na cancelada e ele se liga direto à nova.
                vendaOrigemId = await _db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                    .Where(p => p.Id == order.ErpPedidoId && p.EmpresaId == order.EmpresaId)
                    .Select(p => p.VendaId).FirstOrDefaultAsync(ct);
            }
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
            // Reentrega após cancelamento: o recebimento é o da primeira entrega (dia antigo); a Venda nova vale o instante da reentrega.
            var dataVenda = (anterior is null ? await InstanteDoRecebimentoIntegralAsync(order, ct) : null)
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
            venda.VendaOrigemId = vendaOrigemId;
            // #3776 (pwa-mobile-7): nada vai ao contexto antes do fim; falha no meio nao deixa Venda sem itens para o SaveChanges do lote.
            var novos = new List<object> { venda };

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
                    .OrderBy(ie => ie.LojaId == null).ThenBy(ie => ie.Id) // #3776: lote da loja primeiro, depois o menor Id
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
                    novos.Add(novoItem);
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
                novos.Add(itemVenda);
            }

            _db.AddRange(novos);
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
    /// #950: a Venda entra no caixa no lugar dos recebimentos do pedido (<c>Pedido.VendaId</c>). Quando eles
    /// somam o total, ela carrega o instante do último, e o dinheiro fica no dia em que entrou. Recebimento
    /// parcial, ou acima do total (prato retirado), devolve null: a Venda segue no instante da entrega, e o
    /// caixa desconta dela o que já entrou.
    /// </summary>
    private async Task<DateTime?> InstanteDoRecebimentoIntegralAsync(Order order, CancellationToken ct)
    {
        if (order.ErpPedidoId is not { } pedidoId) return null;
        // O ajuste que veio no mesmo envio ainda não foi gravado: vale o total que ele deixou no pedido.
        var total = _db.Set<Pedido>().Local.FindEntry(pedidoId) is { State: EntityState.Modified } ajustado
            ? ajustado.Entity.Total
            : await _db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.Id == pedidoId && p.EmpresaId == order.EmpresaId)
                .Select(p => p.Total)
                .FirstOrDefaultAsync(ct);
        if (total is null || total.Valor <= 0) return null;
        var recebimentos = await _db.Set<PedidoPagamento>().IgnoreQueryFilters().AsNoTracking()
            .Where(pg => pg.PedidoId == pedidoId)
            .Select(pg => new { pg.Valor, pg.PagoEm })
            .ToListAsync(ct);
        if (recebimentos.Count == 0 || recebimentos.Sum(r => r.Valor) != total.Valor) return null;
        return recebimentos.Max(r => r.PagoEm);
    }

    private const string MarcaDeCancelamentoLegada = "[CANCELADO no mobile";

    /// <summary>Cancelada pelo estado ou, na venda anterior ao <c>CanceladaEm</c>, pela marca em Observações (sem backfill).</summary>
    private static bool JaCancelada(Venda v) => v.CanceladaEm != null || CanceladaNoLegado(v);

    private static bool CanceladaNoLegado(Venda v) =>
        v.Observacoes?.StartsWith(MarcaDeCancelamentoLegada, StringComparison.Ordinal) ?? false;

    /// <summary>
    /// Cancelamento de pedido entregue: marca a Venda existente como cancelada (<see cref="Venda.CanceladaEm"/>), que
    /// o caixa abate no dia do cancelamento (pwa-mobile-1), e registra a observação. Não deleta — preserva audit trail. A devolução ao
    /// estoque já é tratada pelo MobileStockReconciler (Onda 2.2) ou pela esteira do ERP.
    /// </summary>
    public async Task<bool> CancelVendaForOrderAsync(Order order, CancellationToken ct = default)
    {
        try
        {
            if (!order.ErpVendaId.HasValue) return false;

            // IgnoreQueryFilters: endpoint mobile sem JWT (CurrentTenantId=Empty).
            var venda = await _db.Set<Venda>().IgnoreQueryFilters()
                .FirstOrDefaultAsync(v => v.Id == order.ErpVendaId, ct);
            if (venda == null) return false;
            // #1543: o vinculo chama de novo a cada reenvio do pedido cancelado; o cancelamento entra uma vez.
            if (JaCancelada(venda)) return false;
            var agora = DateTime.UtcNow;
            if (!venda.Cancelar(agora)) return false;

            venda.Observacoes = MarcaDeCancelamentoLegada + " em " + agora.ToString("dd/MM HH:mm") + "] " + (venda.Observacoes ?? "");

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
}
