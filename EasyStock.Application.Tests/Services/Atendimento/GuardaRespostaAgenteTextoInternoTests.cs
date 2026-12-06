using EasyStock.Application.Services.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>F8 (#3662): resumo interno de comanda ("Cobertura atual", "Situação registrada") não sai ao cliente.</summary>
public class GuardaRespostaAgenteTextoInternoTests
{
    [Theory]
    [InlineData("Comanda #5. Situação registrada: Cancelado. Total: R$ 19,00.")]
    [InlineData("Total: R$ 19,00. COBERTURA ATUAL: R$ 0,00.")]
    [InlineData("Situacao registrada: Em preparo")]
    public void TermoInternoDeComandaEBarrado(string texto) =>
        GuardaRespostaAgente.Avaliar(texto, ["Total: R$ 19,00", "R$ 0,00"], ["consultar_pedido"])
            .Should().Be("texto interno da comanda no lugar da resposta");

    [Fact]
    public void ConversaNormalContinuaPassando() =>
        GuardaRespostaAgente.Avaliar("Oi! Qual lasanha você quer hoje?", [], ["consultar_pedido"]).Should().BeNull();
}
