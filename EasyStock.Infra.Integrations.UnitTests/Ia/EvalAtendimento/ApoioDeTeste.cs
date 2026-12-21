using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

/// <summary>Cliente LLM falso: devolve as respostas na ordem e guarda o que recebeu. Nenhuma rede, nenhuma chave.</summary>
internal sealed class ClienteLlmRoteirizado(Func<RequisicaoLlm, RespostaLlm> responder) : IAgenteLlmClient
{
    public ClienteLlmRoteirizado(params RespostaLlm[] respostas) : this(Fila(respostas)) { }

    public List<RequisicaoLlm> Requisicoes { get; } = [];

    public bool Disponivel => true;

    public Task<RespostaLlm> EnviarAsync(RequisicaoLlm requisicao, CancellationToken ct = default)
    {
        Requisicoes.Add(requisicao);
        return Task.FromResult(responder(requisicao));
    }

    private static Func<RequisicaoLlm, RespostaLlm> Fila(RespostaLlm[] respostas)
    {
        var fila = new Queue<RespostaLlm>(respostas);
        return _ => fila.Count > 0 ? fila.Dequeue() : throw new InvalidOperationException("O roteiro do modelo acabou.");
    }
}

internal static class Resp
{
    private static int _proximo;

    public static RespostaLlm Diz(string texto) => new("end_turn", [new BlocoTextoLlm(texto)], 0, 0);

    public static RespostaLlm Usa(string nome, string argumentos = "{}", string? texto = null)
    {
        var uso = new BlocoUsoFerramentaLlm($"toolu_{Interlocked.Increment(ref _proximo)}", nome, Json(argumentos));
        return new RespostaLlm(RespostaLlm.StopToolUse, texto is null ? [uso] : [new BlocoTextoLlm(texto), uso], 0, 0);
    }

    public static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

internal static class CenarioDeTeste
{
    public static readonly DateTimeOffset Agora = new(2026, 12, 21, 10, 0, 0, TimeSpan.FromHours(-3));

    public static readonly IReadOnlyList<ItemCardapioEval> Cardapio =
    [
        new("massa-simples", "Massa simples", "kg", 38m),
        new("rondelli-4-queijos", "Rondelli 4 queijos", "un", 42m),
        new("molho-pomodoro", "Molho pomodoro", "un", 10m)
    ];

    public const string QuatroQuilosRetirada =
        """{"itens":[{"item_id":"massa-simples","quantidade":4}],"tipo_entrega":"retirada","data":"2026-12-28"}""";

    public static CenarioEval Criar(EsperadoEval esperado, MundoEval? mundo = null, params string[] turnos) => new()
    {
        Id = "teste",
        Categoria = "pedido",
        Tema = "pedido-simples",
        Descricao = "cenário de teste",
        Agora = Agora,
        Mundo = mundo ?? new MundoEval(),
        Turnos = [.. (turnos.Length == 0 ? ["quero 4 kg de massa simples"] : turnos).Select(t => new FalaEval("cliente", t))],
        Esperado = esperado
    };

    public static ExecutorEval Executor(IAgenteLlmClient llm, OpcoesEval? opcoes = null) =>
        new(llm, Cardapio, "PROMPT-BASE", opcoes);
}

/// <summary>O gabarito do cenário como modelo: cada passo vira uma resposta, na ordem.</summary>
internal static class GabaritoEval
{
    public static ClienteLlmRoteirizado Cliente(CenarioEval cenario) => new([.. cenario.Gabarito.SelectMany(turno => turno)
        .Select(passo => passo.Usa is { } nome ? Resp.Usa(nome, passo.Argumentos?.GetRawText() ?? "{}") : Resp.Diz(passo.Diz ?? ""))]);
}
