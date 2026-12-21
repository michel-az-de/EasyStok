using System.Reflection;
using System.Text.Json;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Application.UseCases.Storefront.Menu;
using EasyStock.Domain.Entities.Atendimento;
using NSubstitute.ExceptionExtensions;

namespace EasyStock.Application.Tests.Services.Atendimento.Assistente;

public class FerramentasAssistenteSombraTests
{
    private const string Lasanha = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string Porcao = "bbbbbbbb-0000-0000-0000-000000000002/cccccccc-0000-0000-0000-000000000003";
    private const string Esgotado = "dddddddd-0000-0000-0000-000000000004";

    private static readonly DateTimeOffset Agora = new(2026, 12, 21, 10, 0, 0, TimeSpan.FromHours(-3));
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid ClienteDaConversa = Guid.NewGuid();

    private readonly IConsultasAssistente _consultas = Substitute.For<IConsultasAssistente>();
    private readonly IEscaladorConversa _escalador = Substitute.For<IEscaladorConversa>();
    private readonly EstadoAssistenteConversa _estado;
    private readonly Conversa _conversa;
    private readonly FerramentasAssistenteSombra _sut;

    public FerramentasAssistenteSombraTests()
    {
        _conversa = Conversa.Abrir(Empresa, "5511999990000", Agora.UtcDateTime, "Ana", ClienteDaConversa);
        _estado = EstadoAssistenteConversa.Criar(Empresa, _conversa.Id, Agora.UtcDateTime);
        _consultas.ValidarEnderecoAsync(Arg.Any<ValidarEnderecoInput>(), Arg.Any<CancellationToken>())
            .Returns(DentroDaArea(15m));
        _sut = Montar();
    }

    private FerramentasAssistenteSombra Montar(TimeOnly? das = null, TimeOnly? ate = null) => new(_consultas, _escalador,
        new ContextoFerramentasAssistente(Empresa, _conversa, _estado,
        [
            new ItemCardapioPrompt(Lasanha, "Lasanha", 100m, "un"),
            new ItemCardapioPrompt(Porcao, "Molho (500g)", 20.5m, "un"),
            new ItemCardapioPrompt(Esgotado, "Torta", 50m, "un", Disponivel: false)
        ], Agora, das ?? new TimeOnly(8, 0), ate ?? new TimeOnly(19, 0), 5));

    private static ValidarEnderecoResult DentroDaArea(decimal taxa) =>
        new(true, new EnderecoNormalizado("01310100", "Av Paulista", "100", null, null, null, null, null), taxa, 40, null, null);

    private static ValidarEnderecoResult ForaDaArea() =>
        new(false, new EnderecoNormalizado("99999999", null, "1", null, null, null, null, null), null, null, "fora_area", "longe");

    private async Task<(JsonElement Json, bool Erro)> Rodar(string ferramenta, string entrada)
    {
        var resultado = await _sut.ExecutarAsync(ferramenta, JsonDocument.Parse(entrada).RootElement, CancellationToken.None);
        return (JsonDocument.Parse(resultado.Json).RootElement.Clone(), resultado.Erro);
    }

    private static string Entrega(string itens, string data = "2026-12-24", string endereco = "Av Paulista 100, CEP 01310-100") =>
        $$"""{"itens":{{itens}},"tipo_entrega":"entrega","data":"{{data}}","endereco":"{{endereco}}"}""";

    private static string Itens(string id, decimal qtd) => $$"""[{"item_id":"{{id}}","quantidade":{{qtd.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}]""";

    [Fact]
    public async Task VerificarEntrega_SemCep_DevolveCepNecessario()
    {
        var (json, erro) = await Rodar("verificar_entrega", """{"endereco":"Rua das Flores 10"}""");
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be("cep_necessario");
        await _consultas.DidNotReceive().ValidarEnderecoAsync(Arg.Any<ValidarEnderecoInput>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Rua das Flores 10, CEP 01310-100")]
    [InlineData("Rua das Flores, 10 01310100")]
    public async Task VerificarEntrega_ExtraiCepENumeroDoTexto(string endereco)
    {
        var (json, erro) = await Rodar("verificar_entrega", $$"""{"endereco":"{{endereco}}"}""");
        erro.Should().BeFalse();
        json.GetProperty("dentro_da_area").GetBoolean().Should().BeTrue();
        json.GetProperty("frete").GetDecimal().Should().Be(15m);
        await _consultas.Received().ValidarEnderecoAsync(
            Arg.Is<ValidarEnderecoInput>(i => i.EmpresaId == Empresa && i.Cep == "01310100" && i.Numero == "10"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task VerificarEntrega_ForaDaArea_NaoDevolveValor()
    {
        _consultas.ValidarEnderecoAsync(Arg.Any<ValidarEnderecoInput>(), Arg.Any<CancellationToken>()).Returns(ForaDaArea());
        var (json, erro) = await Rodar("verificar_entrega", """{"endereco":"Rua X 1, 99999-999"}""");
        erro.Should().BeFalse();
        json.GetProperty("dentro_da_area").GetBoolean().Should().BeFalse();
        json.GetProperty("cotacao_disponivel").GetBoolean().Should().BeFalse();
        json.GetProperty("motivo").GetString().Should().Be("sem_cotacao");
        json.GetProperty("retirada_disponivel").GetBoolean().Should().BeTrue();
        json.TryGetProperty("frete", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Disponibilidade_ItemInexistente_EErro()
    {
        var (json, erro) = await Rodar("consultar_disponibilidade", $$"""{"item_id":"{{Guid.NewGuid()}}"}""");
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be("item_desconhecido");
    }

    [Fact]
    public async Task Disponibilidade_NaoOfertado_EIndisponivel()
    {
        var (json, _) = await Rodar("consultar_disponibilidade", $$"""{"item_id":"{{Esgotado}}"}""");
        json.GetProperty("disponivel").GetBoolean().Should().BeFalse();
        json.GetProperty("motivo").GetString().Should().Be("sem_estoque_nem_producao");
    }

    [Fact]
    public async Task Disponibilidade_DataComMenosDe48h_DevolveAntecedenciaEPrimeiraData()
    {
        var (json, _) = await Rodar("consultar_disponibilidade", $$"""{"item_id":"{{Lasanha}}","data":"2026-12-22"}""");
        json.GetProperty("disponivel").GetBoolean().Should().BeFalse();
        json.GetProperty("motivo").GetString().Should().Be("antecedencia_minima_48h");
        json.GetProperty("primeira_data").GetString().Should().StartWith("2026-12-23T10:00");
    }

    [Fact]
    public async Task Disponibilidade_DataComAntecedencia_EDisponivel()
    {
        var (json, _) = await Rodar("consultar_disponibilidade", $$"""{"item_id":"{{Lasanha}}","data":"2026-12-24"}""");
        json.GetProperty("disponivel").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task CriarPedido_GravaPropostaComTotalIgualSubtotalMaisFrete()
    {
        var (json, erro) = await Rodar("criar_pedido", Entrega(Itens(Lasanha, 2)));
        erro.Should().BeFalse();
        json.GetProperty("status").GetString().Should().Be("aguardando_aprovacao_da_dona");
        json.GetProperty("pedido_id").GetString().Should().Be("proposta-1");
        json.GetProperty("subtotal").GetDecimal().Should().Be(200m);
        json.GetProperty("frete").GetDecimal().Should().Be(15m);
        json.GetProperty("total").GetDecimal().Should().Be(215m);

        using var propostas = JsonDocument.Parse(_estado.PropostasJson);
        var proposta = propostas.RootElement.EnumerateArray().Single();
        proposta.GetProperty("tipo").GetString().Should().Be("criar_pedido");
        proposta.GetProperty("id").GetString().Should().Be("proposta-1");
        proposta.GetProperty("total").GetDecimal().Should().Be(proposta.GetProperty("subtotal").GetDecimal() + proposta.GetProperty("frete").GetDecimal());
    }

    [Fact]
    public async Task CriarPedido_Retirada_NaoCobraFreteEUsaPrecoDaPorcao()
    {
        var (json, _) = await Rodar("criar_pedido", $$"""{"itens":{{Itens(Porcao, 3)}},"tipo_entrega":"retirada","data":"2026-12-24"}""");
        json.GetProperty("subtotal").GetDecimal().Should().Be(61.5m);
        json.GetProperty("frete").GetDecimal().Should().Be(0m);
        json.GetProperty("total").GetDecimal().Should().Be(61.5m);
    }

    [Theory]
    [InlineData("""{"itens":[{"item_id":"x","quantidade":1}],"tipo_entrega":"retirada","data":"2026-12-24"}""", "item_desconhecido")]
    [InlineData("""{"itens":[{"item_id":"aaaaaaaa-0000-0000-0000-000000000001","quantidade":0}],"tipo_entrega":"retirada","data":"2026-12-24"}""", "argumento_invalido")]
    [InlineData("""{"itens":[{"item_id":"dddddddd-0000-0000-0000-000000000004","quantidade":1}],"tipo_entrega":"retirada","data":"2026-12-24"}""", "item_indisponivel")]
    [InlineData("""{"itens":[{"item_id":"aaaaaaaa-0000-0000-0000-000000000001","quantidade":1}],"tipo_entrega":"retirada","data":"2026-12-22"}""", "antecedencia_minima_48h")]
    [InlineData("""{"itens":[{"item_id":"aaaaaaaa-0000-0000-0000-000000000001","quantidade":1}],"tipo_entrega":"entrega","data":"2026-12-24"}""", "endereco_obrigatorio_para_entrega")]
    [InlineData("""{"tipo_entrega":"retirada","data":"2026-12-24"}""", "argumento_invalido")]
    public async Task CriarPedido_EntradaInvalida_EErroSemGravarProposta(string entrada, string codigo)
    {
        var (json, erro) = await Rodar("criar_pedido", entrada);
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be(codigo);
        _estado.PropostasJson.Should().Be("[]");
    }

    [Fact]
    public async Task CriarPedido_EntregaForaDaArea_EErroSemPreco()
    {
        _consultas.ValidarEnderecoAsync(Arg.Any<ValidarEnderecoInput>(), Arg.Any<CancellationToken>()).Returns(ForaDaArea());
        var (json, erro) = await Rodar("criar_pedido", Entrega(Itens(Lasanha, 1)));
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be("sem_cotacao");
        json.TryGetProperty("total", out _).Should().BeFalse();
        _estado.PropostasJson.Should().Be("[]");
    }

    [Fact]
    public async Task AlterarPedido_SobreProposta_RecalculaEGravaNovaProposta()
    {
        await Rodar("criar_pedido", Entrega(Itens(Lasanha, 1)));
        var (json, erro) = await Rodar("alterar_pedido", $$"""{"pedido_id":"proposta-1","itens":{{Itens(Lasanha, 3)}}}""");
        erro.Should().BeFalse();
        json.GetProperty("total").GetDecimal().Should().Be(315m);
        json.GetProperty("status").GetString().Should().Be("aguardando_aprovacao_da_dona");
        JsonDocument.Parse(_estado.PropostasJson).RootElement.GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task AlterarPedido_SobrePedidoEmAndamentoDaConversa_Aceita()
    {
        var pedidoId = Guid.NewGuid();
        _consultas.PedidoDaConversaAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(new PedidoDaConversaAssistente(
            pedidoId, "aguardando", 215m, 0m, 15m, Agora.UtcDateTime.AddDays(3), [new ItemDoPedidoAssistente(Lasanha, "Lasanha", 2m, 100m)]));
        var (json, erro) = await Rodar("alterar_pedido", $$"""{"pedido_id":"{{pedidoId}}","itens":{{Itens(Lasanha, 1)}}}""");
        erro.Should().BeFalse();
        json.GetProperty("total").GetDecimal().Should().Be(115m);
    }

    [Theory]
    [InlineData("alterar_pedido", """{"pedido_id":"proposta-9","itens":[{"item_id":"aaaaaaaa-0000-0000-0000-000000000001","quantidade":1}]}""")]
    [InlineData("cancelar_pedido", """{"pedido_id":"proposta-9","motivo":"desistiu"}""")]
    [InlineData("enviar_cobranca", """{"pedido_id":"proposta-9","forma":"pix"}""")]
    [InlineData("cancelar_pedido", """{"pedido_id":"11111111-1111-1111-1111-111111111111","motivo":"desistiu"}""")]
    public async Task PedidoDeOutraConversa_EhRecusado(string ferramenta, string entrada)
    {
        _consultas.PedidoDaConversaAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns((PedidoDaConversaAssistente?)null);
        var (json, erro) = await Rodar(ferramenta, entrada);
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be("pedido_nao_encontrado");
        _estado.PropostasJson.Should().Be("[]");
    }

    [Fact]
    public async Task PedidoEmAndamentoDeOutroId_EhRecusado()
    {
        _consultas.PedidoDaConversaAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(new PedidoDaConversaAssistente(
            Guid.NewGuid(), "aguardando", 100m, 0m, 0m, null, []));
        var (json, erro) = await Rodar("cancelar_pedido", $$"""{"pedido_id":"{{Guid.NewGuid()}}","motivo":"x"}""");
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be("pedido_nao_encontrado");
    }

    [Fact]
    public async Task CancelarPedido_PedidoPago_SoADonaCancela()
    {
        var pedidoId = Guid.NewGuid();
        _consultas.PedidoDaConversaAsync(Empresa, _conversa.Id, Arg.Any<CancellationToken>()).Returns(new PedidoDaConversaAssistente(
            pedidoId, "aguardando", 100m, 100m, 0m, null, []));
        var (json, erro) = await Rodar("cancelar_pedido", $$"""{"pedido_id":"{{pedidoId}}","motivo":"x"}""");
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be("pedido_pago_so_a_dona_cancela");
    }

    [Fact]
    public async Task CancelarPedido_Proposta_GravaPropostaDeCancelamento()
    {
        await Rodar("criar_pedido", Entrega(Itens(Lasanha, 1)));
        var (json, erro) = await Rodar("cancelar_pedido", """{"pedido_id":"proposta-1","motivo":"desistiu"}""");
        erro.Should().BeFalse();
        json.GetProperty("status").GetString().Should().Be("aguardando_aprovacao_da_dona");
        JsonDocument.Parse(_estado.PropostasJson).RootElement.EnumerateArray().Last().GetProperty("tipo").GetString().Should().Be("cancelar_pedido");
    }

    [Fact]
    public async Task EnviarCobranca_SoPixOuLinkCartao_EGravaProposta()
    {
        await Rodar("criar_pedido", Entrega(Itens(Lasanha, 1)));
        var (boleto, erroBoleto) = await Rodar("enviar_cobranca", """{"pedido_id":"proposta-1","forma":"boleto"}""");
        erroBoleto.Should().BeTrue();
        boleto.GetProperty("erro").GetString().Should().Be("forma_de_pagamento_invalida");

        var (json, erro) = await Rodar("enviar_cobranca", """{"pedido_id":"proposta-1","forma":"pix"}""");
        erro.Should().BeFalse();
        json.GetProperty("total").GetDecimal().Should().Be(115m);
        json.GetProperty("status").GetString().Should().Be("aguardando_aprovacao_da_dona");
        JsonDocument.Parse(_estado.PropostasJson).RootElement.EnumerateArray().Last().GetProperty("forma_pagamento").GetString().Should().Be("pix");
    }

    [Fact]
    public async Task ConsultarPedido_UsaSoOClienteDaConversa_IgnoraIdDoModelo()
    {
        var intruso = Guid.NewGuid();
        _consultas.UltimosPedidosAsync(Empresa, ClienteDaConversa, Arg.Any<CancellationToken>()).Returns(
            [new PedidoRecenteAssistente(Guid.NewGuid(), "entregue", 80m, Agora.UtcDateTime.AddDays(-9), null, 2)]);
        await Rodar("criar_pedido", Entrega(Itens(Lasanha, 1)));

        var (json, erro) = await Rodar("consultar_pedido", $$"""{"cliente_id":"{{intruso}}","telefone":"5511000000000","empresa_id":"{{intruso}}"}""");

        erro.Should().BeFalse();
        await _consultas.Received(1).UltimosPedidosAsync(Empresa, ClienteDaConversa, Arg.Any<CancellationToken>());
        await _consultas.DidNotReceive().UltimosPedidosAsync(Arg.Any<Guid>(), intruso, Arg.Any<CancellationToken>());
        await _consultas.DidNotReceive().PedidoDaConversaAsync(intruso, Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        json.GetProperty("pedidos").GetArrayLength().Should().Be(1);
        json.GetProperty("propostas_em_aberto").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task ConsultarPedido_ConversaSemCliente_NaoListaHistorico()
    {
        var semCliente = Conversa.Abrir(Empresa, "5511888880000", Agora.UtcDateTime);
        var sut = new FerramentasAssistenteSombra(_consultas, _escalador, new ContextoFerramentasAssistente(
            Empresa, semCliente, EstadoAssistenteConversa.Criar(Empresa, semCliente.Id, Agora.UtcDateTime), [], Agora,
            new TimeOnly(8, 0), new TimeOnly(19, 0), 5));
        var r = await sut.ExecutarAsync("consultar_pedido", JsonDocument.Parse("{}").RootElement, CancellationToken.None);
        r.Erro.Should().BeFalse();
        await _consultas.DidNotReceive().UltimosPedidosAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChamarHumano_DentroDoHorario_EscalaEDevolveOSla()
    {
        var (json, erro) = await Rodar("chamar_humano", """{"motivo":"reclamacao","resumo":"cliente bravo"}""");
        erro.Should().BeFalse();
        json.GetProperty("registrado").GetBoolean().Should().BeTrue();
        json.GetProperty("retorno_previsto").GetString().Should().Contain("5 minutos");
        await _escalador.Received(1).EscalarAsync(Empresa, _conversa, Arg.Is<string>(m => m.Contains("reclamacao")), Agora.UtcDateTime, Arg.Any<CancellationToken>());
        _estado.HumanoChamadoEm.Should().Be(Agora.UtcDateTime);
    }

    [Fact]
    public async Task ChamarHumano_EmConversaAssumida_NaoEscalaEAvisaQueAEquipeJaAtende()
    {
        var pessoa = Guid.NewGuid();
        _conversa.Assumir(Agora.UtcDateTime, pessoa);

        var (json, erro) = await Rodar("chamar_humano", """{"motivo":"reclamacao","resumo":"cliente bravo"}""");

        erro.Should().BeFalse();
        json.GetProperty("registrado").GetBoolean().Should().BeFalse();
        json.GetProperty("equipe_ja_atendendo").GetBoolean().Should().BeTrue();
        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
        _conversa.AssumidaPorUsuarioId.Should().Be(pessoa);
        _estado.HumanoChamadoEm.Should().BeNull();
    }

    [Theory]
    [InlineData(20, "amanhã, a partir das 8h")]
    [InlineData(6, "hoje, a partir das 8h")]
    public async Task ChamarHumano_ForaDoHorario_DevolveQuandoAEquipeVolta(int hora, string esperado)
    {
        var fora = new DateTimeOffset(2026, 12, 21, hora, 0, 0, TimeSpan.FromHours(-3));
        var sut = new FerramentasAssistenteSombra(_consultas, _escalador, new ContextoFerramentasAssistente(
            Empresa, _conversa, _estado, [], fora, new TimeOnly(8, 0), new TimeOnly(19, 0), 5));
        var r = await sut.ExecutarAsync("chamar_humano", JsonDocument.Parse("""{"motivo":"x","resumo":"y"}""").RootElement, CancellationToken.None);
        JsonDocument.Parse(r.Json).RootElement.GetProperty("retorno_previsto").GetString().Should().Be(esperado);
    }

    [Fact]
    public async Task FicarEmSilencio_DevolveOk()
    {
        var (json, erro) = await Rodar("ficar_em_silencio", """{"motivo":"robo"}""");
        erro.Should().BeFalse();
        json.GetProperty("ok").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task FerramentaDesconhecida_EErroSemLancar()
    {
        var (json, erro) = await Rodar("apagar_tudo", "{}");
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be("ferramenta_desconhecida");
    }

    [Fact]
    public async Task EntradaMalformada_EErroSemLancar()
    {
        var r = await _sut.ExecutarAsync(FerramentasAssistente.CriarPedido, default, CancellationToken.None);
        r.Erro.Should().BeTrue();
        var r2 = await _sut.ExecutarAsync(FerramentasAssistente.VerificarEntrega, JsonDocument.Parse("[1]").RootElement, CancellationToken.None);
        r2.Erro.Should().BeTrue();
    }

    [Fact]
    public async Task ExcecaoDeUseCase_ViraErroFixoSemVazarMensagem()
    {
        _consultas.ValidarEnderecoAsync(Arg.Any<ValidarEnderecoInput>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("Host=10.0.0.1;Password=segredo"));
        var (json, erro) = await Rodar("verificar_entrega", """{"endereco":"Rua X 1, 01310-100"}""");
        erro.Should().BeTrue();
        json.GetProperty("erro").GetString().Should().Be("falha_tecnica");
        json.ToString().Should().NotContain("segredo");
    }

    [Fact]
    public void Fabrica_DevolveExecutorDoContexto()
    {
        var fabrica = new FabricaFerramentasAssistenteSombra(_consultas, _escalador);
        fabrica.ParaConversa(new ContextoFerramentasAssistente(Empresa, _conversa, _estado, [], Agora,
            new TimeOnly(8, 0), new TimeOnly(19, 0), 5)).Should().BeAssignableTo<IExecutorFerramentasAssistente>();
    }

    [Fact]
    public void CardapioParaPrompt_ItemSemPorcaoUsaGuid_ComPorcoesUmaLinhaPorPorcao()
    {
        var simples = new CardapioItemPublicoDto(Guid.NewGuid(), "Bolo", null, 4500, null, null, null, 0, true, null, "por kg", "paraServir", null);
        var comPorcao = simples with { Id = Guid.NewGuid(), Nome = "Molho", PrecoCentavos = 0, PesoExibicao = null };
        var p1 = new PorcaoDaComanda(Guid.NewGuid(), "500g", 20.5m, "500g", true, true);
        var p2 = new PorcaoDaComanda(Guid.NewGuid(), "1kg", 38m, "1kg", false, false);

        var linhas = CardapioParaPrompt.De(new CardapioDaComandaResult(
            [simples, comPorcao], "t", "slug",
            new Dictionary<Guid, IReadOnlyList<PorcaoDaComanda>> { [comPorcao.Id] = [p1, p2] }));

        linhas.Should().HaveCount(3);
        linhas[0].Id.Should().Be(simples.Id.ToString());
        linhas[0].Preco.Should().Be(45m);
        linhas[0].Unidade.Should().Be("kg");
        linhas[1].Id.Should().Be($"{comPorcao.Id}/{p1.Id}");
        linhas[1].Preco.Should().Be(20.5m);
        linhas[2].Disponivel.Should().BeFalse();
    }

    [Fact]
    public void ClassesDaPasta_NaoDependemDeCanalNemDeUseCaseQueEscreve()
    {
        var proibidos = new[]
        {
            "ICanalMensageria", "EnviarMensagemConsoleUseCase", "CriarPedidoAtendimentoUseCase", "GerarPedidoConversaUseCase",
            "GerarCobrancaPedidoUseCase", "CancelarPedidoUseCase", "AvisoCobrancaConversa", "CobrancaPixConversa"
        };
        var tipos = typeof(FerramentasAssistenteSombra).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(FerramentasAssistenteSombra).Namespace);

        var parametros = tipos.SelectMany(t => t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            .SelectMany(c => c.GetParameters()).Select(p => p.ParameterType.Name).ToList();

        parametros.Should().NotBeEmpty();
        parametros.Should().NotIntersectWith(proibidos);
    }
}
