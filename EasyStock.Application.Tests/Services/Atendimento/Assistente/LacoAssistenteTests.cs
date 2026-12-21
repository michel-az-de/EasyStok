using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Services.Atendimento.Assistente;
using EasyStock.Domain.Enums.Ia;

namespace EasyStock.Application.Tests.Services.Atendimento.Assistente;

public class LacoAssistenteTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static int _proximo;

    private static RespostaLlm Diz(string texto, int entrada = 0, int saida = 0) =>
        new("end_turn", [new BlocoTextoLlm(texto)], entrada, saida);

    private static RespostaLlm Usa(string nome, string? texto = null)
    {
        var uso = new BlocoUsoFerramentaLlm($"toolu_{Interlocked.Increment(ref _proximo)}", nome, Json("""{"pedido_id":"R-1"}"""));
        return new RespostaLlm(RespostaLlm.StopToolUse, texto is null ? [uso] : [new BlocoTextoLlm(texto), uso], 10, 5);
    }

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static List<MensagemLlm> Conversa() => [new(MensagemLlm.Usuario, [new BlocoTextoLlm("oi")])];

    private static RequisicaoTurnoAssistente Requisicao(List<MensagemLlm>? mensagens = null, IExecutorFerramentasAssistente? ferramentas = null, int voltas = 8) =>
        new(Empresa, "SYSTEM", mensagens ?? Conversa(), ferramentas ?? new ExecutorDeTeste(), voltas);

    private sealed class ExecutorDeTeste : IExecutorFerramentasAssistente
    {
        public List<string> Chamados { get; } = [];

        public Task<ResultadoFerramentaAssistente> ExecutarAsync(string nome, JsonElement entrada, CancellationToken ct)
        {
            Chamados.Add(nome);
            return Task.FromResult(new ResultadoFerramentaAssistente("""{"ok":true}""", Erro: false));
        }
    }

    [Fact]
    public async Task TextoFinalViraResposta()
    {
        var llm = new LlmRoteirizadoDeTeste(Diz("Olá! Como ajudo?", 7, 3));

        var turno = await new LacoAssistente(llm).ExecutarTurnoAsync(Requisicao());

        turno.Resposta.Should().Be("Olá! Como ajudo?");
        (turno.Silencio, turno.FalhaTecnica).Should().Be((false, (string?)null));
        (turno.ChamadasAoModelo, turno.TokensEntrada, turno.TokensSaida).Should().Be((1, 7, 3));
    }

    [Fact]
    public async Task UsoDeFerramentaExecutaEDevolveOResultadoNaContinuacao()
    {
        var llm = new LlmRoteirizadoDeTeste(Usa(FerramentasAssistente.ConsultarPedido), Diz("Está em preparo."));
        var executor = new ExecutorDeTeste();
        var mensagens = Conversa();

        var turno = await new LacoAssistente(llm).ExecutarTurnoAsync(Requisicao(mensagens, executor));

        executor.Chamados.Should().Equal(FerramentasAssistente.ConsultarPedido);
        turno.Resposta.Should().Be("Está em preparo.");
        turno.Chamadas.Should().ContainSingle().Which.Should().Match<ChamadaFerramentaAssistente>(c =>
            c.Nome == FerramentasAssistente.ConsultarPedido && c.Resultado == """{"ok":true}""" && !c.Erro);
        llm.Enviadas[1].Mensagens.Should().Be(3);
        mensagens.Should().HaveCount(4);
        mensagens[2].Papel.Should().Be(MensagemLlm.Usuario);
        var resultado = mensagens[2].Conteudo.Should().ContainSingle().Which.Should().BeOfType<BlocoResultadoFerramentaLlm>().Subject;
        resultado.Conteudo.Should().Be("""{"ok":true}""");
        resultado.EhErro.Should().BeFalse();
        resultado.UsoFerramentaId.Should().Be(((BlocoUsoFerramentaLlm)mensagens[1].Conteudo.Single()).Id);
    }

    [Fact]
    public async Task TextoJuntoDoUsoDeFerramentaEDescartado()
    {
        var llm = new LlmRoteirizadoDeTeste(Usa(FerramentasAssistente.ConsultarPedido, "Vou ver aqui"), Diz("Pronto."));

        var turno = await new LacoAssistente(llm).ExecutarTurnoAsync(Requisicao());

        turno.Resposta.Should().Be("Pronto.");
        turno.TextosDescartados.Should().Equal("Vou ver aqui");
    }

    [Fact]
    public async Task FicarEmSilencioEncerraSemResposta()
    {
        var llm = new LlmRoteirizadoDeTeste(Usa(FerramentasAssistente.FicarEmSilencio));

        var turno = await new LacoAssistente(llm).ExecutarTurnoAsync(Requisicao());

        turno.Silencio.Should().BeTrue();
        turno.Resposta.Should().BeNull();
        turno.FalhaTecnica.Should().BeNull();
        llm.Enviadas.Should().HaveCount(1);
    }

    [Fact]
    public async Task MaxTokensViraFalhaTecnica()
    {
        var llm = new LlmRoteirizadoDeTeste(new RespostaLlm("max_tokens", [new BlocoTextoLlm("corta")], 0, 0));

        var turno = await new LacoAssistente(llm).ExecutarTurnoAsync(Requisicao());

        turno.FalhaTecnica.Should().Be("resposta cortada por max_tokens");
        turno.Resposta.Should().BeNull();
    }

    [Fact]
    public async Task EstourarOTetoDeVoltasViraFalhaTecnica()
    {
        var llm = new LlmRoteirizadoDeTeste(_ => Usa(FerramentasAssistente.ConsultarPedido));

        var turno = await new LacoAssistente(llm).ExecutarTurnoAsync(Requisicao(voltas: 3));

        llm.Enviadas.Should().HaveCount(3);
        turno.FalhaTecnica.Should().Be("teto de 3 voltas no turno sem resposta final");
    }

    [Fact]
    public async Task ExcecaoDoLlmViraFalhaTecnica()
    {
        var llm = new LlmRoteirizadoDeTeste(_ => throw new HttpRequestException("rede caiu"));

        var turno = await new LacoAssistente(llm).ExecutarTurnoAsync(Requisicao());

        turno.FalhaTecnica.Should().Be("falha do modelo: HttpRequestException: rede caiu");
    }

    [Fact]
    public async Task CancelamentoRealPropaga()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var llm = new LlmRoteirizadoDeTeste(_ => throw new OperationCanceledException(cts.Token));

        var acao = () => new LacoAssistente(llm).ExecutarTurnoAsync(Requisicao(), cts.Token);

        await acao.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task RequisicaoLevaEmpresaFinalidadeEFerramentas()
    {
        var llm = new LlmRoteirizadoDeTeste(Diz("oi"));
        var requisicao = Requisicao() with { Modelo = "modelo-x" };

        await new LacoAssistente(llm).ExecutarTurnoAsync(requisicao);

        var enviada = llm.Enviadas.Single().Requisicao;
        enviada.EmpresaId.Should().Be(Empresa);
        enviada.Finalidade.Should().Be(FinalidadeIa.Atendimento);
        enviada.System.Should().Be("SYSTEM");
        enviada.Modelo.Should().Be("modelo-x");
        enviada.Ferramentas.Should().BeSameAs(FerramentasAssistente.Definicoes);
    }
}
