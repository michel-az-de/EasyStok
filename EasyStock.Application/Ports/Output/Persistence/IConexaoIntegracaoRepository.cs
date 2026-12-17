using EasyStock.Domain.Integration;

namespace EasyStock.Application.Ports.Output.Persistence;

/// <summary>Conexão da loja com um provedor (F1.1, #3857). Só prepara a gravação: quem confirma é o <see cref="IUnitOfWork"/>.</summary>
public interface IConexaoIntegracaoRepository
{
    /// <summary>A conexão da empresa com o provedor, rastreada para alteração; null se nunca conectou.</summary>
    Task<ConexaoIntegracao?> ObterAsync(Guid empresaId, string provedor, CancellationToken ct = default);

    Task AdicionarAsync(ConexaoIntegracao conexao, CancellationToken ct = default);

    /// <summary>Há pedido do canal em status não final? O canal tem o mesmo nome do provedor (<c>ifood</c>).</summary>
    Task<bool> ExistePedidoAbertoDoCanalAsync(Guid empresaId, string canal, CancellationToken ct = default);
}
