using EasyStock.Api.Authorization;
using EasyStock.Application.UseCases.Analytics.Dia;
using EasyStock.Application.UseCases.Painel;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

/// <summary>
/// O que o deck mostra (#3599, #3746). Só agregados, sem dado de cliente; horários em UTC. <c>ProximoAgendadoEm</c> e
/// <c>AguardandoDesde</c> são nulos quando não há pedido agendado por vir nem conversa esperando.
/// </summary>
public sealed record PainelDeckResponse(
    int PedidosPendentes, decimal FaturamentoHoje, decimal SaldoCaixaAtual, bool CaixaAbertaHoje,
    DateTime? ProximoAgendadoEm, int PedidosAtrasados, int ConversasAguardando, DateTime? AguardandoDesde);

/// <summary>
/// Números do dia para o deck Ulanzi, só-leitura. Autentica pela chave <c>X-Painel-Deck-Api-Key</c> (policy
/// <c>PainelDeck</c>, sem JWT); a empresa vem da configuração da chave, nunca da query.
/// </summary>
[SwaggerTag("Painel do deck")]
[ApiController]
[Route("api/painel/deck")]
[Authorize(Policy = PainelDeckApiKeyAuthHandler.Policy)]
public sealed class PainelDeckController(
    ObterResumoDiaUseCase resumoDia, ObterPulsoDaLojaUseCase pulsoDaLoja, ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    [SwaggerOperation(Summary = "Numbers for the deck: pending orders, revenue today, cash balance, cash open, next scheduled order, late orders, chats waiting")]
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var r = await resumoDia.ExecuteAsync(new ObterResumoDiaCommand(currentUser.EmpresaId, null));
        var pulso = await pulsoDaLoja.ExecuteAsync(new ObterPulsoDaLojaCommand(currentUser.EmpresaId), ct);
        return DataOk(new PainelDeckResponse(
            r.PedidosPendentes, r.FaturamentoHoje, r.SaldoCaixaAtual, r.CaixaAbertaHoje,
            pulso.ProximoAgendadoEm, pulso.PedidosAtrasados, pulso.ConversasAguardando, pulso.AguardandoDesde));
    }
}
