namespace EasyStock.Application.Services.Auth;

/// <summary>O IP passou do teto de pedidos de acesso (N8): o controller responde 429 com <c>Retry-After</c>.</summary>
public sealed class LimitePedidosAcessoExcedidoException(int retryAfterSeconds)
    : Exception("Muitas tentativas. Tente de novo em alguns minutos.")
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}

/// <summary>
/// Teto por IP dos pedidos de acesso (N8): 5 em 15 min, somando <c>forgot-password</c>, <c>reset-password</c> e
/// <c>reset-password-code</c>. Conta em <see cref="ICacheService"/> com a chave no hash do IP, nunca o IP. O contador e o fim
/// da janela vão juntos num só valor gravado com a validade restante: uma gravação só, então a chave nunca fica sem validade
/// (queda do processo no meio) e contar de novo não estende nem encurta a janela. O balde <c>auth</c> do ASP.NET (20 por
/// minuto) segue como teto grosso. A versão da chave (<c>v2</c>) sobe quando o formato do valor muda: o Redis sobrevive
/// ao deploy e uma chave <c>v1</c> viva guarda um <c>long</c>, que o formato novo não lê (nem o rollback lê o novo). Sem IP (jobs, testes) não limita.
/// </summary>
public sealed class LimitePedidosAcesso(ICacheService cache, TimeProvider? relogio = null, TimeSpan? esperaMaxima = null)
{
    public const int PedidosPorJanela = 5;

    public static readonly TimeSpan Janela = TimeSpan.FromMinutes(15);

    /// <summary>Balde padrão, somado entre os pedidos de acesso.</summary>
    public const string BaldePedidos = "pedido-acesso";

    /// <summary>#2201: a chave de acesso conta à parte, para forgot-password no Wi-Fi da loja não travar a entrada.</summary>
    public const string BaldeChaveDeAcesso = "chave-acesso";

    /// <summary>Contagem da janela e o instante em que ela fecha.</summary>
    public sealed record ContadorDaJanela(int Contagem, DateTimeOffset FimDaJanela);

    // Serializa o ler-e-gravar dentro do processo, em faixas: IPs de faixas diferentes não esperam um pelo outro e o
    // número de travas é fixo (sem dicionário que cresce por IP).
    private const int Faixas = 64;

    private static readonly SemaphoreSlim[] Travas = Enumerable.Range(0, Faixas).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private readonly TimeProvider _relogio = relogio ?? TimeProvider.System;

    // Como o lock do incremento do cache (RedisCacheService): cache travado não empilha todos os pedidos.
    private readonly TimeSpan _esperaMaxima = esperaMaxima ?? TimeSpan.FromSeconds(5);

    /// <summary>Faixa da chave: o hash de string é estável durante a vida do processo, que é o alcance da trava.</summary>
    public static SemaphoreSlim TravaDa(string chave) => Travas[(uint)chave.GetHashCode() % Faixas];

    public static string Chave(string ip, string balde = BaldePedidos) =>
        $"auth:{balde}:v2:{TokenHashHelper.ComputeSha256Hash(ip)}";

    /// <summary>Conta este pedido. <c>false</c> quando já passou de <see cref="PedidosPorJanela"/> na janela.</summary>
    public async Task<bool> TentarAsync(string? ip, CancellationToken ct = default, string balde = BaldePedidos)
    {
        if (string.IsNullOrWhiteSpace(ip)) return true;

        var chave = Chave(ip, balde);
        var trava = TravaDa(chave);
        if (!await trava.WaitAsync(_esperaMaxima, ct))
            throw new TimeoutException("Timeout ao adquirir a trava do limite de pedidos de acesso.");
        try
        {
            var agora = _relogio.GetUtcNow();
            var atual = await cache.GetAsync<ContadorDaJanela>(chave);
            var vivo = atual is not null && atual.FimDaJanela > agora;
            var fim = vivo ? atual!.FimDaJanela : agora + Janela;
            var contagem = vivo ? atual!.Contagem + 1 : 1;
            await cache.SetAsync(chave, new ContadorDaJanela(contagem, fim), fim - agora);
            return contagem <= PedidosPorJanela;
        }
        finally
        {
            trava.Release();
        }
    }

    /// <summary>Conta o pedido e lança <see cref="LimitePedidosAcessoExcedidoException"/> quando o IP passou do teto.</summary>
    public async Task ExigirAsync(string? ip, CancellationToken ct = default, string balde = BaldePedidos)
    {
        if (!await TentarAsync(ip, ct, balde))
            throw new LimitePedidosAcessoExcedidoException((int)Janela.TotalSeconds);
    }
}
