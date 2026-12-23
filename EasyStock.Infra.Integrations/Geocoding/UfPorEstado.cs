using EasyStock.Domain.ValueObjects;

namespace EasyStock.Infra.Integrations.Geocoding;

/// <summary>Sigla da UF pelo nome do estado por extenso, sem depender de acento nem de caixa.</summary>
internal static class UfPorEstado
{
    private static readonly Dictionary<string, string> Siglas = new()
    {
        ["acre"] = "AC", ["alagoas"] = "AL", ["amapa"] = "AP", ["amazonas"] = "AM", ["bahia"] = "BA",
        ["ceara"] = "CE", ["distrito federal"] = "DF", ["espirito santo"] = "ES", ["goias"] = "GO",
        ["maranhao"] = "MA", ["mato grosso"] = "MT", ["mato grosso do sul"] = "MS", ["minas gerais"] = "MG",
        ["para"] = "PA", ["paraiba"] = "PB", ["parana"] = "PR", ["pernambuco"] = "PE", ["piaui"] = "PI",
        ["rio de janeiro"] = "RJ", ["rio grande do norte"] = "RN", ["rio grande do sul"] = "RS",
        ["rondonia"] = "RO", ["roraima"] = "RR", ["santa catarina"] = "SC", ["sao paulo"] = "SP",
        ["sergipe"] = "SE", ["tocantins"] = "TO",
    };

    public static string? Sigla(string? estado) => Siglas.GetValueOrDefault(EnderecoBr.NormalizarBairro(estado));
}
