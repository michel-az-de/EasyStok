using EasyStock.Api.Authorization;
using EasyStock.Application.UseCases.Analytics.Dia;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

/// <summary>Os quatro números que o deck mostra (#3599). Só agregados, sem dado de cliente.</summary>
public sealed record PainelDeckResponse(int PedidosPendentes, decimal FaturamentoHoje, decimal SaldoCaixaAtual, bool CaixaAbertaHoje);

/// <summary>
/// Números do dia para o deck Ulanzi, só-leitura. Autentica pela chave <c>X-Painel-Deck-Api-Key</c> (policy
/// <c>PainelDeck</c>, sem JWT); a empresa vem da configuração da chave, nunca da query.
/// </summary>
[SwaggerTag("Painel do deck")]
[ApiController]
[Route("api/painel/deck")]
[Authorize(Policy = PainelDeckApiKeyAuthHandler.Policy)]
public sealed class PainelDeckController(ObterResumoDiaUseCase resumoDia, ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    [SwaggerOperation(Summary = "Day numbers for the deck: pending orders, revenue today, cash balance, cash open")]
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var r = await resumoDia.ExecuteAsync(new ObterResumoDiaCommand(currentUser.EmpresaId, null));
        return DataOk(new PainelDeckResponse(r.PedidosPendentes, r.FaturamentoHoje, r.SaldoCaixaAtual, r.CaixaAbertaHoje));
    }
}
