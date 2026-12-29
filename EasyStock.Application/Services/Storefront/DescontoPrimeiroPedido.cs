using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.ValueObjects;
using DomainPedido = EasyStock.Domain.Entities.Pedido;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Services.Storefront;

/// <summary>
/// #3545: a regra única do desconto de primeiro pedido da loja. A conta do percentual é só de
/// <see cref="DomainPedido.DescontoDe"/>; aqui ficam a vigência (a data é a operacional de Brasília, a mesma do checkout) e a
/// elegibilidade do número (a chave é o <c>Cliente.TelefoneHash</c> do número confirmado).
/// </summary>
public static class DescontoPrimeiroPedido
{
    /// <summary>Percentual vigente na data, ou nulo com a promoção desligada ou vencida.</summary>
    public static decimal? PercentualVigente(StorefrontEntity storefront, DateOnly hoje)
    {
        ArgumentNullException.ThrowIfNull(storefront);
        return storefront.DescontoPrimeiroPedidoVigenteEm(hoje) is { } p and > 0m ? p : null;
    }

    /// <summary>Prévia: o desconto em reais para o subtotal dos pratos; zero com a promoção desligada ou vencida.</summary>
    public static decimal Previa(StorefrontEntity storefront, DateOnly hoje, decimal subtotalDosPratos) =>
        PercentualVigente(storefront, hoje) is { } percentual ? DomainPedido.DescontoDe(subtotalDosPratos, percentual) : 0m;

    /// <summary>Índice único de <c>pedidos</c> (PedidoConfiguration) que garante uma vez por número.</summary>
    public const string IndiceUnico = "ux_pedidos_empresa_desconto_primeiro_pedido";

    /// <summary>A violação de unicidade veio do índice do desconto, e não de outro índice do pedido.</summary>
    public static bool EhViolacaoDoIndice(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex.Message.Contains(IndiceUnico, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>O número ainda não tem pedido não cancelado da loja com o desconto.</summary>
    public static async Task<bool> NumeroElegivelAsync(
        IPedidoStorefrontRepository pedidos, Guid empresaId, string chave, CancellationToken ct) =>
        !await pedidos.ExisteDescontoPrimeiroPedidoAsync(empresaId, chave, ct);

    /// <summary>
    /// Valida o pedido de desconto antes de criar qualquer coisa e devolve o percentual a aplicar. Recusa com
    /// <see cref="DescontoPrimeiroPedidoIndisponivelException"/> se a loja não tem percentual vigente, o número já usou
    /// ou o <paramref name="descontoVisto"/> não bate com o calculado.
    /// </summary>
    public static async Task<decimal> ExigirAsync(
        StorefrontEntity storefront, DateOnly hoje, string chave, decimal subtotalDosPratos, decimal? descontoVisto,
        IPedidoStorefrontRepository pedidos, CancellationToken ct)
    {
        if (PercentualVigente(storefront, hoje) is not { } percentual
            || !await NumeroElegivelAsync(pedidos, storefront.EmpresaId, chave, ct))
            throw new DescontoPrimeiroPedidoIndisponivelException();
        var desconto = DomainPedido.DescontoDe(subtotalDosPratos, percentual);
        if (descontoVisto is { } visto && Dinheiro.Arredondar(visto) != desconto)
            throw new DescontoPrimeiroPedidoIndisponivelException(desconto);
        return percentual;
    }
}
