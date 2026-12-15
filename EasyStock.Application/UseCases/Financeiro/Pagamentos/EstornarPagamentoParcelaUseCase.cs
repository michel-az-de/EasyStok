using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Common;
using EasyStock.Application.UseCases.Caixa;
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
        if (pag.Status == StatusPagamentoParcela.Estornado) return true; // idempotente (retry pos-sucesso)

        try
        {
            pag.Estornar(cmd.UserId, cmd.Motivo);

            // Caixa (so-contabil, round-8): se o movimento do pagamento esta num dia ABERTO, soft-marca
            // in-place; se o dia ja foi FECHADO, NAO toca o periodo congelado — a reversao fica so no razao
            // (conta/parcela/pagamento). Sem compensatorio, sem bloqueio.
            if (pag.MovimentoCaixaId.HasValue)
            {
                var mov = await caixaRepo.GetMovimentoAsync(cmd.EmpresaId, pag.MovimentoCaixaId.Value);
                if (mov is not null && mov.EstornadoEm is null)
                {
                    // Só o movimento que o fechamento retratou fica intocado; o lançado depois de fechar é estornado.
                    var retratado = await CaixaFechadoGuard.RetratadoAsync(caixaRepo, cmd.EmpresaId, mov.DataMovimento, mov.LojaId);
                    if (!retratado)
                    {
                        mov.Estornar(cmd.UserId, cmd.UserNome,
                            cmd.Motivo ?? $"Estorno pagamento parcela {parcela.Numero}");
                        await caixaRepo.UpdateMovimentoAsync(mov);
                    }
                }
            }

            // #2095 (F2): em conta cancelada a parcela estornada fica cancelada e a conta não reabre.
            conta.ReavaliarParcelaAposEstorno(parcela, HorarioBrasil.HojeInstanteUtc());

            await contaRepo.AddEventoAsync(ContaFinanceiraEvento.ParaContaPagar(
                conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.PagamentoEstornado,
                descricao: cmd.Motivo,
                valorDepois: $"-R$ {pag.Valor:F2}",
                usuarioId: cmd.UserId, usuarioNome: cmd.UserNome,
                origem: "api"), ct);

            await contaRepo.UpdateAsync(conta, ct);
            await uow.CommitAsync();

            logger.LogInformation("Pagamento {PagId} estornado (parcela={ParcId}, CP={ContaId}, mov={MovId}).",
                pag.Id, parcela.Id, conta.Id, pag.MovimentoCaixaId);
            return true;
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
        var pixARemover = new List<CobrancaPixObsoleta>();
        var estornado = pedidos is null ? await EstornarAsync(cmd, pixARemover, ct)
            : await uow.ExecuteInTransactionSemRetryAsync(t => EstornarAsync(cmd, pixARemover, t), ct);
        if (pixARemover.Count > 0 && remocaoPix is not null) await remocaoPix.RemoverAsync(pixARemover);
        return estornado;
    }

    private async Task<bool> EstornarAsync(EstornarPagamentoParcelaReceberCommand cmd, List<CobrancaPixObsoleta> pixARemover, CancellationToken ct)
    {
        var parcela = await contaRepo.GetParcelaWithContaAsync(cmd.EmpresaId, cmd.ParcelaId, ct);
        if (parcela is null) return false;
        var conta = parcela.ContaReceber
                    ?? throw new UseCaseValidationException("Parcela orfa.");
        var pag = parcela.Pagamentos.FirstOrDefault(p => p.Id == cmd.PagamentoId);
        if (pag is null) return false;
        if (pag.Status == StatusPagamentoParcela.Estornado) return true; // idempotente (retry pos-sucesso)

        try
        {
            pag.Estornar(cmd.UserId, cmd.Motivo);

            // Caixa (so-contabil, round-8): dia ABERTO soft-marca in-place; dia FECHADO NAO toca o
            // periodo congelado (a reversao fica so no razao).
            if (pag.MovimentoCaixaId.HasValue)
            {
                var mov = await caixaRepo.GetMovimentoAsync(cmd.EmpresaId, pag.MovimentoCaixaId.Value);
                if (mov is not null && mov.EstornadoEm is null)
                {
                    // Só o movimento que o fechamento retratou fica intocado; o lançado depois de fechar é estornado.
                    var retratado = await CaixaFechadoGuard.RetratadoAsync(caixaRepo, cmd.EmpresaId, mov.DataMovimento, mov.LojaId);
                    if (!retratado)
                    {
                        mov.Estornar(cmd.UserId, cmd.UserNome,
                            cmd.Motivo ?? $"Estorno recebimento parcela {parcela.Numero}");
                        await caixaRepo.UpdateMovimentoAsync(mov);
                    }
                }
            }

            // #2095 (F2): em conta cancelada a parcela estornada fica cancelada e a conta não reabre.
            conta.ReavaliarParcelaAposEstorno(parcela, HorarioBrasil.HojeInstanteUtc());

            await contaRepo.AddEventoAsync(ContaFinanceiraEvento.ParaContaReceber(
                conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.PagamentoEstornado,
                descricao: cmd.Motivo,
                valorDepois: $"-R$ {pag.Valor:F2}",
                usuarioId: cmd.UserId, usuarioNome: cmd.UserNome,
                origem: "api"), ct);

            // #3783: sem a baixa, a conta do pedido volta a cobrar so o que o pedido ainda deve. A trava do pedido (a mesma do
            // pagamento dele) vem antes de ler o saldo: o pagamento simultaneo ve a conta paga e nao a ajusta.
            if (pedidos is not null && conta is { Origem: OrigemContaFinanceira.Pedido, OrigemRefId: { } pedidoId })
            {
                await pedidos.TravarAsync(cmd.EmpresaId, pedidoId, ct);
                if (await pedidos.GetByIdWithDetailsAsync(cmd.EmpresaId, pedidoId) is { } pedido)
                    await ContaReceberDoPedido.AjustarAoSaldoAsync(contaRepo, saldos, pedido, cmd.UserId, pixARemover, ct);
            }

            await contaRepo.UpdateAsync(conta, ct);
            await uow.CommitAsync();

            logger.LogInformation("Pagamento {PagId} (CR) estornado (parcela={ParcId}, CR={ContaId}, mov={MovId}).",
                pag.Id, parcela.Id, conta.Id, pag.MovimentoCaixaId);
            return true;
        }
        catch (RegraDeDominioVioladaException ex)
        {
            throw new UseCaseValidationException(ex.Message);
        }
    }
}
