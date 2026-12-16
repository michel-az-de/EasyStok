using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Pedidos;

/// <summary>#3776 (dinheiro-1): conta a receber do pedido com parcela parcialmente paga nao derruba o cancelamento do pedido.</summary>
public class CancelarPedidoComContaParcialTests
{
    [Fact]
    public async Task Conta_com_parcela_parcialmente_paga_fica_para_estorno_e_nao_lanca()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId, null, Guid.NewGuid(), "web");
        var conta = ContaReceber.Criar(empresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(5));
        conta.Emitir();
        parcela.RegistrarPagamento(
            PagamentoParcela.CriarConfirmado(empresaId, TipoLadoFinanceiro.Receber, 30m, "pix", DateTime.UtcNow), DateTime.UtcNow);
        parcela.Status.Should().Be(StatusParcela.ParcialmentePaga);
        var repo = Substitute.For<IContaReceberRepository>();
        repo.GetByOrigemAsync(empresaId, OrigemContaFinanceira.Pedido, pedido.Id).Returns(conta);
        var efeitos = new EfeitosCancelamentoPedido(repo, Substitute.For<IVagaOcupadaRepository>(),
            NullLogger<EfeitosCancelamentoPedido>.Instance);

        var cancelada = await efeitos.AplicarAsync(pedido, "cliente desistiu", null);

        cancelada.ContaCancelada.Should().BeFalse();
        conta.Status.Should().NotBe(StatusContaFinanceira.Cancelada);
        await repo.DidNotReceive().UpdateAsync(Arg.Any<ContaReceber>());
    }

    [Fact]
    public async Task Conta_com_uma_parcela_quitada_e_outra_aberta_cancela_como_antes()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId, null, Guid.NewGuid(), "web");
        var conta = ContaReceber.Criar(empresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        var quitada = conta.AdicionarParcela(1, 50m, DateTime.UtcNow.AddDays(1));
        var aberta = conta.AdicionarParcela(2, 50m, DateTime.UtcNow.AddDays(5));
        conta.Emitir();
        quitada.RegistrarPagamento(
            PagamentoParcela.CriarConfirmado(empresaId, TipoLadoFinanceiro.Receber, 50m, "pix", DateTime.UtcNow), DateTime.UtcNow);
        quitada.Status.Should().Be(StatusParcela.Paga);
        var repo = Substitute.For<IContaReceberRepository>();
        repo.GetByOrigemAsync(empresaId, OrigemContaFinanceira.Pedido, pedido.Id).Returns(conta);
        var efeitos = new EfeitosCancelamentoPedido(repo, Substitute.For<IVagaOcupadaRepository>(),
            NullLogger<EfeitosCancelamentoPedido>.Instance);

        var cancelada = await efeitos.AplicarAsync(pedido, "cliente desistiu", null);

        cancelada.ContaCancelada.Should().BeTrue();
        cancelada.Aviso.Should().Contain(50m.ToString("C", Cultura.PtBr));
        aberta.Status.Should().Be(StatusParcela.Cancelada);
        conta.Status.Should().Be(StatusContaFinanceira.Cancelada);
        await repo.Received(1).UpdateAsync(conta);
    }
}
