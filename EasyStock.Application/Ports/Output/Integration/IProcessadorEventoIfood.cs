using EasyStock.Domain.Integration;

namespace EasyStock.Application.Ports.Output.Integration;

/// <summary>
/// Ponto de extensão da F1.3 (#3859): o que fazer com um evento do iFood já gravado e confirmado. Roda num escopo da
/// empresa dona do evento. A F1.5 (#3861) troca a implementação padrão pela que importa o pedido. Lançar exceção conta
/// uma tentativa; no limite o evento fica <see cref="SituacaoEventoIfood.Falhou"/>.
/// </summary>
public interface IProcessadorEventoIfood
{
    /// <summary>Situação final do evento: <see cref="SituacaoEventoIfood.Processado"/> ou <see cref="SituacaoEventoIfood.AguardandoImportacao"/>.</summary>
    Task<SituacaoEventoIfood> ProcessarAsync(EventoIfood evento, CancellationToken ct);
}

/// <summary>Padrão até a F1.5: não cria pedido e não perde o evento, que fica guardado como "aguardando importação".</summary>
public sealed class ProcessadorEventoIfoodAguardandoImportacao : IProcessadorEventoIfood
{
    public Task<SituacaoEventoIfood> ProcessarAsync(EventoIfood evento, CancellationToken ct) =>
        Task.FromResult(SituacaoEventoIfood.AguardandoImportacao);
}
