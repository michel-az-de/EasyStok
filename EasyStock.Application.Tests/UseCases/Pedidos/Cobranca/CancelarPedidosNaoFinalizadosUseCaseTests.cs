using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>#4072: a rotina das 4h só cancela quando o provedor confirma que não há pagamento.</summary>
public class CancelarPedidosNaoFinalizadosUseCaseTests
{
    private const string Conta = "conta-da-loja";

    private static CancelarPedidosNaoFinalizadosUseCase UseCase(CobrancaPedidoFixture f)
    {
        f.Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<EasyStock.Application.UseCases.Pedidos.PedidoResult?>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<EasyStock.Application.UseCases.Pedidos.PedidoResult?>>>()(ci.Arg<CancellationToken>()));
        var estoque = new PedidoEstoqueIntegrationService(Substitute.For<IItemEstoqueRepository>(), Substitute.For<IMovimentacaoEstoqueRepository>(),
            Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(),
            Options.Create(new PedidoEstoqueOptions()), NullLogger<PedidoEstoqueIntegrationService>.Instance);
        var cancelar = new CancelarPedidoUseCase(f.PedidoRepo, estoque,
            new EfeitosCancelamentoPedido(Substitute.For<IContaReceberRepository>(), f.VagaRepo, NullLogger<EfeitosCancelamentoPedido>.Instance, SaldoComBaixaDaConta.SemEstorno()), f.Uow,
            NullLogger<CancelarPedidoUseCase>.Instance, f.CobrancaRepo,
            Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(),
            Substitute.For<EasyStock.Application.Ports.Output.Atendimento.IOperacaoEventPublisher>(), SaldoComBaixaDaConta.SemEstorno());
        return new CancelarPedidosNaoFinalizadosUseCase(f.CobrancaRepo, cancelar, f.MpClient, f.Confirmar(), f.Relogio,
            NullLogger<CancelarPedidosNaoFinalizadosUseCase>.Instance);
    }

    [Theory]
    [InlineData("sem pagamento", true)]
    [InlineData("sem credencial", false)]
    [InlineData("aprovado sem conciliar", false)]
    [InlineData("confirmado", false)]
    [InlineData("ja saiu do aguardando", false)]
    public async Task Cancela_SoSemPagamentoEAindaAguardando(string caso, bool cancela)
    {
        var status = caso == "ja saiu do aguardando" ? StatusPedidoMapper.Preparando : StatusPedidoMapper.AguardandoPagamento;
        var f = new CobrancaPedidoFixture(status);
        f.MpClient.ObterContaRecebedoraAsync(Arg.Any<CancellationToken>()).Returns(caso == "sem credencial" ? "outra" : Conta);
        f.AdicionarOnline(conta: Conta);
        if (caso is "aprovado sem conciliar" or "confirmado")
            f.PagamentosNoMercadoPago.Add(new PagamentoMercadoPago("pay-1", "approved", null, f.Pedido.Id.ToString(), 25m,
                CobrancaPedidoFixture.Agora, "pix", "bank_transfer", CollectorId: caso == "confirmado" ? Conta : "outra"));

        var cancelou = await UseCase(f).CancelarAsync(new PedidoNaoFinalizado(f.EmpresaId, f.Pedido.Id));

        cancelou.Should().Be(cancela);
        (f.Pedido.Status == StatusPedidoMapper.Cancelado).Should().Be(cancela);
    }

    [Fact]
    public async Task ProvedorForaDoAr_PropagaENaoCancela()
    {
        var f = new CobrancaPedidoFixture();
        f.MpClient.ObterContaRecebedoraAsync(Arg.Any<CancellationToken>()).Returns(Conta);
        f.MpClient.BuscarPagamentosPorReferenciaAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<PagamentoMercadoPago>>(_ => throw new HttpRequestException("fora do ar"));
        f.AdicionarOnline(conta: Conta);

        var cancelar = () => UseCase(f).CancelarAsync(new PedidoNaoFinalizado(f.EmpresaId, f.Pedido.Id));

        await cancelar.Should().ThrowAsync<HttpRequestException>();
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
    }
}
