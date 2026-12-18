using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #3862 (F1.6): o teto do estorno online é a mesma conta do manual, do cancelamento e da ficha: o que o iFood
/// recebeu não sai da loja, então o cupom não pode ser devolvido por cima do que a loja recebeu.
/// </summary>
public class EstornosOnlineComIfoodTests
{
    [Fact]
    public async Task Com_ifood_e_cupom_a_loja_so_devolve_o_que_ainda_e_dela()
    {
        // iFood 60 + Mercado Pago 40, e R$ 30 viraram cupom: o iFood devolve os 60 e a loja só tem R$ 10 a devolver.
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Cancelado);
        f.Pedido.Pagamentos.Clear();
        f.AdicionarPagamento("IFOOD-1", 60m, metodo: "ifood");
        f.AdicionarPagamento("MP-1", 40m, metodo: "pix");
        var mp = f.Pedido.Pagamentos.Single(p => p.Metodo == "pix");
        f.Creditos.TotaisDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns((30m, 0m));
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<PedidoEstornoManual>());
        f.Estornos.RecebimentosAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<RecebimentoOnline> { new(mp.Id, Guid.NewGuid(), "MP-EXT-1", 40m, "pix", f.Relogio.Agora, null, false) });
        f.Estornos.ListarAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(new List<PedidoEstornoOnline>());
        f.Uow.SetupExecuteInTransactionSemRetry<PedidoEstornoOnline>();
        var servico = new EstornosOnlineService(f.PedidoRepo, f.Estornos, f.CobrancaRepo, f.MpClient, f.CaixaRepo, f.Uow,
            f.Tenant, f.Relogio, f.Saldos());
        SolicitarEstornoOnlineInput Devolver(decimal valor) => new(f.EmpresaId, f.Pedido.Id, Guid.NewGuid(), mp.Id, valor,
            "Desistência", Guid.NewGuid(), "Dona", NivelAcesso.Admin);

        (await FluentActions.Invoking(() => servico.ReservarAsync(Devolver(40m))).Should().ThrowAsync<CobrancaPedidoConflitoException>())
            .Which.Codigo.Should().Be("valor_ja_destinado");
        (await servico.ReservarAsync(Devolver(10m))).Valor.Should().Be(10m);
    }
}
