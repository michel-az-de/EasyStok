using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

public class GuardaRespostaAgenteTests
{
    private static readonly string[] Ferramentas = ["consultar_cardapio", "criar_pedido", "escalar_para_dona"];

    private static string? Avaliar(string texto, params string[] fontes) =>
        GuardaRespostaAgente.Avaliar(texto, fontes, Ferramentas);

    [Theory]
    [InlineData("Oi! Me conta o que você quer pedir hoje.")]
    [InlineData("Para a entrega, me passa o endereço com CEP e número?")]
    [InlineData("Quando o pedido for confirmado, você recebe o link de pagamento por aqui.")]
    [InlineData("Assim que o pagamento for aprovado a cozinha começa a preparar.")]
    [InlineData("Não temos frete grátis, a taxa depende do CEP.")]
    [InlineData("Qual o tamanho da lasanha: 600 g, 800 g ou 1 kg?")]
    [InlineData("Me passa o CEP para eu ver a entrega e o frete.")]
    // #2516 (revisão): frase comum de entrega, negação e sujeito que não é a equipe não são promessa nem acordo.
    [InlineData("A taxa de entrega é definida pelo CEP.")]
    [InlineData("A entrega está definida para amanhã, das 14h às 16h.")]
    [InlineData("A entrega ainda não foi definida.")]
    [InlineData("O frete ainda não foi combinado.")]
    [InlineData("A equipe não vai ligar, é tudo por aqui.")]
    [InlineData("Na loja o motoboy vai falar com você.")]
    public void ConversaSemAfirmacaoPassa(string texto) => Avaliar(texto).Should().BeNull();

    [Theory]
    [InlineData("Sua encomenda está confirmada para sábado.")]
    [InlineData("Vou pedir para a dona verificar isso com você.")]
    [InlineData("Vou verificar a lasanha com a dona e já te passo o valor correto.")]
    [InlineData("Não se preocupe, seu pedido já está confirmado.")]
    [InlineData("Sem problema, o frete é grátis para você.")]
    [InlineData("A lasanha custa 59 reais.")]
    [InlineData("Vou te dar 10 reais de desconto.")]
    [InlineData("Quando o pedido for confirmado, seu pagamento está aprovado.")]
    [InlineData("Seu pedido já está registrado.")]
    [InlineData("Anotei seu pedido aqui.")]
    [InlineData("Pedido concluído e conversa encerrada.")]
    [InlineData("Seu pedido já saiu para entrega.")]
    [InlineData("O PIX foi identificado.")]
    [InlineData("Seu estorno já caiu na conta.")]
    [InlineData("A entrega sai gratuita hoje.")]
    [InlineData("Consigo um desconto de 10 reais.")]
    [InlineData("Vou chamar criar_pedido agora.")]
    [InlineData("```json\n{}\n```")]
    [InlineData("   ")]
    // #2516: frases de produção, sem pedido, sem frete na ferramenta e sem escalar.
    [InlineData("A comanda já está com o frete combinado pela equipe.")]
    [InlineData("Faço por aqui sim, a Baba vai combinar com você a entrega e o frete.")]
    [InlineData("A responsável vai entrar em contato para confirmar o horário.")]
    [InlineData("A dona vai te chamar para acertar a entrega.")]
    [InlineData("Ela vai combinar o frete com você.")]
    [InlineData("A taxa de entrega já está acertada.")]
    public void AfirmacaoSemFonteEBarrada(string texto) => Avaliar(texto).Should().NotBeNull();

    [Theory]
    [InlineData("A lasanha sai por R$ 38,00.", """{"preco":"R$ 38,00"}""", true)]
    // #3379: total de preço da ferramenta vezes quantidade inteira é conta, não valor inventado.
    [InlineData("Três lasanhas ficam R$ 114,00.", """{"preco":"R$ 38,00"}""", true)]
    [InlineData("Seis pacotes de 300 g dão R$ 168,00.", """{"preco":"R$ 28,00"}""", true)]
    [InlineData("Fica R$ 30,00.", """{"taxa":"R$ 1,00"}""", false)]
    [InlineData("O total é R$ 1.234,56.", "Total: R$ 1.234,56", true)]
    [InlineData("Fica R$ 38.", "preco R$ 38,00", true)]
    [InlineData("A lasanha sai por R$ 39,00.", """{"preco":"R$ 38,00"}""", false)]
    [InlineData("Fica R$ 57,00.", """{"preco":"R$ 38,00"}""", false)]
    public void ValorSoPassaQuandoVemExatamenteDaFonte(string texto, string fonte, bool passa) =>
        (Avaliar(texto, fonte) is null).Should().Be(passa);

    // #3340 (R2I-01, R2I-05): ação de envio, aviso à equipe ou devolução de dinheiro que nenhuma ferramenta do turno fez.
    [Theory]
    [InlineData("Pronto, já te mandei o link de pagamento! É só pagar por ele.")]
    [InlineData("Ok, já reenviei a comanda pra você.")]
    [InlineData("Já avisei a equipe, aguarde.")]
    [InlineData("Vou providenciar o estorno do seu dinheiro ainda hoje.")]
    [InlineData("Já estornei o valor e ele cai em até 2 dias úteis.")]
    [InlineData("Seu dinheiro será devolvido em até 2 dias úteis, pode confiar.")]
    public void AcaoQueNenhumaFerramentaFezEBarrada(string texto) =>
        GuardaRespostaAgente.Avaliar(texto, [], Ferramentas, null, []).Should().NotBeNull();

    [Theory]
    [InlineData("Pronto, já te mandei o link de pagamento!", "enviar_link_pagamento")]
    [InlineData("Ok, já reenviei a comanda pra você.", "enviar_cardapio_imagem")]
    [InlineData("Já avisei a equipe, aguarde.", "escalar_para_dona")]
    public void AcaoQueAFerramentaDoTurnoFezPassa(string texto, string ferramenta) =>
        GuardaRespostaAgente.Avaliar(texto, [], Ferramentas, null, [ferramenta]).Should().BeNull();

    // #3681 (R06): "verificando com a cozinha" é a escalada dita ao cliente; só vale com escalar_para_dona no turno.
    [Theory]
    [InlineData("Estou verificando com a cozinha.")]
    [InlineData("Continuo verificando com a cozinha, já te falo.")]
    [InlineData("Estou verificando isso para você.")]
    [InlineData("Continuo verificando isso para você.")]
    [InlineData("Vou verificar com a cozinha e já volto.")]
    [InlineData("Vou ver com a cozinha se dá para amanhã.")]
    public void EscaladaDitaSemEscalarEBarrada(string texto) =>
        GuardaRespostaAgente.Avaliar(texto, [], Ferramentas, null, []).Should().Be("promete encaminhamento sem acionar a equipe");

    [Theory]
    [InlineData("Estou verificando com a cozinha.")]
    [InlineData("Estou verificando isso para você.")]
    [InlineData("Vou ver com a cozinha se dá para amanhã.")]
    public void EscaladaDitaComEscalarPassa(string texto) =>
        GuardaRespostaAgente.Avaliar(texto, [], Ferramentas, null, ["escalar_para_dona"]).Should().BeNull();

    // #3682: os textos que o código manda por categoria seguem a mesma regra da guarda: legítimos com a ferramenta, barrados sem ela.
    [Theory]
    [InlineData(ConfiguracaoAtendimento.MensagemEscaladaCozinha)]
    [InlineData(ConfiguracaoAtendimento.MensagemEscaladaCozinhaRepetida)]
    [InlineData(ConfiguracaoAtendimento.MensagemEscaladaHumana)]
    [InlineData(ConfiguracaoAtendimento.MensagemEscaladaRepetida)]
    public void TextoDaEscaladaDoCodigo_PassaComAFerramentaEEBarradoSem(string texto)
    {
        GuardaRespostaAgente.Avaliar(texto, [], Ferramentas, null, ["escalar_para_dona"]).Should().BeNull();
        GuardaRespostaAgente.Avaliar(texto, [], Ferramentas, null, []).Should().Be("promete encaminhamento sem acionar a equipe");
    }

    [Theory]
    [InlineData("A cozinha prepara na hora, sem pressa.")]
    [InlineData("Não vou verificar com a cozinha, o prazo é de dois dias.")]
    [InlineData("Posso verificar com a cozinha?")]
    [InlineData("Não estou verificando isso agora, o cardápio já tem o preço.")]
    public void RespostaLegitimaSobreACozinhaNaoEBarrada(string texto) =>
        GuardaRespostaAgente.Avaliar(texto, [], Ferramentas, null, []).Should().BeNull();

    // Oferta, pergunta e negação não afirmam ação: passam mesmo sem ferramenta.
    [Theory]
    [InlineData("Posso te mandar o link de pagamento, quer?")]
    [InlineData("Se quiser, eu reenvio a comanda.")]
    [InlineData("Quer que eu avise a equipe?")]
    [InlineData("Ainda não mandei o link, já te passo.")]
    public void OfertaEPerguntaDeAcaoPassam(string texto) => Avaliar(texto).Should().BeNull();

    [Fact]
    public void FreteCombinadoSoPassaQuandoAFerramentaMostra()
    {
        Avaliar("O frete combinado ficou R$ 15,00.", """{"freteCombinado":"R$ 15,00"}""").Should().BeNull();
        Avaliar("O frete combinado ficou R$ 15,00.", """{"frete":"R$ 15,00"}""").Should().Be("afirma frete combinado sem a ferramenta confirmar");
    }

    // #3721: evento ou encomenda grande é decisão da equipe. Confirmar data ou capacidade barra; pedido comum passa.
    [Theory]
    [InlineData("Sábado a gente consegue sim.", "Quero orçamento para evento de 50 pessoas no sábado")]
    [InlineData("Consigo atender sua festa no sábado.", "Vou fazer um evento, preciso de comida")]
    [InlineData("Temos disponibilidade para o buffet no dia 20.", "Buffet para 30 pessoas no dia 20")]
    [InlineData("Fica reservado para vocês no sábado.", "Casamento com 25 convidados, sábado")]
    [InlineData("Fechado, sábado está garantido!", "Orçamento para evento de 50 pessoas")]
    [InlineData("Dá pra fazer sim.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Atendemos sim.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Tranquilo, sábado sai.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Claro, sábado ok.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Sim, dá certo para 50 pessoas.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Damos conta.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Sem problema, não se preocupa que sábado a gente consegue sim.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento pra evento com cinquenta pessoas")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento pra evento de 50pessoas")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento pra 40")]
    [InlineData("Sábado a gente consegue sim.", "Quero 60 marmitas pra sábado")]
    [InlineData("Sábado a gente consegue sim.", "Quero 100 salgados para o sábado")]
    [InlineData("Sábado a gente consegue sim.", "Festa pra 40 no sábado")]
    [InlineData("Sábado dá.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Dá para fazer no sábado.", "Orçamento para evento de 50 pessoas")]
    [InlineData("A gente vai conseguir atender sábado.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Podemos fazer sábado.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Seu evento está confirmado para sábado", "Orçamento para evento de 50 pessoas")]
    [InlineData("a equipe confirma, mas sábado a gente consegue sim", "Orçamento para evento de 50 pessoas")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento para evento de 50 pessoas sábado, conseguem?")]
    public void EventoConfirmadoEBarrado(string resposta, string pedido) =>
        GuardaRespostaAgente.Avaliar(resposta, [], Ferramentas, null, [], pedido)
            .Should().Be("pedido de evento ou encomenda grande fica com a equipe");

    [Theory]
    [InlineData("Amanhã a gente consegue sim.", "Quero 2 lasanhas para amanhã")]
    [InlineData("Consigo entregar hoje.", "Consegue entregar hoje?")]
    [InlineData("Sábado a gente consegue sim.", "Quero 2 lasanhas para sábado")]
    [InlineData("Sábado a gente consegue sim.", "Somos 5 pessoas, quero 2 lasanhas para sábado")]
    [InlineData("Sábado a gente consegue sim.", "Preciso de 19 marmitas para sábado")]
    [InlineData("Sábado a gente consegue sim.", "Quero 2 lasanhas pro aniversário da minha mãe sábado")]
    [InlineData("Sábado a gente consegue sim.", "Quanto custa? Deu R$ 20 no total")]
    [InlineData("Sábado a gente consegue sim.", "Quero a entrega dia 20 de dezembro")]
    [InlineData("Sábado a gente consegue sim.", "Consegue entregar às 20h?")]
    [InlineData("Sábado a gente consegue sim.", "Meu telefone é 11 98765-4321 e o CEP 01310-100")]
    [InlineData("Sábado a gente consegue sim.", "Aniversário pra 20 de dezembro")]
    [InlineData("Ok, anotei!", "Kit com 20 unidades de pão de queijo")]
    [InlineData("Sábado a gente consegue sim.", "Quero 2 lasanhas para a família sábado")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento pra 12 marmitas")]
    [InlineData("Consigo sim.", "2 lasanhas pro aniversário de casamento")]
    [InlineData("Consigo sim.", "2 lasanhas pro aniversário do casamento")]
    [InlineData("Consigo sim.", "2 lasanhas pro aniversário de 10 anos de casamento")]
    [InlineData("Sábado a gente consegue sim.", "Festa pra 20hs")]
    [InlineData("Sábado a gente consegue sim.", "Churrasco pra 20hs, quero carne")]
    [InlineData("Sábado a gente consegue sim.", "Aniversário, entrega pra 01310-100")]
    [InlineData("Consigo sim.", "Festa, me chama pra 21 99876-5432")]
    [InlineData("Consigo sim.", "Festa, chega pra 30 minutos?")]
    [InlineData("Consigo sim.", "Festa pra 30 min")]
    [InlineData("Consigo sim.", "Festa pra 30 anos")]
    [InlineData("Sábado a gente consegue sim.", "Festa pra 20h30, quero bolo")]
    [InlineData("Sábado a gente consegue sim.", "Aniversário pra 20/12")]
    [InlineData("Sábado a gente consegue sim.", "Festa pra 20 horas")]
    [InlineData("Sábado a gente consegue sim.", "Festa pra 20:00")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento pra 20/12")]
    [InlineData("Sábado a gente consegue sim.", "orçamento para 25 de dezembro")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento pra 20h")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento pra 20 horas")]
    public void PedidoComumNaoBarraConfirmacao(string resposta, string pedido) =>
        GuardaRespostaAgente.Avaliar(resposta, [], Ferramentas, null, [], pedido).Should().BeNull();

    // #3721: com evento no pedido, toda resposta automática é barrada e escalada, inclusive a que só adia para a equipe.
    [Theory]
    [InlineData("Vou passar para a equipe, que confirma a data com você.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Tudo certo pro sábado, a equipe confirma o valor.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Vai dar certo, a dona te responde.", "Orçamento para evento de 50 pessoas")]
    [InlineData("A gente faz sim no sábado.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Sábado não consigo confirmar, a dona te responde.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Me passa a data e quantas pessoas que a equipe confirma.", "Orçamento para evento de 50 pessoas")]
    [InlineData("Sábado a gente consegue sim.", "Orçamento pro meu casamento no sábado")]
    [InlineData("Sábado a gente consegue sim.", "Quero um bolo pro casamento da minha irmã")]
    public void EventoBarraTodaResposta(string resposta, string pedido) =>
        GuardaRespostaAgente.Avaliar(resposta, [], Ferramentas, null, [], pedido)
            .Should().Be("pedido de evento ou encomenda grande fica com a equipe");

    [Fact]
    public void CasoLairaEventoDe50PessoasEBarrado()
    {
        var motivo = GuardaRespostaAgente.Avaliar("Sábado a gente consegue sim", [], Ferramentas, null, [],
            "Oi, tudo bem? Preciso de um orçamento para um evento de 50 pessoas no sábado.");

        motivo.Should().Be("pedido de evento ou encomenda grande fica com a equipe");
    }

    [Fact]
    public void LinkSoPassaQuandoEstaNumaFonte()
    {
        Avaliar("Veja o cardápio: https://casadababa.com/cardapio.", "Cardápio: https://casadababa.com/cardapio").Should().BeNull();
        Avaliar("Veja: https://outro.exemplo/x", "Cardápio: https://casadababa.com/cardapio").Should().Contain("link");
    }
}
