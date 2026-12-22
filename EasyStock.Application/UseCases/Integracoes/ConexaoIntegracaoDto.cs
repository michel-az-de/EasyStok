using EasyStock.Domain.Integration;

using System.Text.Json;

namespace EasyStock.Application.UseCases.Integracoes;

/// <summary>A conexão como a tela a enxerga. Sem segredo; o identificador é da própria empresa.</summary>
public sealed record ConexaoIntegracaoDto(string Modo, string Saude, string IdentificadorExterno, DateTime? UltimoTesteEm, int FalhasSeguidas)
{
    public static ConexaoIntegracaoDto De(ConexaoIntegracao c) =>
        new(Camel(c.Modo), Camel(c.Saude), c.IdentificadorExterno, c.UltimoTesteEm, c.FalhasSeguidas);

    internal static string Camel(Enum valor) => JsonNamingPolicy.CamelCase.ConvertName(valor.ToString());
}
