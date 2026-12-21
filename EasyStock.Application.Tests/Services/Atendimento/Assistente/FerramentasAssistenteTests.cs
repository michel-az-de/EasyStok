using System.Text.Json;
using EasyStock.Application.Services.Atendimento.Assistente;

namespace EasyStock.Application.Tests.Services.Atendimento.Assistente;

public class FerramentasAssistenteTests
{
    [Fact]
    public void TemNoveDefinicoesComNomesUnicos()
    {
        FerramentasAssistente.Definicoes.Should().HaveCount(9);
        FerramentasAssistente.Definicoes.Select(f => f.Nome).Should().OnlyHaveUniqueItems()
            .And.Contain([
                FerramentasAssistente.VerificarEntrega, FerramentasAssistente.ConsultarDisponibilidade, FerramentasAssistente.CriarPedido,
                FerramentasAssistente.AlterarPedido, FerramentasAssistente.EnviarCobranca, FerramentasAssistente.ConsultarPedido,
                FerramentasAssistente.CancelarPedido, FerramentasAssistente.ChamarHumano, FerramentasAssistente.FicarEmSilencio]);
    }

    [Fact]
    public void CadaEsquemaEJsonValidoDoTipoObject()
    {
        foreach (var ferramenta in FerramentasAssistente.Definicoes)
        {
            ferramenta.Descricao.Should().NotBeNullOrWhiteSpace();
            using var doc = JsonDocument.Parse(ferramenta.SchemaJson);
            doc.RootElement.GetProperty("type").GetString().Should().Be("object", ferramenta.Nome);
        }
    }
}
