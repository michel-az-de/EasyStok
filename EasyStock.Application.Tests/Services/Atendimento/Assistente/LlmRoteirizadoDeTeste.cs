using EasyStock.Application.Ports.Output.Ai;

namespace EasyStock.Application.Tests.Services.Atendimento.Assistente;

/// <summary>Cliente LLM de teste: devolve as respostas na ordem (ou lança) e guarda o que recebeu.</summary>
internal sealed class LlmRoteirizadoDeTeste(Func<RequisicaoLlm, RespostaLlm> responder) : IAgenteLlmClient
{
    public LlmRoteirizadoDeTeste(params RespostaLlm[] respostas) : this(Fila(respostas)) { }

    /// <summary>Cópia das mensagens no instante do envio: o laço continua acrescentando na lista original.</summary>
    public List<(RequisicaoLlm Requisicao, int Mensagens)> Enviadas { get; } = [];

    public bool Disponivel => true;

    public Task<RespostaLlm> EnviarAsync(RequisicaoLlm requisicao, CancellationToken ct = default)
    {
        Enviadas.Add((requisicao, requisicao.Mensagens.Count));
        return Task.FromResult(responder(requisicao));
    }

    private static Func<RequisicaoLlm, RespostaLlm> Fila(RespostaLlm[] respostas)
    {
        var fila = new Queue<RespostaLlm>(respostas);
        return _ => fila.Count > 0 ? fila.Dequeue() : throw new InvalidOperationException("O roteiro do modelo acabou.");
    }
}
