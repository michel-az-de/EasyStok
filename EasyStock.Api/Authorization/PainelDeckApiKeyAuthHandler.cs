using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace EasyStock.Api.Authorization;

/// <summary>
/// Configuração do deck Ulanzi (#3599), seção <c>PainelDeck</c>. A chave vem de secret store / env var
/// (<c>PainelDeck__ApiKey</c>), nunca do appsettings. Sem chave ou sem empresa, a rota responde 401.
/// </summary>
public sealed class PainelDeckOptions
{
    public const string Section = "PainelDeck";

    /// <summary>Chave do deck, enviada no header <c>X-Painel-Deck-Api-Key</c>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Empresa cujos números o deck lê. Uma chave = uma empresa.</summary>
    public Guid? EmpresaId { get; set; }
}

/// <summary>
/// Autentica o deck pelo header <c>X-Painel-Deck-Api-Key</c>. O scheme não é default e só a policy
/// <see cref="Policy"/> o aceita (ela não aceita JWT), então a chave não abre nenhuma outra rota. Falha vira 401.
/// </summary>
public sealed class PainelDeckApiKeyAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    IOptionsMonitor<PainelDeckOptions> painelOptions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    public const string SchemeName = "PainelDeckApiKey";
    public const string Policy = "PainelDeck";
    public const string HeaderName = "X-Painel-Deck-Api-Key";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var valores) || string.IsNullOrWhiteSpace(valores.ToString()))
            return Task.FromResult(AuthenticateResult.NoResult());

        var config = painelOptions.CurrentValue;
        if (string.IsNullOrWhiteSpace(config.ApiKey) || config.EmpresaId is not { } empresaId || empresaId == Guid.Empty)
        {
            Logger.LogWarning("PainelDeckApiKey: PainelDeck:ApiKey ou PainelDeck:EmpresaId não configurado — rejeitando.");
            return Task.FromResult(AuthenticateResult.Fail("Painel do deck não configurado no servidor."));
        }

        if (!IguaisEmTempoConstante(valores.ToString().Trim(), config.ApiKey.Trim()))
        {
            Logger.LogWarning("PainelDeckApiKey: chave inválida — IP={RemoteIp}",
                Context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            return Task.FromResult(AuthenticateResult.Fail("Chave inválida."));
        }

        var identity = new ClaimsIdentity(
        [
            new Claim("sub", "painel-deck"),
            new Claim("empresaId", empresaId.ToString()),
            new Claim("scheme", SchemeName),
        ], SchemeName, "sub", "nivel");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    private static bool IguaisEmTempoConstante(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(a)),
            SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}

public static class PainelDeckApiKeyAuthExtensions
{
    public static AuthenticationBuilder AddPainelDeckApiKeyScheme(this AuthenticationBuilder builder, IConfiguration configuration)
    {
        builder.Services.Configure<PainelDeckOptions>(configuration.GetSection(PainelDeckOptions.Section));
        return builder.AddScheme<AuthenticationSchemeOptions, PainelDeckApiKeyAuthHandler>(
            PainelDeckApiKeyAuthHandler.SchemeName, _ => { });
    }

    /// <summary>Policy do deck: só o scheme da chave (nunca JWT).</summary>
    public static AuthorizationOptions AddPainelDeckPolicy(this AuthorizationOptions options)
    {
        options.AddPolicy(PainelDeckApiKeyAuthHandler.Policy, policy =>
        {
            policy.AuthenticationSchemes = [PainelDeckApiKeyAuthHandler.SchemeName];
            policy.RequireAuthenticatedUser();
        });
        return options;
    }
}
