using EasyStock.Application.Ports.Output.Integration.Logistica;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Entregas;

/// <summary>
/// Despacho sem provedor neste host: o Worker e os conteineres que só montam a aplicação não registram a Lalamove.
/// Existe para o grafo de DI de quem cancela pedido (que cancela a corrida junto) fechar em todo host; o host da API
/// registra o gateway real por cima. Toda chamada diz que o despacho está indisponível, e o cancelamento do pedido
/// trata isso como "corrida a conferir" na trilha.
/// </summary>
public sealed class GatewayLogisticaIndisponivel : ILogisticaGateway
{
    private static readonly LogisticaIndisponivelException Indisponivel = new("O despacho pela API não está disponível neste serviço.");

    public EmpresaEntregador Provedor => EmpresaEntregador.Lalamove;
    public Task<bool> ConectadoAsync(Guid empresaId, CancellationToken ct = default) => Task.FromResult(false);
    public Task<CotacaoCorrida> CotarAsync(Guid empresaId, PedidoCotacaoCorrida pedido, CancellationToken ct = default) => throw Indisponivel;
    public Task<CotacaoCorrida> ObterCotacaoAsync(Guid empresaId, string cotacaoId, CancellationToken ct = default) => throw Indisponivel;
    public Task<SituacaoCorridaProvedor> ChamarAsync(Guid empresaId, PedidoChamadaCorrida pedido, CancellationToken ct = default) => throw Indisponivel;
    public Task<SituacaoCorridaProvedor?> ConsultarAsync(Guid empresaId, string idExterno, CancellationToken ct = default) => throw Indisponivel;
    public Task<MotoristaCorrida?> ObterMotoristaAsync(Guid empresaId, string idExterno, string motoristaIdExterno, CancellationToken ct = default) => throw Indisponivel;
    public Task CancelarAsync(Guid empresaId, string idExterno, CancellationToken ct = default) => throw Indisponivel;
    public Task AdicionarGorjetaAsync(Guid empresaId, string idExterno, int centavos, CancellationToken ct = default) => throw Indisponivel;
    public Task<bool> WebhookAutenticoAsync(Guid empresaId, string corpo, CancellationToken ct = default) => Task.FromResult(false);
}
