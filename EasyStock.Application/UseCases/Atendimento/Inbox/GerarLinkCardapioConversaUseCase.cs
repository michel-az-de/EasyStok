using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Inbox;

/// <summary>
/// "Enviar cardápio" do console (#1353): gera o link do cardápio da loja ligado à conversa, o mesmo
/// que o agente manda (<see cref="LinkCardapioConversaService"/>, S48). Conversa de outra empresa é 404
/// e não grava link. #3509: conversa encerrada é recusada (409) e o link vigente já enviado volta sem gerar outro;
/// <c>novo</c> é a escolha explícita que vence o anterior.
/// </summary>
public sealed class GerarLinkCardapioConversaUseCase(
    IConversaRepository conversaRepository,
    LinkCardapioConversaService linkCardapio,
    IUnitOfWork unitOfWork,
    TimeProvider relogio)
{
    public async Task<LinkCardapioConversaGerado> ExecuteAsync(Guid empresaId, Guid conversaId, bool novo = false, CancellationToken ct = default)
    {
        var conversa = await conversaRepository.ObterPorIdAsync(empresaId, conversaId, ct)
            ?? throw new ConversaNaoEncontradaException(conversaId);

        // A comanda de conversa encerrada responde 410 ao cliente: não gera nem vence link.
        if (!conversa.EstaAberta)
            throw new RegraDeDominioVioladaException("Conversa encerrada: reabra o atendimento antes de enviar o cardápio.");

        var agora = relogio.GetUtcNow().UtcDateTime;
        if (!novo && await linkCardapio.ReaproveitarAsync(conversaRepository, empresaId, conversaId, agora, ct) is { } vigente)
            return vigente with { NumeroComanda = conversa.NumeroComanda };

        var link = await linkCardapio.GerarAsync(empresaId, conversaId, agora, ct);
        await unitOfWork.CommitAsync();
        return link with { NumeroComanda = conversa.NumeroComanda };
    }
}
