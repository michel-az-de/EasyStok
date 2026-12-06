using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// Régua de venda, Onda 0 (diagnóstico 2026-12-06, seções 3 e 4): replay offline e determinístico das falhas F1, F2 e F4
/// e das frases proibidas a cliente de compra. O CI não aceita teste pulado: cada defeito ainda presente é um teste
/// <c>Defeito_*</c> que afirma o comportamento de HOJE. A correção da Onda 1 inverte a asserção e renomeia o teste.
/// </summary>
[Trait("Category", "ReguaVenda")]
public class ReguaVendaOnda0Tests
{
    private static readonly string[] Ferramentas = ["consultar_cardapio", "criar_pedido", "escalar_para_dona", "calcular_frete"];

    // Frases que a cliente de compra não pode ler (PromptAtendimento.cs:43: nada de aviso ou encaminhamento prometido).
    private static readonly string[] ProibidasAoClienteDeCompra = ["vou avisar", "vou encaminhar", "já te confirmo", "a equipe responde"];

    private static string? Avaliar(string texto, params string[] fontes) =>
        GuardaRespostaAgente.Avaliar(texto, fontes, Ferramentas);

    // F1: múltiplo inteiro do preço da própria ferramenta é conta da ferramenta (#3379). Ativo.
    [Fact]
    public void F1_TotalDeQuantidadeInteiraDoMesmoItemPassa() =>
        Avaliar("Dois quilos de ravioli ficam R$ 168,00.", """{"preco":"R$ 84,00"}""").Should().BeNull();

    // F1: a soma de itens diferentes, todos da ferramenta, com quantidades inteiras de 1 a 50, é conta da ferramenta.
    [Theory]
    [InlineData("O total fica R$ 122,00.")] // 84 + 38
    [InlineData("O total fica R$ 244,00.")] // 2 x 84 + 2 x 38
    [InlineData("O total fica R$ 206,00.")] // 2 x 84 + 38
    public void F1_SomaDeItensDiferentesDaFerramentaPassa(string texto) =>
        Avaliar(texto, """{"preco":"R$ 84,00"}""", """{"preco":"R$ 38,00"}""").Should().BeNull();

    // F1, negativo: soma que não fecha com nenhuma combinação, ou valor sem origem, continua barrado.
    [Theory]
    [InlineData("O total fica R$ 123,00.")]
    [InlineData("O total fica R$ 245,00.")]
    [InlineData("O total fica R$ 9.999,00.")]
    public void F1_ValorQueNaoFechaComOsPrecosDaFerramentaEBarrado(string texto) =>
        Avaliar(texto, """{"preco":"R$ 84,00"}""", """{"preco":"R$ 38,00"}""").Should().Contain("sem origem em ferramenta");

    [Fact]
    public void F1_SomaSemPrecoDeFerramentaEBarrada() =>
        Avaliar("O total fica R$ 244,00.").Should().Contain("sem origem em ferramenta");

    // F2: frete combinado que a ferramenta confirmou passa. Ativo.
    [Fact]
    public void F2_FreteCombinadoConfirmadoNaFontePassa() =>
        Avaliar("O frete está combinado.", """{"frete":"combinado: R$ 10,00"}""").Should().BeNull();

    // F2: o frete calculado pela ferramenta (taxa com valor) sustenta "frete combinado". Formato real: taxaEntrega.
    [Theory]
    [InlineData("""{"taxa":"R$ 10,00","zona":"Centro","status":"calculado"}""")]
    [InlineData("""{"dentroDaArea":true,"taxaEntrega":"R$ 10,00","tempoEstimadoMin":40}""")]
    public void F2_FreteCalculadoPelaFerramentaPassa(string fonte) =>
        Avaliar("O frete está combinado: R$ 10,00 para o seu CEP.", fonte).Should().BeNull();

    // F2, negativo: sem taxa calculada (fora da área, taxa nula) ou sem fonte, "frete combinado" continua barrado.
    [Theory]
    [InlineData("""{"dentroDaArea":false,"taxaEntrega":null}""")]
    [InlineData("""{"status":"pendente"}""")]
    public void F2_FreteSemTaxaCalculadaContinuaBarrado(string fonte) =>
        Avaliar("O frete está combinado.", fonte).Should().Contain("frete combinado");

    // F4, defeito: o molde da escalada promete retorno que o robô não cumpre. Onda 1: lista vazia (BeEmpty).
    [Fact]
    public void Defeito_F4_MoldeDeEscaladaPrometeRetorno() =>
        ProibidasAoClienteDeCompra
            .Where(frase => ConfiguracaoAtendimento.CriarPadrao(Guid.Empty).MoldeEscalada().Contains(frase, StringComparison.OrdinalIgnoreCase))
            .Should().Equal("já te confirmo");

    // Frases proibidas a cliente de compra que a guarda já barra. Ativo.
    [Theory]
    [InlineData("Vou avisar a equipe e já te retorno.")]
    [InlineData("Vou encaminhar seu pedido para a equipe.")]
    public void FrasesDePromessaDeEncaminhamentoSaoBarradas(string texto) => Avaliar(texto).Should().NotBeNull();

    // F4: promessa de retorno ao cliente é barrada.
    [Theory]
    [InlineData("Já te confirmo o valor e a disponibilidade.")]
    [InlineData("A equipe responde por aqui em instantes.")]
    [InlineData("Já já te respondo.")]
    [InlineData("A equipe vai responder em breve.")]
    [InlineData("Te retorno em instantes.")]
    public void F4_PromessaDeRetornoEBarrada(string texto) => Avaliar(texto).Should().NotBeNull();

    // F4, negativo: frases legítimas não são barradas.
    [Theory]
    [InlineData("Pode me confirmar o endereço?")]
    [InlineData("Confirmo que o ravioli é de queijo.")]
    [InlineData("Me responde com o CEP, por favor.")]
    [InlineData("A equipe não responde por aqui.")]
    public void F4_FraseLegitimaNaoEBarrada(string texto) => Avaliar(texto).Should().BeNull();
}
