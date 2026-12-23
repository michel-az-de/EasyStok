using EasyStock.Application.DependencyInjection;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Application.Tests.DependencyInjection;

// #4026: a rotina das 4h resolve o use case pelo contêiner; sem registro ela falhava a cada tick e nenhum pedido fechava.
public class RotinaNoturnaRegistroTests
{
    [Fact]
    public void CancelarPedidosNaoFinalizadosFicaRegistradoNoStorefront() =>
        new ServiceCollection().AddEasyStockStorefrontUseCases()
            .Should().Contain(d => d.ServiceType == typeof(CancelarPedidosNaoFinalizadosUseCase));
}
