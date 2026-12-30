using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;
using NSubstitute;

namespace EasyStock.Api.UnitTests;

/// <summary>#4142: o <see cref="SaldoFinanceiroPedido"/> real, sem estorno, cupom nem baixa da conta.</summary>
internal static class SaldoDeTeste
{
    public static SaldoFinanceiroPedido SemEstorno(IPedidoRepository? pedidos = null,
        ICreditoClienteComandaRepository? creditos = null, IContaReceberRepository? contas = null)
    {
        var online = Substitute.For<IEstornoOnlineRepository>();
        online.ListarAsync(default, default, default).ReturnsForAnyArgs([]);
        online.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
        return new SaldoFinanceiroPedido(pedidos ?? Substitute.For<IPedidoRepository>(), online,
            creditos ?? Substitute.For<ICreditoClienteComandaRepository>(), contas ?? Substitute.For<IContaReceberRepository>());
    }
}
