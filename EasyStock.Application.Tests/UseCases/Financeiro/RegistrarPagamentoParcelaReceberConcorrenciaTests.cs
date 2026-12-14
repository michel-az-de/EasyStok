using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>#3759 (checkout-pedido-1): receber parcela relê a conta atrás da trava do caixa, senão dois cliques recebem duas vezes.</summary>
public class RegistrarPagamentoParcelaReceberConcorrenciaTests
{
    private static readonly Guid Empresa = Guid.NewGuid();

    [Fact]
    public async Task OutroCliquePagouEnquantoEsperavaATrava_NaoGravaSegundaEntradaNoCaixa()
    {
        var conta = ContaReceber.Criar(Empresa, null, Guid.NewGuid(), "Encomenda", DateTime.UtcNow);
        conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(10));
        conta.AdicionarParcela(2, 100m, DateTime.UtcNow.AddDays(40));
        conta.Emitir();
        var parcela = conta.Parcelas.First(p => p.Numero == 1);
        parcela.ContaReceber = conta;

        var repo = Substitute.For<IContaReceberRepository>();
        repo.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
        var caixa = Substitute.For<ICaixaRepository>();
        // O outro clique grava o pagamento depois da primeira leitura: so aparece na releitura atras da trava.
        repo.When(r => r.RecarregarContaAsync(conta, Arg.Any<CancellationToken>())).Do(_ =>
            parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 100m, "pix",
                DateTime.UtcNow, "Manual", null, null, null, null), DateTime.UtcNow));
        var uc = new RegistrarPagamentoParcelaReceberUseCase(repo, caixa,
            Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<RegistrarPagamentoResult?>(),
            Substitute.For<ILogger<RegistrarPagamentoParcelaReceberUseCase>>());

        var acao = () => uc.ExecuteAsync(new RegistrarPagamentoParcelaReceberCommand(Empresa, parcela.Id, 100m, "pix"));

        await acao.Should().ThrowAsync<UseCaseValidationException>();
        await caixa.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
        Received.InOrder(() =>
        {
            caixa.TravarSaidasAsync(Empresa, conta.LojaId, Arg.Any<CancellationToken>());
            repo.RecarregarContaAsync(conta, Arg.Any<CancellationToken>());
        });
        parcela.Pagamentos.Count(p => p.Status == StatusPagamentoParcela.Confirmado).Should().Be(1);
    }
}
