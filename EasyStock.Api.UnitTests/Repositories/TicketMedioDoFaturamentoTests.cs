using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Api.UnitTests.Repositories;

public class TicketMedioDoFaturamentoTests
{
    [Fact]
    public void Meio_centavo_no_ticket_medio_sobe_como_no_resumo_de_pedidos()
    {
        IReadOnlyList<FaturamentoLoja> faturamento = [new(null, PedidosEntregues: 2, VendasAvulsas: 0, Valor: 100.01m)];

        faturamento.TicketMedio().Should().Be(50.01m);
    }
}
