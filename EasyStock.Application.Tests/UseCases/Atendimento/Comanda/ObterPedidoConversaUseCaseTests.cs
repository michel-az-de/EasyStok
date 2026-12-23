using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Comanda;

/// <summary>F03: o console acompanha pelo polling o pedido e o pagamento da conversa.</summary>
public class ObterPedidoConversaUseCaseTests
{
    private static readonly DateTime Agora = new(2026, 9, 30, 15, 0, 0, DateTimeKind.Utc);

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly IPedidoRepository _pedidos = Substitute.For<IPedidoRepository>();
    private readonly ICobrancaPedidoRepository _cobrancas = Substitute.For<ICobrancaPedidoRepository>();
    private readonly ObterPedidoConversaUseCase _useCase;

    public ObterPedidoConversaUseCaseTests()
    {
        _useCase = new ObterPedidoConversaUseCase(_conversas, _pedidos, _cobrancas,
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.Storefront.IVagaOcupadaRepository>());
    }

    private Conversa NovaConversa()
    {
        var conversa = Conversa.Abrir(_empresaId, "5511999998888", Agora, "Maria");
        _conversas.ObterPorIdAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        return conversa;
    }

    private Pedido NovoPedido(Conversa conversa, string status = StatusPedidoMapper.AguardandoPagamento)
    {
        var cardapioItemId = Guid.NewGuid();
        var pedido = new Pedido
        {
            Id = Guid.NewGuid(), EmpresaId = _empresaId, Status = status, Total = Dinheiro.FromDecimal(33m), CriadoEm = Agora,
        };
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, CardapioItemId = cardapioItemId,
            Nome = "Lasanha", Quantidade = 1, PrecoUnitario = 25m, Subtotal = 25m, Observacao = "sem cebola" });
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id,
            Nome = "Entrega — Centro", Quantidade = 1, PrecoUnitario = 8m, Subtotal = 8m });
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        _pedidos.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        return pedido;
    }

    [Theory]
    [InlineData("Dona R4")]
    [InlineData(null)]
    public async Task PagamentoPreservaAutorRegistradoSemInventarAutorParaLegado(string? autor)
    {
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa, StatusPedidoMapper.Aguardando);
        var pagamento = new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix",
            Valor = 10m, PagoEm = Agora, RegistradoPorNome = autor };
        pedido.Pagamentos.Add(pagamento);

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        var recebido = resultado!.Pagamentos.Should().ContainSingle().Subject;
        recebido.Id.Should().Be(pagamento.Id);
        recebido.Valor.Should().Be(10m);
        recebido.Metodo.Should().Be("pix");
        recebido.PagoEm.Should().Be(Agora);
        recebido.RegistradoPorNome.Should().Be(autor);
    }

    [Fact]
    public async Task PedidoQueRequerAprovacao_AvisaOConsoleAntesDaBaixa()
    {
        // #1474: a baixa manual com link pendente troca a forma e registra o pagamento; com pedido
        // que requer aprovação o registro falha depois da troca. O console precisa saber antes.
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa);
        pedido.MarcarRequerAprovacao("fora da área");

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        resultado!.RequerAprovacao.Should().BeTrue();
    }

    [Fact]
    public async Task PedidoComDescontoDePrimeiroPedido_DevolveODescontoParaOConsole()
    {
        // #3545: 10% sobre 25,00 de pratos = 2,50.
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa);
        pedido.AplicarDescontoPrimeiroPedido(25m, 10m, "chave");

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        resultado!.Desconto.Should().Be(2.5m);
    }

    [Fact]
    public async Task PedidoSemDesconto_DevolveDescontoZero()
    {
        var conversa = NovaConversa();
        NovoPedido(conversa);

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        resultado!.Desconto.Should().Be(0m);
    }

    // #2002 comanda-12: a alteração da comanda troca só os pratos do cardápio. O que o pedido tem além deles (frete e a linha
    // que a casa lançou à mão pelo PWA) fica no total, então entra na conta do total proposto e na do aceite, a mesma.
    [Fact]
    public async Task ForaDoCardapio_SomaOFreteEALinhaLancadaPelaCasa_EAFichaSeparaSoOFrete()
    {
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa);
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, ProdutoId = Guid.NewGuid(),
            Nome = "Embalagem térmica", Quantidade = 1, PrecoUnitario = 4m, Subtotal = 4m });

        pedido.ValorForaDoCardapio.Should().Be(12m, "frete 8 + linha da casa 4");
        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);
        resultado!.Frete.Should().Be(8m, "a tela separa só o frete; a linha da casa aparece entre os itens");
        resultado.Itens.Should().Contain(i => i.Nome == "Embalagem térmica");
    }

    [Fact]
    public async Task LinhaAvulsaDaCasaSemProduto_EItemNaFicha_NaoEFrete()
    {
        // #2018: antes, a linha sem produto e sem cardapio que nao era frete ("Taxa extra") entrava na conta do frete da tela.
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa);
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id,
            Nome = "Taxa extra", Quantidade = 1, PrecoUnitario = 3m, Subtotal = 3m });

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        resultado!.Frete.Should().Be(8m);
        resultado.Itens.Should().Contain(i => i.Nome == "Taxa extra").And.NotContain(i => i.Nome.StartsWith("Entrega"));
        pedido.TotalComPratos(25m).Should().Be(36m, "frete 8 + avulsa 3 + pratos 25");
    }

    [Fact]
    public async Task SemPedido_DevolveNulo()
    {
        var conversa = NovaConversa();

        (await _useCase.ExecuteAsync(_empresaId, conversa.Id)).Should().BeNull();
    }

    [Fact]
    public async Task ConversaDeOutraEmpresa_NaoEncontrada()
    {
        var conversa = NovaConversa();
        NovoPedido(conversa);

        var act = () => _useCase.ExecuteAsync(Guid.NewGuid(), conversa.Id);

        await act.Should().ThrowAsync<ConversaNaoEncontradaException>();
    }

    [Fact]
    public async Task SeparaItensDoFreteETrazACobrancaMaisRecente()
    {
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa);
        var expirada = CobrancaPedido.CriarOnline(_empresaId, pedido.Id, 33m, "pref-1", "https://mp/1",
            Agora.AddMinutes(-40), 1, Agora.AddMinutes(-70), conversa.Id);
        expirada.Expirar(Agora.AddMinutes(-39));
        var atual = CobrancaPedido.CriarOnline(_empresaId, pedido.Id, 33m, "pref-2", "https://mp/2",
            Agora.AddMinutes(25), 2, Agora.AddMinutes(-5), conversa.Id);
        _cobrancas.ListarDoPedidoAsync(_empresaId, pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<CobrancaPedido> { expirada, atual });

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        resultado!.PedidoId.Should().Be(pedido.Id);
        resultado.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        resultado.Total.Should().Be(33m);
        resultado.Frete.Should().Be(8m);
        resultado.Itens.Should().ContainSingle().Which.Observacao.Should().Be("sem cebola");
        resultado.Cobranca!.LinkPagamento.Should().Be("https://mp/2");
        resultado.Cobranca.Status.Should().Be("Pendente");
        resultado.Cobranca.Tentativa.Should().Be(2);
    }

    /// <summary>#1724-7: o pagamento a menor registrado não é "a cobrança paga" do pedido; vale o link original.</summary>
    [Fact]
    public async Task PagamentoAMenorRegistrado_NaoViraACobrancaDoPedido()
    {
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa);
        var link = CobrancaPedido.CriarOnline(_empresaId, pedido.Id, 33m, "pref-1", "https://mp/1",
            Agora.AddMinutes(-1), 1, Agora.AddMinutes(-40), conversa.Id);
        var aMenor = CobrancaPedido.RegistrarPagamentoAMenor(link, "pay-menor", 20m, "pix", Agora.AddMinutes(-20), "valor_menor");
        link.Expirar(Agora);
        _cobrancas.ListarDoPedidoAsync(_empresaId, pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<CobrancaPedido> { link, aMenor });

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        resultado!.Cobranca!.LinkPagamento.Should().Be("https://mp/1");
        resultado.Cobranca.Status.Should().Be("Expirada");
    }

    [Fact]
    public async Task CobrancaPagaVenceAsOutras()
    {
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa, StatusPedidoMapper.Aguardando);
        var paga = CobrancaPedido.CriarOnline(_empresaId, pedido.Id, 33m, "pref-1", "https://mp/1",
            Agora.AddMinutes(20), 1, Agora.AddMinutes(-10), conversa.Id);
        paga.MarcarPaga("pay-1", 33m, "pix", Agora.AddMinutes(-2));
        var cancelada = CobrancaPedido.CriarOnline(_empresaId, pedido.Id, 33m, "pref-2", "https://mp/2",
            Agora.AddMinutes(25), 1, Agora.AddMinutes(-1), conversa.Id);
        cancelada.Cancelar("teste", Agora);
        _cobrancas.ListarDoPedidoAsync(_empresaId, pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<CobrancaPedido> { paga, cancelada });

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        resultado!.Cobranca!.Status.Should().Be("Paga");
        resultado.Cobranca.ValorPago.Should().Be(33m);
        resultado.Cobranca.MetodoPagamento.Should().Be("pix");
    }

    // #3611: o console lê do servidor o que falta receber e se cancelar exige a gerência, em vez de refazer a conta.
    private ObterPedidoConversaUseCase ComSaldo(ICreditoClienteComandaRepository creditos)
    {
        var estornos = Substitute.For<IEstornoOnlineRepository>();
        estornos.ListarAsync(default, default, default).ReturnsForAnyArgs([]);
        estornos.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
        _pedidos.ListarEstornosManuaisAsync(default, default, default).ReturnsForAnyArgs([]);
        return new ObterPedidoConversaUseCase(_conversas, _pedidos, _cobrancas,
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.Storefront.IVagaOcupadaRepository>(),
            new EasyStock.Application.Services.Pedidos.SaldoFinanceiroPedido(_pedidos, estornos, creditos, Substitute.For<IContaReceberRepository>()));
    }

    [Fact]
    public async Task PagoSoComCupom_ExigeGerenciaEDevolveOQueFalta()
    {
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa, StatusPedidoMapper.Aguardando);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(_empresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns((0m, 13m));

        var resultado = await ComSaldo(creditos).ExecuteAsync(_empresaId, conversa.Id);

        resultado!.ExigeGerenciaParaCancelar.Should().BeTrue("o cupom aplicado conta como pagamento no cancelamento");
        resultado.AReceber.Should().Be(20m, "33 menos os 13 do cupom");
    }

    [Fact]
    public async Task SemNadaRecebido_NaoExigeGerencia()
    {
        var conversa = NovaConversa();
        NovoPedido(conversa);

        var resultado = await ComSaldo(Substitute.For<ICreditoClienteComandaRepository>()).ExecuteAsync(_empresaId, conversa.Id);

        resultado!.ExigeGerenciaParaCancelar.Should().BeFalse();
        resultado.AReceber.Should().Be(33m);
    }

    [Fact]
    public async Task QuitadoDoHistorico_NaoTemNadaAReceber()
    {
        var conversa = NovaConversa();
        var pedido = NovoPedido(conversa, StatusPedidoMapper.Entregue);
        pedido.MarcarQuitadoHistorico(Agora);

        var resultado = await ComSaldo(Substitute.For<ICreditoClienteComandaRepository>()).ExecuteAsync(_empresaId, conversa.Id);

        resultado!.AReceber.Should().Be(0m);
    }

    [Fact]
    public async Task SemSaldoFinanceiro_DeixaOsCamposNulosParaOConsoleUsarAContaDele()
    {
        var conversa = NovaConversa();
        NovoPedido(conversa);

        var resultado = await _useCase.ExecuteAsync(_empresaId, conversa.Id);

        resultado!.AReceber.Should().BeNull();
        resultado.ExigeGerenciaParaCancelar.Should().BeNull();
    }
}
