using EasyStock.Api.Mobile.DTOs;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services.Linkers;

/// <summary>#3930: a quantidade que o aparelho mudou depois que o pedido já virou Pedido do ERP.</summary>
public sealed partial class OrderLinker
{
    /// <summary>
    /// Leva ao Pedido que nasceu no aparelho o que mudou entre as linhas gravadas em <paramref name="order"/> e as que
    /// chegaram. Roda no envio, antes de as linhas serem trocadas e no mesmo SaveChanges delas: só ali dá para separar o
    /// ajuste do aparelho do que o console mudou, e o reenvio não tem diferença a levar. O que o console acrescentou ou
    /// alterou fica. Pedido do console e pedido finalizado não mudam.
    /// </summary>
    /// <param name="preferenciasCanceladas">Recebe o link do Mercado Pago que o ajuste cancelou, para expirar depois do commit (#3935).</param>
    public static async Task LevarAjusteAoPedidoAsync(EasyStockDbContext db, MobileStockReconciler estoque, ILogger log,
        Order order, IReadOnlyList<OrderItemDto> chegaram, Guid? empresaId, string? operador, ICollection<string> preferenciasCanceladas)
    {
        // O mesmo pedido pode vir duas vezes no lote: a linha que o envio anterior já tirou não conta.
        var ajustes = AjustesDeQuantidade(order.Items.ToList().Where(i => db.Entry(i).State != EntityState.Deleted), chegaram);
        if (ajustes.Count == 0 || empresaId is not { } empresa || order.Status is "entregue" or "cancelado") return;

        var idDoErp = order.ErpPedidoId ?? (Guid.TryParse(order.Id, out var eco) ? eco : (Guid?)null);
        var origem = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.EmpresaId == empresa && (idDoErp != null ? p.Id == idDoErp : p.MobileOrderId == order.Id))
            .Select(p => new { p.Id, p.Origem }).FirstOrDefaultAsync();
        var pedidoJaBaixou = false;
        if (origem is not null)
        {
            if (origem.Origem != Pedido.OrigemDoAparelho) return;
            var pedido = await db.Set<Pedido>().IgnoreQueryFilters().Include(p => p.Itens).FirstAsync(p => p.Id == origem.Id && p.EmpresaId == empresa);
            if (pedido.EstaFinalizado) return;
            order.ErpPedidoId ??= origem.Id; // A baixa e o cancelamento deste mesmo envio precisam ver as saídas da esteira.
            pedidoJaBaixou = PedidoStateMachine.DescontaEstoque(pedido.StatusEnum);
            ajustes = await AjustarItensAsync(db, log, pedido, ajustes, operador, preferenciasCanceladas);
        }

        foreach (var a in ajustes.Where(a => !string.IsNullOrWhiteSpace(a.Linha.ProductId)))
            if (await db.Set<Product>().FindAsync(a.Linha.ProductId) is { } produto && produto.EmpresaId == empresa)
                await estoque.AjustarVendaAsync(produto, a.Para - a.De, order.Id,
                    a.ItemId is { } item ? $"{origem!.Id}:{item}" : null, order.LojaId, itemSemBaixa: pedidoJaBaixou && a.De == 0);
    }

    /// <param name="ItemId">O item do Pedido que recebeu o ajuste; nulo enquanto o Pedido não existe.</param>
    private readonly record struct AjusteDeQuantidade(OrderItemDto Linha, int De, int Para, Guid? ItemId = null);

    /// <summary>Linha que só existe de um lado conta como zero no outro. Linhas iguais não aparecem.</summary>
    private static List<AjusteDeQuantidade> AjustesDeQuantidade(IEnumerable<OrderItem> gravadas, IReadOnlyList<OrderItemDto> chegaram)
    {
        // Preço em centavos, como a coluna guarda: sem isto o reenvio de um preço com mais casas pareceria outra linha.
        static (string, string, decimal) Chave(string? produto, string nome, decimal preco) =>
            (produto ?? "", nome.Trim(), Math.Round(preco, 2, MidpointRounding.AwayFromZero));

        var antes = gravadas.ToLookup(i => Chave(i.ProductId, i.Name, i.UnitPrice));
        var depois = chegaram.ToLookup(i => Chave(i.ProductId, i.Name, i.UnitPrice));
        var ajustes = new List<AjusteDeQuantidade>();
        foreach (var chave in antes.Select(g => g.Key).Union(depois.Select(g => g.Key)))
        {
            var de = antes[chave].Select(i => i.Qty).ToList();
            var para = new List<int>();
            foreach (var quantidade in depois[chave].Select(i => SyncMutationDispatcher.QtyDoEspelho(i.Qty)))
                if (!de.Remove(quantidade)) para.Add(quantidade);
            var linha = depois[chave].FirstOrDefault()
                ?? antes[chave].Select(i => new OrderItemDto(i.ProductId ?? "", i.Name, i.Emoji, i.Unit, i.Qty, i.UnitPrice)).First();
            linha = linha with { Name = chave.Item2, UnitPrice = chave.Item3 };
            for (var i = 0; i < Math.Max(de.Count, para.Count); i++)
                ajustes.Add(new(linha, de.ElementAtOrDefault(i), para.ElementAtOrDefault(i)));
        }
        return ajustes.Where(a => a.De != a.Para).ToList();
    }

    /// <returns>Só o que entrou no Pedido: a linha que o console já tinha mudado fica de fora também do estoque.</returns>
    private static async Task<List<AjusteDeQuantidade>> AjustarItensAsync(EasyStockDbContext db, ILogger log, Pedido pedido,
        List<AjusteDeQuantidade> ajustes, string? operador, ICollection<string> preferenciasCanceladas)
    {
        var agora = DateTime.UtcNow;
        var totalAntes = pedido.Total.Valor;
        var aplicados = new List<AjusteDeQuantidade>();
        foreach (var (linha, de, para, _) in ajustes)
        {
            var item = de == 0 ? null : pedido.Itens.OrderBy(i => i.CriadoEm)
                .FirstOrDefault(i => i.Nome == linha.Name && i.PrecoUnitario == linha.UnitPrice && i.Quantidade == de);
            if (de != 0 && item is null)
            {
                log.LogWarning("Pedido do ERP {ErpId}: o aparelho ajustou {Item} de {De} para {Para}, mas o console já tinha mudado a linha. Fica a do console.",
                    pedido.Id, linha.Name, de, para);
                continue;
            }
            if (item is null)
            {
                item = new PedidoItem
                {
                    Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = linha.Name, Emoji = linha.Emoji, Unidade = linha.Unit,
                    PrecoUnitario = linha.UnitPrice, CriadoEm = agora,
                    ProdutoId = await db.Set<Product>().IgnoreQueryFilters()
                        .Where(p => p.Id == linha.ProductId && p.EmpresaId == pedido.EmpresaId)
                        .Join(db.Set<Produto>().IgnoreQueryFilters().Where(p => p.EmpresaId == pedido.EmpresaId),
                            p => p.ErpProductId, p => (Guid?)p.Id, (_, produto) => (Guid?)produto.Id)
                        .FirstOrDefaultAsync()
                };
                db.Add(item);
                if (!pedido.Itens.Contains(item)) pedido.Itens.Add(item);
            }
            if (para == 0) pedido.Itens.Remove(item);
            item.Quantidade = para;
            item.RecalcularSubtotal();
            aplicados.Add(new(linha, de, para, item.Id));
            db.Add(new PedidoEvento
            {
                Id = Guid.NewGuid(), PedidoId = pedido.Id, Tipo = para > de ? "item_added" : "item_removed",
                UsuarioNome = operador, Origem = Pedido.OrigemDoAparelho, OcorridoEm = agora,
                Detalhes = $"{para - de:+0;-0} {linha.Name} (ajuste no aparelho, de {de} para {para})"
            });
        }
        if (aplicados.Count == 0) return aplicados;
        pedido.RecalcularTotal();
        await AcertarCobrancasPendentesAsync(db, pedido, pedido.Total.Valor - totalAntes, agora, preferenciasCanceladas);
        return aplicados;
    }

    /// <summary>A cobrança na entrega segue o total novo. O link e o Pix já levam o valor velho: são cancelados.</summary>
    private static async Task AcertarCobrancasPendentesAsync(EasyStockDbContext db, Pedido pedido, decimal diferenca, DateTime agora,
        ICollection<string> preferenciasCanceladas)
    {
        if (diferenca == 0m) return;
        foreach (var cobranca in await db.Set<CobrancaPedido>().IgnoreQueryFilters()
                     .Where(c => c.PedidoId == pedido.Id && c.EmpresaId == pedido.EmpresaId && c.Status == StatusCobrancaPedido.Pendente)
                     .ToListAsync())
        {
            if (!cobranca.EhOnline && !cobranca.EhPixDireto && cobranca.Valor + diferenca > 0m)
                cobranca.AjustarValorManual(cobranca.Valor + diferenca);
            else
            {
                cobranca.Cancelar(GerarCobrancaPedidoUseCase.MotivoValorAlterado, agora);
                if (cobranca is { EhOnline: true, ReferenciaExterna: { } preferencia }) preferenciasCanceladas.Add(preferencia);
            }
        }
    }
}
