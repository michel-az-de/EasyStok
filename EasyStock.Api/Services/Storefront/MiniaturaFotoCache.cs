using Microsoft.Extensions.Caching.Memory;

namespace EasyStock.Api.Services.Storefront;

public sealed class MiniaturaFotoCache(IMemoryCache cache) : IMiniaturaFotoCache
{
    private readonly Lock _trava = new();

    public async Task<T> ObterOuGerarAsync<T>(string chave, TimeSpan validade, Func<Task<T>> gerar)
    {
        var chaveCache = $"miniatura:{chave}";
        Lazy<Task<T>> pronta;
        // GetOrCreate não é atômico: a trava garante um único Lazy por chave. Criar o Lazy é barato; a geração roda fora dela.
        lock (_trava)
        {
            pronta = cache.GetOrCreate(chaveCache, entrada =>
            {
                entrada.AbsoluteExpirationRelativeToNow = validade;
                entrada.Size = 1; // ignorado sem SizeLimit; necessário se o cache ganhar um
                return new Lazy<Task<T>>(gerar, LazyThreadSafetyMode.ExecutionAndPublication);
            })!;
        }

        try { return await pronta.Value; }
        catch
        {
            // Falha não fica guardada; só remove se a entrada ainda for a que falhou.
            lock (_trava)
            {
                if (cache.TryGetValue(chaveCache, out Lazy<Task<T>>? atual) && ReferenceEquals(atual, pronta)) cache.Remove(chaveCache);
            }
            throw;
        }
    }
}
