using EasyStock.Domain.Entities.Atendimento;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Atendimento;

/// <summary>As chaves do recibo (itens, total, forma de pagamento, data) só valem no texto do recibo; no resto, são chave desconhecida.</summary>
public class ModeloTextoAtendimentoReciboTests
{
    private static readonly Dictionary<string, string?> Valores = new()
    {
        ["nome"] = "Ana",
        ["itens"] = "2x Pão, 1x Bolo",
        ["total"] = "R$ 35,50",
    };

    [Fact]
    public void ChaveDoReciboEhRecusadaForaDoRecibo() =>
        ModeloTextoAtendimento.ChavesDesconhecidas("Itens: {itens}").Should().Contain("{itens}");

    [Fact]
    public void ChaveDoReciboEhAceitaNoRecibo() =>
        ModeloTextoAtendimento.ChavesDesconhecidas("Itens: {itens}, total {total}", comRecibo: true).Should().BeNull();

    [Fact]
    public void ReciboRenderizaItensETotal() =>
        ModeloTextoAtendimento.Renderizar("Oi, {nome}! {itens} = {total}", Valores, comRecibo: true)
            .Should().Be("Oi, Ana! 2x Pão, 1x Bolo = R$ 35,50");
}
