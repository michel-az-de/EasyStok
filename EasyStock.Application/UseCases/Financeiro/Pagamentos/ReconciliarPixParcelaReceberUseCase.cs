using System.Globalization;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

/// <summary>
/// Reconcilia uma parcela CR via Pix. Usado:
/// 1. Pelo <see cref="WebhookPixController"/> quando recebe notificacao Efi.
/// 2. Pelo <c>ContaReceberPixReconciliacaoJob</c> horario consultando gateway.
///
/// <para>Idempotente:</para>
/// - Se ja existe pagamento confirmado com mesmo Txid, no-op.
/// - Se valor pago diverge da parcela, registra com valor recebido (parcial).
/// </summary>
public sealed record ReconciliarPixParcelaReceberCommand(
    string Txid,
    decimal? ValorPagoEfi = null,
    DateTime? PagoEm = null,
    string? E2eId = null,
    // #2095 (F3): a baixa manual informa a empresa de quem chama e a parcela da rota; o webhook e o job não.
    Guid? EmpresaId = null,
    Guid? ParcelaIdEsperada = null);

public sealed record ReconciliarPixResult(
    Guid? PagamentoId,
    Guid? ParcelaId,
    Guid? ContaId,
    string? StatusParcela,
    string? StatusConta,
    bool Reconciliado,
    string? Motivo);

public class ReconciliarPixParcelaReceberUseCase(
    IContaReceberRepository contaRepo,
    ICaixaRepository caixaRepo,
    IEfiPixService pix,
    IUnitOfWork uow,
    ILogger<ReconciliarPixParcelaReceberUseCase> logger,
    IPedidoRepository? pedidos = null,
    Lazy<QuitacaoPedido>? quitacao = null,
    ITenantContextAccessor? tenant = null)
{
    public async Task<ReconciliarPixResult> ExecuteAsync(ReconciliarPixParcelaReceberCommand cmd, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cmd.Txid))
            return new ReconciliarPixResult(null, null, null, null, null, false, "txid vazio");

        var parcela = await contaRepo.GetParcelaByEfiTxidAsync(cmd.Txid, ct);
        if (parcela is null)
            return new ReconciliarPixResult(null, null, null, null, null, false, "parcela nao encontrada");
        // A busca por txid ignora o filtro de empresa (o webhook não tem sessão): na baixa manual, txid de outra
        // empresa ou de outra parcela é tratado como inexistente.
        if ((cmd.EmpresaId.HasValue && parcela.EmpresaId != cmd.EmpresaId.Value)
            || (cmd.ParcelaIdEsperada.HasValue && parcela.Id != cmd.ParcelaIdEsperada.Value))
            return new ReconciliarPixResult(null, null, null, null, null, false, "txid nao pertence a esta parcela");

        var conta = parcela.ContaReceber;
        if (conta is null)
            return new ReconciliarPixResult(null, parcela.Id, null, null, null, false, "parcela orfa");

        if (JaProcessado(parcela, conta, cmd.Txid) is { } repetido) return repetido;

        // Se nao recebemos valor, consultar Efi
        decimal valorPago;
        DateTime pagoEm;
        if (cmd.ValorPagoEfi.HasValue && cmd.ValorPagoEfi.Value > 0m)
        {
            valorPago = cmd.ValorPagoEfi.Value;
            pagoEm = cmd.PagoEm ?? DateTime.UtcNow;
        }
        else
        {
            var efi = await pix.ConsultarCobrancaAsync(cmd.Txid, ct);
            if (efi.Status != EfiCobrancaStatus.Concluida)
                return new ReconciliarPixResult(null, parcela.Id, conta.Id,
                    parcela.Status.ToString(), conta.Status.ToString(), false,
                    $"status efi={efi.Status}");
            if (!efi.ValorPago.HasValue || efi.ValorPago.Value <= 0m)
                return new ReconciliarPixResult(null, parcela.Id, conta.Id,
                    parcela.Status.ToString(), conta.Status.ToString(), false, "valor zero");
            valorPago = efi.ValorPago.Value;
            pagoEm = efi.PagoEm ?? DateTime.UtcNow;
        }

        // #4044: webhook e job não têm claim; sem o tenant, o filtro global zera pedido, cobranças e saldo. O override vale
        // para o escopo inteiro, então é redefinido a cada txid.

        // #4044: webhook e job não têm claim; sem o tenant, o filtro global zera pedido, cobranças e saldo. O override vale
        // para o escopo inteiro, então é redefinido a cada txid.
        tenant?.SetCurrentTenant(conta.EmpresaId);

        try
        {
            EfeitosQuitacao? quitado = null;
            var resultado = await uow.ExecuteInTransactionSemRetryAsync(async tx =>
            {
                // #2763: o Pix de parcela entra no Caixa como o recebimento manual (#2736): toma a trava que o
                // fechamento também toma, e o instante do movimento é lido depois dela, nunca antes.
                await caixaRepo.TravarSaidasAsync(conta.EmpresaId, conta.LojaId, tx);
                await pedidos.TravarPedidoDaContaAsync(conta, tx);
                // #4032: quem segurava as travas pode ter baixado, estornado ou cancelado; tudo abaixo sai da releitura.
                await contaRepo.RecarregarContaAsync(conta, tx);
                if (JaProcessado(parcela, conta, cmd.Txid) is { } feitoNaEspera) return feitoNaEspera;

                // Tolerancia: se valor pago for menor que saldo da parcela (cliente pagou parcial), aceitar
                // Se valor pago > saldo, cap no saldo (preserva invariante)
                var aplicado = Math.Min(valorPago, parcela.Saldo);
                var excedente = valorPago - aplicado;
                if (excedente > 0m)
                    // Sem o txid: na baixa manual ele vem do corpo da requisição (CodeQL, log de entrada do usuário).
                    logger.LogWarning("Pix acima do saldo: parcela={ParcId} pago={Pago} saldo={Saldo}; excedente registrado na linha do tempo da conta",
                        parcela.Id, valorPago, parcela.Saldo);
                // #2736: o que passou do saldo entrou na conta bancária e não vira crédito no Extrato: fica na linha do
                // tempo da conta, para quem concilia o banco devolver ou lançar o valor.
                Task RegistrarExcedenteAsync() => contaRepo.AddEventoAsync(ContaFinanceiraEvento.ParaContaReceber(
                    conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.PixReconciliado,
                    descricao: $"Pix excedente de {excedente.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} " +
                               $"a devolver ou conciliar: o Pix foi de {valorPago.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} " +
                               $"e a parcela aceitou {aplicado.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} (txid={cmd.Txid})",
                    origem: "webhook"), ct);

                if (aplicado <= 0m)
                {
                    // #4032: parcela quitada antes do Pix. Nenhum pagamento grava o txid, então o job de hora em hora volta:
                    // o próprio evento é a marca de que este txid já foi registrado. Marco vazio = vale qualquer data.
                    if (!await contaRepo.ExisteEventoAposMarcoAsync(conta.EmpresaId, conta.Id,
                            TipoEventoContaFinanceira.PixReconciliado, $"(txid={cmd.Txid})", string.Empty, ct))
                    {
                        await RegistrarExcedenteAsync();
                        await uow.CommitAsync();
                    }
                    return new ReconciliarPixResult(null, parcela.Id, conta.Id,
                        parcela.Status.ToString(), conta.Status.ToString(), false, "saldo zero");
                }

                var pagamento = PagamentoParcela.CriarConfirmado(
                    conta.EmpresaId, TipoLadoFinanceiro.Receber,
                    aplicado, "pix", DataUtc.ParaUtc(pagoEm),
                    "EfiPix", cmd.Txid, "Reconciliado via Pix Efi");
                parcela.RegistrarPagamento(pagamento, HorarioBrasil.HojeInstanteUtc());

                var mov = MovimentoCaixa.Criar(
                    conta.EmpresaId, "entrada", aplicado,
                    dataMovimento: DateTime.UtcNow,
                    lojaId: conta.LojaId);
                mov.Descricao = $"Pix recebido — parcela {parcela.Numero}/{conta.Parcelas.Count} — {conta.Descricao}";
                mov.Metodo = "pix";
                mov.Categoria = "contas-a-receber";
                mov.Referencia = ReferenciaDeParcela.DoPix("cr", conta.Id, parcela.Id, cmd.Txid);
                mov.Origem = "webhook";

                await caixaRepo.AddMovimentoAsync(mov);
                pagamento.AssociarMovimentoCaixa(mov.Id);

                conta.AtualizarStatusPorParcelas();

                await contaRepo.AddEventoAsync(ContaFinanceiraEvento.ParaContaReceber(
                    conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.PixReconciliado,
                    descricao: $"Pix reconciliado: R$ {aplicado:F2} (txid={cmd.Txid})",
                    origem: "webhook"), ct);

                if (excedente > 0m) await RegistrarExcedenteAsync();

                await contaRepo.UpdateAsync(conta, ct);
                await uow.CommitAsync();
                quitado = await quitacao.QuitarPedidoDaContaAsync(pedidos, conta, pagamento, tx);
                if (quitado is not null) await uow.CommitAsync();

                logger.LogInformation("Pix reconciliado: parcela={ParcId} txid={Txid} valor={Valor}",
                    parcela.Id, cmd.Txid, aplicado);

                return new ReconciliarPixResult(
                    pagamento.Id, parcela.Id, conta.Id,
                    parcela.Status.ToString(), conta.Status.ToString(), true, null);
            }, ct);
            if (quitado is not null) await quitacao!.Value.PublicarAsync(conta.EmpresaId, quitado, CancellationToken.None);
            return resultado;
        }
        catch (RegraDeDominioVioladaException ex)
        {
            // O rollback não limpa o rastreamento: sem isto, o próximo txid do mesmo POST gravaria o marco e o pedido.pago.
            uow.DescartarAlteracoesPendentes();
            return new ReconciliarPixResult(null, parcela.Id, conta.Id,
                parcela.Status.ToString(), conta.Status.ToString(), false, ex.Message);
        }
    }

    // Idempotencia: o txid ja gerou pagamento. #2501: o estornado tambem conta; o estorno mantem o txid na
    // parcela e o indice unico do txid barraria um segundo pagamento a cada rodada do job.
    private static ReconciliarPixResult? JaProcessado(ParcelaReceber parcela, ContaReceber conta, string txid)
    {
        var feito = parcela.Pagamentos.FirstOrDefault(p => p.GatewayProvedor == "EfiPix" && p.GatewayTransactionId == txid);
        return feito is null ? null : new ReconciliarPixResult(null, parcela.Id, conta.Id,
            parcela.Status.ToString(), conta.Status.ToString(), false,
            feito.Status == StatusPagamentoParcela.Estornado ? "pix estornado" : "ja reconciliado");
    }
}
