using EasyStock.Application.Services.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// #3449: o ok do cliente ao resumo do pedido. A mensagem começa por uma expressão de ok (ou é só emoji de aprovação)
/// e não tem pergunta nem ressalva ("mas", "porém", "só que", "não"). Fora isso, continua a conversa.
/// </summary>
public class DetectorOkDoResumoTests
{
    [Theory]
    [InlineData("ok")]
    [InlineData("Ok!")]
    [InlineData("okay")]
    [InlineData("okk")]
    [InlineData("sim")]
    [InlineData("s")]
    [InlineData("pode")]
    [InlineData("pode ser")]
    [InlineData("pode sim")]
    [InlineData("pode mandar")]
    [InlineData("pode mandar o link")]
    [InlineData("manda")]
    [InlineData("fechado")]
    [InlineData("fechou")]
    [InlineData("isso")]
    [InlineData("isso mesmo")]
    [InlineData("certo")]
    [InlineData("certinho")]
    [InlineData("tá certo")]
    [InlineData("ta bom")]
    [InlineData("tá ótimo")]
    [InlineData("tudo certo")]
    [InlineData("perfeito")]
    [InlineData("beleza")]
    [InlineData("blz")]
    [InlineData("show")]
    [InlineData("bora")]
    [InlineData("confirmo")]
    [InlineData("confirmado")]
    [InlineData("correto")]
    [InlineData("exato")]
    [InlineData("ok obrigada")]
    [InlineData("sim por favor")]
    [InlineData("\U0001F44D")]
    [InlineData("\U0001F44D\U0001F3FD")]
    [InlineData("\U0001F44C")]
    [InlineData("✅")]
    [InlineData("ok sem problema")]
    [InlineData("\U0001F60D")]
    public void ConfirmacaoClaraAceita(string texto)
    {
        DetectorOkDoResumo.EhOk(texto).Should().BeTrue(texto);
    }

    [Theory]
    [InlineData("certo?")]
    [InlineData("ok, mas troca")]
    [InlineData("ok porém sem cebola")]
    [InlineData("ok, só que sem cebola")]
    [InlineData("ok, não")]
    [InlineData("não")]
    [InlineData("nao quero")]
    [InlineData("quero trocar")]
    [InlineData("troca a lasanha")]
    [InlineData("sim mas troca o molho")]
    [InlineData("pode cancelar")]
    [InlineData("oi")]
    [InlineData("obrigada")]
    [InlineData("Pix")]
    [InlineData("quanto fica?")]
    [InlineData("sim, acrescenta uma coca")]
    [InlineData("manda mais uma coca")]
    [InlineData("pode ser sem cebola")]
    [InlineData("")]
    [InlineData(null)]
    public void QualquerOutraMensagemNaoConta(string? texto)
    {
        DetectorOkDoResumo.EhOk(texto).Should().BeFalse(texto ?? "(nulo)");
    }

    [Theory]
    [InlineData("troca a lasanha")]
    [InlineData("não")]
    [InlineData("muda o molho")]
    [InlineData("tira a cebola")]
    [InlineData("acrescenta uma coca")]
    [InlineData("quero outro sabor")]
    [InlineData("cancela")]
    [InlineData("pode cancelar")]
    [InlineData("manda mais uma coca")]
    [InlineData("sem cebola")]
    [InlineData("pode tirar a cebola")]
    [InlineData("nao quero")]
    public void PedidoDeMudancaOuRecusaEhDetectado(string texto)
    {
        DetectorOkDoResumo.PedeMudanca(texto).Should().BeTrue(texto);
    }

    [Theory]
    [InlineData("Pix")]
    [InlineData("cartão")]
    [InlineData("obrigada")]
    [InlineData("\U0001F64F")]
    [InlineData("oi")]
    [InlineData("outro dia eu pago")]
    [InlineData("pode tirar a nota?")]
    [InlineData("obrigada, não precisa de talher")]
    [InlineData("Pix não, cartão")]
    [InlineData("ok sem problema")]
    [InlineData("")]
    [InlineData(null)]
    public void MensagemNeutraNaoEhMudanca(string? texto)
    {
        DetectorOkDoResumo.PedeMudanca(texto).Should().BeFalse(texto ?? "(nulo)");
    }

    [Fact]
    public void OkDepoisDeMudancaExigeResumoNovo()
    {
        DetectorOkDoResumo.Situacao(["ok", "troca a lasanha", "sim"]).Should().Be(SituacaoResumo.PediuMudanca);
    }

    [Fact]
    public void OkSemMudancaConfirma()
    {
        DetectorOkDoResumo.Situacao(["ok", "Pix"]).Should().Be(SituacaoResumo.Confirmado);
    }

    [Fact]
    public void SemOkNemMudancaAindaNaoConfirma()
    {
        DetectorOkDoResumo.Situacao(["oi"]).Should().Be(SituacaoResumo.SemConfirmacao);
        DetectorOkDoResumo.Situacao([]).Should().Be(SituacaoResumo.SemConfirmacao);
    }
}
