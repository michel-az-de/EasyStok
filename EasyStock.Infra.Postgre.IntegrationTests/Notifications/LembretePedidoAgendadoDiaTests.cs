using EasyStock.Infra.Postgre.Notifications.Agendamento;

namespace EasyStock.Infra.Postgre.IntegrationTests.Notifications;

public class LembretePedidoAgendadoDiaTests
{
    // Entrega amanhã (13/12) às 19h de Brasília = 22h UTC.
    private static readonly DateTime Entrega = new(2026, 12, 13, 22, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NaVesperaAs20hDeBrasiliaAindaNaoEODia() =>
        Assert.False(LembretesPedidoAgendadoTick.ChegouODiaDaEntrega(new DateTime(2026, 12, 12, 23, 0, 0, DateTimeKind.Utc), Entrega));

    [Fact]
    public void AMeiaNoiteDeBrasiliaDoDiaDaEntregaJaEODia() =>
        Assert.True(LembretesPedidoAgendadoTick.ChegouODiaDaEntrega(new DateTime(2026, 12, 13, 3, 0, 0, DateTimeKind.Utc), Entrega));
}
