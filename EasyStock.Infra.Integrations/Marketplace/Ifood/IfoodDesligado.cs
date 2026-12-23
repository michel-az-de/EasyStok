using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>Sem credencial o host sobe e o iFood fica desligado (rollback da F1.2). O aviso sai na partida: <see cref="IfoodAvisoDesligado"/>.</summary>
public sealed class IfoodDesligado : IIfoodApi
{
    public bool Habilitado => false;

    public Task<T?> LerAsync<T>(string caminho, CancellationToken ct = default) => throw Desligado();

    public Task EscreverAsync(HttpMethod metodo, string caminho, object? corpo = null, CancellationToken ct = default) =>
        throw Desligado();

    public Task<IReadOnlyList<IfoodEvento>> BuscarEventosAsync(IReadOnlyCollection<string> merchantIds, CancellationToken ct = default) =>
        throw Desligado();

    public Task ConfirmarEventosAsync(IReadOnlyCollection<string> eventoIds, CancellationToken ct = default) => throw Desligado();

    private static InvalidOperationException Desligado() => new("Integração com o iFood desligada (sem credencial).");
}

/// <summary>Avisa uma vez, na partida do host, que o iFood está desligado: ninguém precisa resolver <see cref="IIfoodApi"/> para o aviso sair.</summary>
public sealed class IfoodAvisoDesligado(ILogger<IfoodAvisoDesligado> logger, bool baseUrlInvalida = false) : IHostedService
{
    public Task StartAsync(CancellationToken ct)
    {
        if (baseUrlInvalida)
            logger.LogError("Integração com o iFood desligada neste host: Ifood:BaseUrl deve ser uma URL absoluta https (http só em loopback). Pedidos do iFood não entram.");
        else
            logger.LogWarning("Integração com o iFood desligada neste host: defina Ifood:ClientId e Ifood:ClientSecret (ou desligue Ifood:ModoSoWorker). Pedidos do iFood não entram.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
