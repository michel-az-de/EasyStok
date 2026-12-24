using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.UseCases.CancelarPedido;

namespace EasyStock.Application.UseCases.Pedidos.Cobranca;

/// <summary>
/// #3964: rotina da madrugada. O pedido do site que ficou em aguardando pagamento de um dia para o outro, com o link
/// vencido e sem pagamento, é cancelado e a vaga da janela volta. Decisao do Felipe em 22/12 (#3989): o pedido feito no site fecha mesmo com conversa; o criado pela equipe no atendimento segue com ela (#1889). O pago
/// ou pago a menor fica de fora (a regra do cancelamento exige o nível da dona) e quem espera credencial não é tocado.
/// Cross-tenant: o host lista com bypass de RLS e cancela um a um, cada um num escopo com o tenant dele.
/// </summary>
public sealed class CancelarPedidosNaoFinalizadosUseCase(
    ICobrancaPedidoRepository cobrancas, CancelarPedidoUseCase cancelarPedido, IMercadoPagoClient mercadoPago,
    ConfirmarPagamentoPedidoUseCase confirmar, TimeProvider relogio, ILogger<CancelarPedidosNaoFinalizadosUseCase> logger)
{
    public const int LotePadrao = 100;
    public const string Motivo = "nao_finalizado_na_noite";

    /// <summary>O corte é o início do dia de hoje em Brasília, em UTC: o que venceu ontem ou antes entra.</summary>
    public static DateTime CorteUtc(DateTime agoraUtc)
    {
        var hoje = HorarioBrasil.ConverterParaBrasilia(agoraUtc).Date;
        return agoraUtc - (HorarioBrasil.ConverterParaBrasilia(agoraUtc) - hoje);
    }

    public Task<IReadOnlyList<PedidoNaoFinalizado>> ListarAsync(CancellationToken ct = default)
    {
        var agora = relogio.GetUtcNow().UtcDateTime;
        return cobrancas.ListarPedidosNaoFinalizadosAsync(CorteUtc(agora), agora.AddHours(-24), LotePadrao, ct);
    }

    /// <remarks>O chamador fixa o tenant da empresa do item no escopo.</remarks>
    public async Task<bool> CancelarAsync(PedidoNaoFinalizado item, CancellationToken ct = default)
    {
        if (!await SemPagamentoNoProvedorAsync(item, ct))
        {
            logger.LogInformation("Pedido {PedidoId} não cancelado na noite: pagamento achado, em análise ou sem como conferir.", item.PedidoId);
            return false;
        }

        try
        {
            var resultado = await cancelarPedido.ExecuteAsync(new CancelarPedidoCommand(
                item.EmpresaId, item.PedidoId, UsuarioNome: "Sistema", Motivo: Motivo, Origem: "sistema",
                SoSeAguardandoPagamento: true));
            return resultado is not null;
        }
        catch (Exception ex) when (ex is RegraDeDominioVioladaException or UseCaseValidationException or UnauthorizedAccessException)
        {
            logger.LogInformation(ex, "Pedido {PedidoId} não cancelado na noite: {Motivo}", item.PedidoId, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// #4072: como o job da cobrança vencida, consulta o Mercado Pago antes de cancelar. Aprovado que o webhook perdeu é
    /// confirmado; em análise, ou com a credencial fora do alcance, o pedido fica. Provedor fora do ar propaga ao chamador.
    /// </summary>
    private async Task<bool> SemPagamentoNoProvedorAsync(PedidoNaoFinalizado item, CancellationToken ct)
    {
        var ultima = (await cobrancas.ListarDoPedidoAsync(item.EmpresaId, item.PedidoId, ct)).LastOrDefault(c => c.EhOnline);
        if (ultima is null) return true;
        var vencida = new CobrancaPedidoVencida(ultima.Id, item.EmpresaId, item.PedidoId, ultima.ContaRecebedoraId);
        return !await ConferirPagamentoPedidoUseCase.CredencialNaoAlcancaAsync(mercadoPago, vencida, ct)
            && (await ConferirPagamentoPedidoUseCase.ConsultarAsync(mercadoPago, confirmar, vencida, ct)).Situacao
                == ConferirPagamentoPedidoUseCase.SituacaoNaoEncontrado;
    }
}
