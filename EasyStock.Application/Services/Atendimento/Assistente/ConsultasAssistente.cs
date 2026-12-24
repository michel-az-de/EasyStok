using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Application.UseCases.ListarPedidosCliente;

namespace EasyStock.Application.Services.Atendimento.Assistente;

/// <summary>Linha de pedido como a assistente a enxerga. <c>ItemId</c> segue o id do cardápio da assistente (<c>item</c> ou <c>item/porcao</c>).</summary>
public sealed record ItemDoPedidoAssistente(string ItemId, string Nome, decimal Quantidade, decimal PrecoUnitario);

/// <summary>Pedido em andamento da conversa.</summary>
/// <param name="ForaDoCardapio">#4074: item lançado à mão pela equipe. Entra no total e na leitura; as ferramentas da assistente não o alteram.</param>
public sealed record PedidoDaConversaAssistente(
    Guid Id, string Status, decimal Total, decimal TotalPago, decimal Frete, DateTime? AgendadoParaEm,
    IReadOnlyList<ItemDoPedidoAssistente> Itens, IReadOnlyList<ItemDoPedidoAssistente>? ForaDoCardapio = null);

/// <summary>Linha do histórico de pedidos do cliente da conversa.</summary>
public sealed record PedidoRecenteAssistente(Guid Id, string Status, decimal Total, DateTime CriadoEm, DateTime? AgendadoParaEm, int ItensCount);

/// <summary>
/// #3900: as leituras reais de que as ferramentas da assistente precisam. Porta mínima sobre use cases concretos
/// (<see cref="FerramentasAssistenteSombra"/> não monta cada um deles no teste). Só leitura.
/// </summary>
public interface IConsultasAssistente
{
    Task<ValidarEnderecoResult> ValidarEnderecoAsync(ValidarEnderecoInput input, CancellationToken ct);

    Task<PedidoDaConversaAssistente?> PedidoDaConversaAsync(Guid empresaId, Guid conversaId, CancellationToken ct);

    Task<IReadOnlyList<PedidoRecenteAssistente>> UltimosPedidosAsync(Guid empresaId, Guid clienteId, CancellationToken ct);

    /// <summary>O cardápio da vitrine ativa. Sem vitrine ativa: <see cref="Domain.Exceptions.Storefront.StorefrontNaoEncontradoException"/>.</summary>
    Task<CardapioDaComandaResult> CardapioAsync(Guid empresaId, CancellationToken ct);
}

public sealed class ConsultasAssistente(
    ValidarEnderecoUseCase validarEndereco,
    ObterPedidoConversaUseCase obterPedidoConversa,
    ListarPedidosUseCase listarPedidos,
    ListarCardapioComandaUseCase listarCardapio) : IConsultasAssistente
{
    public const int UltimosPedidos = 5;

    public Task<ValidarEnderecoResult> ValidarEnderecoAsync(ValidarEnderecoInput input, CancellationToken ct) =>
        validarEndereco.ExecuteAsync(input, ct);

    public Task<CardapioDaComandaResult> CardapioAsync(Guid empresaId, CancellationToken ct) =>
        listarCardapio.ExecuteAsync(empresaId, ct);

    public async Task<PedidoDaConversaAssistente?> PedidoDaConversaAsync(Guid empresaId, Guid conversaId, CancellationToken ct)
    {
        var pedido = await obterPedidoConversa.ExecuteAsync(empresaId, conversaId, ct);
        return pedido is null
            ? null
            : new PedidoDaConversaAssistente(
                pedido.PedidoId, pedido.Status, pedido.Total, PagoEfetivo(pedido.Total, pedido.TotalPago, pedido.AReceber), pedido.Frete, pedido.AgendadoParaEm,
                pedido.Itens.Where(i => i.CardapioItemId is not null).Select(i => new ItemDoPedidoAssistente(
                    i.VariacaoId is { } porcao ? $"{i.CardapioItemId}/{porcao}" : i.CardapioItemId!.Value.ToString(),
                    i.Nome, i.Quantidade, i.PrecoUnitario)).ToList(),
                pedido.Itens.Where(i => i.CardapioItemId is null)
                    .Select(i => new ItemDoPedidoAssistente(string.Empty, i.Nome, i.Quantidade, i.PrecoUnitario)).ToList());
    }

    /// <summary>#3802: o pago que a assistente enxerga é o total menos o que falta com a baixa da conta; sem o saldo, o do pedido.</summary>
    public static decimal PagoEfetivo(decimal total, decimal totalPago, decimal? aReceber) =>
        aReceber is { } falta ? Math.Max(totalPago, total - falta) : totalPago;

    public async Task<IReadOnlyList<PedidoRecenteAssistente>> UltimosPedidosAsync(Guid empresaId, Guid clienteId, CancellationToken ct)
    {
        var lista = await listarPedidos.ExecuteAsync(new ListarPedidosQuery(empresaId, PageSize: UltimosPedidos, ClienteId: clienteId), ct);
        return lista.Items.Select(p => new PedidoRecenteAssistente(p.Id, p.Status, p.Total, p.CriadoEm, p.AgendadoParaEm, p.ItensCount)).ToList();
    }
}
