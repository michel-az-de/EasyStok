using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Atendimento;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Pedidos;

/// <summary>#3802: o cupom devolvido ao cancelar tem teto no que o pedido alocou, sem a baixa da conta a receber.</summary>
public class CupomDoCancelamentoComBaixaDaContaTests
{
    [Fact]
    public async Task Baixa_de_40_na_conta_nao_sobe_o_cupom_devolvido_ao_cancelar()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId, null, Guid.NewGuid(), "web");
        pedido.ClienteId = Guid.NewGuid();
        // Cupom de 100 aplicado, 40 já devolvidos fora do pedido: ele alocou 60. Os 40 da conta (Alocado = 100) não são dele.
        var saldos = SaldoComBaixaDaConta.Montar(baixaDaConta: 40m, cupomAplicado: 100m, devolvidoManual: 40m);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.ObterPorOperacaoAsync(default, default, default).ReturnsForAnyArgs((CreditoClienteComanda?)null);
        var efeitos = new EfeitosCancelamentoPedido(Substitute.For<IContaReceberRepository>(), Substitute.For<IVagaOcupadaRepository>(),
            NullLogger<EfeitosCancelamentoPedido>.Instance, saldos, creditos);

        pedido.Cancelar();
        await efeitos.AplicarAsync(pedido, "cliente desistiu", null);

        await creditos.Received(1).AddAsync(Arg.Is<CreditoClienteComanda>(c => c.Valor == 60m), Arg.Any<CancellationToken>());
    }
}
