using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3744: o pedido em andamento da conversa. É o vínculo da conversa (<see cref="Conversa.PedidoEmAndamentoId"/>), com o
/// mesmo cliente; sem vínculo, o último pedido do cliente quando a equipe o lançou (origem que não é do site nem do agente).
/// Conta só o que ainda está em cotação (antes da produção) e foi criado há no máximo 48 h.
/// </summary>
public static class PedidoEmAndamentoDaConversa
{
    /// <summary>Status antes da produção: o pedido ainda pode ser cotado, alterado ou cobrado.</summary>
    private static readonly StatusPedido[] EmCotacao =
        [StatusPedido.Rascunho, StatusPedido.AguardandoPagamento, StatusPedido.Aguardando, StatusPedido.AguardandoAprovacaoBaba, StatusPedido.AprovadoBaba];

    private static readonly TimeSpan IdadeMaxima = TimeSpan.FromHours(48);

    public static async Task<Pedido?> ResolverAsync(IPedidoRepository pedidos, Guid empresaId, Conversa conversa, DateTime agora, CancellationToken ct)
    {
        if (conversa.PedidoEmAndamentoId is { } vinculado
            && await pedidos.GetByIdWithDetailsAsync(empresaId, vinculado) is { } vinculo
            && vinculo.EmpresaId == empresaId && EmCotacaoAgora(vinculo, agora) && DoMesmoCliente(vinculo, conversa))
            return vinculo;

        if (conversa.ConferenciaDeVisitanteDoSite || conversa.ClienteId is not { } clienteId)
            return null;
        var ultimo = (await pedidos.ListByClienteAsync(empresaId, clienteId, max: 1)).FirstOrDefault();
        if (ultimo is null || !CriadoPelaEquipe(ultimo) || !EmCotacaoAgora(ultimo, agora))
            return null;
        return await pedidos.GetByIdWithDetailsAsync(empresaId, ultimo.Id);
    }

    /// <summary>Pedido lançado pela equipe (aplicativo, console, importação): não é do site nem do agente, que não cobra o que não cotou.</summary>
    public static bool CriadoPelaEquipe(Pedido pedido) =>
        pedido.Origem is not (OrigemPedido.Storefront or OrigemPedido.StorefrontGuest or OrigemPedido.WhatsApp);

    private static bool EmCotacaoAgora(Pedido pedido, DateTime agora) =>
        EmCotacao.Contains(pedido.StatusEnum) && agora - pedido.CriadoEm <= IdadeMaxima;

    private static bool DoMesmoCliente(Pedido pedido, Conversa conversa) =>
        conversa.ConferenciaDeVisitanteDoSite ? pedido.ClienteId is null : pedido.ClienteId == conversa.ClienteId;
}
