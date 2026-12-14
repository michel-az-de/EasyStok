using System.Globalization;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Services.Pedidos;

/// <summary>
/// #3759: ajusta a conta a receber gerada do pedido ao saldo que o pedido deve agora. Serve ao pagamento (o saldo cai) e
/// ao estorno (o saldo volta). Nao grava: o chamador faz o commit da propria transacao. Grava na conta o evento de quem
/// cancelou, reabriu ou ajustou e devolve em <c>cobrancasPixARemover</c> o txid das cobrancas Efi que a mudanca tornou
/// obsoletas (a parcela perde o Pix aqui; o chamador remove na Efi depois do commit, por <see cref="UseCases.Financeiro.Pagamentos.RemocaoCobrancaPix"/>).
/// </summary>
public static class ContaReceberDoPedido
{
    public static async Task AjustarAoSaldoAsync(IContaReceberRepository? contas, SaldoFinanceiroPedido? saldos, Pedido pedido,
        Guid? userId, ICollection<string> cobrancasPixARemover, CancellationToken ct)
    {
        if (contas is null) return;
        var conta = await contas.GetByOrigemAsync(pedido.EmpresaId, OrigemContaFinanceira.Pedido, pedido.Id, ct);
        if (conta is null) return;
        // #3783: pedido cancelado nao deve nada; sem isto, devolver o pagamento dele reabria a conta.
        var saldo = pedido.StatusEnum == StatusPedido.Cancelado ? 0m
            : saldos is null ? pedido.AReceberPelosPagamentos : await saldos.AReceberAsync(pedido, ct);
        var vencimento = HorarioBrasil.CivilComoInstanteUtc(HorarioBrasil.Hoje().AddDays(7));
        var statusAntes = conta.Status;
        var antes = conta.Parcelas.ToDictionary(p => p.Id, p => (p.Status, p.Valor));
        if (!conta.AjustarAoSaldoDoPedido(saldo, GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido, userId, vencimento))
            return;

        var (tipo, descricao) = (statusAntes, conta.Status) switch
        {
            (not StatusContaFinanceira.Cancelada, StatusContaFinanceira.Cancelada) =>
                (TipoEventoContaFinanceira.Cancelada, $"Conta cancelada pelo pedido: {GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido}."),
            (StatusContaFinanceira.Cancelada or StatusContaFinanceira.Paga, _) =>
                (TipoEventoContaFinanceira.Reaberta, "Conta reaberta: o saldo do pedido voltou."),
            (_, StatusContaFinanceira.Paga) =>
                (TipoEventoContaFinanceira.ParcelaAjustada, "Conta encerrada no valor já recebido: o pedido não deve mais." + RecebidoAMais(conta.TotalRecebido - saldo)),
            _ => (TipoEventoContaFinanceira.ParcelaAjustada, "Parcela ajustada ao saldo do pedido."),
        };
        var (valorAntes, valorDepois) = (Texto(antes.Values.Where(v => v.Status is not StatusParcela.Cancelada).Sum(v => v.Valor)),
            Texto(conta.Parcelas.Where(p => p.Status is not StatusParcela.Cancelada).Sum(p => p.Valor)));
        await contas.AddEventoAsync(Evento(conta, tipo, descricao, userId, valorAntes, valorDepois), ct);

        foreach (var parcela in conta.Parcelas.Where(p => !string.IsNullOrWhiteSpace(p.EfiTxid)))
        {
            if (!antes.TryGetValue(parcela.Id, out var anterior) || anterior.Status is StatusParcela.Cancelada or StatusParcela.Paga) continue;
            if (parcela.Status != StatusParcela.Cancelada && parcela.Valor == anterior.Valor) continue;
            var txid = parcela.EfiTxid!;
            parcela.LimparPix();
            cobrancasPixARemover.Add(txid);
            await contas.AddEventoAsync(Evento(conta, TipoEventoContaFinanceira.PixLimpado,
                $"Pix da parcela {parcela.Numero} (txid {txid}) retirado: a cobranca nao vale mais.", userId), ct);
        }
        await contas.UpdateAsync(conta, ct);
    }

    private static string RecebidoAMais(decimal valor) => valor <= 0m ? ""
        : $" Entraram {valor.ToString("C", Cultura.PtBr)} a mais, somando a conta e o pedido: confira se é para devolver.";

    private static string Texto(decimal valor) => valor.ToString("0.00", CultureInfo.InvariantCulture);

    private static ContaFinanceiraEvento Evento(ContaReceber conta, TipoEventoContaFinanceira tipo, string descricao, Guid? userId,
        string? valorAntes = null, string? valorDepois = null) =>
        ContaFinanceiraEvento.ParaContaReceber(conta.EmpresaId, conta.Id, tipo, descricao, valorAntes, valorDepois,
            usuarioId: userId, origem: "pedido");
}
