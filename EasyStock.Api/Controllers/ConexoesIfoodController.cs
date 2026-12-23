using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.Integracoes;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

/// <summary>
/// Conexão da loja com o iFood (F1.1, #3857): consultar, conectar e desconectar. Rota própria, separada do
/// PUT de chaves em <c>/api/integracoes</c>. A empresa vem sempre do JWT. O merchant que já é de outra empresa
/// responde 409 neutro, sem dizer de quem é. O teste confere o merchant no iFood e grava a saúde (#3968).
/// </summary>
[SwaggerTag("iFood connection")]
[ApiController]
[Route("api/conexoes/ifood")]
[Authorize(Policy = "Admin")]
public class ConexoesIfoodController(
    ConsultarConexaoIntegracaoUseCase consultarUseCase,
    ConectarConexaoIntegracaoUseCase conectarUseCase,
    DesconectarConexaoIntegracaoUseCase desconectarUseCase,
    TestarConexaoIntegracaoUseCase testarUseCase,
    ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    private const string Provedor = EasyStock.Domain.Integration.ProvedoresIntegracao.Ifood;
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
        Description = "Fica em produção. Com o cliente iFood ligado, a loja é conferida entre as autorizadas e a conexão nasce saudável e verificada; com o cliente desligado, fica sem teste e sem conferência. Religar a mesma loja em somente consulta mantém a saúde (#3917). O identificador é o UUID do merchant. 400 CONEXAO_MERCHANT_NAO_AUTORIZADO se o merchant não está entre as lojas autorizadas e 400 CONEXAO_CONFERENCIA_INDISPONIVEL se o iFood não pôde ser consultado. 409 se o merchant já estiver vinculado a outra loja (sem dizer qual) ou se trocar de loja com pedido aberto, ou se a conexão mudou durante o salvamento. O corpo traz o code estável (CONEXAO_INDISPONIVEL, CONEXAO_PEDIDO_ABERTO, CONEXAO_ALTERADA).")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPut]
    public async Task<IActionResult> Conectar([FromBody] ConectarIfoodBody body, CancellationToken ct)
    {
        if (currentUser.EmpresaId == Guid.Empty) return DataBadRequest(EmpresaObrigatoria);
        try
        {
            return DataOk(await conectarUseCase.ExecuteAsync(
                new ConectarConexaoIntegracaoCommand(currentUser.EmpresaId, Provedor, body.IdentificadorExterno ?? ""), ct));
        }
        catch (UseCaseValidationException ex)
        {
            return Falha(ex);
        }
    }

    [SwaggerOperation(Summary = "Test the iFood connection",
        Description = "Confere no iFood que o merchant segue entre as lojas autorizadas e grava a saúde (saudavel ou falhando). 404 CONEXAO_NAO_ENCONTRADA sem conexão; 409 CONEXAO_INDISPONIVEL se o merchant já é de outra loja; 400 CONEXAO_CONFERENCIA_INDISPONIVEL se o iFood não pôde ser consultado.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPost("testar")]
    public async Task<IActionResult> Testar(CancellationToken ct)
    {
        if (currentUser.EmpresaId == Guid.Empty) return DataBadRequest(EmpresaObrigatoria);
        try
        {
            return DataOk(await testarUseCase.ExecuteAsync(new TestarConexaoIntegracaoCommand(currentUser.EmpresaId, Provedor), ct));
        }
        catch (UseCaseValidationException ex) when (ex.Code == ConexaoIntegracaoErros.NaoEncontrada)
        {
            return DataNotFound(ex);
        }
        catch (UseCaseValidationException ex)
        {
            return Falha(ex);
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
            return DataOk(await desconectarUseCase.ExecuteAsync(new DesconectarConexaoIntegracaoCommand(currentUser.EmpresaId, Provedor), ct));
        }
        catch (UseCaseValidationException ex)
        {
            return Falha(ex);
        }
    }

    /// <summary>Um só lugar para o código do caso de uso virar status: 404, 409 ou 400 (B-10).</summary>
    private IActionResult Falha(UseCaseValidationException ex) => ex.Code switch
    {
        ConexaoIntegracaoErros.NaoEncontrada => DataNotFound(ex),
        ConexaoIntegracaoErros.Indisponivel or ConexaoIntegracaoErros.PedidoAberto or ConexaoIntegracaoErros.ConexaoAlterada => DataConflict(ex),
        _ => DataBadRequest(ex),
    };
}

public sealed record ConectarIfoodBody(string? IdentificadorExterno);
