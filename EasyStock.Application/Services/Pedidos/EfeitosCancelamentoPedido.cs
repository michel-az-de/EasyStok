using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Services.Pedidos;

/// <summary>
/// Efeitos de um pedido que passou a Cancelado, comuns a todo caminho de cancelamento
/// (<c>CancelarPedidoUseCase</c> e a troca de status genérica do KDS/PWA). #1506: antes só o
/// primeiro cancelava a ContaReceber e nenhum dos dois liberava a vaga da janela de entrega, que
/// seguia "esgotada" no site.
///   1. Encerra a ContaReceber gerada do pedido (#4031): sem baixa cancela; com baixa fecha no valor recebido, sem cobrar o
///      resto, e os Pix das parcelas que mudaram voltam em <c>CobrancasPixARemover</c>. O recebido não vira devolução
///      automática: o estorno da baixa é cascata maior (EstornarPagamentoParcela).
///   2. Libera a <c>VagaOcupada</c> da janela (idempotente).
/// Não commita: compõe na unidade de trabalho do chamador.
/// </summary>
public class EfeitosCancelamentoPedido(
    IContaReceberRepository contaReceberRepo,
    IVagaOcupadaRepository vagaOcupadaRepo,
    ILogger<EfeitosCancelamentoPedido> logger,
    SaldoFinanceiroPedido? saldos = null, ICreditoClienteComandaRepository? creditos = null,
    IViagemRepository? viagens = null)
{
    /// <summary>
    /// #3611: a regra única de "tem pagamento" para cancelar ou recusar: total pago, cobrança paga ou saldo alocado
    /// (o cupom aplicado entra no alocado; o devolvido como crédito sai). O console lê o resultado, não refaz a conta.
    /// </summary>
    public static bool TemPagamento(decimal totalPago, bool cobrancaPaga, decimal? alocado) =>
        totalPago > 0 || cobrancaPaga || alocado > 0;

    public static void ExigirPermissao(bool temPagamento, NivelAcesso nivel)
    {
        if (temPagamento && nivel is not (NivelAcesso.Gerente or NivelAcesso.Admin or NivelAcesso.SuperAdmin))
            throw new UnauthorizedAccessException("Só a dona ou um gerente pode cancelar pedido com pagamento, inclusive parcial.");
    }

    /// <summary>#3800: tipo do evento da trilha com o aviso de valor recebido que sobrou na conta; sobrevive ao timeout do POST.</summary>
    public const string EventoAvisoCancelamento = "cancelamento_com_recebido";

    public static PedidoEvento EventoDoAviso(Pedido pedido, string aviso, Guid? usuarioId, string? usuarioNome, DateTime ocorridoEm) => new()
    {
        Id = Guid.NewGuid(), PedidoId = pedido.Id, Tipo = EventoAvisoCancelamento, Detalhes = aviso,
        UsuarioId = usuarioId, UsuarioNome = usuarioNome, Origem = "sistema", OcorridoEm = ocorridoEm
    };

    /// <summary>#3800: o que o cancelamento fez com a conta e o aviso ao operador quando sobra valor recebido nela.</summary>
    public readonly record struct Resultado(bool ContaCancelada, string? Aviso = null)
    {
        /// <summary>#4031: Pix das parcelas que o cancelamento tirou da cobrança; quem commita remove na Efí depois (<c>RemocaoCobrancaPix</c>).</summary>
        public IReadOnlyCollection<CobrancaPixObsoleta> CobrancasPixARemover { get; init; } = [];
    }

    /// <returns>Se a ContaReceber do pedido foi cancelada agora, o aviso de valor recebido que sobrou nela (#3800) e o Pix a remover na Efí (#4031).</returns>
    public async Task<Resultado> AplicarAsync(Pedido pedido, string? motivo, Guid? usuarioId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        if (pedido.StatusEnum != StatusPedido.Cancelado)
            throw new InvalidOperationException("Os efeitos do cancelamento exigem o pedido ja Cancelado: a conta a receber se ajusta ao saldo dele.");
        var motivoTexto = string.IsNullOrWhiteSpace(motivo) ? "Pedido cancelado" : motivo;

        await vagaOcupadaRepo.LiberarPorPedidoAsync(pedido.EmpresaId, pedido.Id, $"Pedido cancelado: {motivoTexto}", ct);
        // estoque-03: o pedido cancelado sai da viagem; a da logística contratada tem o retorno próprio e não é mexida.
        if (viagens is not null && await viagens.ObterAtivaDoPedidoAsync(pedido.EmpresaId, pedido.Id, ct) is { } viagem
            && !await viagens.VinculadaLogisticaAsync(pedido.EmpresaId, viagem.Id, ct))
            viagem.RetirarParadaDePedidoCancelado(pedido.Id, DateTime.UtcNow);
        // Créditos usados voltam à carteira; recebimentos em dinheiro seguem a devolução existente.
        if (saldos is not null && creditos is not null && pedido.ClienteId is { } clienteId
            && await creditos.ObterPorOperacaoAsync(pedido.EmpresaId, pedido.Id, ct) is null)
        {
            var saldo = await saldos.ConsultarAsync(pedido, ct);
            var devolver = Math.Min(Math.Max(0, saldo.CupomAplicado - saldo.ConvertidoEmCupom), Math.Max(0, saldo.AlocadoPeloPedido));
            if (devolver > 0) await creditos.AddAsync(CreditoClienteComanda.Criar(pedido.EmpresaId, clienteId,
                pedido.Id, pedido.Id, devolver, DateTime.UtcNow), ct);
        }

        var contaReceber = await contaReceberRepo.GetByOrigemAsync(
            pedido.EmpresaId, OrigemContaFinanceira.Pedido, pedido.Id, ct);
        if (contaReceber is null || contaReceber.Status == StatusContaFinanceira.Cancelada) return new(false);
        // #3800: o recebido (pagamento estornado já saiu da soma) não vira devolução sozinho; o operador precisa saber que falta estornar.
        var recebido = contaReceber.TotalRecebido;
        var aviso = recebido > 0m
            ? $"Pedido cancelado, mas a conta tem {recebido.ToString("C", Cultura.PtBr)} recebidos. Estorne o pagamento em Financeiro, Contas a receber, Parcelas e histórico."
            : null;

        // #4031: a mesma regra do pagamento e do estorno (ContaReceberDoPedido): pedido cancelado nao deve nada, entao a conta
        // sem baixa cancela e a com baixa fecha no recebido, sem cobrar o resto. O Pix das parcelas que mudaram sai da parcela
        // aqui; quem commita remove na Efi depois.
        var pixARemover = new List<CobrancaPixObsoleta>();
        var mudou = await ContaReceberDoPedido.AjustarAoSaldoAsync(contaReceberRepo, saldos, pedido, usuarioId, pixARemover, ct, motivo);
        if (mudou && recebido > 0m && contaReceber.Status == StatusContaFinanceira.Paga)
            logger.LogWarning("Pedido {Id} cancelado: ContaReceber {CrId} tem {Recebido} recebidos e fecha nesse valor; a baixa nao vira devolucao sozinha, estorne-a se for devolver.",
                pedido.Id, contaReceber.Id, recebido);
        return new(mudou && contaReceber.Status == StatusContaFinanceira.Cancelada, aviso) { CobrancasPixARemover = pixARemover };
    }
}
