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

    /// <summary>Chave do deck (papel <c>deck</c>: lê números, lista, entrega e responde), no header <c>X-Painel-Deck-Api-Key</c>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Chave de envio (#3612, papel <c>envio</c>: só cria mensagem e consulta a sua), no mesmo header. Env
    /// <c>PainelDeck__ApiKeyEnvio</c>. Sem ela, nada entra com papel de envio.
    /// </summary>
    public string? ApiKeyEnvio { get; set; }

    /// <summary>Empresa cujos números o deck lê. Uma chave = uma empresa.</summary>
    public Guid? EmpresaId { get; set; }
}

/// <summary>
/// Autentica o deck pelo header <c>X-Painel-Deck-Api-Key</c>. O scheme não é default e só as policies do deck o
/// aceitam (elas não aceitam JWT), então a chave não abre nenhuma outra rota. Falha vira 401. A chave dá o papel
/// (claim <c>papel</c>): <c>deck</c> ou <c>envio</c>; cada policy exige o seu, e papel errado vira 403.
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

    /// <summary>#3612: criar mensagem (papel envio).</summary>
    public const string PolicyEnvio = "PainelDeckEnvio";

    /// <summary>#3612: consultar uma mensagem (papel deck ou envio).</summary>
    public const string PolicyConsulta = "PainelDeckConsulta";

    public const string HeaderName = "X-Painel-Deck-Api-Key";
    public const string PapelDeck = "deck";
    public const string PapelEnvio = "envio";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var valores) || string.IsNullOrWhiteSpace(valores.ToString()))
            return Task.FromResult(AuthenticateResult.NoResult());

        var config = painelOptions.CurrentValue;
        var temChave = !string.IsNullOrWhiteSpace(config.ApiKey) || !string.IsNullOrWhiteSpace(config.ApiKeyEnvio);
        if (!temChave || config.EmpresaId is not { } empresaId || empresaId == Guid.Empty)
        {
            Logger.LogWarning("PainelDeckApiKey: PainelDeck:ApiKey/ApiKeyEnvio ou PainelDeck:EmpresaId não configurado — rejeitando.");
            return Task.FromResult(AuthenticateResult.Fail("Painel do deck não configurado no servidor."));
        }

        // Papéis distintos exigem chaves distintas: com a mesma chave nas duas, o papel seria ambíguo (e o deck
        // ganharia o de envio, ou o contrário). Falha para as duas, sem a chave no log.
        if (!string.IsNullOrWhiteSpace(config.ApiKey) && !string.IsNullOrWhiteSpace(config.ApiKeyEnvio)
            && IguaisEmTempoConstante(config.ApiKey.Trim(), config.ApiKeyEnvio.Trim()))
        {
            Logger.LogWarning("PainelDeckApiKey: PainelDeck:ApiKey e PainelDeck:ApiKeyEnvio iguais — rejeitando as duas.");
            return Task.FromResult(AuthenticateResult.Fail("Chaves do painel do deck iguais."));
        }

        // As duas comparações rodam sempre, para o tempo não dizer qual chave estava certa.
        var enviada = valores.ToString().Trim();
        var ehDeck = Confere(enviada, config.ApiKey);
        var ehEnvio = Confere(enviada, config.ApiKeyEnvio);
        if (!ehDeck && !ehEnvio)
        {
            Logger.LogWarning("PainelDeckApiKey: chave inválida — IP={RemoteIp}",
                Context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            return Task.FromResult(AuthenticateResult.Fail("Chave inválida."));
        }

        var identity = new ClaimsIdentity(
        [
            new Claim("sub", ehDeck ? "painel-deck" : "painel-deck-envio"),
            new Claim("empresaId", empresaId.ToString()),
            new Claim("papel", ehDeck ? PapelDeck : PapelEnvio),
            new Claim("scheme", SchemeName),
        ], SchemeName, "sub", "nivel");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    private static bool Confere(string enviada, string? configurada) =>
        IguaisEmTempoConstante(enviada, configurada?.Trim() ?? "") & !string.IsNullOrWhiteSpace(configurada);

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

    /// <summary>
    /// Policies do deck: só o scheme da chave (nunca JWT), cada uma com o papel da chave. A de envio nunca lê
    /// números nem lista; a do deck nunca cria.
    /// </summary>
    public static AuthorizationOptions AddPainelDeckPolicy(this AuthorizationOptions options)
    {
        AddPolicyDoDeck(options, PainelDeckApiKeyAuthHandler.Policy, PainelDeckApiKeyAuthHandler.PapelDeck);
        AddPolicyDoDeck(options, PainelDeckApiKeyAuthHandler.PolicyEnvio, PainelDeckApiKeyAuthHandler.PapelEnvio);
        AddPolicyDoDeck(options, PainelDeckApiKeyAuthHandler.PolicyConsulta,
            PainelDeckApiKeyAuthHandler.PapelDeck, PainelDeckApiKeyAuthHandler.PapelEnvio);
        return options;
    }

    private static void AddPolicyDoDeck(AuthorizationOptions options, string nome, params string[] papeis) =>
        options.AddPolicy(nome, policy =>
        {
            policy.AuthenticationSchemes = [PainelDeckApiKeyAuthHandler.SchemeName];
            policy.RequireAuthenticatedUser();
            policy.RequireClaim("papel", papeis);
        });
}
