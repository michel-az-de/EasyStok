using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;

namespace EasyStock.Application.UseCases.Atendimento.Assistente;

/// <summary>Rascunho da assistente para a dona ver (#3900). <c>Texto</c> e <c>Em</c> nulos quando não há rascunho a mostrar.</summary>
public sealed record RascunhoAssistenteResult(string? Texto, DateTime? Em, string Persona);

/// <summary>
/// #3900: o rascunho que a assistente deixou na conversa, se ainda vale. Só aparece quando é ESTRITAMENTE posterior à última
/// mensagem do cliente ou da equipe: depois dela, o rascunho já foi superado (a dona respondeu enquanto o turno rodava, ou o
/// cliente falou de novo). Só lê.
/// </summary>
public sealed class ObterRascunhoAssistenteUseCase(
    IConversaRepository conversas,
    IEstadoAssistenteConversaRepository estados,
    IConfiguracaoAtendimentoRepository configuracoes)
{
    public async Task<RascunhoAssistenteResult> ExecuteAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default)
    {
        if (await conversas.ObterSituacaoAsync(empresaId, conversaId, ct) is null)
            throw new ConversaNaoEncontradaException(conversaId);

        var persona = (await configuracoes.GetOrDefaultAsync(empresaId)).PersonaAssistente;
        var estado = await estados.ObterAsync(empresaId, conversaId, ct);
        if (estado is not { RascunhoTexto: { } texto, RascunhoEm: { } em })
            return new RascunhoAssistenteResult(null, null, persona);

        var ultima = await conversas.ObterInstanteDaUltimaMensagemDePessoaAsync(empresaId, conversaId, ct);
        return ultima is { } u && em <= u
            ? new RascunhoAssistenteResult(null, null, persona)
            : new RascunhoAssistenteResult(texto, em, persona);
    }
}
