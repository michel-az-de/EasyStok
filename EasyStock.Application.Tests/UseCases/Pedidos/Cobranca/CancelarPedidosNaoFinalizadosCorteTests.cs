using EasyStock.Application.UseCases.Pedidos.Cobranca;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

public class CancelarPedidosNaoFinalizadosCorteTests
{
    [Theory]
    [InlineData(2026, 12, 22, 7, 0)]   // 4h em Brasília: o dia começou às 3h UTC
    [InlineData(2026, 12, 22, 3, 0)]   // meia-noite em Brasília: o corte é o próprio instante
    [InlineData(2026, 12, 22, 2, 59)]  // 23h59 de ontem: o corte é o início de ontem
    public void Corte_e_o_inicio_do_dia_em_Brasilia(int ano, int mes, int dia, int hora, int minuto)
    {
        var agora = new DateTime(ano, mes, dia, hora, minuto, 0, DateTimeKind.Utc);
        var esperado = hora >= 3 ? new DateTime(ano, mes, dia, 3, 0, 0, DateTimeKind.Utc) : new DateTime(ano, mes, dia, 3, 0, 0, DateTimeKind.Utc).AddDays(-1);

        CancelarPedidosNaoFinalizadosUseCase.CorteUtc(agora).Should().Be(esperado);
    }
}
