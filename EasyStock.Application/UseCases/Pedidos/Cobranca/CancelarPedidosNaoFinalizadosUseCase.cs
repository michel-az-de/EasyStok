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
    ICobrancaPedidoRepository cobrancas, CancelarPedidoUseCase cancelarPedido, TimeProvider relogio,
    ILogger<CancelarPedidosNaoFinalizadosUseCase> logger)
{
    public const int LotePadrao = 100;
    public const string Motivo = "nao_finalizado_na_noite";

    /// <summary>O corte é o início do dia de hoje em Brasília, em UTC: o que venceu ontem ou antes entra.</summary>
    public static DateTime CorteUtc(DateTime agoraUtc)
    {
        var hoje = HorarioBrasil.ConverterParaBrasilia(agoraUtc).Date;
        return agoraUtc - (HorarioBrasil.ConverterParaBrasilia(agoraUtc) - hoje);
    }

    public Task<IReadOnlyList<PedidoNaoFinalizado>> ListarAsync(CancellationToken ct = default) =>
        cobrancas.ListarPedidosNaoFinalizadosAsync(CorteUtc(relogio.GetUtcNow().UtcDateTime), LotePadrao, ct);

    /// <remarks>O chamador fixa o tenant da empresa do item no escopo.</remarks>
    public async Task<bool> CancelarAsync(PedidoNaoFinalizado item)
    {
        try
        {
            var resultado = await cancelarPedido.ExecuteAsync(new CancelarPedidoCommand(
                item.EmpresaId, item.PedidoId, UsuarioNome: "Sistema", Motivo: Motivo, Origem: "sistema"));
            return resultado is not null;
        }
        catch (Exception ex) when (ex is RegraDeDominioVioladaException or UseCaseValidationException or UnauthorizedAccessException)
        {
            logger.LogInformation(ex, "Pedido {PedidoId} não cancelado na noite: {Motivo}", item.PedidoId, ex.Message);
            return false;
        }
    }
}
