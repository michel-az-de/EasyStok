namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>
/// Token do iFood na memória do processo (ADR-0075 D2: cada host guarda o seu; nada vai para o Redis). Singleton,
/// com a trava que impede duas chamadas de pedirem token ao mesmo tempo.
/// </summary>
public sealed class IfoodTokenArmazem(TimeProvider relogio)
{
    private sealed record Entrada(string Token, DateTimeOffset Expira);

    private volatile Entrada? _entrada;

    public SemaphoreSlim Trava { get; } = new(1, 1);

    /// <summary>O token ainda válido, ou nulo se não há ou já venceu.</summary>
    public string? Atual => _entrada is { } e && relogio.GetUtcNow() < e.Expira ? e.Token : null;

    public void Guardar(string token, TimeSpan validade) => _entrada = new Entrada(token, relogio.GetUtcNow() + validade);
}
