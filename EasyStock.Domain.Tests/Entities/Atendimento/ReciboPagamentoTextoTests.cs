using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Exceptions;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Atendimento;

/// <summary>S89 (plano 24): o aviso de pagamento confirmado leva o recibo em texto; as chaves do recibo só valem nesse gatilho.</summary>
public class ReciboPagamentoTextoTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly DateTime Agora = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    private static Dictionary<string, string?> Valores(bool comRecibo = true) => new()
    {
        ["nome"] = "Ana",
        ["pedido"] = "12",
        ["faixa"] = "30/11 às 10:00",
        ["itens"] = comRecibo ? "2x Pão, 1x Bolo" : null,
        ["total"] = comRecibo ? "R$ 35,50" : null,
        ["forma_pagamento"] = comRecibo ? "Pix" : null,
        ["data"] = comRecibo ? "29/11 às 09:30" : null,
    };

    [Fact]
    public void PadraoDePagamentoRenderizaItensTotalFormaEData()
    {
        var padrao = RegraAutomatica.Padrao(Empresa, GatilhoAutomacao.PagamentoConfirmado, Agora)!;

        padrao.Ligada.Should().BeTrue();
        padrao.Renderizar(Valores()).Should().Be(
            "Oi, Ana! Pagamento recebido do pedido 12: 2x Pão, 1x Bolo, total R$ 35,50, Pix em 29/11 às 09:30. "
            + "Pronto para 30/11 às 10:00.");
    }

    [Theory]
    [InlineData("itens")]
    [InlineData("total")]
    [InlineData("data")]
    public void CampoDoReciboVazioCaiNoTextoAtualENaoLanca(string vazio)
    {
        var valores = Valores();
        valores[vazio] = null;

        var padrao = RegraAutomatica.Padrao(Empresa, GatilhoAutomacao.PagamentoConfirmado, Agora)!;

        padrao.Renderizar(valores).Should().Be("Oi, Ana! Pagamento recebido. Seu pedido está confirmado para 30/11 às 10:00.");
    }

    [Fact]
    public void PedidoAusenteCaiNoTextoAtual()
    {
        var padrao = RegraAutomatica.Padrao(Empresa, GatilhoAutomacao.PagamentoConfirmado, Agora)!;
        var valores = new Dictionary<string, string?> { ["nome"] = "Ana", ["faixa"] = "30/11 às 10:00" };

        padrao.Renderizar(valores).Should().Be("Oi, Ana! Pagamento recebido. Seu pedido está confirmado para 30/11 às 10:00.");
    }

    [Fact]
    public void RegraGravadaPelaLojaMantemOTextoDela()
    {
        var regra = RegraAutomatica.Criar(Empresa, GatilhoAutomacao.PagamentoConfirmado, "Obrigada, {nome}! Recebemos.", true, Agora);

        regra.Renderizar(Valores()).Should().Be("Obrigada, Ana! Recebemos.");
    }

    [Theory]
    [InlineData(GatilhoAutomacao.PrimeiroContato)]
    [InlineData(GatilhoAutomacao.ForaDoHorario)]
    [InlineData(GatilhoAutomacao.PosEntrega)]
    [InlineData(GatilhoAutomacao.CobrancaVencendo)]
    public void ChaveDoReciboEhRecusadaEmOutroGatilho(GatilhoAutomacao gatilho)
    {
        var act = () => RegraAutomatica.Criar(Empresa, gatilho, "Itens: {itens}", true, Agora);

        act.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*{itens}*");
    }

    [Fact]
    public void ChaveDoReciboEhAceitaNoPagamentoConfirmado()
    {
        var regra = RegraAutomatica.Criar(Empresa, GatilhoAutomacao.PagamentoConfirmado,
            "{itens} {total} {forma_pagamento} {data}", true, Agora);

        regra.Texto.Should().Contain("{forma_pagamento}");
    }

    [Fact]
    public void ChaveDoReciboEhRecusadaNaRespostaPronta()
    {
        var act = () => RespostaPronta.Criar(Empresa, "T", "/p", "Total {total}", Agora);

        act.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*{total}*");
    }

    // S89: forma de pagamento não reconhecida (ex.: "outro") não derruba o recibo: sai sem a forma, sem vírgula solta.
    [Fact]
    public void PadraoSemFormaDePagamentoSaiComReciboSemAForma()
    {
        var padrao = RegraAutomatica.Padrao(Empresa, GatilhoAutomacao.PagamentoConfirmado, Agora)!;
        var valores = Valores();
        valores["forma_pagamento"] = null;

        padrao.Renderizar(valores).Should().Be(
            "Oi, Ana! Pagamento recebido do pedido 12: 2x Pão, 1x Bolo, total R$ 35,50 em 29/11 às 09:30. Pronto para 30/11 às 10:00.");
    }

    [Fact]
    public void TextoDaLojaComFormaSemFormaContinuaCaindoNoTextoSemRecibo()
    {
        var regra = RegraAutomatica.Criar(Empresa, GatilhoAutomacao.PagamentoConfirmado, "Recebido: {forma_pagamento}.", true, Agora);
        var valores = Valores();
        valores["forma_pagamento"] = null;

        regra.Renderizar(valores).Should().Be(RegraAutomatica.TextoPadraoPagamentoConfirmadoSemRecibo
            .Replace("{nome}", "Ana").Replace("{faixa}", "30/11 às 10:00"));
    }
}
