using EasyStock.Application.Ports.Output.Integration.Conexao;

namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>
/// Lojas que as credenciais do integrador alcançam no iFood (B-2): GET <c>merchant/v1.0/merchants</c>, lista de
/// <c>{ id, name, corporateName }</c> (doc oficial do iFood). A prova contra uma loja real depende do spike F0.1 (#3855, aberta):
/// até lá o contrato vale pela doc e pelos testes com HTTP falso.
/// </summary>
public sealed class LojasDoIfood(IIfoodApi api) : ILojasDoMarketplace
{
    public const string Provedor = EasyStock.Domain.Integration.ProvedoresIntegracao.Ifood;
    internal const string Caminho = "merchant/v1.0/merchants";

    public async Task<IReadOnlyList<LojaDoMarketplace>?> ListarAsync(string provedor, CancellationToken ct = default)
    {
        if (!string.Equals(provedor, Provedor, StringComparison.OrdinalIgnoreCase) || !api.Habilitado) return null;

        try
        {
            var lojas = await api.LerAsync<List<Merchant>>(Caminho, ct) ?? [];
            return lojas.Where(m => !string.IsNullOrWhiteSpace(m.Id)).Select(m => new LojaDoMarketplace(m.Id!, m.Name)).ToList();
        }
        catch (Exception ex) when (ex is IfoodApiException or HttpRequestException or System.Text.Json.JsonException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new LojasIndisponiveisException("Não foi possível listar as lojas do iFood.", ex);
        }
    }

    private sealed record Merchant(string? Id, string? Name);
}
