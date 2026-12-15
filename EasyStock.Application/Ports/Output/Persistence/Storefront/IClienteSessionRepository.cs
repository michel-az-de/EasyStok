using EasyStock.Domain.Entities.Storefront;

namespace EasyStock.Application.Ports.Output.Persistence.Storefront;

public interface IClienteSessionRepository
{
    /// <summary>Lookup por sid (UUID embutido no JWT). Retorna null se não existe.</summary>
    Task<ClienteSession?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task AddAsync(ClienteSession session, CancellationToken ct = default);
    Task UpdateAsync(ClienteSession session, CancellationToken ct = default);

    /// <summary>
    /// seguranca-sessao-4 (#3756): renova só <c>UltimoUsoEm</c>, num UPDATE próprio e sem tocar no unit of work da
    /// requisição (o commit dele gravaria alterações parciais de outro use case). Nunca revive sessão revogada.
    /// #3773: só grava se o último uso é anterior a <paramref name="usadoAntesDe"/> e devolve se gravou. O cookie é reemitido em todo uso válido, gravando ou não.
    /// </summary>
    Task<bool> RenovarUsoAsync(Guid id, DateTime agora, DateTime usadoAntesDe, CancellationToken ct = default);

    /// <summary>
    /// seguranca-sessao-3 (#3756): o cliente da sessão existe na empresa e não está bloqueado, e a loja da empresa segue ativa.
    /// Roda com o tenant da requisição já fixado (RLS vale); o filtro por empresa e cliente é a segunda trava.
    /// #3773: a loja ativa é a do <paramref name="slug"/> da rota, não qualquer loja da empresa.
    /// </summary>
    Task<bool> ClienteELojaAtivosAsync(Guid empresaId, Guid clienteId, string slug, CancellationToken ct = default);
}
