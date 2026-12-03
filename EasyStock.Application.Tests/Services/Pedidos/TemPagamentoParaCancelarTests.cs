using EasyStock.Application.Services.Pedidos;

namespace EasyStock.Application.Tests.Services.Pedidos;

/// <summary>
/// #3611: "tem pagamento" decide se cancelar ou recusar exige a gerência. Uma regra só, a do cancelamento:
/// total pago, cobrança paga ou saldo alocado (o cupom aplicado entra no alocado; o cupom devolvido como crédito sai).
/// </summary>
public class TemPagamentoParaCancelarTests
{
    [Theory]
    [InlineData(0, false, null, false)]   // nada recebido
    [InlineData(0, false, 0.0, false)]      // saldo zerado
    [InlineData(10, false, null, true)]   // pagamento registrado
    [InlineData(0, true, null, true)]     // cobrança paga ainda sem o pagamento lançado
    [InlineData(0, false, 15.0, true)]      // pago só com cupom: o alocado tem o cupom
    [InlineData(0, false, -5.0, false)]     // cupom usado e devolvido como crédito
    public void SegueARegraDoCancelamento(decimal totalPago, bool cobrancaPaga, double? alocado, bool esperado) =>
        EfeitosCancelamentoPedido.TemPagamento(totalPago, cobrancaPaga, (decimal?)alocado).Should().Be(esperado);
}
