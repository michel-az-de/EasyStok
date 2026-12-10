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
    [InlineData("ok sem problemas")]
    [InlineData("ok sem pressa")]
    [InlineData("ok sem stress")]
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
    [InlineData("cancela, não tenho dinheiro")]
    [InlineData("troca a lasanha e pago no pix")]
    [InlineData("coloca uma coca também")]
    [InlineData("põe uma coca")]
    [InlineData("poe uma coca")]
    [InlineData("por uma coca")]
    [InlineData("bota uma coca")]
    [InlineData("colocar uma coca")]
    [InlineData("botar uma coca")]
    [InlineData("inclui sobremesa")]
    [InlineData("incluir sobremesa")]
    [InlineData("adiciona uma coca")]
    [InlineData("adicionar uma coca")]
    [InlineData("mais uma coca")]
    [InlineData("não, troca o molho")]
    [InlineData("não precisa de cebola")]
    [InlineData("não precisa da salada")]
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
    [InlineData("sem problemas")]
    [InlineData("sem pressa")]
    [InlineData("sem stress")]
    [InlineData("no cartão")]
    [InlineData("mais uma vez")]
    [InlineData("pode colocar no pix")]
    [InlineData("bota no cartão")]
    [InlineData("coloca no débito")]
    [InlineData("sem troco")]
    [InlineData("dinheiro, sem troco")]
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

    [Theory]
    [InlineData("não, obrigada")]
    [InlineData("não precisa")]
    [InlineData("não, valeu")]
    [InlineData("não precisa de talher")]
    [InlineData("não precisa de nada")]
    [InlineData("pode colocar no pix")]
    [InlineData("dinheiro, sem troco")]
    public void RecusaDeCortesiaDepoisDoOkNaoEhMudanca(string resposta)
    {
        DetectorOkDoResumo.Situacao(["ok", resposta]).Should().Be(SituacaoResumo.Confirmado);
    }

    [Theory]
    [InlineData("não precisa de mais nada")]
    [InlineData("não precisa de embalagem")]
    [InlineData("não precisa de cpf")]
    [InlineData("não precisa do garfo")]
    [InlineData("não precisa de colher")]
    [InlineData("não precisa de talher nem guardanapo")]
    [InlineData("não precisa de embalagem, obrigada")]
    [InlineData("não precisa de troco, vou pagar no pix")]
    [InlineData("não, obrigada, pode mandar")]
    [InlineData("não, valeu 🙏")]
    [InlineData("não precisa de nada não")]
    [InlineData("não precisa de canudos")]
    [InlineData("ok, e uma ótima noite")]
    [InlineData("obrigada, e um bom dia")]
    [InlineData("obrigada, e uma boa tarde")]
    [InlineData("pode enviar")]
    [InlineData("não, obrigada, pode enviar")]
    [InlineData("ok, pode mandar, obrigada")]
    [InlineData("sim, e uma ótima noite pra vocês")]
    [InlineData("fechado, no pix")]
    [InlineData("beleza, pode enviar o link")]
    public void CortesiaDepoisDoOkNaoEhMudanca(string resposta)
    {
        DetectorOkDoResumo.Situacao(["ok", resposta]).Should().Be(SituacaoResumo.Confirmado);
    }

    [Theory]
    [InlineData("não precisa de talher nem de coca")]
    [InlineData("não precisa de talher nem coca")]
    [InlineData("não precisa de mais nada além de uma coca")]
    [InlineData("não precisa de embalagem, mas quero uma coca")]
    [InlineData("não precisa de garfo, e uma coca também")]
    [InlineData("valeu, tira a cebola")]
    [InlineData("não, obrigada, pode mandar, quero uma coca")]
    [InlineData("não precisa de troco, no pix, quero um suco")]
    [InlineData("ok, e uma boa coca gelada, boa noite")]
    [InlineData("ok, e duas cocas")]
    [InlineData("valeu, e 2 sucos")]
    [InlineData("ok, e uma coca")]
    [InlineData("obrigada, e uma lasanha")]
    [InlineData("obrigada, e uma coca")]
    [InlineData("obrigada, e mais uma coca")]
    public void CortesiaSeguidaDeItemEhMudanca(string resposta)
    {
        DetectorOkDoResumo.Situacao(["ok", resposta]).Should().Be(SituacaoResumo.PediuMudanca);
    }

    [Theory]
    [InlineData("não precisa trocar o molho")]
    [InlineData("não quero")]
    [InlineData("não, troca o molho")]
    [InlineData("não precisa de cebola")]
    [InlineData("não precisa da salada")]
    [InlineData("coloca uma coca")]
    public void RecusaDeCortesiaComPedidoDepoisDoOkContinuaMudanca(string resposta)
    {
        DetectorOkDoResumo.Situacao(["ok", resposta]).Should().Be(SituacaoResumo.PediuMudanca);
    }

    [Theory]
    [InlineData("não, não")]
    [InlineData("não, não manda o link")]
    [InlineData("nao nao pode mandar")]
    [InlineData("isso não")]
    [InlineData("não, no cartão")]
    [InlineData("não precisa mandar o link, vou pagar no dinheiro")]
    [InlineData("nada, não manda")]
    [InlineData("não manda")]
    [InlineData("pode mandar não")]
    [InlineData("não quero")]
    [InlineData("show, não manda ainda")]
    [InlineData("tudo certo não")]
    public void RecusaAposOkTravaOLink(string resposta)
    {
        DetectorOkDoResumo.Situacao(["ok", resposta]).Should().Be(SituacaoResumo.PediuMudanca);
    }

    [Theory]
    [InlineData("tudo certo, pode mandar")]
    [InlineData("pode ser")]
    [InlineData("show")]
    [InlineData("ta otimo")]
    [InlineData("ok 👍")]
    [InlineData("não, valeu 🙏")]
    [InlineData("não precisa")]
    [InlineData("não precisa de troco, vou pagar no pix")]
    [InlineData("não precisa, obrigada")]
    [InlineData("não precisa de nada não")]
    public void RespostaAposOkConfirma(string resposta)
    {
        DetectorOkDoResumo.Situacao(["ok", resposta]).Should().Be(SituacaoResumo.Confirmado);
    }

    [Fact]
    public void NaoSozinhoAposResumoSemOkContinuaRecusa()
    {
        DetectorOkDoResumo.Situacao(["não"]).Should().Be(SituacaoResumo.PediuMudanca);
        DetectorOkDoResumo.Situacao(["não, obrigada"]).Should().Be(SituacaoResumo.PediuMudanca);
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
