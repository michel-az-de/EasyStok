using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Pedido;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

public class CancelarPedidoFornecedorUseCaseTests
{
    [Fact]
    public async Task Trava_o_pedido_antes_de_decidir_o_cancelamento()
    {
        var repo = Substitute.For<IPedidoFornecedorRepository>();
        var uow = Substitute.For<IUnitOfWork>();
        uow.SetupExecuteInTransactionSemRetry<bool>();
        var pedido = new PedidoFornecedor
        {
            Id = Guid.NewGuid(), EmpresaId = Guid.NewGuid(), FornecedorId = Guid.NewGuid(),
            DataPedido = DateTime.UtcNow, Status = StatusPedidoFornecedor.Aberto,
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
        };
        repo.GetByIdAsync(pedido.Id).Returns(pedido);

        await new CancelarPedidoFornecedorUseCase(repo, uow, Substitute.For<ILogger<CancelarPedidoFornecedorUseCase>>())
            .ExecuteAsync(new CancelarPedidoFornecedorCommand(pedido.Id, pedido.EmpresaId));

        pedido.Status.Should().Be(StatusPedidoFornecedor.Cancelado);
        Received.InOrder(() =>
        {
            repo.TravarAsync(pedido.EmpresaId, pedido.Id, Arg.Any<CancellationToken>());
            repo.GetByIdAsync(pedido.Id);
        });
    }
}
