using Microsoft.Extensions.Caching.Memory;

namespace EasyStock.Api.Services.Storefront;

public sealed class MiniaturaFotoCache(IMemoryCache cache) : IMiniaturaFotoCache
{
    public async Task<T> ObterOuGerarAsync<T>(string chave, TimeSpan validade, Func<Task<T>> gerar)
    {
        var chaveCache = $"miniatura:{chave}";
        var pronta = cache.GetOrCreate(chaveCache, entrada =>
        {
            entrada.AbsoluteExpirationRelativeToNow = validade;
            entrada.Size = 1; // ignorado sem SizeLimit; necessário se o cache ganhar um
            return new Lazy<Task<T>>(gerar, LazyThreadSafetyMode.ExecutionAndPublication);
        })!;

        try { return await pronta.Value; }
        catch
        {
            cache.Remove(chaveCache); // falha não fica guardada
            throw;
        }
    }
}
