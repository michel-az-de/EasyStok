using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Storefront.Auth;
using EasyStock.Domain.Entities.Storefront;

namespace EasyStock.Api.Services.Storefront;

/// <summary>
/// Ponto único da sessão do cliente do site (#3773): valida o cookie <c>__Host-cdb_session</c>, confere cliente e loja
/// ativos e renova o uso, reemitindo o cookie para que a janela de 30 dias deslize de fato no navegador.
/// Não é esquema de autenticação: o esquema roda antes de o tenant estar fixado e a tabela tem RLS forçada.
/// Decisão (#3773): não há checagem de navegador (fingerprint) nem teto absoluto de vida. A sessão em uso
/// desliza para sempre; quem precisar derrubá-la usa a revogação da sessão ou o bloqueio do cliente.
/// </summary>
public sealed class SessaoClienteDoSite(IClienteSessionRepository sessoes, TimeProvider tempo)
{
    public const string CookieName = "__Host-cdb_session";

    /// <summary>Único lugar que monta o cookie: login e renovação saem com os mesmos atributos.</summary>
    public static void EmitirCookie(HttpResponse resposta, Guid sessaoId)
    {
        resposta.Cookies.Append(CookieName, sessaoId.ToString(), new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromSeconds(ValidarOtpUseCase.MaxAgeSecs),
            Path = "/",
        });
        // Resposta com Set-Cookie nunca entra em cache compartilhado, nem a de erro (404) do mesmo pedido.
        resposta.GetTypedHeaders().CacheControl = new Microsoft.Net.Http.Headers.CacheControlHeaderValue { Private = true, NoStore = true };
    }

    /// <summary>Corpo único do 401 de sessão ausente, inválida, expirada ou de cliente/loja inativos.</summary>
    public static ProblemDetails Recusa() => new()
    {
        Status = StatusCodes.Status401Unauthorized,
        Title = "Sessão inválida ou expirada",
        Detail = "Sessão ausente, inválida ou expirada. Faça login via OTP.",
    };

    /// <summary>A sessão válida do cookie, já renovada; <c>null</c> quando o pedido deve responder 401.</summary>
    public async Task<ClienteSession?> ObterAsync(HttpContext http, string slug, CancellationToken ct)
    {
        if (!Guid.TryParse(http.Request.Cookies[CookieName], out var id)) return null;

        var sessao = await sessoes.GetByIdAsync(id, ct);
        if (sessao is null || !sessao.EstaValida(tempo)
            || !await sessoes.ClienteELojaAtivosAsync(sessao.EmpresaId, sessao.ClienteId, slug, ct))
            return null;

        // Se o cliente abortou, a leitura acima já cancelou; a renovação grava mesmo assim para não perder o uso.
        // A gravação é limitada a uma por dia, mas o cookie sai em todo uso válido: se a resposta que gravou se perder,
        // a seguinte ainda empurra a validade no navegador.
        var agora = tempo.GetUtcNow().UtcDateTime;
        await sessoes.RenovarUsoAsync(sessao.Id, agora, agora - ClienteSession.IntervaloDeRenovacao, CancellationToken.None);
        EmitirCookie(http.Response, sessao.Id);
        return sessao;
    }
}
