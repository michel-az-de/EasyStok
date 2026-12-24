using System.Linq.Expressions;

namespace EasyStock.Application.UseCases.CriarPedido;

/// <summary>
/// Valores de <c>Pedido.Origem</c> (string, até 20 caracteres, ver <see cref="CriarPedidoCommand.Origem"/>).
/// </summary>
public static class OrigemPedido
{
    /// <summary>Checkout logado do site (<c>IniciarCheckoutUseCase</c>).</summary>
    public const string Storefront = "storefront";

    /// <summary>Checkout sem login do site (<c>IniciarCheckoutGuestUseCase</c>, #680).</summary>
    public const string StorefrontGuest = "storefront-guest";

    /// <summary>Pedido fechado na conversa do WhatsApp pela equipe (S10).</summary>
    public const string WhatsApp = "whatsapp";

    /// <summary>O chat do site conserva a origem do storefront; os demais canais mantêm a origem do atendimento.</summary>
    public static string DoCanal(EasyStock.Domain.Enums.Atendimento.CanalConversa canal) =>
        canal == EasyStock.Domain.Enums.Atendimento.CanalConversa.ChatSite ? Storefront : WhatsApp;

    /// <summary>
    /// #4072: o cliente fez sozinho no site. A origem não basta: o pedido que a equipe lança no chat do site também é
    /// <see cref="Storefront"/>, e o que o separa é o evento de criação (<see cref="PedidoEvento.TipoCriado"/>).
    /// </summary>
    public static readonly Expression<Func<EasyStock.Domain.Entities.Pedido, bool>> FeitoPeloClienteNoSite = p =>
        (p.Origem == Storefront || p.Origem == StorefrontGuest) && !p.Eventos.Any(e => e.Tipo == PedidoEvento.TipoCriado);
}
