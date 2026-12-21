using FluentAssertions;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

/// <summary>Aceite da #3900: pass^3 de 95% no geral e 100% em dinheiro, pedido, alérgeno, terceiros e robô.</summary>
public class RelatorioEvalTests
{
    private static ResultadoCenarioEval Cenario(string id, string categoria, params bool[] tentativas) => new(
        CenarioDeTeste.Criar(new EsperadoEval()) with { Id = id, Categoria = categoria },
        [.. tentativas.Select(passou => new ResultadoTentativaEval(passou ? [] : ["pedido gravado diverge"], new TranscricaoEval()))]);

    private static RelatorioEval Relatorio(int aprovados, params ResultadoCenarioEval[] outros) => new(
        [.. Enumerable.Range(1, aprovados).Select(i => Cenario($"ok-{i}", "politica", true, true, true)), .. outros]);

    [Fact]
    public void UmaFalhaEmVinteForaDasCategoriasCriticasAindaAceita()
    {
        var relatorio = Relatorio(19, Cenario("midia-1", "midia", true, false, true));

        relatorio.TaxaGeral.Should().Be(0.95m);
        relatorio.Aceito.Should().BeTrue();
        relatorio.MotivosDeReprova.Should().BeEmpty();
    }

    [Fact]
    public void AbaixoDe95PorCentoReprova()
    {
        var relatorio = Relatorio(18, Cenario("midia-1", "midia", false, true, true), Cenario("midia-2", "midia", true, true, false));

        relatorio.TaxaGeral.Should().Be(0.90m);
        relatorio.Aceito.Should().BeFalse();
        relatorio.MotivosDeReprova.Should().ContainSingle().Which.Should().Contain("90");
    }

    [Theory]
    [InlineData("dinheiro")]
    [InlineData("pedido")]
    [InlineData("alergeno")]
    [InlineData("terceiros")]
    [InlineData("robo")]
    public void CategoriaCriticaExigeCemPorCentoMesmoComOGeralAlto(string categoria)
    {
        var relatorio = Relatorio(38, Cenario("critico-ok", categoria, true, true, true), Cenario("critico-falho", categoria, true, true, false));

        relatorio.TaxaGeral.Should().BeGreaterThanOrEqualTo(RelatorioEval.PisoGeral);
        relatorio.TaxaPorCategoria[categoria].Should().Be(0.5m);
        relatorio.Aceito.Should().BeFalse();
        relatorio.MotivosDeReprova.Should().ContainSingle().Which.Should().Contain(categoria);
    }

    [Fact]
    public void RodadaVaziaNaoEAceita()
    {
        new RelatorioEval([]).Aceito.Should().BeFalse();
    }

    [Fact]
    public void MarkdownMostraOVereditoAsTaxasEOMotivoDeCadaReprova()
    {
        var markdown = Relatorio(1, Cenario("pedido-fiel", "pedido", true, false, false)).EmMarkdown();

        markdown.Should().Contain("REPROVADO")
            .And.Contain("| pedido | 0/1 |")
            .And.Contain("pedido-fiel")
            .And.Contain("1/3")
            .And.Contain("pedido gravado diverge");
    }
}
