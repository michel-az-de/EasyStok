using EasyStock.Domain.Integration;

namespace EasyStock.Application.Ports.Output.Persistence;

/// <summary>Dados do pedido de canal (F1.4, #3860). Só prepara a gravação: quem confirma é o <see cref="IUnitOfWork"/>.</summary>
public interface IPedidoCanalRepository
{
    Task AdicionarAsync(PedidoCanal pedidoCanal, CancellationToken ct = default);

    /// <summary>
    /// Expurgo de 1 ano (D20): apaga documento e JSON bruto dos pedidos criados antes de <see cref="PedidoCanal.LimiteDeRetencao"/>
    /// e mantém os valores. Devolve quantos pedidos mudaram. Roda no escopo da empresa do contexto (ou de todas, sob bypass do job).
    /// </summary>
    Task<int> ExpurgarAsync(DateTime agora, CancellationToken ct = default);
}
