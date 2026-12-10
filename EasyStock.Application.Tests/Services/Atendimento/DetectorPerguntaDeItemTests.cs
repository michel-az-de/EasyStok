using EasyStock.Application.Services.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3449: pergunta sobre um prato pelo nome dispara a foto; pedido, queixa, palavra comum e nome ambíguo não.</summary>
public class DetectorPerguntaDeItemTests
{
    private static readonly Guid Ravioli = Guid.NewGuid();
    private static readonly Guid LasanhaBolonhesa = Guid.NewGuid();
    private static readonly Guid Lasanha4Queijos = Guid.NewGuid();
    private static readonly Guid Pizza1 = Guid.NewGuid();
    private static readonly Guid Pizza2 = Guid.NewGuid();
    private static readonly Guid TortaDaCasa = Guid.NewGuid();

    private static readonly (Guid Id, string Nome)[] Cardapio =
    [
        (Ravioli, "Ravioli de queijo"),
        (LasanhaBolonhesa, "Lasanha bolonhesa"),
        (Lasanha4Queijos, "Lasanha quatro queijos"),
        (Pizza1, "Pizza calabresa"),
        (Pizza2, "Pizza margherita"),
    ];

    [Theory]
    [InlineData("como é o ravioli de queijo?")]
    [InlineData("tem foto da lasanha bolonhesa?")]
    [InlineData("COMO É A LASANHA BOLONHESA")]
    [InlineData("como é a lasanha bolonhesa, é boa?")]
    public void NomeCompletoEmPerguntaCitaOItem(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().NotBeNull();

    [Theory]
    [InlineData("como é o ravioli?")]
    [InlineData("tem foto do ravioli?")]
    [InlineData("o que vem no ravioli?")]
    [InlineData("ravioli é bom?")]
    [InlineData("qual o tamanho do ravioli?")]
    [InlineData("o ravioli serve quantos?")]
    [InlineData("o ravioli vem com molho?")]
    [InlineData("o que leva o ravioli?")]
    [InlineData("o ravioli é de batata?")]
    [InlineData("o que tem no ravioli?")]
    public void NomeParcialUnicoEmPerguntaCitaOItem(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().Be(Ravioli);

    [Theory]
    [InlineData("como são os raviolis?")]
    [InlineData("tem foto dos ravíolis?")]
    public void PluralEAcentoNaoImpedemOCasamento(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().Be(Ravioli);

    [Fact]
    public void NomeCompletoVenceNomeParcialMaisCurto()
    {
        // "Lasanha" (nome curto, casa por completo) e "Lasanha bolonhesa" casam; o de nome mais longo vale.
        var itens = new[] { (Ravioli, "Lasanha"), (LasanhaBolonhesa, "Lasanha bolonhesa") };
        DetectorPerguntaDeItem.Encontrar("tem foto da lasanha bolonhesa?", itens).Should().Be(LasanhaBolonhesa);
    }

    [Theory]
    [InlineData("vou levar o ravioli e de sobremesa o pudim")]
    [InlineData("o ravioli e de bebida uma coca")]
    [InlineData("vocês entregam o ravioli? como é?")]
    [InlineData("como é o frete do ravioli?")]
    [InlineData("como são os preços dos raviolis?")]
    [InlineData("como é o valor do ravioli?")]
    [InlineData("como é a taxa do ravioli?")]
    [InlineData("como é o horário do ravioli?")]
    [InlineData("como fica o ravioli, quanto custa?")]
    [InlineData("qual o preço dos raviolis")]
    [InlineData("como é, quanto custa o ravioli?")]
    [InlineData("o ravioli é de quanto?")]
    [InlineData("quanto tem de desconto no ravioli?")]
    public void ConjuncaoEOuLogisticaComVariacaoNaoDispara(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().BeNull();

    [Theory]
    [InlineData("qual é o frete pro ravioli?")]
    [InlineData("qual é o valor do ravioli?")]
    [InlineData("qual é o horário de entrega do ravioli?")]
    [InlineData("o ravioli é de entrega rápida?")]
    public void LogisticaNaoDispara(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().BeNull();

    [Theory]
    [InlineData("como é a lasanha?")]
    [InlineData("tem foto da pizza?")]
    public void NomeAmbiguoNaoDispara(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().BeNull();

    [Theory]
    [InlineData("quero 2 lasanhas bolonhesa")]
    [InlineData("manda um ravioli pra mim")]
    [InlineData("vou querer uma pizza calabresa")]
    public void PedidoSemPerguntaNaoDispara(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().BeNull();

    [Theory]
    [InlineData("oi, tudo bem?")]
    [InlineData("qual o horário de funcionamento?")]
    [InlineData("tem algo sem queijo?")]
    [InlineData("entregam em casa?")]
    public void PerguntaSemNomeDeItemNaoDispara(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().BeNull();

    [Theory]
    [InlineData("a lasanha bolonhesa veio fria?")]
    [InlineData("por que o ravioli não veio no pedido?")]
    [InlineData("quero 2 lasanhas bolonhesa, pode ser?")]
    [InlineData("como é a lasanha bolonhesa que veio fria?")]
    [InlineData("como é o ravioli, chegou errado?")]
    [InlineData("tem foto do ravioli, faltou no pedido?")]
    [InlineData("me vê o ravioli, como é?")]
    public void QueixaOuPedidoNaoDispara(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().BeNull();

    [Theory]
    [InlineData("o ravioli serve quanto?")]
    [InlineData("quanto pesa o ravioli?")]
    public void QuantoSemCustoNaoRecusa(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().Be(Ravioli);

    [Theory]
    [InlineData("como é o queijo?")]
    [InlineData("como é a casa?")]
    public void PalavraComumDoNomeNaoCasa(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, [(Ravioli, "Ravioli de queijo"), (TortaDaCasa, "Torta da casa")]).Should().BeNull();

    [Fact]
    public void TextoVazioNaoDispara() =>
        DetectorPerguntaDeItem.Encontrar("   ", Cardapio).Should().BeNull();

    [Fact]
    public void ItemForaDaListaNaoDispara() =>
        DetectorPerguntaDeItem.Encontrar("como é o ravioli?", []).Should().BeNull();
}
