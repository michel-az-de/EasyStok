using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>Sem credencial o host sobe e o iFood fica desligado (rollback da F1.2). Avisa uma vez ao ser resolvido.</summary>
public sealed class IfoodDesligado : IIfoodApi
{
    public IfoodDesligado(ILogger<IfoodDesligado> logger) =>
        logger.LogWarning("Integração com o iFood desligada: defina Ifood:ClientId e Ifood:ClientSecret. Pedidos do iFood não entram.");

    public bool Habilitado => false;

    public Task<T?> LerAsync<T>(string caminho, CancellationToken ct = default) => throw Desligado();

    public Task EscreverAsync(HttpMethod metodo, string caminho, object? corpo = null, CancellationToken ct = default) =>
        throw Desligado();

    private static InvalidOperationException Desligado() => new("Integração com o iFood desligada (sem credencial).");
}
