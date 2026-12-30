using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>
/// #917: a mesma referência só é repetição com o mesmo valor, a mesma forma e o mesmo dia. Com outro valor, devolver a
/// baixa antiga dizia "registrado" e deixava a diferença fora da parcela e do Caixa.
/// </summary>
public class BaixaComMesmaReferenciaTests
{
    private const string Referencia = "ref-1";
    private static readonly Guid Empresa = Guid.NewGuid();

    [Theory]
    [InlineData(TipoLadoFinanceiro.Pagar, false, 80, "pix")]
    [InlineData(TipoLadoFinanceiro.Pagar, true, 80, "pix")]
    [InlineData(TipoLadoFinanceiro.Pagar, false, 50, "dinheiro")]
    [InlineData(TipoLadoFinanceiro.Receber, false, 80, "pix")]
    [InlineData(TipoLadoFinanceiro.Receber, true, 80, "pix")]
    [InlineData(TipoLadoFinanceiro.Receber, false, 50, "dinheiro")]
    public async Task Com_outro_valor_ou_outra_forma_e_recusada_e_diz_o_que_ja_entrou(
        TipoLadoFinanceiro lado, bool soApareceAtrasDaTrava, int valor, string metodo)
    {
        var c = ComBaixaDe50NoPix(lado, soApareceAtrasDaTrava);

        var acao = () => c.Baixar(valor, metodo, Referencia, null);

        (await acao.Should().ThrowAsync<UseCaseValidationException>()).Which.Message
            .Should().Be("O envio anterior já registrou R$ 50,00 nesta parcela. Feche e confira a conta.");
        await c.Caixa.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Theory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Igual_devolve_a_mesma_baixa_mesmo_com_espaco_na_referencia(TipoLadoFinanceiro lado)
    {
        var c = ComBaixaDe50NoPix(lado, soApareceAtrasDaTrava: false);

        var repetida = await c.Baixar(50.004m, " PIX ", $" {Referencia} ", c.Existente.DataPagamento);

        repetida!.PagamentoId.Should().Be(c.Existente.Id);
        await c.Caixa.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Theory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Com_outro_dia_e_recusada(TipoLadoFinanceiro lado)
    {
        var c = ComBaixaDe50NoPix(lado, soApareceAtrasDaTrava: false);

        var acao = () => c.Baixar(50m, "pix", Referencia, c.Existente.DataPagamento.AddDays(-1));

        await acao.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*Feche e confira a conta.");
    }

    private sealed record Cenario(PagamentoParcela Existente, ICaixaRepository Caixa,
        Func<decimal, string, string, DateTime?, Task<RegistrarPagamentoResult?>> Baixar);

    private static Cenario ComBaixaDe50NoPix(TipoLadoFinanceiro lado, bool soApareceAtrasDaTrava)
    {
        var existente = PagamentoParcela.CriarConfirmado(Empresa, lado, 50m, "pix", DateTime.UtcNow, gatewayTransactionId: Referencia);
        var caixa = Substitute.For<ICaixaRepository>();
        var uow = Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<RegistrarPagamentoResult?>();

        if (lado == TipoLadoFinanceiro.Pagar)
        {
            var conta = ContaPagar.Criar(Empresa, null, Guid.NewGuid(), "Aluguel", DateTime.UtcNow);
            conta.AdicionarParcela(1, 200m, DateTime.UtcNow.AddDays(10));
            conta.Emitir();
            var parcela = conta.Parcelas.Single();
            parcela.ContaPagar = conta;
            void Baixar() => parcela.RegistrarPagamento(existente, DateTime.UtcNow);
            var repo = Substitute.For<IContaPagarRepository>();
            repo.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
            if (soApareceAtrasDaTrava) repo.When(r => r.RecarregarContaAsync(conta, Arg.Any<CancellationToken>())).Do(_ => Baixar());
            else Baixar();
            var uc = new RegistrarPagamentoParcelaPagarUseCase(repo, caixa,
                new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(caixa), caixa), uow,
                Substitute.For<ILogger<RegistrarPagamentoParcelaPagarUseCase>>());
            return new Cenario(existente, caixa, (valor, metodo, referencia, data) => uc.ExecuteAsync(
                new RegistrarPagamentoParcelaPagarCommand(Empresa, parcela.Id, valor, metodo, data, GatewayTransactionId: referencia)));
        }
        else
        {
            var conta = ContaReceber.Criar(Empresa, null, Guid.NewGuid(), "Encomenda", DateTime.UtcNow);
            conta.AdicionarParcela(1, 200m, DateTime.UtcNow.AddDays(10));
            conta.Emitir();
            var parcela = conta.Parcelas.Single();
            parcela.ContaReceber = conta;
            void Baixar() => parcela.RegistrarPagamento(existente, DateTime.UtcNow);
            var repo = Substitute.For<IContaReceberRepository>();
            repo.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
            if (soApareceAtrasDaTrava) repo.When(r => r.RecarregarContaAsync(conta, Arg.Any<CancellationToken>())).Do(_ => Baixar());
            else Baixar();
            var uc = new RegistrarPagamentoParcelaReceberUseCase(repo, caixa, uow,
                Substitute.For<ILogger<RegistrarPagamentoParcelaReceberUseCase>>());
            return new Cenario(existente, caixa, (valor, metodo, referencia, data) => uc.ExecuteAsync(
                new RegistrarPagamentoParcelaReceberCommand(Empresa, parcela.Id, valor, metodo, data, GatewayTransactionId: referencia)));
        }
    }
}
