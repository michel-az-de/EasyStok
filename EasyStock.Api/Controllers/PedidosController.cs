using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.AdicionarItemPedido;
using EasyStock.Application.UseCases.AtualizarStatusPedido;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.FinalizarVendaBalcao;
using EasyStock.Application.UseCases.ListarPedidosCliente;
using EasyStock.Application.UseCases.ObterPedidoDetalhes;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Application.UseCases.RemoverItemPedido;
using EasyStock.Application.UseCases.RemoverPagamentoPedido;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Api.Middleware;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

[SwaggerTag("Pedidos (encomendas)")]
[ApiController]
[Route("api/pedidos")]
[Authorize]
[ValidateEmpresaId]
public class PedidosController(
    CriarPedidoUseCase criarUseCase,
    AtualizarStatusPedidoUseCase statusUseCase,
    CancelarPedidoUseCase cancelarUseCase,
    AlterarAgendamentoPedidoUseCase agendamentoUseCase,
    ListarPedidosUseCase listarUseCase,
    ObterPedidoDetalhesUseCase obterUseCase,
    AdicionarItemPedidoUseCase addItemUseCase,
    RemoverItemPedidoUseCase removeItemUseCase,
    RegistrarPagamentoPedidoUseCase addPagUseCase,
    RemoverPagamentoPedidoUseCase removePagUseCase,
    FinalizarVendaBalcaoUseCase finalizarBalcaoUseCase,
    ICurrentUserAccessor currentUser,
    IIdempotencyKeyRepository idempotencia,
    IOptions<Microsoft.AspNetCore.Mvc.JsonOptions> json) : EasyStockControllerBase
{
    [SwaggerOperation(Summary = "List orders (paginated, filterable)")]
    [HttpGet]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> GetAll(
        [FromQuery] Guid? empresaId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null,
        [FromQuery] Guid? clienteId = null,
        [FromQuery] DateTime? desde = null,
        [FromQuery] DateTime? ate = null,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = "criadoem",
        [FromQuery] string? order = "desc",
        [FromQuery] DateTime? entregaDesde = null,
        [FromQuery] DateTime? entregaAte = null,
        [FromQuery] bool sinais = false)
    {
        if (!TryResolveEmpresaId(currentUser, empresaId, out var emp, out var err)) return err!;
        var (p, sz) = NormalisePage(page, pageSize);
        var result = await listarUseCase.ExecuteAsync(new ListarPedidosQuery(
            emp, p, sz, status, clienteId, DataUtc.InicioDoPeriodoUtc(desde), DataUtc.FimDoPeriodoUtc(ate), search, sort, NormaliseOrder(order),
            DataUtc.InicioDoPeriodoUtc(entregaDesde), DataUtc.FimDoPeriodoUtc(entregaAte), sinais));
        return DataPaged(result.Items, result.Total, result.Page, result.PageSize);
    }

    [SwaggerOperation(Summary = "Get order details (items + events + payments)")]
    [HttpGet("{id}")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> GetById(Guid id, [FromQuery] Guid? empresaId, CancellationToken ct = default)
    {
        if (!TryResolveEmpresaId(currentUser, empresaId, out var emp, out var err)) return err!;
        var result = await obterUseCase.ExecuteAsync(new ObterPedidoDetalhesQuery(emp, id), ct);
        return result == null ? DataNotFound("Pedido não encontrado.") : DataOk(result);
    }

    [SwaggerOperation(Summary = "Create order")]
    [HttpPost]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> Create([FromBody] CriarPedidoCommand command)
    {
        if (!TryResolveEmpresaId(currentUser, command.EmpresaId, out var emp, out var err)) return err!;
        var result = await criarUseCase.ExecuteAsync(command with
        {
            EmpresaId = emp,
            CriadoPorUserId = currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
            Origem = command.Origem ?? "web"
        });
        return DataCreated($"/api/pedidos/{result.Id}", result);
    }

    [SwaggerOperation(Summary = "Venda balcao atomica: cliente+produto+entrada+pedido+saida+pagamento numa transacao")]
    [HttpPost("balcao")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> CreateBalcao([FromBody] FinalizarVendaBalcaoCommand command)
    {
        if (!TryResolveEmpresaId(currentUser, command.EmpresaId, out var emp, out var err)) return err!;
        var result = await finalizarBalcaoUseCase.ExecuteAsync(command with
        {
            EmpresaId = emp,
            CriadoPorUserId = currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
            // #1547: mesmo motivo de AddPagamento. O nome vai para o autor do pagamento; o do corpo só
            // vale quando a sessão não traz nome.
            CriadoPorNome = NomeDaSessao() ?? command.CriadoPorNome
        });
        return DataCreated($"/api/pedidos/{result.PedidoId}", result);
    }

    [SwaggerOperation(Summary = "Update order status (aguardando→preparando→pronto→entregue)")]
    [HttpPatch("{id}/status")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] AtualizarStatusPedidoCommand command)
    {
        if (!TryResolveEmpresaId(currentUser, command.EmpresaId, out var emp, out var err)) return err!;
        var result = await statusUseCase.ExecuteAsync(command with
        {
            EmpresaId = emp,
            Id = id,
            UsuarioId = currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
            UsuarioNome = User?.Identity?.Name,
            Origem = command.Origem ?? "web",
            NivelSolicitante = currentUser.Nivel
        });
        return result == null ? DataNotFound("Pedido não encontrado.") : DataOk(result);
    }

    [SwaggerOperation(Summary = "Cancel order")]
    [HttpPost("{id}/cancelar")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> Cancelar(Guid id, [FromBody] CancelarPedidoCommand command)
    {
        if (!TryResolveEmpresaId(currentUser, command.EmpresaId, out var emp, out var err)) return err!;
        var result = await cancelarUseCase.ExecuteAsync(command with
        {
            EmpresaId = emp,
            Id = id,
            UsuarioId = currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
            UsuarioNome = User?.Identity?.Name,
            Origem = command.Origem ?? "web",
            NivelSolicitante = currentUser.Nivel
        });
        return result == null ? DataNotFound("Pedido não encontrado.") : DataOk(result);
    }

    [SwaggerOperation(Summary = "Alter or remove scheduling date")]
    [HttpPatch("{id}/agendamento")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> AlterarAgendamento(Guid id, [FromBody] AlterarAgendamentoPedidoCommand command)
    {
        if (!TryResolveEmpresaId(currentUser, command.EmpresaId, out var emp, out var err)) return err!;
        var result = await agendamentoUseCase.ExecuteAsync(command with
        {
            EmpresaId = emp,
            PedidoId = id,
            UsuarioId = currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
            Origem = command.Origem ?? "web"
        });
        return result == null ? DataNotFound("Pedido não encontrado.") : DataOk(result);
    }

    // ── Itens ──────────────────────────────────────────────────────

    [SwaggerOperation(Summary = "Add item to order")]
    [HttpPost("{id}/itens")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> AddItem(Guid id, [FromBody] AdicionarItemPedidoCommand command)
    {
        if (!TryResolveEmpresaId(currentUser, command.EmpresaId, out var emp, out var err)) return err!;
        var result = await addItemUseCase.ExecuteAsync(command with
        {
            EmpresaId = emp,
            PedidoId = id,
            UsuarioId = currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
            Origem = command.Origem ?? "web"
        });
        return result == null ? DataNotFound("Pedido não encontrado.") : DataOk(result);
    }

    [SwaggerOperation(Summary = "Remove item")]
    [HttpDelete("{id}/itens/{itemId}")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> RemoveItem(Guid id, Guid itemId, [FromQuery] Guid? empresaId)
    {
        if (!TryResolveEmpresaId(currentUser, empresaId, out var emp, out var err)) return err!;
        try
        {
            var result = await removeItemUseCase.ExecuteAsync(new RemoverItemPedidoCommand(
                emp, id, itemId,
                currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
                null, "web"));
            return result == null ? DataNotFound("Pedido não encontrado.") : DataOk(result);
        }
        catch (CobrancaPedidoConflitoException ex)
        {
            // #1724-5: valor recebido não some com o item; a comanda confere a devolução.
            return DataConflict(ex.Message, ex.Codigo);
        }
    }

    // ── Pagamentos ─────────────────────────────────────────────────

    [SwaggerOperation(Summary = "Register payment (parcial ou total)")]
    [HttpPost("{id}/pagamentos")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> AddPagamento(Guid id, [FromBody] RegistrarPagamentoPedidoCommand command,
        CancellationToken ct = default)
    {
        if (!TryResolveEmpresaId(currentUser, command.EmpresaId, out var emp, out var err)) return err!;
        var entradaId = HttpContext?.Items[IdempotencyMiddleware.EntradaDaRequisicao] as Guid?;
        try
        {
            var result = await addPagUseCase.ExecuteAsync(command with
            {
                EmpresaId = emp,
                PedidoId = id,
                RegistradoPorUserId = currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
                // Autor vem da sessão: o nome do corpo falsificava a trilha e, como "Mercado Pago",
                // criava um recebimento que nenhuma devolução aceitava.
                RegistradoPorNome = NomeDaSessao(),
                Origem = "web",
                ConfirmadoPeloProvedor = false
            }, ct, entradaId is null ? null : GuardarReciboAsync,
                entradaId is null ? null : RecuperarReciboAsync);
            return result == null ? DataNotFound("Pedido não encontrado.") : DataOk(result);
        }
        catch (CobrancaPedidoConflitoException ex)
        {
            // #4169: o que falta receber mudou enquanto a pessoa registrava; a tela decide pelo código e mostra quanto falta.
            return Conflict(new ApiErrorResponse(new ApiError(ex.Codigo, ex.Message, null, null)
            {
                Details = new { aReceber = ex.AReceber },
            }));
        }

        Task GuardarReciboAsync(PedidoResult resposta, CancellationToken token)
        {
            var corpo = JsonSerializer.Serialize(((ObjectResult)DataOk(resposta)).Value, json.Value.JsonSerializerOptions);
            return idempotencia.MarcarConcluidoAsync(entradaId!.Value, StatusCodes.Status200OK,
                Encoding.UTF8.GetByteCount(corpo) <= IdempotencyMiddleware.CacheMaxBytes ? corpo : null, token);
        }

        async Task<PedidoResult?> RecuperarReciboAsync(CancellationToken token)
        {
            // #1940-5: a entrada é gravada pelo IdempotencyMiddleware com a empresa do token, não com a do corpo
            // (diferem com o SuperAdmin agindo em outra empresa). A conferência abaixo continua com a do corpo.
            var recibo = await idempotencia.ObterConcluidoAsync(entradaId!.Value, currentUser.EmpresaId, token);
            if (recibo is null) return null;
            if (string.IsNullOrEmpty(recibo.RespostaJson))
                throw new UseCaseValidationException("Recebimento já registrado. Atualize o pedido antes de tentar de novo.");
            var resposta = JsonSerializer.Deserialize<ApiResponse<PedidoResult>>(recibo.RespostaJson, json.Value.JsonSerializerOptions)?.Data;
            if (resposta is null || resposta.EmpresaId != emp || resposta.Id != id)
                throw new UseCaseValidationException("Recibo de recebimento inválido. Atualize o pedido.");
            Response.Headers["X-Idempotent-Replay"] = "true";
            return resposta;
        }
    }

    [SwaggerOperation(Summary = "Remove payment")]
    [HttpDelete("{id}/pagamentos/{pagamentoId}")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> RemovePagamento(Guid id, Guid pagamentoId, [FromQuery] Guid? empresaId)
    {
        if (!TryResolveEmpresaId(currentUser, empresaId, out var emp, out var err)) return err!;
        var result = await removePagUseCase.ExecuteAsync(new RemoverPagamentoPedidoCommand(
            emp, id, pagamentoId,
            currentUser.UsuarioId != Guid.Empty ? currentUser.UsuarioId : null,
            NomeDaSessao(), "web", currentUser.Nivel));
        return result == null ? DataNotFound("Pedido não encontrado.") : DataOk(result);
    }

    // O nome do usuário aceita 150 caracteres; a coluna do autor do pagamento, 120.
    private string? NomeDaSessao()
    {
        var nome = User?.FindFirst("nome")?.Value;
        return nome is { Length: > 120 } ? nome[..120] : nome;
    }
}
