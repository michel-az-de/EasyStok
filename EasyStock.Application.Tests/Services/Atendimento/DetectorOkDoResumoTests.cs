using EasyStock.Application.Services.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// #3449: o ok do cliente ao resumo do pedido. Só confirmação clara conta (texto normalizado, sem acento e minúsculas);
/// negação, troca, dúvida, cumprimento ou vazio continuam a conversa.
/// </summary>
public class DetectorOkDoResumoTests
{
    [Theory]
    [InlineData("ok")]
    [InlineData("Ok!")]
    [InlineData("sim")]
    [InlineData("pode")]
    [InlineData("pode sim")]
    [InlineData("ok, pode mandar")]
    [InlineData("fechado")]
    [InlineData("isso")]
    [InlineData("certo")]
    [InlineData("confirmo")]
    [InlineData("tá ótimo")]
    [InlineData("Tá ótimo.")]
    [InlineData("\U0001F44D")]
    public void ConfirmacaoClaraAceita(string texto)
    {
        DetectorOkDoResumo.EhOk(texto).Should().BeTrue(texto);
    }

    [Theory]
    [InlineData("não")]
    [InlineData("nao quero")]
    [InlineData("nao quero, quero trocar")]
    [InlineData("quero trocar")]
    [InlineData("muda a lasanha")]
    [InlineData("oi")]
    [InlineData("quanto fica?")]
    [InlineData("sim mas troca o molho")]
    [InlineData("")]
    [InlineData(null)]
    public void QualquerOutraMensagemNaoConta(string? texto)
    {
        DetectorOkDoResumo.EhOk(texto).Should().BeFalse(texto ?? "(nulo)");
    }

    [Fact]
    public void CortesiaDepoisDoOkNaoTrava()
    {
        DetectorOkDoResumo.EhConfirmacao(["ok", "obrigada"]).Should().BeTrue();
        DetectorOkDoResumo.EhConfirmacao(["ok, pode mandar", "valeu!", "\U0001F64F"]).Should().BeTrue();
    }

    [Fact]
    public void CortesiaDepoisDeNegacaoNaoConfirma()
    {
        DetectorOkDoResumo.EhConfirmacao(["não", "obrigada"]).Should().BeFalse();
    }

    [Fact]
    public void SoCortesiaNaoConfirma()
    {
        DetectorOkDoResumo.EhConfirmacao(["obrigada"]).Should().BeFalse();
        DetectorOkDoResumo.EhConfirmacao(["\U0001F64F"]).Should().BeFalse();
    }

    [Fact]
    public void OiDepoisDoOkNaoConfirma()
    {
        DetectorOkDoResumo.EhConfirmacao(["ok", "oi"]).Should().BeFalse();
    }

    [Fact]
    public void SemRespostaNaoConfirma()
    {
        DetectorOkDoResumo.EhConfirmacao([]).Should().BeFalse();
        DetectorOkDoResumo.EhConfirmacao([null]).Should().BeFalse();
    }
}
