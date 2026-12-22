using EasyStock.Domain.Integration;

namespace EasyStock.Application.UseCases.Integracoes;

/// <summary>Traduz a recusa do domínio (<see cref="ArgumentException"/>) em erro de validação do caso de uso (B-8).</summary>
internal static class ConexaoIntegracaoValidacao
{
    public static string Provedor(string? valor) => Traduzir(() => ConexaoIntegracao.NormalizarProvedor(valor));

    public static string Identificador(string? valor) => Traduzir(() => ConexaoIntegracao.NormalizarIdentificador(valor));

    private static string Traduzir(Func<string> normalizar)
    {
        try
        {
            return normalizar();
        }
        catch (ArgumentException ex)
        {
            throw new UseCaseValidationException(ex.Message);
        }
    }
}
