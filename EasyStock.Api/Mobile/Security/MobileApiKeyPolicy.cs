namespace EasyStock.Api.Mobile.Security;

/// <summary>
/// Regra única de <c>Mobile:RequireApiKey</c> (#3762, seguranca-sessao-16): valor configurado vale como está;
/// sem valor, Production exige a chave (falha fechada) e os demais ambientes não.
/// </summary>
public static class MobileApiKeyPolicy
{
    public static bool Exige(IConfiguration configuration, IHostEnvironment environment) =>
        configuration.GetValue<bool?>("Mobile:RequireApiKey") ?? environment.IsProduction();
}
