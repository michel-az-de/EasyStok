using EasyStock.Application.Services.Atendimento.Assistente;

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
}
