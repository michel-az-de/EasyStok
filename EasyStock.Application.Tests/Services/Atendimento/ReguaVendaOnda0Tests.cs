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

    // F1, defeito: a soma de itens diferentes, todos da ferramenta, é barrada. Onda 1: deve passar (BeNull).
    [Fact]
    public void Defeito_F1_SomaDeItensDiferentesDaFerramentaEBarrada() =>
        Avaliar("O total fica R$ 244,00.", """{"preco":"R$ 84,00"}""", """{"preco":"R$ 38,00"}""").Should().Contain("sem origem em ferramenta");

    // F2: frete combinado que a ferramenta confirmou passa. Ativo.
    [Fact]
    public void F2_FreteCombinadoConfirmadoNaFontePassa() =>
        Avaliar("O frete está combinado.", """{"frete":"combinado: R$ 10,00"}""").Should().BeNull();

    // F2, defeito: o frete calculado pela ferramenta é barrado porque "combinado" não veio na fonte. Onda 1: deve passar.
    [Fact]
    public void Defeito_F2_FreteCalculadoPelaFerramentaEBarrado() =>
        Avaliar("O frete está combinado: R$ 10,00 para o seu CEP.", """{"taxa":"R$ 10,00","zona":"Centro","status":"calculado"}""").Should().Contain("frete combinado");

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

    // F4, defeito: promessas de retorno passam pela guarda. Onda 1: devem ser barradas (NotBeNull).
    [Theory]
    [InlineData("Já te confirmo o valor e a disponibilidade.")]
    [InlineData("A equipe responde por aqui em instantes.")]
    public void Defeito_F4_PromessaDeRetornoPassaPelaGuarda(string texto) => Avaliar(texto).Should().BeNull();
}
