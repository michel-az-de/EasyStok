using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.RemoverPagamentoPedido;
using EasyStock.Domain.Financeiro;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// F1.6 (#3862): o pagamento do iFood é registrado pelo provedor e devolvido por ele. O "marquei por engano" do atendimento
/// não o apaga: o pedido voltaria a dever o total e a entrega lançaria dinheiro na gaveta que o iFood já pagou no app.
/// </summary>
public class RemoverPagamentoIfoodTests
{
    [Theory]
    [InlineData("ifood")]
    [InlineData(" iFood ")]
    public async Task Marquei_por_engano_nao_apaga_pagamento_do_ifood(string metodo)
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        var pagamento = new PedidoPagamento
        {
            Id = Guid.NewGuid(), PedidoId = f.Pedido.Id, Metodo = metodo, Valor = f.Pedido.Total.Valor,
            Referencia = "ifood-1", PagoEm = CobrancaPedidoFixture.Agora
        };
        f.Pedido.Pagamentos.Add(pagamento);

        var remover = () => new RemoverPagamentoPedidoUseCase(f.PedidoRepo, f.CobrancaRepo, f.Uow,
                NullLogger<RemoverPagamentoPedidoUseCase>.Instance,
                QuitacaoPedidoTeste.Criar(f.PedidoRepo, f.CobrancaRepo, f.ConversaRepo, f.ImpressaoRepo, f.Publicador, f.OperacaoEventos, f.PrazoQueries),
                f.CaixaRepo)
            .ExecuteAsync(new RemoverPagamentoPedidoCommand(f.EmpresaId, f.Pedido.Id, pagamento.Id));

        (await remover.Should().ThrowAsync<UseCaseValidationException>()).Which.Message.Should().Contain("iFood");
        f.Pedido.Pagamentos.Should().ContainSingle("o pagamento do iFood fica no pedido");
        MetodosPagamentoCaixa.EhIfood(metodo).Should().BeTrue();
    }
}
