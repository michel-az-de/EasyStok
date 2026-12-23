using EasyStock.Api.Configuration;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using Microsoft.AspNetCore.RateLimiting;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

[SwaggerTag("Enderecos")]
[ApiController]
[Route("api/enderecos")]
[Authorize]
[ValidateEmpresaId]
public class EnderecosController(
    SugerirEnderecosUseCase sugerirUseCase,
    ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    [SwaggerOperation(Summary = "Suggest addresses by CEP or street name")]
    [HttpGet("sugestoes")]
    [Authorize(Policy = "Operador")]
    [EnableRateLimiting(SugestaoEnderecoRateLimit.Politica)]
    public async Task<IActionResult> Sugestoes(
        [FromQuery] string? texto, [FromQuery] Guid? empresaId, CancellationToken ct)
    {
        if (!TryResolveEmpresaId(currentUser, empresaId, out var emp, out var err)) return err!;
        var itens = await sugerirUseCase.ExecuteAsync(new SugerirEnderecosInput(emp, texto), ct);
        return DataOk<IEnumerable<SugestaoEnderecoResult>>(itens);
    }
}
