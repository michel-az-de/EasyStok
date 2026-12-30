using EasyStock.Domain.Entities.Storefront;

namespace EasyStock.Application.Ports.Output.Persistence.Storefront;

public interface ICardapioItemRepository
{
    Task<CardapioItem?> GetByIdAsync(Guid storefrontId, Guid id, CancellationToken ct = default);

    /// <summary>
    /// Os itens pedidos do storefront numa ida ao banco, com a mesma carga de <see cref="GetByIdAsync"/> (#1725-8).
    /// Id de outro storefront ou inexistente fica fora; a ordem não é garantida.
    /// </summary>
    Task<IReadOnlyList<CardapioItem>> ListarPorIdsAsync(Guid storefrontId, IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>
    /// Busca item por id COM escopo de empresa (ADR-0031 §3 — fecha IDOR cross-tenant).
    /// <paramref name="empresaId"/> null = SuperAdmin (sem filtro de empresa); com valor =
    /// só retorna o item se o Storefront pertencer àquela empresa, devolvendo null (→ 404,
    /// não 403, para não vazar existência) caso o item seja de outro tenant.
    /// </summary>
    Task<CardapioItem?> GetByIdAndScopeAsync(Guid storefrontId, Guid itemId, Guid? empresaId, CancellationToken ct = default);

    Task<IReadOnlyList<CardapioItem>> GetVisiveisDoStorefrontAsync(Guid storefrontId, CancellationToken ct = default);
    Task<IReadOnlyList<CardapioItem>> GetTodosDoStorefrontAsync(Guid storefrontId, CancellationToken ct = default);

    /// <summary>Só os itens tirados do cardápio (arquivados), com a mesma carga de <see cref="GetTodosDoStorefrontAsync"/> (#1575).</summary>
    Task<IReadOnlyList<CardapioItem>> GetArquivadosDoStorefrontAsync(Guid storefrontId, CancellationToken ct = default);
    Task AddAsync(CardapioItem item, CancellationToken ct = default);
    Task UpdateAsync(CardapioItem item, CancellationToken ct = default);

    /// <summary>Remove (hard delete) o item. Seguro: sem FK de pedido/checkout para cardapio_item.</summary>
    Task RemoveAsync(CardapioItem item, CancellationToken ct = default);

    /// <summary>Conta items (visíveis ou não) no storefront — admin listagem.</summary>
    Task<int> ContarPorStorefrontAsync(Guid storefrontId, CancellationToken ct = default);

    /// <summary>
    /// Conta items por storefront para vários storefronts numa única query (evita N+1 na
    /// listagem admin). Storefronts sem nenhum item não aparecem no dicionário (use default 0).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> ContarPorStorefrontsAsync(IReadOnlyCollection<Guid> storefrontIds, CancellationToken ct = default);

    /// <summary>ProdutoIds já em uso pelo storefront — filtra dropdown ao adicionar.</summary>
    Task<IReadOnlyCollection<Guid>> GetProdutoIdsDoStorefrontAsync(Guid storefrontId, CancellationToken ct = default);

    /// <summary>#1776: o produto está ligado a algum item do cardápio de uma vitrine da empresa (inclusive arquivado).</summary>
    Task<bool> ProdutoEstaNoCardapioAsync(Guid empresaId, Guid produtoId, CancellationToken ct = default);

    /// <summary>#4143: alguma porção do cardápio da empresa aponta para a variação.</summary>
    Task<bool> VariacaoEstaNoCardapioAsync(Guid empresaId, Guid variacaoId, CancellationToken ct = default);
}
