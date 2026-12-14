using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Storefront.Checkout;
using EasyStock.Application.UseCases.Storefront.Pedidos;
using EasyStock.Domain.Exceptions.Storefront;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Net.Http.Headers;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers.Storefront;

/// <summary>
/// Endpoint autenticado de listagem de pedidos do cliente storefront
/// (TASK-EZ-PEDIDOS-001 — consumido por <c>casa-da-baba/meus-pedidos.html</c>).
///
/// <para>
/// Exige cookie <c>__Host-cdb_session</c> com o <c>sid</c> (Guid) da sessão ativa
/// — mesmo mecanismo do <see cref="CheckoutController"/>. Sem cookie ou sessão
/// inválida → 401. Tenant resolvido via slug na rota.
/// </para>
/// </summary>
[SwaggerTag("Storefront Pedidos")]
[ApiController]
[Route("api/storefront/{slug}/pedidos")]
[AllowAnonymous]
[TenantDoStorefront]
public sealed class PedidosClienteController(
    ListarPedidosClienteUseCase listarUseCase,
    ObterPedidoClienteUseCase obterUseCase,
    ObterPedidoGuestUseCase obterGuestUseCase,
    AcompanhamentoTokenService acompanhamentoTokenService,
    IClienteSessionRepository clienteSessionRepository,
    TimeProvider timeProvider) : EasyStockControllerBase
{
    private const string SessionCookieName = "__Host-cdb_session";

    /// <summary>
    /// Lista os pedidos do cliente autenticado, ordenados por CriadoEm DESC.
    /// MVP retorna no máximo 50 pedidos (clamp do use case).
    /// </summary>
    [SwaggerOperation(
        Summary = "Listar pedidos do cliente",
        Description = "Retorna lista de pedidos do cliente autenticado para o storefront. " +
                      "Exige cookie de sessão __Host-cdb_session.")]
    [ProducesResponseType(typeof(ListarPedidosClienteResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet]
    public async Task<IActionResult> Listar(
        [FromRoute] string slug,
        [FromQuery] int? limit,
        CancellationToken ct)
    {
        // ── Auth: validar sessão via cookie ──────────────────────────────
        var sessionId = ObterSessionId();
        if (sessionId is null)
            return Unauthorized(new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Sessão necessária",
                Detail = "Cookie __Host-cdb_session ausente. Faça login via OTP.",
            });

        var session = await clienteSessionRepository.GetByIdAsync(sessionId.Value, ct);
        if (session is null || !session.EstaValida(timeProvider)
            || !await clienteSessionRepository.ClienteELojaAtivosAsync(session.EmpresaId, session.ClienteId, ct)) // seguranca-sessao-3 (#3756)
            return Unauthorized(new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Sessão inválida ou expirada",
                Detail = "Sessão não encontrada ou expirada. Refaça o login.",
            });

        // ── Executar use case ─────────────────────────────────────────────
        try
        {
            var result = await listarUseCase.ExecuteAsync(
                new ListarPedidosClienteInput(
                    Slug: slug,
                    ClienteId: session.ClienteId,
                    Limit: limit),
                ct);

            // Cache: dado per-cliente, mutável a cada mudança de status.
            Response.GetTypedHeaders().CacheControl = new CacheControlHeaderValue
            {
                Private = true,
                NoStore = true,
            };
            return Ok(result);
        }
        catch (StorefrontNaoEncontradoException ex)
        {
            return DataNotFound(ex.Message);
        }
    }

    /// <summary>
    /// Obtém um pedido individual do cliente autenticado (tela de acompanhamento — issue #670).
    /// 404 se o pedido não existir OU não for do cliente (anti-enumeração).
    /// </summary>
    [SwaggerOperation(
        Summary = "Obter pedido (cliente logado OU guest via token)",
        Description = "Retorna um pedido. Logado: cookie __Host-cdb_session. " +
                      "Guest (#684): query param t=<jwt> assinado pelo AcompanhamentoTokenService.")]
    [ProducesResponseType(typeof(ObterPedidoClienteResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("{pedidoId:guid}")]
    public async Task<IActionResult> Obter(
        [FromRoute] string slug,
        [FromRoute] Guid pedidoId,
        [FromQuery] string? t,
        CancellationToken ct)
    {
        // ── Caminho GUEST (#684): token assinado autoriza posse do link ──
        if (!string.IsNullOrWhiteSpace(t))
        {
            try
            {
                acompanhamentoTokenService.Validar(t, pedidoId);
            }
            catch (AcompanhamentoTokenInvalidoException)
            {
                // Anti-enumeracao: token invalido vira 404, nao 401.
                return DataNotFound("Pedido não encontrado.");
            }

            try
            {
                var result = await obterGuestUseCase.ExecuteAsync(slug, pedidoId, ct);
                if (result is null)
                    return DataNotFound("Pedido não encontrado.");

                Response.GetTypedHeaders().CacheControl = new CacheControlHeaderValue
                {
                    Private = true,
                    NoStore = true,
                };
                return Ok(result);
            }
            catch (StorefrontNaoEncontradoException ex)
            {
                return DataNotFound(ex.Message);
            }
        }

        // ── Caminho LOGADO: cookie de sessao (path antigo, inalterado) ────
        var sessionId = ObterSessionId();
        if (sessionId is null)
            return Unauthorized(new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Sessão necessária",
                Detail = "Cookie __Host-cdb_session ausente. Faça login via OTP.",
            });

        var session = await clienteSessionRepository.GetByIdAsync(sessionId.Value, ct);
        if (session is null || !session.EstaValida(timeProvider)
            || !await clienteSessionRepository.ClienteELojaAtivosAsync(session.EmpresaId, session.ClienteId, ct)) // seguranca-sessao-3 (#3756)
            return Unauthorized(new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Sessão inválida ou expirada",
                Detail = "Sessão não encontrada ou expirada. Refaça o login.",
            });

        try
        {
            var result = await obterUseCase.ExecuteAsync(
                new ObterPedidoClienteInput(
                    Slug: slug,
                    ClienteId: session.ClienteId,
                    PedidoId: pedidoId),
                ct);

            // null = pedido inexistente OU de outro cliente → 404 (anti-enumeração).
            if (result is null)
                return DataNotFound("Pedido não encontrado.");

            Response.GetTypedHeaders().CacheControl = new CacheControlHeaderValue
            {
                Private = true,
                NoStore = true,
            };
            return Ok(result);
        }
        catch (StorefrontNaoEncontradoException ex)
        {
            return DataNotFound(ex.Message);
        }
    }

    /// <summary>
    /// Pix dinâmico do pedido (#3692, casa-da-baba#239): copia-e-cola e QR sobre a cobrança online vigente. A baixa é do
    /// webhook <c>payment</c>. Mesma posse do <see cref="Obter"/>: token guest <c>t</c> no corpo ou cookie de sessão;
    /// token inválido e pedido alheio dão o mesmo 404.
    /// </summary>
    [SwaggerOperation(
        Summary = "Gerar Pix do pedido",
        Description = "Gera o Pix dinâmico (Mercado Pago). Guest: t=<token> no corpo. Logado: cookie __Host-cdb_session. " +
                      "409 PEDIDO_SEM_PIX: sem cobrança online vigente; 503 MP_UNAVAILABLE: gateway fora do ar (use o link).")]
    [ProducesResponseType(typeof(PixDoPedidoResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [HttpPost("{pedidoId:guid}/pix")]
    [EnableRateLimiting("public-post")]
    public async Task<IActionResult> GerarPix(
        [FromRoute] string slug,
        [FromRoute] Guid pedidoId,
        [FromBody] PixDoPedidoRequestBody? corpo,
        [FromServices] GerarPixDoPedidoUseCase gerarPixUseCase,
        CancellationToken ct)
    {
        try
        {
            var t = corpo?.T;
            if (!string.IsNullOrWhiteSpace(t))
            {
                try
                {
                    acompanhamentoTokenService.Validar(t, pedidoId);
                }
                catch (AcompanhamentoTokenInvalidoException)
                {
                    return DataNotFound("Pedido não encontrado.");
                }

                if (await obterGuestUseCase.ExecuteAsync(slug, pedidoId, ct) is null)
                    return DataNotFound("Pedido não encontrado.");
            }
            else
            {
                var sessionId = ObterSessionId();
                if (sessionId is null)
                    return Unauthorized(new ProblemDetails
                    {
                        Status = StatusCodes.Status401Unauthorized,
                        Title = "Sessão necessária",
                        Detail = "Cookie __Host-cdb_session ausente. Faça login via OTP.",
                    });

                var session = await clienteSessionRepository.GetByIdAsync(sessionId.Value, ct);
                if (session is null || !session.EstaValida(timeProvider)
                    || !await clienteSessionRepository.ClienteELojaAtivosAsync(session.EmpresaId, session.ClienteId, ct)) // seguranca-sessao-3 (#3756)
                    return Unauthorized(new ProblemDetails
                    {
                        Status = StatusCodes.Status401Unauthorized,
                        Title = "Sessão inválida ou expirada",
                        Detail = "Sessão não encontrada ou expirada. Refaça o login.",
                    });

                if (await obterUseCase.ExecuteAsync(new ObterPedidoClienteInput(slug, session.ClienteId, pedidoId), ct) is null)
                    return DataNotFound("Pedido não encontrado.");
            }

            var pix = await gerarPixUseCase.ExecuteAsync(slug, pedidoId, ct);
            Response.GetTypedHeaders().CacheControl = new CacheControlHeaderValue { Private = true, NoStore = true };
            return Ok(pix);
        }
        catch (StorefrontNaoEncontradoException ex)
        {
            return DataNotFound(ex.Message);
        }
        catch (CobrancaPedidoConflitoException ex)
        {
            return ProblemaComCodigo(StatusCodes.Status409Conflict, "Pedido sem Pix", ex.Message, "PEDIDO_SEM_PIX");
        }
        catch (MercadoPagoIndisponivelException ex)
        {
            return ProblemaComCodigo(StatusCodes.Status503ServiceUnavailable, "Gateway de pagamento indisponível", ex.Message, "MP_UNAVAILABLE");
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private ObjectResult ProblemaComCodigo(int status, string titulo, string detalhe, string codigo)
    {
        var problema = new ProblemDetails { Status = status, Title = titulo, Detail = detalhe };
        problema.Extensions["code"] = codigo;
        return StatusCode(status, problema);
    }

    /// <summary>
    /// Lê o cookie de sessão: o Guid da <c>ClienteSession</c> que o <c>AuthController</c> grava. #2370: o antigo
    /// parse de JWT sem validar assinatura saiu; o cookie nunca foi JWT e decodificar sem assinatura é convite a forjar.
    /// </summary>
    private Guid? ObterSessionId() =>
        Request.Cookies.TryGetValue(SessionCookieName, out var cookieValue) && Guid.TryParse(cookieValue, out var guid)
            ? guid
            : null;
}

/// <summary>Corpo do Pix: <c>t</c> é o token de acompanhamento do pedido guest; sem ele vale o cookie de sessão.</summary>
public sealed record PixDoPedidoRequestBody(string? T);
