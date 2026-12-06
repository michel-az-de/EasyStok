using EasyStock.Application.Services.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3449: a retirada na loja vale das 10h às 18h, as duas pontas inclusive (decisão da dona em 06/12).</summary>
public class JanelaDeRetiradaTests
{
    [Theory]
    [InlineData("09:59", false)]
    [InlineData("10:00", true)]
    [InlineData("18:00", true)]
    [InlineData("18:01", false)]
    public void Contem_PontasInclusivas(string horario, bool esperado) =>
        JanelaDeRetirada.Contem(TimeOnly.Parse(horario)).Should().Be(esperado);

    [Fact]
    public void Limites_SaoOsDaDona()
    {
        JanelaDeRetirada.Abre.Should().Be(new TimeOnly(10, 0));
        JanelaDeRetirada.Fecha.Should().Be(new TimeOnly(18, 0));
    }
}
