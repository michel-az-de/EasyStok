using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.UseCases.RemoverItemPedido;

public sealed record RemoverItemPedidoCommand(
    Guid EmpresaId,
    Guid PedidoId,
    Guid ItemId,
    Guid? UsuarioId = null,
    string? UsuarioNome = null,
    string? Origem = "web");

public class RemoverItemPedidoUseCase(
    IPedidoRepository repo,
    PedidoEstoqueIntegrationService estoqueIntegration,
    IUnitOfWork uow,
    ILogger<RemoverItemPedidoUseCase> logger,
    SaldoFinanceiroPedido? saldos = null,
    ICobrancaPedidoRepository? cobrancas = null,
    ExpiracaoPreferenciaMercadoPago? expiracao = null)
{
    public async Task<PedidoResult?> ExecuteAsync(RemoverItemPedidoCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);
        UseCaseGuards.EnsureNotEmpty(cmd.PedidoId, "PedidoId");
        UseCaseGuards.EnsureNotEmpty(cmd.ItemId, "ItemId");

        var preferenciasSubstituidas = new List<string>();
        var resultado = await uow.ExecuteInTransactionSemRetryAsync(async ct =>
        {
            preferenciasSubstituidas.Clear();
            // dinheiro-2: a trava do pedido e a mesma do webhook de pagamento. Ler e checar o valor recebido so depois
            // dela evita remover o item de um pedido que acabou de receber pagamento.
            await repo.TravarAsync(cmd.EmpresaId, cmd.PedidoId, ct);
            return await RemoverAsync(cmd, preferenciasSubstituidas, ct);
        });

        // #3694 / #1717-8: o link substituido para de aceitar pagamento no provedor depois do commit (best-effort).
        if (expiracao is not null) await expiracao.ExpirarAsync(preferenciasSubstituidas, CancellationToken.None);
        return resultado;
    }

    private async Task<PedidoResult?> RemoverAsync(RemoverItemPedidoCommand cmd, List<string> preferenciasSubstituidas, CancellationToken ct)
    {
        var pedido = await repo.GetByIdWithDetailsAsync(cmd.EmpresaId, cmd.PedidoId);
        if (pedido == null) return null;
        if (pedido.EstaFinalizado)
            throw new UseCaseValidationException("Não é permitido alterar itens de pedido finalizado.");

        var item = pedido.Itens.FirstOrDefault(i => i.Id == cmd.ItemId);
        if (item == null) return CriarPedidoUseCase.Map(pedido);

        // #1724-5: com valor recebido, tirar item deixaria o total abaixo do pago sem devolução. A comanda do
        // cliente (ConfirmarAlteracaoComandaUseCase) confere o saldo e devolve; o DELETE direto não.
        // #2733: a quitação com crédito do cliente não grava PedidoPagamento (TotalPago = 0), então o
        // crédito aplicado também conta como valor recebido.
        if (pedido.TotalPago > 0m || await CreditoAplicadoAsync(pedido) > 0m)
            throw new CobrancaPedidoConflitoException(CobrancaPedidoConflitoException.ValorRecebido,
                "O pedido já tem valor recebido. Altere os itens pela comanda ou desfaça o pagamento antes de remover.");

        // #939: se o pedido já teve o estoque descontado (Pronto/Entregue), estornar o estoque
        // deste item ANTES de removê-lo — senão as unidades já baixadas ficariam perdidas (a
        // remoção tira o item da coleção e um cancelamento posterior, que itera pedido.Itens,
        // nunca o veria). DevolverItemAsync é idempotente. Mesmo CommitAsync (atômico).
        if (PedidoStateMachine.DescontaEstoque(pedido.StatusEnum))
            await estoqueIntegration.DevolverItemRemovidoAsync(pedido, item);

        // Remocao rastreada: o pedido veio tracked de GetByIdWithDetailsAsync e a FK
        // PedidoItem->Pedido e required+Cascade, entao remover da colecao marca o item
        // como Deleted e o DELETE sai no MESMO SaveChanges do RecalcularTotal + evento
        // (atomico). Antes havia um ExecuteDeleteAsync imediato (fora do UoW) que, se o
        // commit final falhasse, deixava o item apagado com o Total antigo inconsistente. #768
        pedido.Itens.Remove(item);
        pedido.RecalcularTotal();

        // dinheiro-2: a cobranca pendente guarda o total velho; cancela-la na mesma transacao impede o cliente de pagar
        // a mais pelo link antigo. A cobranca nova com o valor certo sai pelo fluxo normal de gerar cobranca.
        if (cobrancas is not null)
        {
            var agora = DateTime.UtcNow;
            var naEntrega = false;
            CobrancaPedido? pixDireto = null;
            foreach (var cobranca in (await cobrancas.ListarDoPedidoAsync(cmd.EmpresaId, pedido.Id, ct)).Where(c => c.EstaPendente))
            {
                // Mesmo padrao da comanda (ConfirmarAlteracaoComandaUseCase): o Pix na chave da loja segue combinado.
                if (cobranca.EhPixDireto) { pixDireto = cobranca; continue; }
                cobranca.Cancelar(GerarCobrancaPedidoUseCase.MotivoValorAlterado, agora);
                if (cobranca is { EhOnline: true, ReferenciaExterna: { } preferencia }) preferenciasSubstituidas.Add(preferencia);
                naEntrega |= !cobranca.EhOnline;
            }
            // Pedido sem pagamento (guarda acima): o saldo e o total novo. Combinado para pagar na entrega, a cobranca
            // pendente continua, com o valor certo (o canhoto depende dela para mostrar "nao pago").
            // O Pix na chave da loja com o valor velho deixaria o cliente pagar a mais: cancela quando o valor mudou (o cliente
            // gera outro com o saldo novo). Se o valor ainda confere, segue pendente.
            if (pixDireto is not null && (naEntrega || pedido.Total.Valor <= 0m || pixDireto.Valor != pedido.Total.Valor))
                pixDireto.Cancelar(GerarCobrancaPedidoUseCase.MotivoValorAlterado, agora);
            if (naEntrega && pedido.Total.Valor > 0m)
                await cobrancas.AddAsync(CobrancaPedido.CriarNaEntrega(cmd.EmpresaId, pedido.Id, pedido.Total.Valor, agora), ct);
        }

        await repo.AddEventoAsync(new PedidoEvento
        {
            Id = Guid.NewGuid(),
            PedidoId = pedido.Id,
            Tipo = "item_removed",
            UsuarioId = cmd.UsuarioId,
            UsuarioNome = cmd.UsuarioNome,
            Origem = cmd.Origem,
            OcorridoEm = DateTime.UtcNow,
            Detalhes = $"-{item.Quantidade} {item.Nome} ({item.Subtotal.ToString("C", Cultura.PtBr)})"
        });

        await repo.UpdateAsync(pedido);
        await uow.CommitAsync();

        logger.LogInformation("Pedido {Id}: item {Item} removido, novo total {Total}.",
            pedido.Id, item.Nome, pedido.Total);
        return CriarPedidoUseCase.Map(pedido);
    }

    private async Task<decimal> CreditoAplicadoAsync(Domain.Entities.Pedido pedido) =>
        saldos is null ? 0m : (await saldos.ConsultarAsync(pedido, CancellationToken.None)).CupomAplicado;
}
