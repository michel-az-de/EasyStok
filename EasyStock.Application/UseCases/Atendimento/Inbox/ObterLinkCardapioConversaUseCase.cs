using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Comanda;

namespace EasyStock.Application.UseCases.Atendimento.Inbox;

/// <param name="Url">Só quando o link já saiu em mensagem; nula significa que não há o que reenviar.</param>
/// <param name="ExpiraEm">Validade do link vigente; nula sem link vigente.</param>
/// <param name="Motivo">Por que não dá para reenviar: <c>sem_link</c>, <c>nao_enviado</c>, <c>conversa_encerrada</c>,
/// <c>perto_de_vencer</c>, <c>outro_dia</c> ou <c>janela_fechada</c>. Nulo quando dá.</param>
public sealed record LinkCardapioVigenteResult(string? Url, DateTime? ExpiraEm, bool PodeEditar,
    IReadOnlyList<ItemSelecionadoComanda> Itens, bool PodeReenviar, string? Motivo, long NumeroComanda);

/// <summary>
/// #3509: o link do cardápio vigente da conversa, para reenviar o mesmo. Só lê: não cria nem vence link. O banco
/// guarda só o hash, então o endereço só volta quando está numa mensagem enviada.
/// </summary>
public sealed class ObterLinkCardapioConversaUseCase(
    IConversaRepository conversaRepository,
    LinkCardapioConversaService linkCardapio,
    ComandaClienteUseCase comanda,
    TimeProvider relogio)
{
    public async Task<LinkCardapioVigenteResult> ExecuteAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default)
    {
        var conversa = await conversaRepository.ObterPorIdAsync(empresaId, conversaId, ct)
            ?? throw new ConversaNaoEncontradaException(conversaId);
        var agora = relogio.GetUtcNow().UtcDateTime;
        if (await linkCardapio.VigenteAsync(empresaId, conversaId, agora, ct) is not { } link)
            return new(null, null, false, [], false, "sem_link", conversa.NumeroComanda);

        var url = await LinkCardapioConversaService.UrlEntregueAsync(conversaRepository, link, ct);
        var estado = await comanda.EstadoAsync(link, ct);
        // Canal sem tag para fora da janela (WhatsApp) não aceita o texto com o link depois dela.
        var motivo = url is null ? "nao_enviado"
            : !conversa.EstaAberta ? "conversa_encerrada"
            : LinkCardapioConversaService.ImpedimentoDeReenvio(link, agora)
                ?? (!conversa.DentroDaJanela(agora) && conversa.Capacidades.TagsForaDaJanela.Count == 0 ? "janela_fechada" : null);
        return new(url, link.ExpiraEm, estado.PodeEditar, estado.Selecao, motivo is null, motivo, conversa.NumeroComanda);
    }
}
