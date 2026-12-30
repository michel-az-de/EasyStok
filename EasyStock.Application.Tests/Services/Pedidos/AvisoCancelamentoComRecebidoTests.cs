using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Pedidos;

/// <summary>#3800 (dinheiro-1): o cancelamento que deixa valor recebido na conta devolve o aviso; o cancelamento em si não muda.</summary>
public class AvisoCancelamentoComRecebidoTests
{
    private static readonly Guid Empresa = Guid.NewGuid();

    private static (EfeitosCancelamentoPedido Efeitos, Pedido Pedido, ContaReceber Conta, ParcelaReceber Parcela) Cenario(decimal recebido)
    {
        var pedido = Pedido.Criar(Empresa, null, Guid.NewGuid(), "web");
        var conta = ContaReceber.Criar(Empresa, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(5));
        conta.Emitir();
        if (recebido > 0m)
        {
            parcela.RegistrarPagamento(
                PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, recebido, "pix", DateTime.UtcNow), DateTime.UtcNow);
            conta.AtualizarStatusPorParcelas();
        }
        var repo = Substitute.For<IContaReceberRepository>();
        repo.GetByOrigemAsync(Empresa, OrigemContaFinanceira.Pedido, pedido.Id).Returns(conta);
        var efeitos = new EfeitosCancelamentoPedido(repo, Substitute.For<IVagaOcupadaRepository>(),
            NullLogger<EfeitosCancelamentoPedido>.Instance, SaldoComBaixaDaConta.SemEstorno(contas: repo));
        return (efeitos, pedido, conta, parcela);
    }

    [Fact]
    public async Task Conta_paga_avisa_o_valor_recebido_e_nao_cancela_a_conta()
    {
        var (efeitos, pedido, conta, _) = Cenario(100m);
        conta.Status.Should().Be(StatusContaFinanceira.Paga);

        pedido.Cancelar();
        var r = await efeitos.AplicarAsync(pedido, "cliente desistiu", null);

        r.ContaCancelada.Should().BeFalse();
        r.Aviso.Should().Contain(100m.ToString("C", Cultura.PtBr)).And.Contain("Estorne");
    }

    [Fact]
    public async Task Conta_com_recebimento_parcial_avisa_so_o_que_foi_recebido()
    {
        var (efeitos, pedido, _, _) = Cenario(30m);

        pedido.Cancelar();
        var r = await efeitos.AplicarAsync(pedido, "cliente desistiu", null);

        r.ContaCancelada.Should().BeFalse();
        r.Aviso.Should().Contain(30m.ToString("C", Cultura.PtBr));
    }

    [Fact]
    public async Task Conta_sem_recebimento_cancela_sem_aviso()
    {
        var (efeitos, pedido, _, _) = Cenario(0m);

        pedido.Cancelar();
        var r = await efeitos.AplicarAsync(pedido, "cliente desistiu", null);

        r.ContaCancelada.Should().BeTrue();
        r.Aviso.Should().BeNull();
    }

    [Fact]
    public async Task Recebimento_ja_estornado_nao_avisa()
    {
        var (efeitos, pedido, conta, parcela) = Cenario(100m);
        parcela.Pagamentos.Single().Estornar(null, "devolvido");
        parcela.AtualizarStatusPorPagamentos(DateTime.UtcNow);
        conta.AtualizarStatusPorParcelas();

        pedido.Cancelar();
        var r = await efeitos.AplicarAsync(pedido, "cliente desistiu", null);

        r.Aviso.Should().BeNull();
        r.ContaCancelada.Should().BeTrue();
    }
}
