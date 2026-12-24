using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

internal static class TravaDoPedidoDaConta
{
    /// <summary>
    /// #4032: a baixa da conta gerada de pedido muda o saldo dele, então toma a trava que o pagamento, o cancelamento
    /// e o estorno tomam. A ordem é sempre Caixa antes do pedido: chame depois de <c>TravarSaidasAsync</c>, nunca tome
    /// a trava do Caixa com a do pedido já tomada (deadlock). Quem chama relê a conta depois.
    /// </summary>
    public static Task TravarPedidoDaContaAsync(this IPedidoRepository? pedidos, ContaReceber conta, CancellationToken ct) =>
        pedidos is not null && conta is { Origem: OrigemContaFinanceira.Pedido, OrigemRefId: { } pedidoId }
            ? pedidos.TravarAsync(conta.EmpresaId, pedidoId, ct)
            : Task.CompletedTask;

    /// <summary>
    /// #4044: quita o pedido quando a baixa da conta zera o saldo dele. Chamar depois do commit da baixa (o saldo lê o
    /// banco) e dentro da mesma transação, com a trava do pedido já tomada. A empresa sai sempre da conta.
    /// </summary>
    public static async Task<EfeitosQuitacao?> QuitarPedidoDaContaAsync(this Lazy<QuitacaoPedido>? quitacao,
        IPedidoRepository? pedidos, ContaReceber conta, PagamentoParcela baixa, CancellationToken ct)
    {
        if (quitacao is null || pedidos is null
            || conta is not { Origem: OrigemContaFinanceira.Pedido, OrigemRefId: { } pedidoId }) return null;
        var pedido = await pedidos.GetByIdWithDetailsAsync(conta.EmpresaId, pedidoId);
        if (pedido is null || pedido.EmpresaId != conta.EmpresaId) return null;
        return await quitacao.Value.ConcluirPelaContaAsync(pedido, baixa, ct);
    }

    /// <summary>
    /// Revisão da PR 4088: a quitação é efeito da baixa, nunca condição dela. Falhou, a baixa já gravada fica: a
    /// transação volta ao ponto de salvamento (uma consulta com erro a aborta e o COMMIT viraria ROLLBACK calado), o
    /// que a quitação rastreou é descartado e o erro vai ao log para a equipe quitar o pedido à mão. Sem isto o Pix
    /// voltava atrás e a Efí reenviava sem fim.
    /// </summary>
    public static async Task<EfeitosQuitacao?> QuitarSemDesfazerABaixaAsync(this Lazy<QuitacaoPedido>? quitacao,
        IPedidoRepository? pedidos, ContaReceber conta, PagamentoParcela baixa, IUnitOfWork uow, ILogger logger,
        CancellationToken ct)
    {
        try
        {
            return await uow.ExecutarComPontoDeSalvamentoAsync("quitacao_pela_conta", async () =>
            {
                var quitado = await quitacao.QuitarPedidoDaContaAsync(pedidos, conta, baixa, ct);
                if (quitado is not null) await uow.CommitAsync();
                return quitado;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Baixa da conta {ContaId} gravada, mas o pedido {PedidoId} não foi quitado; quitar à mão",
                conta.Id, conta.OrigemRefId);
            uow.DescartarAlteracoesPendentes();
            return null;
        }
    }
}
