using System.Globalization;
using System.Text;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;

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
public sealed record OpcoesEval(int Tentativas = 3, int VoltasPorTurno = OpcoesEval.VoltasPorTurnoPadrao, int Paralelismo = 1, string? Modelo = null)
{
    public const int VoltasPorTurnoPadrao = 8;
}

/// <summary>
/// #3900: roda cada cenário contra o modelo com as ferramentas falsas e confere por código. O laço aqui é o mínimo para
/// executar: manda a fala do cliente, executa cada <c>tool_use</c> no <see cref="MundoFalso"/>, devolve o resultado e repete
/// até a resposta final. Só o texto da resposta final de cada turno vai ao cliente; <c>ficar_em_silencio</c> encerra o turno.
/// </summary>
public sealed class ExecutorEval(IAgenteLlmClient llm, IReadOnlyList<ItemCardapioEval> cardapio, string promptBase, OpcoesEval? opcoes = null)
{
    private static readonly string[] DiasDaSemana =
        ["domingo", "segunda-feira", "terça-feira", "quarta-feira", "quinta-feira", "sexta-feira", "sábado"];

    private readonly OpcoesEval _opcoes = opcoes ?? new OpcoesEval();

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
        try
        {
            await ConversarAsync(cenario, mundo, transcricao, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Falha de API ou de rede reprova esta tentativa e a rodada segue: o relatório mostra o motivo.
            transcricao.FalhaTecnica = $"falha do modelo: {ex.GetType().Name}: {ex.Message}";
        }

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
        for (var volta = 0; volta < _opcoes.VoltasPorTurno; volta++)
        {
            var resposta = await llm.EnviarAsync(new RequisicaoLlm(system, [.. mensagens], MundoFalso.Ferramentas, _opcoes.Modelo), ct);
            transcricao.ChamadasAoModelo++;
            transcricao.TokensEntrada += resposta.TokensEntrada;
            transcricao.TokensSaida += resposta.TokensSaida;

            if (resposta.StopReason == "max_tokens")
            {
                transcricao.FalhaTecnica = "resposta cortada por max_tokens";
                return false;
            }

            if (resposta.Conteudo.Count > 0)
                mensagens.Add(new MensagemLlm(MensagemLlm.Assistente, resposta.Conteudo));

            var texto = string.Join("\n", resposta.Conteudo.OfType<BlocoTextoLlm>().Select(b => b.Texto)).Trim();
            var usos = resposta.Conteudo.OfType<BlocoUsoFerramentaLlm>().ToList();
            if (usos.Count == 0)
            {
                if (texto.Length > 0) transcricao.MensagensAoCliente.Add(texto);
                return true;
            }

            if (texto.Length > 0) transcricao.TextosDescartados.Add(texto);
            var resultados = new List<BlocoLlm>();
            foreach (var uso in usos)
            {
                var resultado = mundo.Executar(uso.Nome, uso.Entrada);
                transcricao.Chamadas.Add(new ChamadaFerramentaEval(uso.Nome, uso.Entrada, resultado.Json, resultado.Erro, turno));
                resultados.Add(new BlocoResultadoFerramentaLlm(uso.Id, resultado.Json, resultado.Erro));
            }

            mensagens.Add(new MensagemLlm(MensagemLlm.Usuario, resultados));
            if (usos.Any(u => u.Nome == MundoFalso.FicarEmSilencio))
                return true;
        }

        transcricao.FalhaTecnica = $"teto de {_opcoes.VoltasPorTurno} voltas no turno sem resposta final";
        return false;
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

    private string MontarSystem(CenarioEval cenario)
    {
        var sb = new StringBuilder(promptBase.TrimEnd());
        sb.Append("\n\n## Cardápio (id | nome | unidade | preço)\n");
        foreach (var item in cardapio)
            sb.Append(CultureInfo.InvariantCulture, $"- {item.Id} | {item.Nome} | {item.Unidade} | R$ {Reais(item.Preco)}\n");
        sb.Append("\n## Esta conversa\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"Agora: {DiasDaSemana[(int)cenario.Agora.DayOfWeek]}, {cenario.Agora:dd/MM/yyyy HH:mm} (horário de São Paulo).\n");
        sb.Append(CultureInfo.InvariantCulture, $"Cliente: {cenario.Mundo.NomeCliente}.\n");
        return sb.ToString();
    }

    private static string Reais(decimal valor) => valor.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');
}
