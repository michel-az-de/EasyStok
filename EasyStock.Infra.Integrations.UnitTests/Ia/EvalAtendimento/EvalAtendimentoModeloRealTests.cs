using System.Globalization;
using EasyStock.Infra.Integrations.Ia;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

/// <summary>
/// #3900: a rodada do eval contra o modelo de verdade. Gasta API, então só roda com opt-in explícito e chave; o CI não
/// define nenhum dos dois. Rode por <c>scripts/eval/eval-atendimento.ps1</c>.
/// </summary>
public class EvalAtendimentoModeloRealTests(ITestOutputHelper saida)
{
    [FatoEvalModeloReal]
    [Trait("Category", "EvalModeloReal")]
    public async Task PassaNoAceiteDaIssue3900()
    {
        var opcoes = new AnthropicAgenteOptions
        {
            Enabled = true,
            ApiKey = Ambiente(FatoEvalModeloRealAttribute.Chave),
            TimeoutSegundos = 120
        };
        if (Ambiente("Anthropic__ModeloAgente") is { } modelo) opcoes.ModeloAgente = modelo;
        if (Ambiente("Anthropic__BaseUrl") is { } baseUrl) opcoes.BaseUrl = baseUrl;

        using var http = new HttpClient { BaseAddress = new Uri(opcoes.BaseUrl), Timeout = TimeSpan.FromSeconds(opcoes.TimeoutSegundos) };
        var llm = new AnthropicMessagesClient(http, Options.Create(opcoes), PipelinesDeTeste.Reais(), NullLogger<AnthropicMessagesClient>.Instance);

        var filtro = Ambiente("EVAL_ATENDIMENTO_FILTRO");
        var cenarios = DadosEval.CarregarCenarios(Ambiente("EVAL_ATENDIMENTO_CENARIOS_EXTRAS"))
            .Where(c => filtro is null || c.Id.Contains(filtro, StringComparison.OrdinalIgnoreCase) || c.Categoria == filtro)
            .ToList();
        var paralelismo = int.TryParse(Ambiente("EVAL_ATENDIMENTO_PARALELISMO"), out var p) && p > 0 ? p : 2;

        var relatorio = await new ExecutorEval(llm, DadosEval.CarregarCardapio(), DadosEval.CarregarPromptBase(),
            new OpcoesEval(Paralelismo: paralelismo)).ExecutarAsync(cenarios);

        var markdown = $"Modelo: {opcoes.ModeloAgente}. Cenários: {cenarios.Count}.\n\n{relatorio.EmMarkdown()}";
        var pasta = Path.Combine(DadosEval.RaizDoRepo(), "TestResults", "eval-atendimento");
        Directory.CreateDirectory(pasta);
        var arquivo = Path.Combine(pasta, $"relatorio-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.md");
        await File.WriteAllTextAsync(arquivo, markdown);
        saida.WriteLine(markdown);
        saida.WriteLine($"Relatório gravado em {arquivo}");

        relatorio.Aceito.Should().BeTrue(string.Join("; ", relatorio.MotivosDeReprova));
    }

    private static string? Ambiente(string nome) =>
        Environment.GetEnvironmentVariable(nome) is { Length: > 0 } valor ? valor : null;
}

/// <summary>
/// Pula sem o opt-in e sem a chave. O nome da variável de opt-in aparece no motivo porque
/// <c>scripts/ci/checar-testes-pulados.py</c> só aceita no CI o pulo que cita uma variável da lista dele.
/// </summary>
public sealed class FatoEvalModeloRealAttribute : FactAttribute
{
    public const string OptIn = "EASYSTOK_TEST_EVAL_ATENDIMENTO";
    public const string Chave = "Anthropic__ApiKey";

    public FatoEvalModeloRealAttribute()
    {
        if (Environment.GetEnvironmentVariable(OptIn) != "1" || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Chave)))
            Skip = $"Eval com modelo real desligado. Exige opt-in {OptIn}=1 e {Chave}.";
    }
}
