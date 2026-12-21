using System.Text.Json;

namespace EasyStock.Application.Services.Atendimento.Assistente;

/// <summary>#3900: executa uma ferramenta pedida pelo modelo. Falha de negócio volta como <see cref="ResultadoFerramentaAssistente.Erro"/>, não como exceção.</summary>
public interface IExecutorFerramentasAssistente
{
    Task<ResultadoFerramentaAssistente> ExecutarAsync(string nome, JsonElement entrada, CancellationToken ct);
}

/// <param name="Json">Corpo devolvido ao modelo no <c>tool_result</c>.</param>
public sealed record ResultadoFerramentaAssistente(string Json, bool Erro);
