using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Domain.Financeiro;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// F1.6 (#3862): o pagamento online do iFood vira PedidoPagamento com o método "ifood". Só o provedor o registra, com a
/// Referencia (o índice único só deduplica com ela). Digitado à mão, 400: não é forma de caixa.
/// </summary>
public class RegistrarPagamentoIfoodTests
{
    private readonly IPedidoRepository _repo = Substitute.For<IPedidoRepository>();
    private readonly FakeUnitOfWork _uow = new();

    private RegistrarPagamentoPedidoUseCase Caso() =>
        new(_repo, _uow, Substitute.For<ILogger<RegistrarPagamentoPedidoUseCase>>(),
            new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()), QuitacaoPedidoTeste.Criar(_repo));

    private Pedido NovoPedido(Guid empresaId)
    {
        var pedido = Pedido.Criar(empresaId);
        pedido.Itens.Add(new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Item", Quantidade = 1, PrecoUnitario = 100m, Subtotal = 100m,
            CriadoEm = DateTime.UtcNow
        });
        pedido.RecalcularTotal();
        _repo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        _repo.When(r => r.AddPagamentoAsync(Arg.Any<PedidoPagamento>())).Do(ci => pedido.Pagamentos.Add(ci.Arg<PedidoPagamento>()));
        return pedido;
    }

    [Fact]
    public async Task Provedor_registra_pagamento_ifood_com_referencia()
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);

        await Caso().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresa, pedido.Id, "ifood", 100m,
            Referencia: "ifood-pedido-1", ConfirmadoPeloProvedor: true));

        pedido.Pagamentos.Should().ContainSingle().Which.Should().Match<PedidoPagamento>(p =>
            p.Metodo == MetodosPagamentoCaixa.Ifood && p.Referencia == "ifood-pedido-1" && p.Valor == 100m);
        pedido.TotalPago.Should().Be(100m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Pagamento_ifood_sem_referencia_responde_400(string? referencia)
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);

        var chamada = () => Caso().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresa, pedido.Id, "ifood", 100m,
            Referencia: referencia, ConfirmadoPeloProvedor: true));

        (await chamada.Should().ThrowAsync<UseCaseValidationException>()).Which.Message.Should().Contain("referência");
        pedido.Pagamentos.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ifood")]
    [InlineData("iFood")]
    public async Task Pagamento_ifood_digitado_a_mao_responde_400(string metodo)
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);

        var chamada = () => Caso().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresa, pedido.Id, metodo, 100m,
            Referencia: "ifood-pedido-1"));

        await chamada.Should().ThrowAsync<UseCaseValidationException>();
        pedido.Pagamentos.Should().BeEmpty();
    }

    [Fact]
    public void Ifood_fica_fora_das_formas_de_caixa()
    {
        MetodosPagamentoCaixa.Todos.Should().NotContain(MetodosPagamentoCaixa.Ifood);
        MetodosPagamentoCaixa.Normalizar("ifood").Should().BeNull();
    }
}
