using EasyStock.Api.Controllers;
using EasyStock.Application.UseCases.Atendimento.Avisos;
using EasyStock.Domain.Entities.Atendimento;
using FluentAssertions;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>#4048 e #4049: os interruptores novos atravessam o contrato da tela Avisos nos dois sentidos.</summary>
public class AtendimentoAvisosControllerTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void CorpoLevaOsAvisosDoDiaAoDominio(bool parado, bool caixa)
    {
        var avisos = new AvisosOperacaoBody(PedidoParado: parado, CaixaSemAbertura: caixa).ParaDominio();

        avisos.PedidoParado.Should().Be(parado);
        avisos.CaixaSemAbertura.Should().Be(caixa);
    }

    [Fact]
    public void CorpoSemOsCamposNovosChegaLigado()
    {
        var avisos = new AvisosOperacaoBody().ParaDominio();

        avisos.PedidoParado.Should().BeTrue();
        avisos.CaixaSemAbertura.Should().BeTrue();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RespostaDevolveOsAvisosDoDiaGravados(bool parado, bool caixa)
    {
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(Guid.NewGuid());
        configuracao.DefinirAvisos(new AvisosOperacao { PedidoParado = parado, CaixaSemAbertura = caixa });

        var resposta = AvisosOperacaoResult.De(configuracao);

        resposta.PedidoParado.Should().Be(parado);
        resposta.CaixaSemAbertura.Should().Be(caixa);
    }
}
