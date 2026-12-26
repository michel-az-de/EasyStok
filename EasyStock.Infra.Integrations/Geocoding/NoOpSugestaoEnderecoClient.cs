using EasyStock.Application.Ports.Output.Lookup;

namespace EasyStock.Infra.Integrations.Geocoding;

/// <summary>
/// Busca desligada (<c>Enderecos:Sugestoes:Habilitado=false</c>): nada sai para a rede e a resposta é indisponível.
/// </summary>
public sealed class NoOpSugestaoEnderecoClient : ISugestaoEnderecoClient
{
    public Task<SugestoesDeEndereco> PorCepAsync(string cep, CancellationToken ct = default) =>
        Task.FromResult(SugestoesDeEndereco.ForaDoAr);

    public Task<SugestoesDeEndereco> PorTextoAsync(
        string texto, (double Lat, double Lng)? perto, CancellationToken ct = default) =>
        Task.FromResult(SugestoesDeEndereco.ForaDoAr);
}
