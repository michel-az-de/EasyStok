using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Common;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

public sealed record EstornarPagamentoParcelaPagarCommand(
    Guid EmpresaId,
    Guid ParcelaId,
    Guid PagamentoId,
    string? Motivo,
    Guid? UserId = null,
    string? UserNome = null);

public class EstornarPagamentoParcelaPagarUseCase(
    IContaPagarRepository contaRepo,
    ICaixaRepository caixaRepo,
    IUnitOfWork uow,
    ILogger<EstornarPagamentoParcelaPagarUseCase> logger)
{
    public async Task<bool> ExecuteAsync(EstornarPagamentoParcelaPagarCommand cmd, CancellationToken ct = default)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);
        ValidacaoFinanceira.Texto(cmd.Motivo, ValidacaoFinanceira.MotivoMax, "Motivo do estorno");
        var parcela = await contaRepo.GetParcelaWithContaAsync(cmd.EmpresaId, cmd.ParcelaId, ct);
        if (parcela is null) return false;
        var conta = parcela.ContaPagar
                    ?? throw new UseCaseValidationException("Parcela orfa.");
        var pag = parcela.Pagamentos.FirstOrDefault(p => p.Id == cmd.PagamentoId);
        if (pag is null) return false;

        try
        {
            return await uow.ExecuteInTransactionSemRetryAsync(async tx =>
            {
                // #378: a mesma trava do fechamento e da baixa. Relê atrás dela: o que terminou durante a espera já vale.
                await caixaRepo.TravarSaidasAsync(cmd.EmpresaId, conta.LojaId, tx);
                await contaRepo.RecarregarContaAsync(conta, tx);
                if (pag.Status == StatusPagamentoParcela.Estornado) return true; // idempotente (retry pos-sucesso)

                pag.Estornar(cmd.UserId, cmd.Motivo);
                await caixaRepo.EstornarMovimentoDaParcelaAsync(cmd.EmpresaId, pag, cmd.UserId, cmd.UserNome,
                    cmd.Motivo ?? $"Estorno pagamento parcela {parcela.Numero}");

                // #2095 (F2): em conta cancelada a parcela estornada fica cancelada e a conta não reabre.
                conta.ReavaliarParcelaAposEstorno(parcela, HorarioBrasil.HojeInstanteUtc());

                await contaRepo.AddEventoAsync(ContaFinanceiraEvento.ParaContaPagar(
                    conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.PagamentoEstornado,
                    descricao: cmd.Motivo,
                    valorDepois: $"-R$ {pag.Valor:F2}",
                    usuarioId: cmd.UserId, usuarioNome: cmd.UserNome,
                    origem: "api"), tx);

                await contaRepo.UpdateAsync(conta, tx);
                await uow.CommitAsync();

                logger.LogInformation("Pagamento {PagId} estornado (parcela={ParcId}, CP={ContaId}, mov={MovId}).",
                    pag.Id, parcela.Id, conta.Id, pag.MovimentoCaixaId);
                return true;
            }, ct);
        }
        catch (RegraDeDominioVioladaException ex)
        {
            throw new UseCaseValidationException(ex.Message);
        }
    }
}

public sealed record EstornarPagamentoParcelaReceberCommand(
    Guid EmpresaId,
    Guid ParcelaId,
    Guid PagamentoId,
    string? Motivo,
    Guid? UserId = null,
    string? UserNome = null);

public class EstornarPagamentoParcelaReceberUseCase(
    IContaReceberRepository contaRepo,
    ICaixaRepository caixaRepo,
    IUnitOfWork uow,
    ILogger<EstornarPagamentoParcelaReceberUseCase> logger,
    IPedidoRepository? pedidos = null,
    SaldoFinanceiroPedido? saldos = null,
    RemocaoCobrancaPix? remocaoPix = null)
{
    public async Task<bool> ExecuteAsync(EstornarPagamentoParcelaReceberCommand cmd, CancellationToken ct = default)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);
        ValidacaoFinanceira.Texto(cmd.Motivo, ValidacaoFinanceira.MotivoMax, "Motivo do estorno");
        var parcela = await contaRepo.GetParcelaWithContaAsync(cmd.EmpresaId, cmd.ParcelaId, ct);
        if (parcela is null) return false;
        var conta = parcela.ContaReceber
                    ?? throw new UseCaseValidationException("Parcela orfa.");
        var pag = parcela.Pagamentos.FirstOrDefault(p => p.Id == cmd.PagamentoId);
        if (pag is null) return false;

        var pixARemover = new List<CobrancaPixObsoleta>();
        try
        {
            await uow.ExecuteInTransactionSemRetryAsync(async tx =>
            {
                // #378: a mesma trava do fechamento e da baixa, sempre antes da do pedido (#4032). Relê atrás delas: o que
                // terminou durante a espera já vale.
                await caixaRepo.TravarSaidasAsync(cmd.EmpresaId, conta.LojaId, tx);
                await pedidos.TravarPedidoDaContaAsync(conta, tx);
                await contaRepo.RecarregarContaAsync(conta, tx);
                if (pag.Status == StatusPagamentoParcela.Estornado) return true; // idempotente (retry pos-sucesso)

                pag.Estornar(cmd.UserId, cmd.Motivo);
                await caixaRepo.EstornarMovimentoDaParcelaAsync(cmd.EmpresaId, pag, cmd.UserId, cmd.UserNome,
                    cmd.Motivo ?? $"Estorno recebimento parcela {parcela.Numero}");

                // #2095 (F2): em conta cancelada a parcela estornada fica cancelada e a conta não reabre.
                conta.ReavaliarParcelaAposEstorno(parcela, HorarioBrasil.HojeInstanteUtc());

                await contaRepo.AddEventoAsync(ContaFinanceiraEvento.ParaContaReceber(
                    conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.PagamentoEstornado,
                    descricao: cmd.Motivo,
                    valorDepois: $"-R$ {pag.Valor:F2}",
                    usuarioId: cmd.UserId, usuarioNome: cmd.UserNome,
                    origem: "api"), tx);

                // #3783: sem a baixa, a conta do pedido volta a cobrar so o que o pedido ainda deve. O saldo e lido com o
                // pedido travado: o pagamento simultaneo ve a conta paga e nao a ajusta.
                if (pedidos is not null && conta is { Origem: OrigemContaFinanceira.Pedido, OrigemRefId: { } pedidoId }
                    && await pedidos.GetByIdWithDetailsAsync(cmd.EmpresaId, pedidoId) is { } pedido)
                    await ContaReceberDoPedido.AjustarAoSaldoAsync(contaRepo, saldos, pedido, cmd.UserId, pixARemover, tx);

                await contaRepo.UpdateAsync(conta, tx);
                await uow.CommitAsync();

                logger.LogInformation("Pagamento {PagId} (CR) estornado (parcela={ParcId}, CR={ContaId}, mov={MovId}).",
                    pag.Id, parcela.Id, conta.Id, pag.MovimentoCaixaId);
                return true;
            }, ct);
        }
        catch (RegraDeDominioVioladaException ex)
        {
            throw new UseCaseValidationException(ex.Message);
        }
        if (pixARemover.Count > 0 && remocaoPix is not null) await remocaoPix.RemoverAsync(pixARemover);
        return true;
    }
}
