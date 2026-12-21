using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.Integracoes;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

/// <summary>
/// Conexão da loja com o iFood (F1.1, #3857): consultar, conectar e desconectar. Rota própria, separada do
/// PUT de chaves em <c>/api/integracoes</c>. A empresa vem sempre do JWT. O merchant que já é de outra empresa
/// responde 409 neutro, sem dizer de quem é. Testar e a saúde entram com a F1.2.
/// </summary>
[SwaggerTag("iFood connection")]
[ApiController]
[Route("api/conexoes/ifood")]
[Authorize(Policy = "Admin")]
public class ConexoesIfoodController(
    ConsultarConexaoIntegracaoUseCase consultarUseCase,
    ConectarConexaoIntegracaoUseCase conectarUseCase,
    DesconectarConexaoIntegracaoUseCase desconectarUseCase,
    ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    private const string Provedor = "ifood";
    private const string EmpresaObrigatoria = "EmpresaId é obrigatório.";

    [SwaggerOperation(Summary = "Get the store's iFood connection (data is null if never connected)")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [HttpGet]
    public async Task<IActionResult> Consultar(CancellationToken ct)
    {
        if (currentUser.EmpresaId == Guid.Empty) return DataBadRequest(EmpresaObrigatoria);
        return DataOk(await consultarUseCase.ExecuteAsync(currentUser.EmpresaId, Provedor, ct));
    }

    [SwaggerOperation(Summary = "Connect the store to an iFood merchant",
        Description = "Fica em produção e sem teste; religar a mesma loja em somente consulta mantém a saúde (#3917). O identificador é o UUID do merchant. 409 se o merchant já estiver vinculado a outra loja (sem dizer qual) ou se trocar de loja com pedido aberto, ou se a conexão mudou durante o salvamento. O corpo traz o code estável (CONEXAO_INDISPONIVEL, CONEXAO_PEDIDO_ABERTO, CONEXAO_ALTERADA).")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPut]
    public async Task<IActionResult> Conectar([FromBody] ConectarIfoodBody body, CancellationToken ct)
    {
        if (currentUser.EmpresaId == Guid.Empty) return DataBadRequest(EmpresaObrigatoria);
        try
        {
            await conectarUseCase.ExecuteAsync(
                new ConectarConexaoIntegracaoCommand(currentUser.EmpresaId, Provedor, body.IdentificadorExterno ?? ""), ct);
            return DataOk(await consultarUseCase.ExecuteAsync(currentUser.EmpresaId, Provedor, ct));
        }
        catch (UseCaseValidationException ex) when (ex.Code is ConexaoIntegracaoEntrada.CodigoIndisponivel or ConexaoIntegracaoEntrada.CodigoPedidoAberto
            or ConexaoIntegracaoEntrada.CodigoConexaoAlterada)
        {
            return DataConflict(ex);
        }
        catch (UseCaseValidationException ex)
        {
            return DataBadRequest(ex);
        }
    }

    [SwaggerOperation(Summary = "Disconnect the store from iFood",
        Description = "Com pedido aberto do iFood vira somente consulta; chamar de novo sem pedido aberto desliga e libera o merchant. 404 CONEXAO_NAO_ENCONTRADA sem conexão; 409 CONEXAO_ALTERADA se a conexão mudou durante o salvamento.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpDelete]
    public async Task<IActionResult> Desconectar(CancellationToken ct)
    {
        if (currentUser.EmpresaId == Guid.Empty) return DataBadRequest(EmpresaObrigatoria);
        try
        {
            await desconectarUseCase.ExecuteAsync(new DesconectarConexaoIntegracaoCommand(currentUser.EmpresaId, Provedor), ct);
            return DataOk(await consultarUseCase.ExecuteAsync(currentUser.EmpresaId, Provedor, ct));
        }
        catch (UseCaseValidationException ex) when (ex.Code == ConexaoIntegracaoEntrada.CodigoNaoEncontrada)
        {
            return DataNotFound(ex);
        }
        catch (UseCaseValidationException ex) when (ex.Code == ConexaoIntegracaoEntrada.CodigoConexaoAlterada)
        {
            return DataConflict(ex);
        }
    }
}

public sealed record ConectarIfoodBody(string? IdentificadorExterno);
