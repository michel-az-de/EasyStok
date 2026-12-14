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
    /// </summary>
    Task RenovarUsoAsync(Guid id, DateTime agora, CancellationToken ct = default);

    /// <summary>
    /// seguranca-sessao-3 (#3756): o cliente da sessão existe na empresa e não está bloqueado, e a loja da empresa segue ativa.
    /// Roda antes de o tenant estar resolvido: filtra explicitamente por empresa e cliente.
    /// </summary>
    Task<bool> ClienteELojaAtivosAsync(Guid empresaId, Guid clienteId, CancellationToken ct = default);
}
