using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>#3759: limpar o Pix da parcela remove a cobranca na Efi antes de zerar o txid local.</summary>
public class LimparPixParcelaReceberUseCaseTests
{
    private static readonly Guid Empresa = Guid.NewGuid();

    private sealed record Cenario(LimparPixParcelaReceberUseCase Limpar, GerarPixQrParcelaReceberUseCase Gerar,
        ParcelaReceber Parcela, IEfiPixService Pix, IUnitOfWork Uow, HashSet<string> Ativas);

    private static Cenario Montar()
    {
        var conta = ContaReceber.Criar(Empresa, clienteId: null, Guid.NewGuid(), "Cliente", DateTime.UtcNow);
        conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
        conta.Emitir();
        var parcela = conta.Parcelas.First();
        parcela.ContaReceber = conta;
        var repo = Substitute.For<IContaReceberRepository>();
        repo.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
        var ativas = new HashSet<string>();
        var pix = Substitute.For<IEfiPixService>();
        pix.CriarCobrancaAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => { ativas.Add(ci.ArgAt<string>(0)); return new EfiCobrancaResult(ci.ArgAt<string>(0), "cc", "qr", DateTime.UtcNow.AddHours(1)); });
        pix.ConsultarCobrancaAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => new EfiCobrancaStatusResult(ci.ArgAt<string>(0),
                ativas.Contains(ci.ArgAt<string>(0)) ? EfiCobrancaStatus.Ativa : EfiCobrancaStatus.RemovidaPeloUsuario));
        pix.When(p => p.CancelarCobrancaAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(ci => ativas.Remove(ci.ArgAt<string>(0)));
        var uow = Substitute.For<IUnitOfWork>();
        return new Cenario(
            new LimparPixParcelaReceberUseCase(repo, pix, uow, NullLogger<LimparPixParcelaReceberUseCase>.Instance),
            new GerarPixQrParcelaReceberUseCase(repo, pix, uow, NullLogger<GerarPixQrParcelaReceberUseCase>.Instance),
            parcela, pix, uow, ativas);
    }

    [Fact]
    public async Task Limpar_remove_a_cobranca_na_efi_com_o_txid_antigo_e_zera_o_local()
    {
        var c = Montar();
        var qr = await c.Gerar.ExecuteAsync(new(Empresa, c.Parcela.Id));

        var ok = await c.Limpar.ExecuteAsync(new(Empresa, c.Parcela.Id));

        ok.Should().BeTrue();
        await c.Pix.Received(1).CancelarCobrancaAsync(qr!.Txid, Arg.Any<CancellationToken>());
        c.Parcela.EfiTxid.Should().BeNull();
    }

    /// <summary>#3784: o "limpar" de um Pix ja pago nao fala em gerar outro QR; diz que o dinheiro entrou e espera a conciliacao.</summary>
    [Fact]
    public async Task Limpar_pix_ja_pago_mantem_o_txid_e_diz_que_o_dinheiro_entrou()
    {
        var c = Montar();
        var qr = await c.Gerar.ExecuteAsync(new(Empresa, c.Parcela.Id));
        c.Pix.ConsultarCobrancaAsync(qr!.Txid, Arg.Any<CancellationToken>())
            .Returns(new EfiCobrancaStatusResult(qr.Txid, EfiCobrancaStatus.Concluida));
        c.Uow.ClearReceivedCalls();

        var act = () => c.Limpar.ExecuteAsync(new(Empresa, c.Parcela.Id));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Message.Should().Be(CobrancaPixEfi.MensagemJaPago);
        c.Parcela.EfiTxid.Should().Be(qr.Txid);
        await c.Pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
        await c.Uow.DidNotReceive().CommitAsync();
    }

    // #3833: txid ja pago e estornado: a Efi diria "Concluida" e travaria; o pagamento da parcela prova que o txid encerrou.
    [Fact]
    public async Task Limpar_apos_estorno_do_pix_limpa_sem_consultar_a_efi()
    {
        var c = Montar();
        var qr = await c.Gerar.ExecuteAsync(new(Empresa, c.Parcela.Id));
        var pago = PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 30m, "pix",
            DateTime.UtcNow, "EfiPix", qr!.Txid);
        c.Parcela.RegistrarPagamento(pago, DateTime.UtcNow);
        pago.Estornar(null, "teste");
        c.Pix.ClearReceivedCalls();

        var ok = await c.Limpar.ExecuteAsync(new(Empresa, c.Parcela.Id));

        ok.Should().BeTrue();
        c.Parcela.EfiTxid.Should().BeNull();
        await c.Pix.DidNotReceiveWithAnyArgs().ConsultarCobrancaAsync(default!, default);
    }

    // #3833: 404 da Efi (NaoEncontrada) nao trava o limpar.
    [Fact]
    public async Task Limpar_txid_nao_encontrado_na_efi_limpa_o_local()
    {
        var c = Montar();
        var qr = await c.Gerar.ExecuteAsync(new(Empresa, c.Parcela.Id));
        c.Pix.ConsultarCobrancaAsync(qr!.Txid, Arg.Any<CancellationToken>())
            .Returns(new EfiCobrancaStatusResult(qr.Txid, EfiCobrancaStatus.NaoEncontrada));

        var ok = await c.Limpar.ExecuteAsync(new(Empresa, c.Parcela.Id));

        ok.Should().BeTrue();
        c.Parcela.EfiTxid.Should().BeNull();
    }

    [Fact]
    public async Task Falha_na_remocao_nao_zera_o_txid_e_devolve_erro_claro()
    {
        var c = Montar();
        var qr = await c.Gerar.ExecuteAsync(new(Empresa, c.Parcela.Id));
        c.Pix.CancelarCobrancaAsync(qr!.Txid, Arg.Any<CancellationToken>()).Returns(Task.FromException(new HttpRequestException("efi fora")));
        c.Uow.ClearReceivedCalls();

        var act = () => c.Limpar.ExecuteAsync(new(Empresa, c.Parcela.Id));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Message.Should().Contain("nao foi limpo");
        c.Parcela.EfiTxid.Should().Be(qr.Txid);
        await c.Uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Limpar_e_gerar_nao_deixa_dois_qrs_ativos_na_efi()
    {
        var c = Montar();
        var primeiro = await c.Gerar.ExecuteAsync(new(Empresa, c.Parcela.Id));
        await c.Limpar.ExecuteAsync(new(Empresa, c.Parcela.Id));
        c.Ativas.Should().NotContain(primeiro!.Txid);

        var segundo = await c.Gerar.ExecuteAsync(new(Empresa, c.Parcela.Id));

        c.Ativas.Should().ContainSingle().Which.Should().Be(segundo!.Txid);
    }
}
