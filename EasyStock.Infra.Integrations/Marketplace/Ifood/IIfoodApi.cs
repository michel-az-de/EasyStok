namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>
/// Base HTTP do iFood (F1.2, #3858): token, 401 com uma repetição, retry só na leitura. As portas por módulo (pedido,
/// loja, eventos) nascem nas fatias que as usam e chamam esta. Caminhos são relativos à <c>BaseUrl</c>.
/// </summary>
public interface IIfoodApi
{
    /// <summary>Falso sem <c>Ifood:ClientId</c> e <c>Ifood:ClientSecret</c>: quem chama não deve tentar.</summary>
    bool Habilitado { get; }

    /// <summary>GET com retry em falha de rede, 5xx, 408 e 429. 204 devolve nulo; outro erro lança <see cref="IfoodApiException"/>.</summary>
    Task<T?> LerAsync<T>(string caminho, CancellationToken ct = default);

    /// <summary>Escrita sem retry automático (a ação não é idempotente). Erro lança <see cref="IfoodApiException"/>.</summary>
    Task EscreverAsync(HttpMethod metodo, string caminho, object? corpo = null, CancellationToken ct = default);
}
