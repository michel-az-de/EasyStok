using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// F1.6 (#3862): o pagamento do iFood é registrado e devolvido pelo provedor. "Desfazer pagamento" do atendimento
/// não o apaga: o pedido voltaria a dever o total e a entrega lançaria dinheiro na gaveta que o iFood já pagou no app.
/// </summary>
public class DesfazerPagamentoIfoodTests
{
    private static PedidoPagamento Ifood(CobrancaPedidoFixture f, string metodo = "ifood") => new()
    {
        Id = Guid.NewGuid(), PedidoId = f.Pedido.Id, Metodo = metodo, Valor = 40m, Referencia = "ifood-1",
        PagoEm = CobrancaPedidoFixture.Agora.AddMinutes(-1)
    };

    [Fact]
    public async Task Sem_pagamentoId_e_so_ifood_recusa_e_mantem_o_pagamento()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.Pedido.Pagamentos.Add(Ifood(f));

        await FluentActions.Invoking(() => f.Desfazer().ExecuteAsync(new(f.EmpresaId, f.Pedido.Id, "Engano")))
            .Should().ThrowAsync<CobrancaPedidoConflitoException>().Where(e => e.Codigo == "pagamento_ifood");

        f.Pedido.Pagamentos.Should().ContainSingle();
        await f.Uow.DidNotReceive().CommitAsync();
    }

    [Theory]
    [InlineData("ifood")]
    [InlineData(" iFood ")]
    public async Task Com_pagamentoId_de_ifood_recusa(string metodo)
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        var ifood = Ifood(f, metodo);
        f.Pedido.Pagamentos.Add(ifood);

        await FluentActions.Invoking(() => f.Desfazer().ExecuteAsync(new(f.EmpresaId, f.Pedido.Id, "Engano", PagamentoId: ifood.Id)))
            .Should().ThrowAsync<CobrancaPedidoConflitoException>().Where(e => e.Codigo == "pagamento_ifood");

        f.Pedido.Pagamentos.Should().ContainSingle();
        await f.Uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Sem_pagamentoId_com_ifood_mais_recente_desfaz_o_manual_mais_antigo()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.AdicionarPagamento(referencia: null);
        var manual = f.Pedido.Pagamentos.Single();
        var ifood = Ifood(f);
        f.Pedido.Pagamentos.Add(ifood);

        await f.Desfazer().ExecuteAsync(new(f.EmpresaId, f.Pedido.Id, "Engano"));

        f.Pedido.Pagamentos.Should().ContainSingle().Which.Id.Should().Be(ifood.Id);
        f.Pedido.Pagamentos.Should().NotContain(p => p.Id == manual.Id);
    }
}
