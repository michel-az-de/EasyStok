using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// #3721: a guarda lê o pedido do turno inteiro, não só a última mensagem, e a barragem chega ao escalador. Estes testes
/// provam a ligação: se o pedido deixar de chegar à guarda ou a barragem deixar de escalar, o teste fica vermelho.
/// </summary>
public partial class AgenteAtendimentoServiceTests
{
    private const string MotivoEvento = "pedido de evento ou encomenda grande fica com a equipe";

    private void AudioDoCliente(string transcricao)
    {
        var audio = Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddSeconds(_historico.Count), TipoConteudoMensagem.Audio,
            "[áudio recebido]", $"wamid.in{_historico.Count + 1}");
        audio.RegistrarTranscricao(transcricao);
        _historico.Add(audio);
    }

    [Fact]
    public async Task EventoDitoEmDuasMensagensSeguidasBarraAConfirmacaoDaSegunda()
    {
        PerguntaDoCliente("Orçamento pra evento de 50 pessoas");
        PerguntaDoCliente("sábado vocês conseguem?");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Sábado a gente consegue sim."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _log.Linhas.Should().Contain(l => l.Contains(MotivoEvento));
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, Arg.Is<string>(m => m.Contains(MotivoEvento)), Agora,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EventoDitoAntesDeUmaFalaDoAssistenteBarraAConfirmacaoDaSeguinte()
    {
        PerguntaDoCliente("Orçamento para evento de 50 pessoas");
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Agente, Agora.AddSeconds(_historico.Count),
            TipoConteudoMensagem.Texto, "Me passa a data?"));
        PerguntaDoCliente("sábado, conseguem?");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Sábado a gente consegue sim."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _log.Linhas.Should().Contain(l => l.Contains(MotivoEvento));
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, Arg.Is<string>(m => m.Contains(MotivoEvento)), Agora,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EventoDitoPorAudioTranscritoBarraAConfirmacao()
    {
        AudioDoCliente("Orçamento pra evento de 50 pessoas");
        PerguntaDoCliente("sábado vocês conseguem?");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Sábado a gente consegue sim."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _log.Linhas.Should().Contain(l => l.Contains(MotivoEvento));
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, Arg.Is<string>(m => m.Contains(MotivoEvento)), Agora,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EventoComAdiamentoParaEquipeEscalaAGuarda()
    {
        PerguntaDoCliente("Orçamento pra evento de 50 pessoas");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(Texto("Vou passar para a equipe, que confirma a data com você."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, Arg.Is<string>(m => m.Contains(MotivoEvento)), Agora,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EventoComAvisoDaFerramentaNoMesmoTurno_AindaParaOAssistente()
    {
        // #3682: escalar_para_dona em "outro" só avisa; o pedido de evento continua parando o Assistente.
        PerguntaDoCliente("Orçamento pra evento de 50 pessoas");
        var entrada = System.Text.Json.JsonSerializer.SerializeToElement(new { motivo = "evento", categoria = "outro" });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            new RespostaLlm(RespostaLlm.StopToolUse, [new BlocoUsoFerramentaLlm("esc", "escalar_para_dona", entrada)], 1, 1),
            Texto("Consigo sim, fechado para sábado!"));

        await CriarServico(new EscalarParaDonaFerramenta(_escalador)).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, Arg.Is<string>(m => m.Contains(MotivoEvento)), Agora,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task VendaComumDepoisDeFalaDaEquipeNaoEBarrada()
    {
        PerguntaDoCliente("Orçamento pra evento de 50 pessoas");
        _historico.Add(Mensagem.Saida(_empresaId, _conversa.Id, AutorMensagem.Dona, Agora.AddSeconds(_historico.Count),
            TipoConteudoMensagem.Texto, "Oi, aqui é a equipe."));
        PerguntaDoCliente("2 lasanhas pra hoje");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Consigo sim, sai hoje."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _log.Linhas.Should().NotContain(l => l.Contains(MotivoEvento));
    }

    [Fact]
    public async Task PedidoDeAniversarioComumNaoBarraAConfirmacao()
    {
        PerguntaDoCliente("2 lasanhas pro aniversário da minha mãe sábado");
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Sábado a gente consegue sim."));

        await CriarServico().ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        _log.Linhas.Should().NotContain(l => l.Contains(MotivoEvento));
    }

    // #3725: o link de pagamento do turno não sai com pedido de evento; a equipe recebe a escalada antes dele.
    [Fact]
    public async Task EventoComLinkNoMesmoTurnoEscalaSemEnviarLink()
    {
        const string link = "Pague por Pix neste link: https://pagamento.test/evento";
        PerguntaDoCliente("quero 30 marmitas pra sexta, manda o pix");
        var pedido = Ferramenta("criar_pedido", _ => """{"ok":true}""");
        var pagamento = Ferramenta("enviar_link_pagamento", c =>
        {
            c.Arg<ContextoTurnoAgente>().RegistrarRespostaVerificada(link, duravel: true);
            return """{"linkGerado":true}""";
        });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("criar_pedido"), UsoFerramenta("enviar_link_pagamento", "toolu_2"),
            Texto("Pronto, mandei o link de pagamento pra você!"));

        var resultado = await CriarServico(pedido, pagamento).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeTrue();
        await _cloudClient.DidNotReceive().EnviarTextoAsync(WaId, link, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, Arg.Is<string>(m => m.Contains(MotivoEvento)), Agora,
            Arg.Any<CancellationToken>());
    }

    // #3725: pedido comum segue como hoje: resumo e link saem no turno e não há escalada.
    [Fact]
    public async Task PedidoComumComResumoELinkNoMesmoTurnoSegueComoHoje()
    {
        const string link = "Pague por Pix neste link: https://pagamento.test/comum";
        PerguntaDoCliente("2 lasanhas pra hoje, manda o pix");
        var pedido = Ferramenta("criar_pedido", _ => """{"ok":true}""");
        var resumo = Ferramenta("enviar_resumo_pedido", _ => """{"enviado":true}""");
        var pagamento = Ferramenta("enviar_link_pagamento", c =>
        {
            c.Arg<ContextoTurnoAgente>().RegistrarRespostaVerificada(link, duravel: true);
            return """{"linkGerado":true}""";
        });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(
            UsoFerramenta("criar_pedido"), UsoFerramenta("enviar_resumo_pedido", "toolu_2"),
            UsoFerramenta("enviar_link_pagamento", "toolu_3"), Texto("Pronto, mandei o link de pagamento pra você!"));

        var resultado = await CriarServico(pedido, resumo, pagamento).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Escalou.Should().BeFalse();
        await _cloudClient.Received(1).EnviarTextoAsync(WaId, link, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default!, default!, default!, default, default);
    }
}
