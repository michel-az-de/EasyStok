using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Storefront;
using EasyStock.Domain.Exceptions.Storefront;

namespace EasyStock.Application.UseCases.Storefront.Checkout;

/// <summary>#3545: percentual e valor do desconto de primeiro pedido para o carrinho; zerados com a promoção desligada ou vencida.</summary>
public sealed record PreviaDescontoPrimeiroPedidoResult(decimal Percentual, int DescontoCentavos);

/// <summary>
/// #3545: prévia pública do desconto de primeiro pedido. Usa o preço atual do cardápio (o mesmo do checkout) e a mesma
/// regra do <see cref="DescontoPrimeiroPedido"/>. Não recebe telefone: a elegibilidade do número só se decide no checkout.
/// </summary>
public sealed class PreviaDescontoPrimeiroPedidoUseCase(
    IStorefrontRepository storefrontRepository,
    CheckoutCoreService checkoutCore,
    ITenantContextAccessor tenantContext,
    TimeProvider timeProvider)
{
    public async Task<PreviaDescontoPrimeiroPedidoResult> ExecuteAsync(
        string slug, IReadOnlyList<CheckoutItemInput> items, CancellationToken ct = default)
    {
        var storefront = await storefrontRepository.GetBySlugAsync(slug, ct);
        if (storefront is null || !storefront.Ativo)
            throw new StorefrontNaoEncontradoException(slug);

        // A requisição é anônima, sem tenant do ERP: o da loja liga o filtro e a RLS para ler o cardápio.
        tenantContext.SetCurrentTenant(storefront.EmpresaId);

        var hoje = HorarioBrasil.DataOperacional(timeProvider.GetUtcNow().UtcDateTime);
        if (DescontoPrimeiroPedido.PercentualVigente(storefront, hoje) is not { } percentual)
            return new PreviaDescontoPrimeiroPedidoResult(0m, 0);

        var itens = items.Select(i => new ItemPedidoCheckout(i.CardapioItemId, i.Qtd)).ToList();
        var cardapioItens = await checkoutCore.CarregarItensCardapioAsync(storefront.Id, itens.Select(i => i.CardapioItemId), ct);
        var subtotal = CheckoutCoreService.SubtotalDosItens(itens, cardapioItens);

        var desconto = DescontoPrimeiroPedido.Previa(storefront, hoje, subtotal);
        return new PreviaDescontoPrimeiroPedidoResult(percentual, (int)decimal.Round(desconto * 100m));
    }
}
