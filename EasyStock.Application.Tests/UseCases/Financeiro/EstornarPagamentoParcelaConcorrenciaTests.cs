using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>
/// #378: o estorno da parcela espera a trava do Caixa, a mesma do fechamento e da baixa, e relê a conta atrás dela.
/// Sem isso ele mexe no movimento que o fechamento acabou de retratar, ou repete o estorno de outro clique.
/// </summary>
public class EstornarPagamentoParcelaConcorrenciaTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid Loja = Guid.NewGuid();

    /// <param name="Reler">A releitura da conta, para conferir a ordem.</param>
    /// <param name="NaReleitura">Arma o que outra transação gravou enquanto esta esperava a trava.</param>
    private sealed record Cenario(ICaixaRepository Caixa, IUnitOfWork Uow, MovimentoCaixa Mov, PagamentoParcela Pag,
        Func<Task<bool>> Estornar, Action Reler, Action<Action> NaReleitura);

    private static Cenario Montar(TipoLadoFinanceiro lado)
    {
        var caixa = Substitute.For<ICaixaRepository>();
        var uow = Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<bool>();
        var pag = PagamentoParcela.CriarConfirmado(Empresa, lado, 100m, "pix", DateTime.UtcNow);
        var mov = MovimentoCaixa.Criar(Empresa, lado == TipoLadoFinanceiro.Pagar ? "saida" : "entrada", 100m, DateTime.UtcNow, Loja);
        pag.AssociarMovimentoCaixa(mov.Id);
        caixa.GetMovimentoAsync(Empresa, mov.Id).Returns(mov);

        if (lado == TipoLadoFinanceiro.Pagar)
        {
            var conta = ContaPagar.Criar(Empresa, null, Guid.NewGuid(), "Fornecedor", DateTime.UtcNow, lojaId: Loja);
            var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
            conta.Emitir();
            parcela.ContaPagar = conta;
            parcela.RegistrarPagamento(pag, DateTime.UtcNow);
            conta.AtualizarStatusPorParcelas();
            var repo = Substitute.For<IContaPagarRepository>();
            repo.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
            var uc = new EstornarPagamentoParcelaPagarUseCase(repo, caixa, uow,
                Substitute.For<ILogger<EstornarPagamentoParcelaPagarUseCase>>());
            return new(caixa, uow, mov, pag,
                () => uc.ExecuteAsync(new EstornarPagamentoParcelaPagarCommand(Empresa, parcela.Id, pag.Id, "Engano")),
                () => repo.RecarregarContaAsync(conta, Arg.Any<CancellationToken>()),
                acao => repo.When(r => r.RecarregarContaAsync(conta, Arg.Any<CancellationToken>())).Do(_ => acao()));
        }
        else
        {
            var conta = ContaReceber.Criar(Empresa, null, Guid.NewGuid(), "Cliente", DateTime.UtcNow, lojaId: Loja);
            var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
            conta.Emitir();
            parcela.ContaReceber = conta;
            parcela.RegistrarPagamento(pag, DateTime.UtcNow);
            conta.AtualizarStatusPorParcelas();
            var repo = Substitute.For<IContaReceberRepository>();
            repo.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
            var uc = new EstornarPagamentoParcelaReceberUseCase(repo, caixa, uow,
                Substitute.For<ILogger<EstornarPagamentoParcelaReceberUseCase>>(), SaldoComBaixaDaConta.SemEstorno(contas: repo));
            return new(caixa, uow, mov, pag,
                () => uc.ExecuteAsync(new EstornarPagamentoParcelaReceberCommand(Empresa, parcela.Id, pag.Id, "Engano")),
                () => repo.RecarregarContaAsync(conta, Arg.Any<CancellationToken>()),
                acao => repo.When(r => r.RecarregarContaAsync(conta, Arg.Any<CancellationToken>())).Do(_ => acao()));
        }
    }

    [Theory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Trava_o_caixa_e_rele_a_conta_antes_de_olhar_o_movimento(TipoLadoFinanceiro lado)
    {
        var c = Montar(lado);

        (await c.Estornar()).Should().BeTrue();

        Received.InOrder(() =>
        {
            c.Caixa.TravarSaidasAsync(Empresa, Loja, Arg.Any<CancellationToken>());
            c.Reler();
            c.Caixa.GetMovimentoAsync(Empresa, c.Mov.Id);
        });
        c.Mov.EstornadoEm.Should().NotBeNull();
    }

    [Theory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Fechamento_que_saiu_durante_a_espera_deixa_o_movimento_intocado(TipoLadoFinanceiro lado)
    {
        var c = Montar(lado);
        // O retrato do dia só existe depois que quem segurava a trava a soltou.
        FechamentoCaixa? retrato = null;
        c.Caixa.GetFechamentoDoDiaAsync(Empresa, Arg.Any<DateOnly>(), Loja).Returns(_ => retrato);
        c.Caixa.When(x => x.TravarSaidasAsync(Empresa, Loja, Arg.Any<CancellationToken>()))
            .Do(_ => retrato = FechamentoCaixa.Criar(Empresa, HorarioBrasil.Hoje(), 0m, 0m, 0m, 0m, 0m, Loja));

        (await c.Estornar()).Should().BeTrue();

        c.Pag.Status.Should().Be(StatusPagamentoParcela.Estornado, "a reversão fica no razão");
        c.Mov.EstornadoEm.Should().BeNull("o fechamento já retratou o movimento");
    }

    [Theory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Estorno_de_outro_clique_durante_a_espera_devolve_sucesso_sem_gravar_de_novo(TipoLadoFinanceiro lado)
    {
        var c = Montar(lado);
        c.NaReleitura(() => c.Pag.Estornar(null, "O outro clique"));

        (await c.Estornar()).Should().BeTrue("a repetição é idempotente");

        c.Pag.MotivoEstorno.Should().Be("O outro clique");
        await c.Caixa.DidNotReceive().UpdateMovimentoAsync(Arg.Any<MovimentoCaixa>());
        await c.Uow.DidNotReceive().CommitAsync();
    }
}
