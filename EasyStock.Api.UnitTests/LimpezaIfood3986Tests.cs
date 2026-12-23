using System.Linq.Expressions;
using EasyStock.Domain.Financeiro;
using EasyStock.Domain.Integration;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Api.UnitTests;

/// <summary>#3986 (B5 da revisão do iFood): constante única do provedor/canal e predicado "é iFood" sem função sobre a coluna.</summary>
public class LimpezaIfood3986Tests
{
    [Fact]
    public void C1_9_ProvedorECanalDoIfoodSaoUmaConstanteSo_EManualFicaSeparado()
    {
        ProvedoresIntegracao.Ifood.Should().Be("ifood");
        CanalDoPedido.Ifood.Should().Be(ProvedoresIntegracao.Ifood);
        CanalDoPedido.IfoodManual.Should().NotBe(CanalDoPedido.Ifood);
        CanalDoPedido.Normalizar("iFood").Should().Be(CanalDoPedido.IfoodManual);
        MetodosPagamentoCaixa.Ifood.Should().Be("ifood");
    }

    [Fact]
    public void C2_4_PredicadoDoSqlEIgualdadeSimplesNaColuna_SemFuncaoSobreAColuna()
    {
        var predicado = (LambdaExpression)typeof(CaixaRepository)
            .GetField("EhIfood", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var corpo = predicado.Body;

        corpo.NodeType.Should().Be(ExpressionType.Equal);
        corpo.ToString().Should().NotContain("Trim").And.NotContain("ToLower").And.NotContain("Lower");
        corpo.ToString().Should().Contain("ifood");
    }

    [Theory]
    [InlineData("pix")]
    [InlineData("dinheiro")]
    [InlineData("outro")]
    public void C2_5_FormaMobileUsaALista_DoDominio(string forma)
    {
        EasyStock.Api.Mobile.Services.FormaPagamentoMobile.Normalizar(forma).Should().Be(MetodosPagamentoCaixa.Normalizar(forma));
        EasyStock.Api.Mobile.Services.FormaPagamentoMobile.Normalizar(" ifood ").Should().Be("outro");
        EasyStock.Api.Mobile.Services.FormaPagamentoMobile.Normalizar("bitcoin").Should().Be("outro");
    }
}
