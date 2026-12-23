using EasyStock.Application.Ports.Output.Lookup;

namespace EasyStock.Infra.Integrations.Geocoding;

/// <summary>Busca desligada (<c>Enderecos:Sugestoes:Habilitado=false</c>): nada sai para a rede.</summary>
public sealed class NoOpSugestaoEnderecoClient : ISugestaoEnderecoClient
{
    public Task<SugestaoEndereco?> PorCepAsync(string cep, CancellationToken ct = default) =>
        Task.FromResult<SugestaoEndereco?>(null);

    public Task<IReadOnlyList<SugestaoEndereco>> PorTextoAsync(
        string texto, (double Lat, double Lng)? perto, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SugestaoEndereco>>([]);
}
