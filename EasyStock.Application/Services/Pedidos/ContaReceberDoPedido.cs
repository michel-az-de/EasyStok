using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.Services.Pedidos;

/// <summary>
/// #3759: ajusta a conta a receber gerada do pedido ao saldo que o pedido deve agora. Serve ao pagamento (o saldo cai) e
/// ao estorno (o saldo volta). Nao grava: o chamador faz o commit da propria transacao.
/// </summary>
public static class ContaReceberDoPedido
{
    public static async Task AjustarAoSaldoAsync(IContaReceberRepository? contas, SaldoFinanceiroPedido? saldos, Pedido pedido,
        Guid? userId, CancellationToken ct)
    {
        if (contas is null) return;
        var conta = await contas.GetByOrigemAsync(pedido.EmpresaId, OrigemContaFinanceira.Pedido, pedido.Id, ct);
        if (conta is null) return;
        var saldo = saldos is null ? pedido.AReceberPelosPagamentos : await saldos.AReceberAsync(pedido, ct);
        var vencimento = HorarioBrasil.CivilComoInstanteUtc(HorarioBrasil.Hoje().AddDays(7));
        if (conta.AjustarAoSaldoDoPedido(saldo, GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido, userId, vencimento))
            await contas.UpdateAsync(conta, ct);
    }
}
