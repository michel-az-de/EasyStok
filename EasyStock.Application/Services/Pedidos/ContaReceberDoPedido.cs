using System.Globalization;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Services.Pedidos;

/// <summary>
/// #3759: ajusta a conta a receber gerada do pedido ao saldo que o pedido deve agora. Serve ao pagamento (o saldo cai) e
/// ao estorno (o saldo volta). Nao grava: o chamador faz o commit da propria transacao. Grava na conta o evento de quem
/// cancelou, reabriu ou ajustou e devolve em <c>cobrancasPixARemover</c> o txid das cobrancas Efi que a mudanca tornou
/// obsoletas (a parcela perde o Pix aqui; o chamador remove na Efi depois do commit, por <see cref="UseCases.Financeiro.Pagamentos.RemocaoCobrancaPix"/>).
/// Devolve se ha algo a gravar.
/// </summary>
public static class ContaReceberDoPedido
{
    /// <summary>#3783: motivo da conta encerrada porque o pedido foi cancelado; esta nao reabre.</summary>
    public const string MotivoPedidoCancelado = "Pedido cancelado.";

    /// <summary>#3881: marco gravado quando o excedente foi devolvido (so por movimentacao de dinheiro); o aviso seguinte e de excedente novo.</summary>
    public const string ExcedenteDevolvido = "Excedente devolvido: a conta voltou ao que o pedido deve.";

    private const string TrechoAvisoAMais = "a mais, somando a conta e o pedido";

    private const string DescricaoEncerrada = "Conta encerrada no valor já recebido: o pedido não deve mais.";

    public static async Task<bool> AjustarAoSaldoAsync(IContaReceberRepository? contas, SaldoFinanceiroPedido? saldos, Pedido pedido,
        Guid? userId, ICollection<CobrancaPixObsoleta> cobrancasPixARemover, CancellationToken ct, string? motivoDoPedido = null)
    {
        if (contas is null) return false;
        var conta = await contas.GetByOrigemAsync(pedido.EmpresaId, OrigemContaFinanceira.Pedido, pedido.Id, ct);
        if (conta is null) return false;
        // #3783: pedido cancelado nao deve nada; sem isto, devolver o pagamento dele reabria a conta.
        var cancelado = pedido.StatusEnum == StatusPedido.Cancelado;
        var motivo = cancelado ? MotivoPedidoCancelado : GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido;
        var saldo = cancelado ? 0m
            : saldos is null ? pedido.AReceberPelosPagamentos : await saldos.AReceberPeloPedidoAsync(pedido, ct);
        var vencimento = HorarioBrasil.CivilComoInstanteUtc(HorarioBrasil.Hoje().AddDays(7));
        var statusAntes = conta.Status;
        var antes = conta.Parcelas.ToDictionary(p => p.Id, p => (p.Status, p.Valor, p.DataVencimento));
        var mudou = conta.AjustarAoSaldoDoPedido(saldo, motivo, userId, vencimento);
        var aMais = conta.Status == StatusContaFinanceira.Paga ? conta.TotalRecebido - saldo : 0m;
        var avisoAMais = $"Entraram {aMais.ToString("C", Cultura.PtBr)} a mais, somando a conta e o pedido: confira se é para devolver.";
        // Pedido cancelado: o recebido nao e "a mais", e o que entrou antes do cancelamento e so sai por estorno da baixa.
        var avisoRecebidoAntes = $"Recebido antes do cancelamento: {conta.TotalRecebido.ToString("C", Cultura.PtBr)}. Estorne a baixa para devolver ao cliente.";
        if (!mudou)
        {
            // A conta ja estava paga e o pedido recebeu de novo: nada a ajustar, mas alguem precisa saber.
            // #3834: o aviso do excedente corrente (texto simples ou combinado ao encerramento) nao se repete. #3881: a devolucao
            // que zera o excedente grava o marco ExcedenteDevolvido; so avisos depois dele contam, e um excedente novo avisa de novo.
            if (cancelado) return false;
            if (aMais <= 0m)
            {
                if (!await contas.ExisteEventoAposMarcoAsync(conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.ParcelaAjustada, TrechoAvisoAMais, ExcedenteDevolvido, ct)) return false;
                await contas.AddEventoAsync(Evento(conta, TipoEventoContaFinanceira.ParcelaAjustada, ExcedenteDevolvido, userId), ct);
                return true;
            }
            if (await contas.ExisteEventoAposMarcoAsync(conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.ParcelaAjustada, avisoAMais, ExcedenteDevolvido, ct)) return false;
            await contas.AddEventoAsync(Evento(conta, TipoEventoContaFinanceira.ParcelaAjustada, avisoAMais, userId), ct);
            return true;
        }

        var (tipo, descricao) = (statusAntes, conta.Status) switch
        {
            (not StatusContaFinanceira.Cancelada, StatusContaFinanceira.Cancelada) =>
                (TipoEventoContaFinanceira.Cancelada, $"Conta cancelada pelo pedido: {motivo}"),
            (StatusContaFinanceira.Cancelada or StatusContaFinanceira.Paga, _) =>
                (TipoEventoContaFinanceira.Reaberta, "Conta reaberta: o saldo do pedido voltou." + string.Concat(conta.Parcelas
                    .Where(p => antes.TryGetValue(p.Id, out var era) && era.DataVencimento != p.DataVencimento)
                    .Select(p => $" Vencimento da parcela {p.Numero} mudou de {antes[p.Id].DataVencimento:dd/MM/yyyy} para {p.DataVencimento:dd/MM/yyyy}."))),
            (_, StatusContaFinanceira.Paga) =>
                (TipoEventoContaFinanceira.ParcelaAjustada, DescricaoEncerrada + (cancelado ? " " + avisoRecebidoAntes : aMais > 0m ? " " + avisoAMais : "")),
            _ => (TipoEventoContaFinanceira.ParcelaAjustada, "Parcela ajustada ao saldo do pedido."),
        };
        var (valorAntes, valorDepois) = (Texto(antes.Values.Where(v => v.Status is not StatusParcela.Cancelada).Sum(v => v.Valor)),
            Texto(conta.Parcelas.Where(p => p.Status is not StatusParcela.Cancelada).Sum(p => p.Valor)));
        // #4031: o motivo da conta e sempre o do pedido cancelado; o que o operador escreveu fica na descricao do evento.
        if (cancelado && !string.IsNullOrWhiteSpace(motivoDoPedido)) descricao += $" Motivo do cancelamento do pedido: {motivoDoPedido}";
        await contas.AddEventoAsync(Evento(conta, tipo, descricao, userId, valorAntes, valorDepois), ct);

        foreach (var parcela in conta.Parcelas.Where(p => !string.IsNullOrWhiteSpace(p.EfiTxid)))
        {
            // A paga que segue paga tem o mesmo valor; a que volta a cobrar mudou, e o QR antigo pode estar ativo (baixa manual).
            if (!antes.TryGetValue(parcela.Id, out var anterior) || anterior.Status is StatusParcela.Cancelada) continue;
            if (parcela.Status != StatusParcela.Cancelada && parcela.Valor == anterior.Valor) continue;
            var txid = parcela.EfiTxid!;
            parcela.LimparPix();
            cobrancasPixARemover.Add(new(conta.EmpresaId, parcela.Id, txid));
            await contas.AddEventoAsync(Evento(conta, TipoEventoContaFinanceira.PixLimpado,
                $"Pix da parcela {parcela.Numero} (txid {txid}) retirado: a cobranca nao vale mais.", userId), ct);
        }
        await contas.UpdateAsync(conta, ct);
        return true;
    }

    private static string Texto(decimal valor) => valor.ToString("0.00", CultureInfo.InvariantCulture);

    private static ContaFinanceiraEvento Evento(ContaReceber conta, TipoEventoContaFinanceira tipo, string descricao, Guid? userId,
        string? valorAntes = null, string? valorDepois = null) =>
        ContaFinanceiraEvento.ParaContaReceber(conta.EmpresaId, conta.Id, tipo, descricao, valorAntes, valorDepois,
            usuarioId: userId, origem: "pedido");
}
