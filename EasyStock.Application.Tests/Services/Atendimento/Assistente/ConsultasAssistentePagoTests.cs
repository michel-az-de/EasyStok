using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento.Assistente;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Tests.Services.Atendimento.Assistente;

/// <summary>#3802: a assistente só diz "pago" pelo que cobre o pedido, e a baixa da conta a receber dele também cobre.</summary>
public class ConsultasAssistentePagoTests
{
    [Theory]
    [InlineData(100, 0, 60, 40)]    // 40 baixados na conta, nada no pedido: pago 40
    [InlineData(100, 30, 30, 70)]   // 30 no pedido + 40 na conta: faltam 30
    [InlineData(100, 100, 0, 100)]  // quitado pelo pedido
    [InlineData(100, 130, 0, 130)]  // o excedente deliberado segue valendo
    [InlineData(100, 0, 100, 0)]    // nada recebido
    public void Pago_efetivo_considera_a_baixa_da_conta(decimal total, decimal totalPago, decimal aReceber, decimal esperado) =>
        ConsultasAssistente.PagoEfetivo(total, totalPago, aReceber).Should().Be(esperado);

    [Fact]
    public void Sem_o_saldo_financeiro_vale_o_total_pago() =>
        ConsultasAssistente.PagoEfetivo(100m, 30m, null).Should().Be(30m);

    [Fact]
    public async Task Pedido_da_conversa_quitado_pela_conta_nao_sai_sem_pagamento()
    {
        var resultado = await LerPedidoAsync(NovoPedido(), recebidoDaConta: 100m);

        resultado.TotalPago.Should().Be(100m, "100 baixados na conta quitam o pedido sem pagamento: não é 'sem pagamento'");
    }

    [Fact]
    public async Task Item_lancado_a_mao_sai_fora_do_cardapio_e_a_linha_de_frete_nao_e_item()
    {
        var pedido = NovoPedido();
        var cardapioItemId = Guid.NewGuid();
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), Nome = "Lasanha", CardapioItemId = cardapioItemId, Quantidade = 1, PrecoUnitario = 45m, Subtotal = 45m });
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), Nome = "Lançado à mão", Quantidade = 1, PrecoUnitario = 45m, Subtotal = 45m });
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), Nome = PedidoItem.PrefixoDoFrete + "Centro", Quantidade = 1, PrecoUnitario = 10m, Subtotal = 10m });

        var resultado = await LerPedidoAsync(pedido, recebidoDaConta: 0m);

        resultado.Itens.Should().ContainSingle().Which.ItemId.Should().Be(cardapioItemId.ToString());
        resultado.ForaDoCardapio.Should().ContainSingle().Which.Nome.Should().Be("Lançado à mão");
    }

    private static Pedido NovoPedido() =>
        new() { Id = Guid.NewGuid(), EmpresaId = Guid.NewGuid(), Status = "entregue", Total = Dinheiro.FromDecimal(100m), CriadoEm = DateTime.UtcNow };

    private static async Task<PedidoDaConversaAssistente> LerPedidoAsync(Pedido pedido, decimal recebidoDaConta)
    {
        var empresaId = pedido.EmpresaId;
        var conversa = Conversa.Abrir(empresaId, "5511999998888", DateTime.UtcNow, "Maria");
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var conversas = Substitute.For<IConversaRepository>();
        conversas.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        pedidos.ListarEstornosManuaisAsync(empresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns([]);
        var estornos = Substitute.For<IEstornoOnlineRepository>();
        estornos.ListarAsync(empresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns([]);
        estornos.RecebimentosAsync(empresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns([]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(empresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns((0m, 0m));
        var contas = Substitute.For<IContaReceberRepository>();
        contas.RecebidoDaContaDoPedidoAsync(empresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns(recebidoDaConta);
        var obter = new ObterPedidoConversaUseCase(conversas, pedidos, Substitute.For<ICobrancaPedidoRepository>(),
            Substitute.For<IVagaOcupadaRepository>(), new SaldoFinanceiroPedido(pedidos, estornos, creditos, contas));
        var sut = new ConsultasAssistente(null!, obter, null!, null!);

        return (await sut.PedidoDaConversaAsync(empresaId, conversa.Id, CancellationToken.None))!;
    }
}
