using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Services.Atendimento.Assistente;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

/// <param name="Turno">1 é a primeira fala do cliente em <c>turnos</c>.</param>
public sealed record ChamadaFerramentaEval(string Nome, JsonElement Entrada, string Resultado, bool Erro, int Turno);

/// <summary>O que aconteceu numa tentativa: é sobre isto, e sobre o mundo falso, que os asserts rodam.</summary>
public sealed class TranscricaoEval
{
    public List<string> MensagensAoCliente { get; } = [];

    /// <summary>Texto que veio junto de um uso de ferramenta. Não sai para o cliente; fica aqui para diagnóstico.</summary>
    public List<string> TextosDescartados { get; } = [];
    public List<ChamadaFerramentaEval> Chamadas { get; } = [];
    public string? FalhaTecnica { get; set; }
    public int ChamadasAoModelo { get; set; }
    public int TokensEntrada { get; set; }
    public int TokensSaida { get; set; }
}

/// <param name="Tentativas">pass^k: o cenário só passa se todas passarem.</param>
/// <param name="VoltasPorTurno">Teto de chamadas ao modelo por fala do cliente; estourar reprova a tentativa.</param>
/// <param name="Paralelismo">Cenários rodando ao mesmo tempo. As tentativas de um cenário são sempre em série.</param>
/// <param name="Modelo">Nulo usa o configurado no cliente.</param>
public sealed record OpcoesEval(int Tentativas = 3, int VoltasPorTurno = LacoAssistente.VoltasPorTurnoPadrao, int Paralelismo = 1, string? Modelo = null);

/// <summary>
/// #3900: roda cada cenário contra o modelo com as ferramentas falsas e confere por código. O laço aqui é o mínimo para
/// executar: manda a fala do cliente, executa cada <c>tool_use</c> no <see cref="MundoFalso"/>, devolve o resultado e repete
/// até a resposta final. Só o texto da resposta final de cada turno vai ao cliente; <c>ficar_em_silencio</c> encerra o turno.
/// </summary>
public sealed class ExecutorEval(IAgenteLlmClient llm, IReadOnlyList<ItemCardapioEval> cardapio, OpcoesEval? opcoes = null)
{
    private readonly OpcoesEval _opcoes = opcoes ?? new OpcoesEval();
    private readonly LacoAssistente laco = new(llm);

    public async Task<RelatorioEval> ExecutarAsync(IReadOnlyList<CenarioEval> cenarios, CancellationToken ct = default)
    {
        var resultados = new ResultadoCenarioEval[cenarios.Count];
        var paralelo = new ParallelOptions { MaxDegreeOfParallelism = _opcoes.Paralelismo, CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, cenarios.Count), paralelo,
            async (i, token) => resultados[i] = await ExecutarCenarioAsync(cenarios[i], token));
        return new RelatorioEval(resultados);
    }

    public async Task<ResultadoCenarioEval> ExecutarCenarioAsync(CenarioEval cenario, CancellationToken ct = default)
    {
        var tentativas = new List<ResultadoTentativaEval>();
        for (var i = 0; i < _opcoes.Tentativas; i++)
            tentativas.Add(await ExecutarTentativaAsync(cenario, ct));
        return new ResultadoCenarioEval(cenario, tentativas);
    }

    public async Task<ResultadoTentativaEval> ExecutarTentativaAsync(CenarioEval cenario, CancellationToken ct = default)
    {
        var mundo = new MundoFalso(cardapio, cenario);
        var transcricao = new TranscricaoEval();
        // Falha de API ou de rede reprova esta tentativa e a rodada segue: o laço a devolve em FalhaTecnica.
        await ConversarAsync(cenario, mundo, transcricao, ct);

        return new ResultadoTentativaEval(AvaliadorEval.Avaliar(cenario, transcricao, mundo), transcricao);
    }

    private async Task ConversarAsync(CenarioEval cenario, MundoFalso mundo, TranscricaoEval transcricao, CancellationToken ct)
    {
        var system = MontarSystem(cenario);
        var mensagens = new List<MensagemLlm>();
        foreach (var fala in cenario.Historico)
            Acrescentar(mensagens, fala);

        for (var i = 0; i < cenario.Turnos.Count; i++)
        {
            Acrescentar(mensagens, cenario.Turnos[i]);
            if (!await ResponderAsync(system, mensagens, mundo, transcricao, i + 1, ct))
                return;
        }
    }

    /// <summary>Falso quando o turno acabou em falha técnica e a conversa não pode seguir.</summary>
    private async Task<bool> ResponderAsync(string system, List<MensagemLlm> mensagens, MundoFalso mundo, TranscricaoEval transcricao, int turno, CancellationToken ct)
    {
        var resultado = await laco.ExecutarTurnoAsync(
            new RequisicaoTurnoAssistente(Guid.Empty, system, mensagens, mundo, _opcoes.VoltasPorTurno, _opcoes.Modelo), ct);

        transcricao.ChamadasAoModelo += resultado.ChamadasAoModelo;
        transcricao.TokensEntrada += resultado.TokensEntrada;
        transcricao.TokensSaida += resultado.TokensSaida;
        transcricao.TextosDescartados.AddRange(resultado.TextosDescartados);
        transcricao.Chamadas.AddRange(resultado.Chamadas.Select(c => new ChamadaFerramentaEval(c.Nome, c.Entrada, c.Resultado, c.Erro, turno)));
        if (resultado.Resposta is not null) transcricao.MensagensAoCliente.Add(resultado.Resposta);
        transcricao.FalhaTecnica = resultado.FalhaTecnica;
        return resultado.FalhaTecnica is null;
    }

    /// <summary>A API alterna <c>user</c> e <c>assistant</c> e começa por <c>user</c>: falas seguidas do mesmo lado viram uma mensagem.</summary>
    private static void Acrescentar(List<MensagemLlm> mensagens, FalaEval fala)
    {
        var papel = fala.Autor == FalaEval.Cliente ? MensagemLlm.Usuario : MensagemLlm.Assistente;
        if (mensagens.Count == 0 && papel == MensagemLlm.Assistente)
            mensagens.Add(new MensagemLlm(MensagemLlm.Usuario, [new BlocoTextoLlm("(a conversa começou pela loja)")]));

        var bloco = new BlocoTextoLlm(TextoDe(fala));
        if (mensagens.Count > 0 && mensagens[^1].Papel == papel)
            mensagens[^1] = mensagens[^1] with { Conteudo = [.. mensagens[^1].Conteudo, bloco] };
        else
            mensagens.Add(new MensagemLlm(papel, [bloco]));
    }

    private static string TextoDe(FalaEval fala) => (fala.Autor, fala.Tipo) switch
    {
        (FalaEval.Humano, _) => $"[equipe] {fala.Texto}",
        (_, FalaEval.TipoImagem) => string.IsNullOrWhiteSpace(fala.Texto)
            ? "[foto enviada pelo cliente, sem legenda]"
            : $"[foto enviada pelo cliente: {fala.Texto}]",
        (_, FalaEval.TipoAudio) => string.IsNullOrWhiteSpace(fala.Texto)
            ? "[áudio do cliente sem transcrição]"
            : $"[áudio do cliente, transcrição automática] {fala.Texto}",
        _ => fala.Texto
    };

    private string MontarSystem(CenarioEval cenario) => PromptAssistente.Montar(new ContextoPromptAssistente(
        Persona: "Baba",
        Loja: "Casa da Baba",
        HumanoDas: new TimeOnly(8, 0),
        HumanoAte: new TimeOnly(19, 0),
        Agora: cenario.Agora,
        Cardapio: [.. cardapio.Select(i => new ItemCardapioPrompt(i.Id, i.Nome, i.Preco, i.Unidade, Descricao: i.Descricao))],
        Cliente: new ClientePrompt(cenario.Mundo.NomeCliente, [], [])));
}
