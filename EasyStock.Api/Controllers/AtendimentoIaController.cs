using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Application.UseCases.Common;
using Microsoft.AspNetCore.RateLimiting;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

/// <summary>IA por clique no console: sugere cadastro e monta a ficha a partir da conversa. Nunca envia nada ao cliente.</summary>
[SwaggerTag("Attendance AI on demand (console)")]
[ApiController]
[Route("api/atendimento/ia")]
[Authorize(Policy = "Operador")]
public class AtendimentoIaController(ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    /// <summary>#4074: sugestão de resposta ao cliente ou de nota para a equipe. 204 quando não há o que sugerir.</summary>
    [HttpPost("resposta")]
    [EnableRateLimiting("ai")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SugerirResposta([FromBody] SugestaoRespostaBody body,
        [FromServices] SugerirTextoAtendimentoUseCase sugestao, CancellationToken ct = default)
    {
        TipoSugestaoAtendimento? para = body?.Para switch
        {
            "resposta" => TipoSugestaoAtendimento.Resposta,
            "nota" => TipoSugestaoAtendimento.Nota,
            _ => null,
        };
        if (para is null) return DataBadRequest("para deve ser 'resposta' ou 'nota'.");
        try
        {
            var texto = await sugestao.ExecuteAsync(currentUser.EmpresaId, body!.ConversaId, para.Value, ct);
            return texto is null ? NoContent() : DataOk(new SugestaoRespostaResult(texto));
        }
        catch (SugestaoAtendimentoIndisponivelException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new ApiErrorResponse(new ApiError("ASSISTENTE_INDISPONIVEL", ex.Message, null, null)));
        }
        catch (ConversaNaoEncontradaException) { return DataNotFound("Conversa não encontrada."); }
    }

    [HttpPost("cadastro")]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> SugerirCadastro([FromBody] SugestaoCadastroBody body,
        [FromServices] SugerirCadastroConversaUseCase sugestao, CancellationToken ct = default)
    {
        try
        {
            return DataOk(await sugestao.ExecuteAsync(new(currentUser.EmpresaId, body?.ConversaId ?? Guid.Empty), ct));
        }
        catch (SugestaoCadastroIndisponivelException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new ApiErrorResponse(new ApiError("ASSISTENTE_INDISPONIVEL", ex.Message, null, null)));
        }
        catch (ConversaNaoEncontradaException) { return DataNotFound("Conversa não encontrada."); }
        catch (UseCaseValidationException ex) { return DataBadRequest(ex); }
    }

    [HttpPost("ficha")]
    [EnableRateLimiting("ai")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> MontarFicha([FromBody] MontagemFichaBody body,
        [FromServices] MontagemFichaUseCase montagem, CancellationToken ct = default)
    {
        try
        {
            return DataOk(await montagem.ExecuteAsync(new MontagemFichaCommand(currentUser.EmpresaId,
                body?.ConversaId ?? Guid.Empty, body?.Orientacao), ct));
        }
        catch (MontagemFichaIndisponivelException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new ApiErrorResponse(new ApiError("FICHA_IA_INDISPONIVEL", ex.Message, null, null)));
        }
        catch (ConversaNaoEncontradaException) { return DataNotFound("Conversa não encontrada."); }
        catch (UseCaseValidationException ex) { return DataBadRequest(ex); }
    }
}

public sealed record SugestaoRespostaBody(Guid ConversaId, string Para);
public sealed record SugestaoRespostaResult(string Texto);
public sealed record MontagemFichaBody(Guid ConversaId, string? Orientacao = null);
public sealed record SugestaoCadastroBody(Guid ConversaId);
