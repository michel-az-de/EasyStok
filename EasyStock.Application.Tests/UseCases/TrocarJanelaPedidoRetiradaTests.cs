using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases;

public class TrocarJanelaPedidoRetiradaTests
{
    [Theory]
    [InlineData(ModalidadeDoPedido.Retirada)]
    [InlineData(ModalidadeDoPedido.ConsumoNoLocal)] // #3970 (C1-7): consumo no local também não sai entregando
    public async Task PedidoQueNaoEEntrega_NaoOcupaVagaDeEntrega(ModalidadeDoPedido modalidade)
    {
        // #3763 (entregas-6): retirada não tem vaga nem frete; ocupar janela consumiria a capacidade de quem sai entregando.
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.Modalidade = modalidade;
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        var vagas = Substitute.For<IVagaOcupadaRepository>();
        var uow = Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<TrocarJanelaPedidoResult?>();
        var sut = new TrocarJanelaPedidoUseCase(pedidos, vagas, null!, null!, null!, null!, null!, uow);

        var act = () => sut.ExecuteAsync(new TrocarJanelaPedidoCommand(empresaId, pedido.Id, Guid.NewGuid(), new DateOnly(2030, 12, 20)));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*retirada*");
        await vagas.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
    }
}
