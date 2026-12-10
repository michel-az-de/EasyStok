using EasyStock.Application.Services.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3449: pergunta sobre um prato pelo nome dispara a foto; pedido sem pergunta, nome ambíguo e item fora não.</summary>
public class DetectorPerguntaDeItemTests
{
    private static readonly Guid Ravioli = Guid.NewGuid();
    private static readonly Guid LasanhaBolonhesa = Guid.NewGuid();
    private static readonly Guid Lasanha4Queijos = Guid.NewGuid();
    private static readonly Guid Pizza1 = Guid.NewGuid();
    private static readonly Guid Pizza2 = Guid.NewGuid();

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
        // "Lasanha" (parcial) e "Lasanha bolonhesa" (completo) casam; o mais longo é o único que vale.
        DetectorPerguntaDeItem.Encontrar("tem foto da lasanha bolonhesa?", Cardapio).Should().Be(LasanhaBolonhesa);
    }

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
    public void PerguntaSemNomeDeItemNaoDispara(string texto) =>
        DetectorPerguntaDeItem.Encontrar(texto, Cardapio).Should().BeNull();

    [Fact]
    public void TextoVazioNaoDispara() =>
        DetectorPerguntaDeItem.Encontrar("   ", Cardapio).Should().BeNull();

    [Fact]
    public void ItemForaDaListaNaoDispara() =>
        DetectorPerguntaDeItem.Encontrar("como é o ravioli?", []).Should().BeNull();
}
