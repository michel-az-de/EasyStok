using System.Runtime.ExceptionServices;

namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>
/// Token do iFood na memória do processo (ADR-0075 D3: cada host guarda o seu; nada vai para o Redis). Singleton.
/// Dono do protocolo "um pedido de token por vez" (M-7): a trava é privada e quem usa só entrega a função que vai à rede.
/// Falha ao obter o token fica guardada por <see cref="MemoriaDaFalha"/> e é relançada sem ir à rede (A-2), para que
/// credencial recusada ou auth fora do ar não vire um POST de token por chamada na fila.
/// </summary>
public sealed class IfoodTokenArmazem(TimeProvider relogio)
{
    internal static readonly TimeSpan MemoriaDaFalha = TimeSpan.FromSeconds(10);

    private sealed record Entrada(string Token, DateTimeOffset Expira);
    private sealed record Falha(Exception Erro, DateTimeOffset Ate);

    private readonly SemaphoreSlim _trava = new(1, 1);
    private volatile Entrada? _entrada;
    private volatile Falha? _falha;

    /// <summary>O token ainda válido, ou nulo se não há ou já venceu.</summary>
    public string? Atual => _entrada is { } e && relogio.GetUtcNow() < e.Expira ? e.Token : null;

    /// <summary>
    /// Devolve o token válido diferente de <paramref name="invalido"/> (o que o iFood acabou de recusar); se não há,
    /// chama <paramref name="buscar"/> uma única vez para todas as chamadas concorrentes.
    /// </summary>
    public async Task<string> ObterAsync(
        string? invalido, Func<CancellationToken, Task<(string Token, TimeSpan Validade)>> buscar, CancellationToken ct)
    {
        if (Atual is { } atual && atual != invalido) return atual;

        await _trava.WaitAsync(ct);
        try
        {
            // Quem esperou a trava pode ter encontrado o token já renovado por outra chamada.
            if (Atual is { } renovado && renovado != invalido) return renovado;
            if (_falha is { } falha && relogio.GetUtcNow() < falha.Ate) ExceptionDispatchInfo.Capture(falha.Erro).Throw();

            try
            {
                var (token, validade) = await buscar(ct);
                _entrada = new Entrada(token, relogio.GetUtcNow() + validade);
                _falha = null;
                return token;
            }
            catch (Exception ex) when (ex is IfoodApiException or HttpRequestException or OperationCanceledException { InnerException: TimeoutException })
            {
                _falha = new Falha(ex, relogio.GetUtcNow() + MemoriaDaFalha);
                throw;
            }
        }
        finally
        {
            _trava.Release();
        }
    }
}
