using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #4031: cancelar o pedido com a conta a receber recebida em parte tira o Pix do resto da parcela e o remove na Efi
/// DEPOIS do commit (uma vez), sem desfazer o cancelamento se a Efi falhar; dentro de transacao externa espera o commit dela (#3842).
/// </summary>
public class CancelarPedidoRemovePixDaContaTests
{
    private const string Txid = "txid-do-resto";

    private sealed class Cenario
    {
        public CobrancaPedidoFixture F { get; } = new(EasyStock.Domain.Sales.StatusPedidoMapper.AguardandoPagamento);
        public IEfiPixService Pix { get; } = Substitute.For<IEfiPixService>();
        public List<string> Ordem { get; } = [];
        public ParcelaReceber Parcela { get; }

        public Cenario()
        {
            var empresaId = F.EmpresaId;
            var conta = ContaReceber.Criar(empresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
                origem: OrigemContaFinanceira.Pedido, origemRefId: F.Pedido.Id);
            Parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(5));
            conta.Emitir();
            Parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(empresaId, TipoLadoFinanceiro.Receber, 40m, "pix", DateTime.UtcNow), DateTime.UtcNow);
            Parcela.AssociarPix(Txid, "copia", "qr", DateTime.UtcNow.AddHours(1));
            Contas.GetByOrigemAsync(empresaId, OrigemContaFinanceira.Pedido, F.Pedido.Id, Arg.Any<CancellationToken>()).Returns(conta);
            F.Uow.CommitAsync().Returns(_ => { Ordem.Add("commit"); return Task.FromResult(1); });
            Pix.ConsultarCobrancaAsync(Txid, Arg.Any<CancellationToken>())
                .Returns(_ => { Ordem.Add("efi"); return Task.FromResult(new EfiCobrancaStatusResult(Txid, EfiCobrancaStatus.Ativa)); });
        }

        public IContaReceberRepository Contas { get; } = Substitute.For<IContaReceberRepository>();

        public CancelarPedidoUseCase Cancelar()
        {
            var estoque = new PedidoEstoqueIntegrationService(Substitute.For<IItemEstoqueRepository>(),
                Substitute.For<IMovimentacaoEstoqueRepository>(), F.Publicador, Options.Create(new PedidoEstoqueOptions()),
                NullLogger<PedidoEstoqueIntegrationService>.Instance);
            return new CancelarPedidoUseCase(F.PedidoRepo, estoque,
                new EfeitosCancelamentoPedido(Contas, F.VagaRepo, NullLogger<EfeitosCancelamentoPedido>.Instance, SaldoComBaixaDaConta.SemEstorno(contas: Contas)),
                F.Uow, NullLogger<CancelarPedidoUseCase>.Instance, F.CobrancaRepo, F.Publicador, F.OperacaoEventos,
                SaldoComBaixaDaConta.SemEstorno(), remocaoPix: new Lazy<RemocaoCobrancaPix>(() => RemocaoCobrancaPixTeste.Criar(Pix)));
        }
    }

    [Fact]
    public async Task Cancelar_remove_o_pix_do_resto_na_efi_uma_vez_e_so_depois_do_commit()
    {
        var c = new Cenario();

        var r = await c.Cancelar().ExecuteAsync(new CancelarPedidoCommand(c.F.EmpresaId, c.F.Pedido.Id, Guid.NewGuid(), Motivo: "desistiu"));

        r!.Status.Should().Be(EasyStock.Domain.Sales.StatusPedidoMapper.Cancelado);
        c.Parcela.EfiTxid.Should().BeNull();
        await c.Pix.Received(1).CancelarCobrancaAsync(Txid, Arg.Any<CancellationToken>());
        c.Ordem.Should().Equal("commit", "efi");
    }

    [Fact]
    public async Task Cancelar_dentro_de_transacao_externa_so_remove_quando_a_externa_comita()
    {
        var c = new Cenario();
        List<Func<Task>> depois = [];

        await c.Cancelar().ExecuteAsync(new CancelarPedidoCommand(c.F.EmpresaId, c.F.Pedido.Id), aposCommitExterno: depois);

        await c.Pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
        foreach (var acao in depois) await acao();
        await c.Pix.Received(1).CancelarCobrancaAsync(Txid, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Cancelar_com_a_efi_fora_do_ar_segue_cancelado()
    {
        var c = new Cenario();
        c.Pix.CancelarCobrancaAsync(Txid, Arg.Any<CancellationToken>()).Returns(Task.FromException(new HttpRequestException("efi")));

        var r = await c.Cancelar().ExecuteAsync(new CancelarPedidoCommand(c.F.EmpresaId, c.F.Pedido.Id));

        r!.Status.Should().Be(EasyStock.Domain.Sales.StatusPedidoMapper.Cancelado);
    }
}
