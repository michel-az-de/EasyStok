using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;

namespace EasyStock.Application.Tests.Services.Pedidos;

/// <summary>#3802: o <see cref="SaldoFinanceiroPedido"/> real, com a baixa da conta, o cupom aplicado e a devolução manual na medida.</summary>
internal static class SaldoComBaixaDaConta
{
    public static SaldoFinanceiroPedido Montar(decimal baixaDaConta, decimal cupomAplicado = 0m, decimal devolvidoManual = 0m)
    {
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListarEstornosManuaisAsync(default, default, default).ReturnsForAnyArgs(devolvidoManual > 0m
            ? [new PedidoEstornoManual { Id = Guid.NewGuid(), Valor = devolvidoManual }]
            : []);
        var online = Substitute.For<IEstornoOnlineRepository>();
        online.ListarAsync(default, default, default).ReturnsForAnyArgs([]);
        online.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(default, default, default).ReturnsForAnyArgs((0m, cupomAplicado));
        var contas = Substitute.For<IContaReceberRepository>();
        contas.RecebidoDaContaDoPedidoAsync(default, default, default).ReturnsForAnyArgs(baixaDaConta);
        return new SaldoFinanceiroPedido(pedidos, online, creditos, contas);
    }
}
