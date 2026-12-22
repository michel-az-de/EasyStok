using System.Linq.Expressions;

namespace EasyStock.Domain.Sales;

/// <summary>
/// Pedido atrasado (#3294): marcado para uma hora que já passou e ainda não entregue, cancelado nem rascunho.
/// A mesma leitura do "atrasado" da urgência (<c>PedidoOrdering.PorUrgencia</c>). Pedido para agora (sem
/// <c>AgendadoParaEm</c>) nunca fica atrasado nesta regra.
/// <c>aguardando_aceite_canal</c> não atrasa: a loja ainda não aceitou o pedido do canal (iFood), então não há compromisso
/// de entrega na hora marcada; o que vence ali é o prazo de aceite, tratado à parte. Já <c>aguardando_pagamento</c> atrasa
/// de propósito: é pedido da própria loja, com hora combinada com o cliente, que a equipe precisa cobrar ou liberar.
/// </summary>
public static class RegraDeAtraso
{
    public static bool EstaAtrasado(string? status, DateTime? agendadoParaEm, DateTime agoraUtc) =>
        agendadoParaEm is { } marcado && marcado < agoraUtc
        && status is not (StatusPedidoMapper.Entregue or StatusPedidoMapper.Cancelado or StatusPedidoMapper.Rascunho or StatusPedidoMapper.AguardandoAceiteCanal);

    /// <summary>A mesma regra traduzível para SQL pelo EF.</summary>
    public static Expression<Func<Pedido, bool>> Pedido(DateTime agoraUtc) => p =>
        p.AgendadoParaEm != null && p.AgendadoParaEm < agoraUtc
        && p.Status != StatusPedidoMapper.Entregue
        && p.Status != StatusPedidoMapper.Cancelado
        && p.Status != StatusPedidoMapper.Rascunho
        && p.Status != StatusPedidoMapper.AguardandoAceiteCanal;
}
