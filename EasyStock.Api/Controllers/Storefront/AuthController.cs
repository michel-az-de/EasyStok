using EasyStock.Api.Services.Storefront;
using EasyStock.Application.UseCases.Storefront.Auth;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Domain.Exceptions.Storefront;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers.Storefront;

/// <summary>
/// Endpoints publicos de autenticacao do storefront (ADR-0012).
///
/// <para>
/// <strong>Fluxo</strong>: cliente fornece telefone → POST /solicitar-otp → recebe
/// codigo via WhatsApp/SMS → POST /validar-otp → recebe cookie
/// __Host-cdb_session.
/// </para>
///
/// <para>
/// <strong>Anonimo</strong>: cliente storefront NAO esta autenticado nesta fase.
/// Tenant vem do slug na rota.
/// </para>
/// </summary>
[SwaggerTag("Storefront Authentication / Autenticacao do storefront")]
[ApiController]
[Route("api/storefront/{slug}/auth")]
[AllowAnonymous]
[TenantDoStorefront]
public sealed class AuthController(
    SolicitarOtpUseCase solicitarOtpUseCase,
    ValidarOtpUseCase validarOtpUseCase,
    EncerrarSessaoUseCase encerrarSessaoUseCase,
    VincularChatAposLoginUseCase vincularChat,
    VincularComandaAposOtpUseCase vincularComanda,
    IUnitOfWork unitOfWork,
    ILogger<AuthController> logger) : EasyStockControllerBase
{
    [HttpGet("csrf")]
    public IActionResult Csrf([FromServices] IAntiforgery antiforgery)
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        Response.Headers.CacheControl = "no-store";
        return Ok(new { requestToken = tokens.RequestToken });
    }

    [HttpPost("logout")]
    [ValidateAntiForgeryToken]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Logout([FromRoute] string slug, CancellationToken ct)
    {
        Guid? sessionId = Guid.TryParse(Request.Cookies["__Host-cdb_session"], out var parsed) ? parsed : null;
        await encerrarSessaoUseCase.ExecuteAsync(slug, sessionId, Request.Headers["X-Chat-Token"].ToString(), ct);
        Response.Cookies.Delete("__Host-cdb_session", new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
        });
        Response.Headers.CacheControl = "no-store";
        return NoContent();
    }

    public sealed record SolicitarOtpRequest(
        [Required] string Telefone);

    public sealed record SolicitarOtpResponse(
        int ExpiresInSeconds);

    public sealed record ValidarOtpRequest(
        [Required] string Telefone,
        [Required] string Codigo,
        [MaxLength(512)] string? TokenComanda = null);

    public sealed record ValidarOtpResponse(
        string TelefoneOfuscado,
        string PrimeiroNome);

    public sealed record RateLimitErrorResponse(
        int RetryAfterSeconds);

    /// <summary>
    /// Solicita codigo OTP para o telefone informado. Codigo de 6 digitos
    /// numericos e enviado via WhatsApp (provider real em prod, stub em dev).
    ///
    /// <para>
    /// Idempotencia: mesmo telefone em &lt;60s reaproveita o codigo emitido
    /// (sem novo envio). Util para double-tap do botao "Reenviar".
    /// </para>
    ///
    /// <para>
    /// Rate limit anti-abuso: max 3 OTPs/hora por telefone. 4a chamada retorna
    /// 429 com <c>retryAfterSeconds</c>.
    /// </para>
    /// </summary>
    [SwaggerOperation(Summary = "Solicitar codigo OTP", Description = "Gera codigo de 6 digitos e envia via WhatsApp/SMS. Rate limit 3/hora/telefone. Idempotente em <60s.")]
    [ProducesResponseType(typeof(SolicitarOtpResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    [EnableRateLimiting("auth")]
    [HttpPost("solicitar-otp")]
    public async Task<IActionResult> SolicitarOtp(
        [FromRoute] string slug,
        [FromBody] SolicitarOtpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var idempotencyKey = Request.Headers.TryGetValue("X-Idempotency-Key", out var keyValues)
            ? keyValues.ToString()
            : null;
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var ua = Request.Headers.UserAgent.ToString();

        try
        {
            var result = await solicitarOtpUseCase.ExecuteAsync(new SolicitarOtpInput(
                Slug: slug,
                Telefone: request.Telefone,
                IdempotencyKey: string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey,
                IpOrigem: ip,
                UserAgent: string.IsNullOrWhiteSpace(ua) ? null : ua));

            return Accepted(new SolicitarOtpResponse(result.ExpiresInSeconds));
        }
        catch (TelefoneInvalidoException ex)
        {
            return DataBadRequest(ex.Message);
        }
        catch (StorefrontNaoEncontradoException ex)
        {
            return DataNotFound(ex.Message);
        }
        catch (OtpRateLimitExcedidoException ex)
        {
            Response.Headers.Append("Retry-After", ex.RetryAfterSeconds.ToString());
            return StatusCode(
                StatusCodes.Status429TooManyRequests,
                new RateLimitErrorResponse(ex.RetryAfterSeconds));
        }
        catch (OtpProviderException ex)
        {
            // Provider externo falhou (WhatsApp Cloud API timeout/5xx). OTP foi
            // persistido — cliente pode tentar "Reenviar" que reaproveita o registro.
            logger.LogError(ex, "Falha no provider de OTP para slug={Slug}", slug);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                error = new
                {
                    code = "OTP_PROVIDER_UNAVAILABLE",
                    message = "Nao foi possivel enviar o codigo agora. Tente novamente em instantes.",
                },
            });
        }
    }

    /// <summary>
    /// Valida codigo OTP recebido via WhatsApp e inicia sessao server-side.
    ///
    /// <para>
    /// Em caso de sucesso, seta o cookie <c>__Host-cdb_session</c> (HttpOnly, Secure,
    /// SameSite=Lax, Max-Age=30d) contendo o ID da sessao.
    /// </para>
    ///
    /// <para>
    /// Maximo de 5 tentativas por OTP. Na 5a tentativa incorreta, o OTP e
    /// invalidado e o cliente deve solicitar novo codigo via /solicitar-otp.
    /// </para>
    ///
    /// <para>
    /// Respostas de erro (codigo errado vs telefone inexistente) usam a mesma
    /// mensagem generica — anti-enumeracao.
    /// </para>
    /// </summary>
    [SwaggerOperation(
        Summary = "Validar codigo OTP",
        Description = "Verifica codigo de 6 digitos recebido via WhatsApp. Em sucesso seta cookie de sessao __Host-cdb_session.")]
    [ProducesResponseType(typeof(ValidarOtpResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [EnableRateLimiting("auth")]
    [HttpPost("validar-otp")]
    public async Task<IActionResult> ValidarOtp(
        [FromRoute] string slug,
        [FromBody] ValidarOtpRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var ua = Request.Headers.UserAgent.ToString();
        var al = Request.Headers["Accept-Language"].ToString();

        try
        {
            var result = await validarOtpUseCase.ExecuteAsync(new ValidarOtpInput(
                Slug: slug,
                Telefone: request.Telefone,
                Codigo: request.Codigo,
                IpOrigem: ip,
                UserAgent: string.IsNullOrWhiteSpace(ua) ? null : ua,
                AcceptLanguage: string.IsNullOrWhiteSpace(al) ? null : al), ct);

            if (request.TokenComanda is not null)
            {
                try
                {
                    await vincularComanda.ExecuteAsync(slug, result.SessionId, request.TokenComanda, ct);
                }
                catch (Exception ex)
                {
                    // seguranca-sessao-2 (#3756) e #3773: sem cookie na resposta (403 do vínculo inválido ou erro inesperado),
                    // a sessão recém-criada não pode ficar válida no banco sem dono. O OTP segue consumido (prova de posse
                    // não se reaproveita). Falha ao encerrar é logada: não pode trocar a resposta por 500.
                    await EncerrarSemFalharAsync(slug, result.SessionId,
                        ex is VinculoComandaInvalidoException ? "vinculo_comanda_invalido" : "vinculo_comanda_falhou");
                    throw;
                }
            }
            else try
            {
                await vincularChat.ExecuteAsync(slug, result.SessionId, Request.Headers["X-Chat-Token"].ToString(), ct);
            }
            catch (Exception ex) when (ex is SessaoChatSiteInvalidaException or ChatSiteIndisponivelException)
            {
                // Um chat vencido não invalida o OTP já comprovado. O widget abre nova sessão.
                logger.LogInformation("Login concluido com chat indisponivel.");
            }

            // seguranca-sessao-13 (#3756): o cookie é sobrescrito no aparelho; a sessão antiga não segue valendo no banco.
            // Só depois do vínculo da comanda: se ele falhar, quem já estava logado mantém a sessão.
            if (Guid.TryParse(Request.Cookies["__Host-cdb_session"], out var anterior) && anterior != result.SessionId)
                await EncerrarSemFalharAsync(slug, anterior, "novo_login");

            SessaoClienteDoSite.EmitirCookie(Response, result.SessionId);

            return Ok(new ValidarOtpResponse(result.TelefoneOfuscado, result.PrimeiroNome));
        }
        catch (TelefoneInvalidoException ex)
        {
            return DataBadRequest(ex.Message);
        }
        catch (StorefrontNaoEncontradoException ex)
        {
            return DataNotFound(ex.Message);
        }
        catch (OtpExpiradoException ex)
        {
            return StatusCode(StatusCodes.Status410Gone, new { error = new { code = "OTP_EXPIRADO", message = ex.Message } });
        }
        catch (OtpTentativasExcedidasException ex)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new { error = new { code = "OTP_TENTATIVAS_EXCEDIDAS", message = ex.Message } });
        }
        catch (OtpInvalidoException ex)
        {
            return Unauthorized(new { error = new { code = "OTP_INVALIDO", message = ex.Message } });
        }
        catch (VinculoComandaInvalidoException ex)
        {
            return StatusCode(403, new { error = new { code = "COMANDA_VERIFICACAO_INVALIDA", message = ex.Message } });
        }
    }

    private async Task EncerrarSemFalharAsync(string slug, Guid sessionId, string motivo)
    {
        try
        {
            // A falha que trouxe até aqui pode ter deixado alterações rastreadas que o commit do encerramento repetiria.
            unitOfWork.DescartarAlteracoesPendentes();
            await encerrarSessaoUseCase.ExecuteAsync(slug, sessionId, null, CancellationToken.None, motivo);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha ao encerrar sessao storefront: motivo={Motivo}", motivo);
        }
    }
}
