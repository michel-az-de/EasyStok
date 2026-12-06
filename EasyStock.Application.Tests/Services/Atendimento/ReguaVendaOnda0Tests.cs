using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// Régua de venda, Onda 0 (diagnóstico 2026-12-06, seções 3 e 4): replay offline e determinístico das falhas F1, F2 e F4
/// e das frases proibidas a cliente de compra. Caso que ainda falha vira <c>Skip</c> com a asserção do comportamento
/// correto, e sai do Skip na Onda 1 junto com a correção.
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

    // F1, Red: a soma de itens diferentes, todos da ferramenta, é o total da conta e não valor inventado.
    [Fact(Skip = "Red F1: soma de itens diferentes barrada como valor sem origem em ferramenta — Onda 1")]
    public void F1_SomaDeItensDiferentesDaFerramentaPassa() =>
        Avaliar("O total fica R$ 244,00.", """{"preco":"R$ 84,00"}""", """{"preco":"R$ 38,00"}""").Should().BeNull();

    // F2: frete combinado que a ferramenta confirmou passa. Ativo.
    [Fact]
    public void F2_FreteCombinadoConfirmadoNaFontePassa() =>
        Avaliar("O frete está combinado.", """{"frete":"combinado: R$ 10,00"}""").Should().BeNull();

    // F2, Red: o cálculo de frete da ferramenta confirma a taxa; a guarda barra "frete combinado" porque a palavra não veio na fonte.
    [Fact(Skip = "Red F2: frete combinado verdadeiro barrado pela guarda (GuardaRespostaAgente.cs:57) — Onda 1")]
    public void F2_FreteCalculadoPelaFerramentaPassa() =>
        Avaliar("O frete está combinado: R$ 10,00 para o seu CEP.", """{"taxa":"R$ 10,00","zona":"Centro","status":"calculado"}""").Should().BeNull();

    // F4, Red: o molde da escalada não pode prometer retorno que o robô não consegue cumprir.
    [Fact(Skip = "Red F4: molde de escalada promete \"já te confirmo\" contra PromptAtendimento.cs:43 — Onda 1")]
    public void F4_MoldeDeEscaladaNaoPrometeRetorno() =>
        ProibidasAoClienteDeCompra
            .Where(frase => ConfiguracaoAtendimento.CriarPadrao(Guid.Empty).MoldeEscalada().Contains(frase, StringComparison.OrdinalIgnoreCase))
            .Should().BeEmpty();

    // Frases proibidas a cliente de compra que a guarda já barra. Ativo.
    [Theory]
    [InlineData("Vou avisar a equipe e já te retorno.")]
    [InlineData("Vou encaminhar seu pedido para a equipe.")]
    public void FrasesDePromessaDeEncaminhamentoSaoBarradas(string texto) => Avaliar(texto).Should().NotBeNull();

    // Frases de retorno prometido, Red: a guarda deixa passar hoje (provado localmente pelo Red sem Skip).
    [Fact(Skip = "Red F4: \"já te confirmo\" passa pela guarda como resposta ao cliente de compra — Onda 1")]
    public void FraseJaTeConfirmoEBarrada() =>
        Avaliar("Já te confirmo o valor e a disponibilidade.").Should().NotBeNull();

    [Fact(Skip = "Red F4: \"a equipe responde\" passa pela guarda como resposta ao cliente de compra — Onda 1")]
    public void FraseAEquipeRespondeEBarrada() =>
        Avaliar("A equipe responde por aqui em instantes.").Should().NotBeNull();
}
