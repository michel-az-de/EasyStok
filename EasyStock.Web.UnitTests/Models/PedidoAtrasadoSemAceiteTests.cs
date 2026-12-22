using EasyStock.Web.Models.Api;
using FluentAssertions;

namespace EasyStock.Web.UnitTests.Models;

/// <summary>#3962: o "atrasado" do Web segue a RegraDeAtraso: pedido de canal sem aceite não atrasa.</summary>
public class PedidoAtrasadoSemAceiteTests
{
    private static readonly DateTime Vencido = DateTime.UtcNow.AddHours(-2);

    [Theory]
    [InlineData("aguardando_aceite_canal", false)]
    [InlineData("aguardando_pagamento", true)]
    [InlineData("aguardando", true)]
    public void Pedido_com_hora_vencida(string status, bool atrasado) =>
        new Pedido { Id = "p", Status = status, AgendadoParaEm = Vencido }.IsAtrasado.Should().Be(atrasado);

    [Theory]
    [InlineData("aguardando_aceite_canal", false)]
    [InlineData("aguardando_pagamento", true)]
    public void Resumo_do_mobile_com_hora_vencida(string status, bool atrasado) =>
        new MobilePedidoSummary { Id = "p", ClientSnapshotName = "c", Status = status, ScheduledDeliveryAt = Vencido }
            .IsAtrasado.Should().Be(atrasado);
}
