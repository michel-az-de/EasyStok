using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Common;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

[SwaggerTag("WhatsApp attendance configuration")]
[ApiController]
[Route("api/atendimento/configuracao")]
[Authorize(Policy = "Admin")]
public class AtendimentoConfiguracaoController(
    ObterConfiguracaoAtendimentoUseCase obterUseCase,
    AtualizarConfiguracaoAtendimentoUseCase atualizarUseCase,
    DefinirModeloRetomadaUseCase modeloRetomadaUseCase,
    ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    [SwaggerOperation(Summary = "Set the approved template that reopens a conversation after 24 h (S58, Admin only)",
        Description = "Nome vazio desliga a retomada. O modelo precisa estar aprovado na Meta com uma variável (o primeiro nome); na sessão web, precisa existir nas mensagens padrão da loja (#3415).")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [HttpPut("modelo-retomada")]
    public async Task<IActionResult> PutModeloRetomada([FromBody] ModeloRetomadaBody body)
    {
        try
        {
            return DataOk(await modeloRetomadaUseCase.ExecuteAsync(currentUser.EmpresaId, body?.Nome, body?.Idioma));
        }
        catch (UseCaseValidationException ex)
        {
            return DataBadRequest(ex);
        }
    }

    [SwaggerOperation(Summary = "Get WhatsApp attendance configuration (Admin only)",
        Description = "Devolve o padrão em memória quando a empresa ainda não tem registro — nunca 404.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [HttpGet]
    public async Task<IActionResult> Get()
        => DataOk(await obterUseCase.ExecuteAsync(new ObterConfiguracaoAtendimentoQuery(currentUser.EmpresaId)));

    [SwaggerOperation(Summary = "Update WhatsApp attendance configuration (Admin only)")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [HttpPut]
    public async Task<IActionResult> Put([FromBody] AtualizarConfiguracaoAtendimentoBody body)
    {
        try
        {
            var resultado = await atualizarUseCase.ExecuteAsync(new AtualizarConfiguracaoAtendimentoCommand(
                currentUser.EmpresaId,
                body.MensagemForaArea,
                body.RespiroMinutos,
                body.TempoPreparoPadraoMinutos,
                body.SlaRespostaMinutos,
                body.FraseFechoCanhoto));

            return DataOk(resultado);
        }
        catch (UseCaseValidationException ex)
        {
            return DataBadRequest(ex);
        }
    }
}

public sealed record AtualizarConfiguracaoAtendimentoBody(
    string? MensagemForaArea,
    int? RespiroMinutos,
    int? TempoPreparoPadraoMinutos,
    int? SlaRespostaMinutos = null,
    string? FraseFechoCanhoto = null);

public sealed record ModeloRetomadaBody(string? Nome, string? Idioma);
