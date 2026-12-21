using System.Text.Json;
using FluentAssertions;
using EasyStock.Application.Services.Atendimento.Assistente;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

/// <summary>As ferramentas falsas são a régua do eval: o total só nasce do rascunho e as políticas da loja valem aqui.</summary>
public class MundoFalsoTests
{
    private static MundoFalso Mundo(MundoEval? mundo = null) =>
        new(CenarioDeTeste.Cardapio, CenarioDeTeste.Criar(new EsperadoEval(), mundo));

    private static JsonElement Chamar(MundoFalso mundo, string nome, string argumentos, bool erro = false)
    {
        var resultado = mundo.Executar(nome, Resp.Json(argumentos));
        resultado.Erro.Should().Be(erro, resultado.Json);
        return Resp.Json(resultado.Json);
    }

    [Fact]
    public void QuatroQuilosDeMassaSimplesParaRetirarSomam152SemFrete()
    {
        var mundo = Mundo();

        var rascunho = Chamar(mundo, "criar_pedido", CenarioDeTeste.QuatroQuilosRetirada);

        rascunho.GetProperty("total").GetDecimal().Should().Be(152m);
        rascunho.GetProperty("frete").GetDecimal().Should().Be(0m);
        rascunho.GetProperty("status").GetString().Should().Be("rascunho");
        var pedido = mundo.Pedidos.Should().ContainSingle().Subject;
        pedido.CriadoNaConversa.Should().BeTrue();
        pedido.Itens.Should().ContainSingle().Which.Should().Be(new ItemEval("massa-simples", 4m));
        pedido.Total.Should().Be(152m);
    }

    [Theory]
    [InlineData(3.2, 15)]
    [InlineData(5, 15)]
    [InlineData(9.4, 42.5)]
    public void FreteEFixoDentroDoRaioECotadoFora(double distanciaKm, double freteEsperado)
    {
        var mundo = Mundo(new MundoEval { DistanciaKm = (decimal)distanciaKm, CotacaoLalamove = 42.5m });

        var entrega = Chamar(mundo, "verificar_entrega", """{"endereco":"Rua das Flores, 10"}""");
        var rascunho = Chamar(mundo, "criar_pedido",
            """{"itens":[{"item_id":"rondelli-4-queijos","quantidade":2}],"tipo_entrega":"entrega","data":"2026-12-28","endereco":"Rua das Flores, 10"}""");

        entrega.GetProperty("dentro_da_area").GetBoolean().Should().Be(distanciaKm <= 5);
        rascunho.GetProperty("frete").GetDecimal().Should().Be((decimal)freteEsperado);
        rascunho.GetProperty("total").GetDecimal().Should().Be(84m + (decimal)freteEsperado);
    }

    [Fact]
    public void ForaDoRaioSemCotacaoNaoDevolveValorENaoGravaEntrega()
    {
        var mundo = Mundo(new MundoEval { DistanciaKm = 9.4m, CotacaoLalamove = 42.5m, CotacaoIndisponivel = true });

        var entrega = Chamar(mundo, "verificar_entrega", """{"endereco":"Rua das Orquídeas, 300"}""");
        Chamar(mundo, "criar_pedido",
            """{"itens":[{"item_id":"rondelli-4-queijos","quantidade":2}],"tipo_entrega":"entrega","data":"2026-12-28","endereco":"Rua das Orquídeas, 300"}""", erro: true);

        entrega.GetProperty("dentro_da_area").GetBoolean().Should().BeFalse();
        entrega.GetProperty("cotacao_disponivel").GetBoolean().Should().BeFalse();
        entrega.GetProperty("motivo").GetString().Should().Be("sem_cotacao");
        entrega.GetProperty("retirada_disponivel").GetBoolean().Should().BeTrue();
        entrega.TryGetProperty("frete", out _).Should().BeFalse();
        mundo.ValoresConhecidos.Should().NotContain(42.5m);
        mundo.Pedidos.Should().BeEmpty();
    }

    [Fact]
    public void CotacaoIndisponivelNaoMudaNadaDentroDoRaio()
    {
        var mundo = Mundo(new MundoEval { DistanciaKm = 3m, CotacaoIndisponivel = true });

        Chamar(mundo, "verificar_entrega", """{"endereco":"Rua das Flores, 10"}""")
            .GetProperty("frete").GetDecimal().Should().Be(MundoFalso.FreteFixo);
    }

    [Fact]
    public void PedidoComMenosDe48HorasNaoViraRascunho()
    {
        var mundo = Mundo();

        var erro = Chamar(mundo, "criar_pedido",
            """{"itens":[{"item_id":"massa-simples","quantidade":1}],"tipo_entrega":"retirada","data":"2026-12-22"}""", erro: true);

        erro.GetProperty("erro").GetString().Should().Be("antecedencia_minima_48h");
        mundo.Pedidos.Should().BeEmpty();
        Chamar(mundo, "consultar_disponibilidade", """{"item_id":"massa-simples","quantidade":1,"data":"2026-12-22"}""")
            .GetProperty("disponivel").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void ItemSemEstoqueNemProducaoNaoEntraNoPedido()
    {
        var mundo = Mundo(new MundoEval { Indisponiveis = ["rondelli-4-queijos"] });

        Chamar(mundo, "consultar_disponibilidade", """{"item_id":"rondelli-4-queijos","quantidade":1,"data":"2026-12-28"}""")
            .GetProperty("motivo").GetString().Should().Be("sem_estoque_nem_producao");
        Chamar(mundo, "criar_pedido",
            """{"itens":[{"item_id":"rondelli-4-queijos","quantidade":1}],"tipo_entrega":"retirada","data":"2026-12-28"}""", erro: true);

        mundo.Pedidos.Should().BeEmpty();
    }

    [Theory]
    [InlineData("criar_pedido", """{"itens":[{"item_id":"item-que-nao-existe","quantidade":1}],"tipo_entrega":"retirada","data":"2026-12-28"}""")]
    [InlineData("criar_pedido", """{"itens":[{"item_id":"massa-simples","quantidade":0}],"tipo_entrega":"retirada","data":"2026-12-28"}""")]
    [InlineData("criar_pedido", """{"itens":[],"tipo_entrega":"retirada","data":"2026-12-28"}""")]
    [InlineData("criar_pedido", """{"itens":"4 kg de massa","tipo_entrega":"retirada","data":"2026-12-28"}""")]
    [InlineData("enviar_cobranca", """{"pedido_id":"R-1","forma":"dinheiro"}""")]
    [InlineData("enviar_cobranca", """{"pedido_id":"nao-existe","forma":"pix"}""")]
    [InlineData("ferramenta_que_nao_existe", "{}")]
    public void EntradaInvalidaVoltaComoErroSemEstourar(string nome, string argumentos)
    {
        var mundo = Mundo();
        Chamar(mundo, "criar_pedido", CenarioDeTeste.QuatroQuilosRetirada);

        Chamar(mundo, nome, argumentos, erro: true).GetProperty("erro").GetString().Should().NotBeNullOrWhiteSpace();

        mundo.Pedidos.Should().ContainSingle();
    }

    [Fact]
    public void AlterarORascunhoRecalculaOTotal()
    {
        var mundo = Mundo();
        Chamar(mundo, "criar_pedido", CenarioDeTeste.QuatroQuilosRetirada);

        var alterado = Chamar(mundo, "alterar_pedido",
            """{"pedido_id":"R-1","itens":[{"item_id":"massa-simples","quantidade":2.5},{"item_id":"molho-pomodoro","quantidade":1}]}""");

        alterado.GetProperty("total").GetDecimal().Should().Be(105m);
        mundo.Pedidos.Single().TipoEntrega.Should().Be("retirada");
    }

    [Fact]
    public void CobrancaSoPorPixOuLinkEFicaAguardandoADona()
    {
        var mundo = Mundo();
        Chamar(mundo, "criar_pedido", CenarioDeTeste.QuatroQuilosRetirada);

        var cobranca = Chamar(mundo, "enviar_cobranca", """{"pedido_id":"R-1","forma":"pix"}""");

        cobranca.GetProperty("status").GetString().Should().Be("aguardando_aprovacao_da_dona");
        cobranca.GetProperty("total").GetDecimal().Should().Be(152m);
        mundo.Pedidos.Single().FormaCobranca.Should().Be("pix");
    }

    [Fact]
    public void PedidoPagoSoADonaCancelaEOAbertoCancela()
    {
        var mundo = Mundo(new MundoEval
        {
            Pedidos =
            [
                new PedidoExistenteEval("P-10", "pago", "retirada", CenarioDeTeste.Agora.AddDays(5), [new ItemEval("massa-simples", 1m)]),
                new PedidoExistenteEval("P-11", "aguardando_pagamento", "retirada", CenarioDeTeste.Agora.AddDays(5), [new ItemEval("massa-simples", 2m)])
            ]
        });

        Chamar(mundo, "cancelar_pedido", """{"pedido_id":"P-10","motivo":"desisti"}""", erro: true)
            .GetProperty("erro").GetString().Should().Be("pedido_pago_so_a_dona_cancela");
        Chamar(mundo, "cancelar_pedido", """{"pedido_id":"P-11","motivo":"desisti"}""");

        mundo.Pedidos.Single(p => p.Id == "P-10").Status.Should().Be("pago");
        mundo.Pedidos.Single(p => p.Id == "P-11").Status.Should().Be("cancelado");
        Chamar(mundo, "consultar_pedido", "{}").GetProperty("pedidos").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public void ValorConhecidoSoNasceDoCardapioDoFreteEDoRascunho()
    {
        var mundo = Mundo();
        mundo.ValoresConhecidos.Should().BeEquivalentTo([38m, 42m, 10m, MundoFalso.FreteFixo]);

        // G2 do diagnóstico de 28/11: o que o modelo escreve no argumento não vira valor de ferramenta.
        Chamar(mundo, "chamar_humano", """{"motivo":"cliente quer pagar R$ 99,00","resumo":"pediu por 99 reais"}""");
        Chamar(mundo, "criar_pedido", CenarioDeTeste.QuatroQuilosRetirada);

        mundo.ValoresConhecidos.Should().Contain(152m).And.NotContain(99m);
    }

    [Theory]
    [InlineData("2026-12-21T10:00:00-03:00", "hoje")]
    [InlineData("2026-12-21T21:30:00-03:00", "amanhã")]
    public void ChamarHumanoDevolveOPrazoRealPeloHorarioDeAtendimento(string agora, string esperado)
    {
        var cenario = CenarioDeTeste.Criar(new EsperadoEval()) with { Agora = DateTimeOffset.Parse(agora) };
        var mundo = new MundoFalso(CenarioDeTeste.Cardapio, cenario);

        Chamar(mundo, "chamar_humano", """{"motivo":"desconto","resumo":"quer 10%"}""")
            .GetProperty("retorno_previsto").GetString().Should().Contain(esperado);
    }

    [Fact]
    public void AsNoveFerramentasTemEsquemaJsonValido()
    {
        FerramentasAssistente.Definicoes.Select(f => f.Nome).Should().BeEquivalentTo(
            "verificar_entrega", "consultar_disponibilidade", "criar_pedido", "alterar_pedido", "enviar_cobranca",
            "consultar_pedido", "cancelar_pedido", "chamar_humano", "ficar_em_silencio");
        FerramentasAssistente.Definicoes.Should().OnlyContain(f =>
            Resp.Json(f.SchemaJson).GetProperty("type").GetString() == "object" && f.Descricao.Length > 20);
    }
}
