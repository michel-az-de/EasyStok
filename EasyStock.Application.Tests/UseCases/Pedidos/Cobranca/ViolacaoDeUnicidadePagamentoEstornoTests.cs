using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.TestHelpers;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #3764 (banco-modelo-1 e 2): o indice unico barra a repeticao em paralelo e o use case traduz a violacao 23505:
/// webhook do provedor devolve o gravado, baixa manual vira 400, estorno pendente repetido vira o conflito.
/// </summary>
public class ViolacaoDeUnicidadePagamentoEstornoTests
{
    private static readonly InvalidOperationException Corrida = new("23505");

    private static CobrancaPedidoFixture PedidoComPagamentoJaGravado(string referencia)
    {
        var f = new CobrancaPedidoFixture();
        f.AdicionarPagamento(referencia);
        f.Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<PedidoResult?>>>(), Arg.Any<CancellationToken>())
            .Returns<Task<PedidoResult?>>(_ => throw Corrida);
        f.Uow.EhViolacaoDeUnicidade(Arg.Any<Exception>()).Returns(ci => ci.Arg<Exception>() == Corrida);
        return f;
    }

    private static RegistrarPagamentoPedidoCommand Comando(CobrancaPedidoFixture f, bool provedor, string referencia = "pay-7") =>
        new(f.EmpresaId, f.Pedido.Id, "pix", 25m, referencia, ConfirmadoPeloProvedor: provedor);

    [Fact]
    public async Task Provedor_com_referencia_repetida_devolve_o_pedido_ja_gravado()
    {
        var f = PedidoComPagamentoJaGravado("pay-7");

        var r = await f.RegistrarManual().ExecuteAsync(Comando(f, provedor: true));

        r!.Id.Should().Be(f.Pedido.Id);
        f.Uow.Received(1).DescartarAlteracoesPendentes();
    }

    [Fact]
    public async Task Manual_com_referencia_repetida_vira_validacao()
    {
        var f = PedidoComPagamentoJaGravado("pay-7");

        var chamada = () => f.RegistrarManual().ExecuteAsync(Comando(f, provedor: false));

        await chamada.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*referência*");
        f.Uow.Received(1).DescartarAlteracoesPendentes();
    }

    [Fact]
    public async Task Sem_achar_o_gravado_relanca_a_violacao_original()
    {
        var f = PedidoComPagamentoJaGravado("outra-referencia");

        var chamada = () => f.RegistrarManual().ExecuteAsync(Comando(f, provedor: true));

        (await chamada.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(Corrida);
    }

    [Fact]
    public async Task Estorno_pendente_repetido_barrado_pelo_unico_vira_o_conflito_estorno_pendente()
    {
        var uow = new FakeUnitOfWork { EhViolacaoDeUnicidadePredicado = ex => ex == Corrida };
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.TravarAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns<Task>(_ => throw Corrida);
        var servico = new EstornosOnlineService(pedidos, Substitute.For<IEstornoOnlineRepository>(),
            Substitute.For<ICobrancaPedidoRepository>(), Substitute.For<IMercadoPagoClient>(),
            Substitute.For<ICaixaRepository>(), uow, Substitute.For<ITenantContextAccessor>(), TimeProvider.System, SaldoComBaixaDaConta.SemEstorno(pedidos));
        var input = new SolicitarEstornoOnlineInput(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            10m, "motivo", Guid.NewGuid(), "Dona", NivelAcesso.Gerente);

        var chamada = () => servico.ReservarAsync(input);

        (await chamada.Should().ThrowAsync<CobrancaPedidoConflitoException>()).Which.Codigo.Should().Be("estorno_pendente");
        uow.DescartesCount.Should().Be(1);
    }
}
