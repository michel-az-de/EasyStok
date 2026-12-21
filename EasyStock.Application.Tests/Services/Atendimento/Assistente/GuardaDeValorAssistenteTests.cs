using EasyStock.Application.Services.Atendimento.Assistente;

namespace EasyStock.Application.Tests.Services.Atendimento.Assistente;

public class GuardaDeValorAssistenteTests
{
    [Theory]
    [InlineData("O frete é R$ 15 hoje.", 15)]
    [InlineData("Fica R$15,00 no total.", 15)]
    [InlineData("Total de R$ 1.250,50, tudo certo?", 1250.50)]
    [InlineData("Sai por r$ 89,9 cada.", 89.9)]
    [InlineData("Sai por R$ 152.", 152)]
    [InlineData("Sai por 10 reais.", 10)]
    [InlineData("Fica 1.250,50 reais no total.", 1250.50)]
    [InlineData("É 1 real a mais.", 1)]
    public void ValoresDitosLeCadaFormatoEscritoComReais(string texto, double esperado) =>
        GuardaDeValorAssistente.ValoresDitos(texto).Should().Equal((decimal)esperado);

    [Fact]
    public void ValoresDitosDevolveTodosNaOrdemEIgnoraNumeroSemReais() =>
        GuardaDeValorAssistente.ValoresDitos("2 massas a R$ 38,00 e frete R$ 15,00, em 48 horas")
            .Should().Equal(38m, 15m);

    [Fact]
    public void ValoresDitosSemTextoOuSemValorDevolveVazio()
    {
        GuardaDeValorAssistente.ValoresDitos("").Should().BeEmpty();
        GuardaDeValorAssistente.ValoresDitos("Posso ajudar com 4 kg?").Should().BeEmpty();
    }

    [Fact]
    public void ValoresDeResultadoPercorreObjetoAninhadoEListaPeloNomeDaPropriedade()
    {
        const string json = """
            {"pedido_id":"R-1","itens":[{"item_id":"massa-simples","quantidade":4,"preco_unitario":38,"subtotal":152}],
             "frete":{"valor":15.5,"distancia_km":3},"Total":"167,50","sinal":"83.75","restante":"83,75"}
            """;

        GuardaDeValorAssistente.ValoresDeResultado(json)
            .Should().BeEquivalentTo([38m, 152m, 15.5m, 167.50m, 83.75m, 83.75m]);
    }

    [Fact]
    public void ValoresDeResultadoIgnoraCampoQueNaoEDePreco()
    {
        const string json = """{"quantidade":4,"distancia_km":9.4,"dentro_da_area":false,"nome":"12","frete":42.5}""";

        GuardaDeValorAssistente.ValoresDeResultado(json).Should().Equal(42.5m);
    }

    [Fact]
    public void ValoresDeResultadoIgnoraTextoNaoNumericoEValorNulo() =>
        GuardaDeValorAssistente.ValoresDeResultado("""{"frete":null,"total":"sem cotação","valor":true}""").Should().BeEmpty();

    [Theory]
    [InlineData("")]
    [InlineData("não é json")]
    [InlineData("{\"frete\": ")]
    public void ValoresDeResultadoComJsonInvalidoDevolveVazio(string json) =>
        GuardaDeValorAssistente.ValoresDeResultado(json).Should().BeEmpty();

    [Fact]
    public void ValoresSemOrigemDeixaPassarValorConhecidoComparandoPorValorDecimal() =>
        GuardaDeValorAssistente.ValoresSemOrigem("Fica R$ 15 de frete e R$ 38,00 o kg.", [15.00m, 38m]).Should().BeEmpty();

    [Fact]
    public void ValoresSemOrigemReprovaSomaInventada() =>
        GuardaDeValorAssistente.ValoresSemOrigem("4 kg a R$ 38,00 dão R$ 152,00, mais R$ 15,00 de frete: R$ 167,00.", [38m, 15m, 152m])
            .Should().Equal(167m);
}
