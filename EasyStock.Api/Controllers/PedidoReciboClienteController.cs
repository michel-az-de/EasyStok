using EasyStock.Application.UseCases.Atendimento.Avisos;

namespace EasyStock.Api.Controllers;

/// <summary>#3538 (C1): o recibo do pedido ao cliente. Fala com o cliente: exige <see cref="Permissao.AtenderConversas"/>.</summary>
[ApiController]
[Route("api/pedidos")]
[Authorize(Policy = "Operador")]
[ValidateEmpresaId]
public sealed class PedidoReciboClienteController(
    EnviarReciboClienteUseCase useCase, ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    /// <summary>
    /// 200 com <c>situacao</c>, <c>pdfEnviado</c> e <c>conversaId</c>; 409 com o motivo no <c>code</c>
    /// (sem_celular, cliente_bloqueado, whatsapp_revogado, pedido_cancelado, pedido_rascunho,
    /// celular_de_outro_cliente, pagamento_pendente); 503 canal_indisponivel.
    /// </summary>
    [HttpPost("{pedidoId:guid}/recibo-cliente")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Enviar(Guid pedidoId, CancellationToken ct)
    {
        if (!currentUser.TemPermissao(Permissao.AtenderConversas)) return Forbid();
        if (!TryResolveEmpresaId(currentUser, null, out var empresaId, out var erro)) return erro!;
        try
        {
            return await useCase.ExecuteAsync(empresaId, pedidoId, currentUser.UsuarioId, ct) is { } recibo
                ? DataOk(recibo)
                : DataNotFound("Pedido não encontrado.");
        }
        catch (ReciboClienteRecusadoException ex)
        {
            var corpo = new ApiErrorResponse(new ApiError(ex.Codigo, ex.Message, null, null));
            return ex.Codigo == ReciboClienteRecusadoException.CanalIndisponivel
                ? StatusCode(StatusCodes.Status503ServiceUnavailable, corpo)
                : Conflict(corpo);
        }
    }
}
