using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Application.UseCases.RemoverItemPedido;
using EasyStock.Domain.Entities.Pagamentos;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// dinheiro-2 (#3759, alinhado com #3694): remover item de pedido aguardando pagamento muda o total. A cobranca online
/// pendente com o valor velho nao pode seguir aceitando pagamento (o cliente pagaria a mais), e a leitura do pedido
/// e a checagem de valor recebido precisam vir depois da trava do pedido (o webhook de pagamento usa a mesma trava).
/// </summary>
public class RemoverItemPedidoCobrancaTests
{
    private readonly IPedidoRepository _repo = Substitute.For<IPedidoRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly ICobrancaPedidoRepository _cobrancas = Substitute.For<ICobrancaPedidoRepository>();
    private readonly IMercadoPagoClient _mp = Substitute.For<IMercadoPagoClient>();
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly Pedido _pedido;
    private readonly PedidoItem _bebida;

    public RemoverItemPedidoCobrancaTests()
    {
        _uow.SetupExecuteInTransactionSemRetry<PedidoResult?>();
        _pedido = Pedido.Criar(_empresaId);
        _bebida = Item("Bebida", 40m);
        _pedido.Itens.Add(Item("Bolo", 60m));
        _pedido.Itens.Add(_bebida);
        _pedido.RecalcularTotal();
        _repo.GetByIdWithDetailsAsync(_empresaId, _pedido.Id).Returns(_pedido);
    }

    private PedidoItem Item(string nome, decimal preco) => new()
    {
        Id = Guid.NewGuid(), PedidoId = _pedido.Id, Nome = nome, Quantidade = 1, PrecoUnitario = preco, Subtotal = preco,
        CriadoEm = DateTime.UtcNow
    };

    private RemoverItemPedidoUseCase UseCase() =>
        new(_repo,
            new PedidoEstoqueIntegrationService(
                Substitute.For<IItemEstoqueRepository>(),
                Substitute.For<IMovimentacaoEstoqueRepository>(),
                Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(),
                Microsoft.Extensions.Options.Options.Create(new PedidoEstoqueOptions()),
                Substitute.For<ILogger<PedidoEstoqueIntegrationService>>()),
            _uow, Substitute.For<ILogger<RemoverItemPedidoUseCase>>(),
            cobrancas: _cobrancas,
            expiracao: new ExpiracaoPreferenciaMercadoPago(new Lazy<IMercadoPagoClient>(() => _mp), TimeProvider.System,
                Substitute.For<ILogger<ExpiracaoPreferenciaMercadoPago>>()));

    [Fact]
    public async Task Remover_item_cancela_a_cobranca_online_pendente_e_expira_o_link_no_provedor()
    {
        var agora = DateTime.UtcNow;
        var cobranca = CobrancaPedido.CriarOnline(_empresaId, _pedido.Id, 100m, "pref-123", "https://mp/link",
            agora.AddHours(1), 1, agora);
        _cobrancas.ListarDoPedidoAsync(_empresaId, _pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<CobrancaPedido> { cobranca });

        var result = await UseCase().ExecuteAsync(new RemoverItemPedidoCommand(_empresaId, _pedido.Id, _bebida.Id));

        result!.Total.Should().Be(60m);
        cobranca.EstaPendente.Should().BeFalse("o link de R$ 100 nao pode aceitar pagamento com o pedido em R$ 60");
        await _mp.Received(1).ExpirarPreferenciaAsync("pref-123", Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Remover_item_trava_o_pedido_antes_de_le_lo_e_de_checar_o_valor_recebido()
    {
        await UseCase().ExecuteAsync(new RemoverItemPedidoCommand(_empresaId, _pedido.Id, _bebida.Id));

        Received.InOrder(() =>
        {
            _repo.TravarAsync(_empresaId, _pedido.Id, Arg.Any<CancellationToken>());
            _repo.GetByIdWithDetailsAsync(_empresaId, _pedido.Id);
        });
    }
}
