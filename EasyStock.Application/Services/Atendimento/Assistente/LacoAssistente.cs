using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Domain.Enums.Ia;

namespace EasyStock.Application.Services.Atendimento.Assistente;

/// <param name="Mensagens">Histórico até a fala do cliente. O laço acrescenta as mensagens do assistente e os resultados de ferramenta.</param>
/// <param name="VoltasPorTurno">Teto de chamadas ao modelo por fala do cliente; estourar vira falha técnica.</param>
/// <param name="Modelo">Nulo usa o configurado no cliente.</param>
public sealed record RequisicaoTurnoAssistente(
    Guid EmpresaId,
    string System,
    List<MensagemLlm> Mensagens,
    IExecutorFerramentasAssistente Ferramentas,
    int VoltasPorTurno = LacoAssistente.VoltasPorTurnoPadrao,
    string? Modelo = null);

public sealed record ChamadaFerramentaAssistente(string Nome, System.Text.Json.JsonElement Entrada, string Resultado, bool Erro);

public sealed class ResultadoTurnoAssistente
{
    /// <summary>Texto final ao cliente. Nulo no silêncio e na falha técnica.</summary>
    public string? Resposta { get; set; }

    public bool Silencio { get; set; }

    public List<ChamadaFerramentaAssistente> Chamadas { get; } = [];

    /// <summary>Texto que veio junto de um uso de ferramenta. Não sai para o cliente; fica para diagnóstico.</summary>
    public List<string> TextosDescartados { get; } = [];

    public string? FalhaTecnica { get; set; }
    public int ChamadasAoModelo { get; set; }
    public int TokensEntrada { get; set; }
    public int TokensSaida { get; set; }
}

/// <summary>
/// #3900: o laço de tool use de UM turno da assistente: manda a conversa, executa cada <c>tool_use</c>, devolve o resultado
/// e repete até a resposta final. Só o texto da resposta final vai ao cliente; <c>ficar_em_silencio</c> encerra o turno.
/// </summary>
public sealed class LacoAssistente(IAgenteLlmClient llm)
{
    public const int VoltasPorTurnoPadrao = 8;

    public async Task<ResultadoTurnoAssistente> ExecutarTurnoAsync(RequisicaoTurnoAssistente requisicao, CancellationToken ct = default)
    {
        var turno = new ResultadoTurnoAssistente();
        try
        {
            await ConduzirAsync(requisicao, turno, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Falha de API ou de rede encerra o turno com o motivo; quem chama decide o que fazer.
            turno.FalhaTecnica = $"falha do modelo: {ex.GetType().Name}: {ex.Message}";
        }

        return turno;
    }

    private async Task ConduzirAsync(RequisicaoTurnoAssistente requisicao, ResultadoTurnoAssistente turno, CancellationToken ct)
    {
        var mensagens = requisicao.Mensagens;
        for (var volta = 0; volta < requisicao.VoltasPorTurno; volta++)
        {
            var resposta = await llm.EnviarAsync(
                new RequisicaoLlm(requisicao.System, [.. mensagens], FerramentasAssistente.Definicoes, requisicao.Modelo)
                {
                    EmpresaId = requisicao.EmpresaId,
                    Finalidade = FinalidadeIa.Atendimento
                }, ct);
            turno.ChamadasAoModelo++;
            turno.TokensEntrada += resposta.TokensEntrada;
            turno.TokensSaida += resposta.TokensSaida;

            if (resposta.StopReason == "max_tokens")
            {
                turno.FalhaTecnica = "resposta cortada por max_tokens";
                return;
            }

            if (resposta.Conteudo.Count > 0)
                mensagens.Add(new MensagemLlm(MensagemLlm.Assistente, resposta.Conteudo));

            var texto = string.Join("\n", resposta.Conteudo.OfType<BlocoTextoLlm>().Select(b => b.Texto)).Trim();
            var usos = resposta.Conteudo.OfType<BlocoUsoFerramentaLlm>().ToList();
            if (usos.Count == 0)
            {
                if (texto.Length > 0) turno.Resposta = texto;
                return;
            }

            if (texto.Length > 0) turno.TextosDescartados.Add(texto);
            var resultados = new List<BlocoLlm>();
            foreach (var uso in usos)
            {
                var resultado = await requisicao.Ferramentas.ExecutarAsync(uso.Nome, uso.Entrada, ct);
                turno.Chamadas.Add(new ChamadaFerramentaAssistente(uso.Nome, uso.Entrada, resultado.Json, resultado.Erro));
                resultados.Add(new BlocoResultadoFerramentaLlm(uso.Id, resultado.Json, resultado.Erro));
            }

            mensagens.Add(new MensagemLlm(MensagemLlm.Usuario, resultados));
            if (usos.Any(u => u.Nome == FerramentasAssistente.FicarEmSilencio))
            {
                turno.Silencio = true;
                return;
            }
        }

        turno.FalhaTecnica = $"teto de {requisicao.VoltasPorTurno} voltas no turno sem resposta final";
    }
}
