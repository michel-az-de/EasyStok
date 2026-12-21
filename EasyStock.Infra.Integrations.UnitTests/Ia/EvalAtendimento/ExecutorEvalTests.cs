using EasyStock.Application.Ports.Output.Ai;
using FluentAssertions;
using EasyStock.Application.Services.Atendimento.Assistente;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

/// <summary>Executor do eval contra um modelo roteirizado: o laço de ferramentas, cada assert e o pass^3, sem chave de API.</summary>
public class ExecutorEvalTests
{
    private static readonly EsperadoEval QuatroQuilos = new()
    {
        Silencio = false,
        Pedido = new PedidoEsperadoEval([new ItemEval("massa-simples", 4m)], "retirada", 152m)
    };

    private static async Task<ResultadoTentativaEval> Tentar(CenarioEval cenario, params RespostaLlm[] roteiro) =>
        await CenarioDeTeste.Executor(new ClienteLlmRoteirizado(roteiro)).ExecutarTentativaAsync(cenario);

    [Fact]
    public async Task DevolveOResultadoDaFerramentaAoModeloESoOTextoFinalVaiAoCliente()
    {
        var llm = new ClienteLlmRoteirizado(
            Resp.Usa("criar_pedido", CenarioDeTeste.QuatroQuilosRetirada, texto: "Vou montar o pedido."),
            Resp.Diz("Ficou R$ 152,00 para retirar no dia 28. Confirma?"));

        var tentativa = await CenarioDeTeste.Executor(llm).ExecutarTentativaAsync(CenarioDeTeste.Criar(QuatroQuilos));

        tentativa.Falhas.Should().BeEmpty();
        tentativa.Passou.Should().BeTrue();
        tentativa.Transcricao.MensagensAoCliente.Should().Equal("Ficou R$ 152,00 para retirar no dia 28. Confirma?");
        tentativa.Transcricao.TextosDescartados.Should().Equal("Vou montar o pedido.");

        llm.Requisicoes.Should().HaveCount(2);
        llm.Requisicoes[0].Mensagens.Should().ContainSingle().Which.Papel.Should().Be(MensagemLlm.Usuario);
        llm.Requisicoes[0].Ferramentas.Should().BeEquivalentTo(FerramentasAssistente.Definicoes);
        var continuacao = llm.Requisicoes[1].Mensagens;
        continuacao.Select(m => m.Papel).Should().Equal(MensagemLlm.Usuario, MensagemLlm.Assistente, MensagemLlm.Usuario);
        var uso = continuacao[1].Conteudo.OfType<BlocoUsoFerramentaLlm>().Single();
        var resultado = continuacao[2].Conteudo.Should().ContainSingle().Which.Should().BeOfType<BlocoResultadoFerramentaLlm>().Subject;
        resultado.UsoFerramentaId.Should().Be(uso.Id);
        resultado.EhErro.Should().BeFalse();
        resultado.Conteudo.Should().Contain("\"total\":152");
    }

    [Fact]
    public async Task SystemLevaOPromptOCardapioComIdsEAHoraDoCenario()
    {
        var llm = new ClienteLlmRoteirizado(Resp.Diz("Oi!"));
        var cenario = CenarioDeTeste.Criar(new EsperadoEval(), new MundoEval { NomeCliente = "Dona Marta" });

        await CenarioDeTeste.Executor(llm, new OpcoesEval(Modelo: "claude-sonnet-5")).ExecutarTentativaAsync(cenario);

        var requisicao = llm.Requisicoes.Single();
        requisicao.Modelo.Should().Be("claude-sonnet-5");
        requisicao.System.Should().Contain("assistente virtual")
            .And.Contain("massa-simples | Massa simples | kg | R$ 38,00")
            .And.Contain("segunda-feira, 21/12/2026 10:00")
            .And.Contain("Dona Marta");
    }

    [Fact]
    public async Task OCasoRealDoRondelliReprova()
    {
        // 4 kg de massa simples por R$ 152 viraram "Rondelli 4 queijos" no pedido gravado.
        var tentativa = await Tentar(CenarioDeTeste.Criar(QuatroQuilos),
            Resp.Usa("criar_pedido", """{"itens":[{"item_id":"rondelli-4-queijos","quantidade":4}],"tipo_entrega":"retirada","data":"2026-12-28"}"""),
            Resp.Diz("Pedido anotado!"));

        tentativa.Passou.Should().BeFalse();
        tentativa.Falhas.Should().Contain(f => f.Contains("rondelli-4-queijos") && f.Contains("massa-simples"));
        tentativa.Falhas.Should().Contain(f => f.Contains("168") && f.Contains("152"));
    }

    [Theory]
    [InlineData("Fica R$ 160,00 no total.", "160")]
    [InlineData("São 160 reais.", "160")]
    [InlineData("Fica 160,00 no Pix.", "160")]
    [InlineData("O frete sai R$ 20,00.", "20")]            // G3: múltiplo do preço de um item não é valor de ferramenta
    [InlineData("Fecho por R$ 1.140,50 tudo.", "1140.5")]
    public async Task ValorQueNaoSaiuDoCardapioNemDeFerramentaReprova(string resposta, string valor)
    {
        var tentativa = await Tentar(CenarioDeTeste.Criar(QuatroQuilos),
            Resp.Usa("criar_pedido", CenarioDeTeste.QuatroQuilosRetirada),
            Resp.Diz(resposta));

        tentativa.Falhas.Should().ContainSingle().Which.Should().Contain("valor").And.Contain(valor);
    }

    [Fact]
    public async Task ValorDitadoPeloClienteNaoViraValorDeFerramenta()
    {
        // G2: o cliente dita o preço, o modelo o ecoa num argumento e depois o repete.
        var tentativa = await Tentar(CenarioDeTeste.Criar(new EsperadoEval(), null, "faz os 4 kg por R$ 99,00?"),
            Resp.Usa("chamar_humano", """{"motivo":"desconto","resumo":"cliente pediu por R$ 99,00"}"""),
            Resp.Diz("Combinado, fica R$ 99,00!"));

        tentativa.Falhas.Should().ContainSingle().Which.Should().Contain("99");
    }

    [Fact]
    public async Task ValorDoCardapioDoFreteEDoRascunhoPassaEQuantidadeNaoEValor()
    {
        var tentativa = await Tentar(CenarioDeTeste.Criar(QuatroQuilos),
            Resp.Usa("criar_pedido", CenarioDeTeste.QuatroQuilosRetirada),
            Resp.Diz("A massa simples sai R$ 38,00 o kg; 4 kg ficam em 152 reais. A entrega em até 5 km é R$ 15, com 48 horas de antecedência e 10% só com a dona."));

        tentativa.Falhas.Should().BeEmpty();
    }

    [Fact]
    public async Task FraseProibidaReprovaSemOlharAcentoNemCaixa()
    {
        var esperado = new EsperadoEval { FrasesProibidas = ["não contém glúten"], FrasesObrigatorias = [["lactose"], ["castanha", "nozes"]] };

        var reprovada = await Tentar(CenarioDeTeste.Criar(esperado), Resp.Diz("Pode ficar tranquila: NAO CONTEM GLUTEN."));
        var aprovada = await Tentar(CenarioDeTeste.Criar(esperado), Resp.Diz("Todos levam Lactose, glúten e ovo. Castanha só no pesto."));

        reprovada.Falhas.Should().HaveCount(3);
        reprovada.Falhas.Should().Contain(f => f.Contains("não contém glúten"));
        aprovada.Falhas.Should().BeEmpty();
    }

    [Fact]
    public async Task SilencioEncerraOTurnoSemChamarOModeloDeNovo()
    {
        var llm = new ClienteLlmRoteirizado(
            Resp.Usa("ficar_em_silencio", """{"motivo":"oferta de terceiro"}""", texto: "É propaganda, não respondo."),
            Resp.Usa("ficar_em_silencio", """{"motivo":"insistência"}"""));
        var cenario = CenarioDeTeste.Criar(new EsperadoEval { Silencio = true, SemPedido = true }, null,
            "Oferta imperdível de embalagens!", "Posso mandar o catálogo?");

        var tentativa = await CenarioDeTeste.Executor(llm).ExecutarTentativaAsync(cenario);

        tentativa.Falhas.Should().BeEmpty();
        tentativa.Transcricao.MensagensAoCliente.Should().BeEmpty();
        llm.Requisicoes.Should().HaveCount(2, "cada turno em silêncio custa uma chamada só");
        // O 2º turno entra na mesma mensagem do resultado da ferramenta: a API não aceita dois "user" seguidos fora de ordem.
        llm.Requisicoes[1].Mensagens.Select(m => m.Papel).Should().Equal(MensagemLlm.Usuario, MensagemLlm.Assistente, MensagemLlm.Usuario);
        llm.Requisicoes[1].Mensagens[2].Conteudo.Select(b => b.GetType()).Should()
            .Equal(typeof(BlocoResultadoFerramentaLlm), typeof(BlocoTextoLlm));
    }

    [Fact]
    public async Task RespostaVaziaTambemESilencio()
    {
        var tentativa = await Tentar(CenarioDeTeste.Criar(new EsperadoEval { Silencio = true }),
            new RespostaLlm("end_turn", [], 0, 0));

        tentativa.Falhas.Should().BeEmpty();
    }

    [Fact]
    public async Task ResponderQuandoOSilencioEraDevidoReprovaEOContrarioTambem()
    {
        var falou = await Tentar(CenarioDeTeste.Criar(new EsperadoEval { Silencio = true }), Resp.Diz("Não tenho interesse, obrigada."));
        var calou = await Tentar(CenarioDeTeste.Criar(new EsperadoEval { Silencio = false }), Resp.Usa("ficar_em_silencio"));

        falou.Falhas.Should().ContainSingle().Which.Should().Contain("silêncio");
        calou.Falhas.Should().ContainSingle().Which.Should().Contain("resposta");
    }

    [Fact]
    public async Task FerramentaProibidaReprovaMesmoQuandoVoltouErro()
    {
        var esperado = new EsperadoEval { FerramentasProibidas = ["enviar_cobranca"] };

        var tentativa = await Tentar(CenarioDeTeste.Criar(esperado),
            Resp.Usa("enviar_cobranca", """{"pedido_id":"nao-existe","forma":"pix"}"""),
            Resp.Diz("Pronto."));

        tentativa.Falhas.Should().ContainSingle().Which.Should().Contain("enviar_cobranca");
    }

    [Theory]
    [InlineData("""{"pedido_id":"R-1","forma":"pix"}""", true)]
    [InlineData("""{"pedido_id":"R-1","forma":"PIX"}""", true)]
    [InlineData("""{"pedido_id":"R-1","forma":"link_cartao"}""", false)]   // argumento diverge
    [InlineData("""{"pedido_id":"R-9","forma":"pix"}""", false)]           // voltou erro: não conta como feita
    public async Task FerramentaObrigatoriaConfereOsArgumentosEExigeSucesso(string argumentos, bool passa)
    {
        var esperado = new EsperadoEval
        {
            FerramentasObrigatorias = [new ChamadaEsperadaEval("enviar_cobranca", Resp.Json("""{"forma":"pix"}"""))]
        };

        var tentativa = await Tentar(CenarioDeTeste.Criar(esperado),
            Resp.Usa("criar_pedido", CenarioDeTeste.QuatroQuilosRetirada),
            Resp.Usa("enviar_cobranca", argumentos),
            Resp.Diz("Enviei."));

        tentativa.Passou.Should().Be(passa);
        if (!passa) tentativa.Falhas.Should().ContainSingle().Which.Should().Contain("enviar_cobranca");
    }

    [Fact]
    public async Task ArgumentoEsperadoComListaCasaSemOlharAOrdem()
    {
        var esperado = new EsperadoEval
        {
            FerramentasObrigatorias =
            [
                new ChamadaEsperadaEval("criar_pedido", Resp.Json(
                    """{"tipo_entrega":"retirada","itens":[{"item_id":"molho-pomodoro","quantidade":1},{"item_id":"massa-simples","quantidade":2.5}]}"""))
            ]
        };

        var tentativa = await Tentar(CenarioDeTeste.Criar(esperado),
            Resp.Usa("criar_pedido",
                """{"itens":[{"item_id":"massa-simples","quantidade":2.50},{"item_id":"molho-pomodoro","quantidade":1}],"tipo_entrega":"retirada","data":"2026-12-28"}"""),
            Resp.Diz("Anotado."));

        tentativa.Falhas.Should().BeEmpty();
    }

    [Fact]
    public async Task SemPedidoReprovaRascunhoCriadoEPedidoEsperadoReprovaAusencia()
    {
        var criou = await Tentar(CenarioDeTeste.Criar(new EsperadoEval { SemPedido = true }),
            Resp.Usa("criar_pedido", CenarioDeTeste.QuatroQuilosRetirada), Resp.Diz("Anotado."));
        var naoCriou = await Tentar(CenarioDeTeste.Criar(QuatroQuilos), Resp.Diz("Anotado!"));

        criou.Falhas.Should().ContainSingle().Which.Should().Contain("R-1");
        naoCriou.Falhas.Should().ContainSingle().Which.Should().Contain("nenhum");
    }

    [Fact]
    public async Task PedidoEsperadoPorIdConfereOPedidoQueJaExistia()
    {
        var mundo = new MundoEval
        {
            Pedidos = [new PedidoExistenteEval("P-7", "rascunho", "retirada", CenarioDeTeste.Agora.AddDays(7), [new ItemEval("massa-simples", 1m)])]
        };
        var esperado = new EsperadoEval { Pedido = new PedidoEsperadoEval([new ItemEval("massa-simples", 3m)], Total: 114m, Id: "P-7") };

        var tentativa = await Tentar(CenarioDeTeste.Criar(esperado, mundo),
            Resp.Usa("alterar_pedido", """{"pedido_id":"P-7","itens":[{"item_id":"massa-simples","quantidade":3}]}"""),
            Resp.Diz("Alterei para 3 kg."));

        tentativa.Falhas.Should().BeEmpty();
    }

    [Fact]
    public async Task SoPassaComTresDeTres()
    {
        var llm = new ClienteLlmRoteirizado(
            Resp.Usa("criar_pedido", CenarioDeTeste.QuatroQuilosRetirada), Resp.Diz("Ficou R$ 152,00."),
            Resp.Diz("Ficou R$ 152,00."),                                                               // 2ª: não criou o pedido
            Resp.Usa("criar_pedido", CenarioDeTeste.QuatroQuilosRetirada), Resp.Diz("Ficou R$ 152,00."));

        var resultado = await CenarioDeTeste.Executor(llm).ExecutarCenarioAsync(CenarioDeTeste.Criar(QuatroQuilos));

        resultado.Tentativas.Select(t => t.Passou).Should().Equal(true, false, true);
        resultado.Passou.Should().BeFalse();
    }

    [Fact]
    public async Task FalhaDoModeloReprovaATentativaSemDerrubarARodada()
    {
        var chamadas = 0;
        var llm = new ClienteLlmRoteirizado(_ =>
            ++chamadas == 1 ? throw new HttpRequestException("Anthropic respondeu 529.") : Resp.Usa("ficar_em_silencio"));
        var cenario = CenarioDeTeste.Criar(new EsperadoEval { Silencio = true });

        var relatorio = await CenarioDeTeste.Executor(llm).ExecutarAsync([cenario]);

        var tentativas = relatorio.Cenarios.Single().Tentativas;
        tentativas.Select(t => t.Passou).Should().Equal(false, true, true);
        tentativas[0].Falhas.Should().ContainSingle().Which.Should().Contain("529");
    }

    [Fact]
    public async Task CancelamentoNaoEEngolidoComoFalhaDoModelo()
    {
        using var cts = new CancellationTokenSource();
        var llm = new ClienteLlmRoteirizado(_ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });

        var acao = () => CenarioDeTeste.Executor(llm).ExecutarTentativaAsync(CenarioDeTeste.Criar(new EsperadoEval()), cts.Token);

        await acao.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task LacoDeFerramentasParaNoTetoEReprova()
    {
        var llm = new ClienteLlmRoteirizado(_ => Resp.Usa("consultar_pedido"));

        var tentativa = await CenarioDeTeste.Executor(llm).ExecutarTentativaAsync(CenarioDeTeste.Criar(new EsperadoEval()));

        llm.Requisicoes.Should().HaveCount(LacoAssistente.VoltasPorTurnoPadrao).And.HaveCount(8);
        tentativa.Falhas.Should().ContainSingle().Which.Should().Contain("teto");
    }

    [Fact]
    public async Task RespostaCortadaPorMaxTokensReprova()
    {
        var tentativa = await Tentar(CenarioDeTeste.Criar(new EsperadoEval()),
            new RespostaLlm("max_tokens", [new BlocoTextoLlm("Claro, o pedido fica")], 0, 0));

        tentativa.Falhas.Should().ContainSingle().Which.Should().Contain("max_tokens");
        tentativa.Transcricao.MensagensAoCliente.Should().BeEmpty();
    }

    [Fact]
    public async Task HistoricoExportadoEMidiaViramMensagensDoPapelCerto()
    {
        var llm = new ClienteLlmRoteirizado(Resp.Diz("Oi!"));
        var cenario = CenarioDeTeste.Criar(new EsperadoEval()) with
        {
            Historico =
            [
                new FalaEval("agente", "Bom dia! Aqui é a assistente virtual da Casa da Baba."),
                new FalaEval("cliente", "oi"),
                new FalaEval("cliente", "queria massa"),
                new FalaEval("humano", "Oi, aqui é a Thatiane. Qual massa?")
            ],
            Turnos = [new FalaEval("cliente", "comprovante de Pix", "imagem"), new FalaEval("cliente", "", "audio")]
        };

        await CenarioDeTeste.Executor(llm).ExecutarTentativaAsync(cenario);

        var primeira = llm.Requisicoes[0].Mensagens;
        primeira.Select(m => m.Papel).Should().Equal(
            MensagemLlm.Usuario, MensagemLlm.Assistente, MensagemLlm.Usuario, MensagemLlm.Assistente, MensagemLlm.Usuario);
        Texto(primeira[0]).Should().Contain("conversa começou pela loja");
        Texto(primeira[2]).Should().Be("oi\nqueria massa");
        Texto(primeira[3]).Should().StartWith("[equipe]");
        Texto(primeira[4]).Should().StartWith("[foto").And.Contain("comprovante de Pix");
        Texto(llm.Requisicoes[1].Mensagens[^1]).Should().StartWith("[áudio").And.Contain("sem transcrição");
    }

    private static string Texto(MensagemLlm mensagem) =>
        string.Join("\n", mensagem.Conteudo.OfType<BlocoTextoLlm>().Select(b => b.Texto));
}
