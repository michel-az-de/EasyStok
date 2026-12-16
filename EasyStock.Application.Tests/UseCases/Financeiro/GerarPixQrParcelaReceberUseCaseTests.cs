using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>Issue 826: geração do Pix da parcela a receber, sem chamar provedor real.</summary>
public class GerarPixQrParcelaReceberUseCaseTests
{
    private static readonly Guid Empresa = Guid.NewGuid();

    private sealed record Cenario(
        GerarPixQrParcelaReceberUseCase Uc, ParcelaReceber Parcela, IEfiPixService Pix, IUnitOfWork Uow);

    private static Cenario Montar()
    {
        var conta = ContaReceber.Criar(Empresa, clienteId: null, Guid.NewGuid(), "Cliente", DateTime.UtcNow);
        conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
        conta.Emitir();
        var parcela = conta.Parcelas.First();
        parcela.ContaReceber = conta;

        var contaRepo = Substitute.For<IContaReceberRepository>();
        contaRepo.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
        var pix = Substitute.For<IEfiPixService>();
        pix.CriarCobrancaAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => new EfiCobrancaResult(ci.ArgAt<string>(0), "copia-e-cola", "qr", DateTime.UtcNow.AddHours(1)));
        pix.ConsultarCobrancaAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => new EfiCobrancaStatusResult(ci.ArgAt<string>(0), EfiCobrancaStatus.Ativa));
        var uow = Substitute.For<IUnitOfWork>();
        var uc = new GerarPixQrParcelaReceberUseCase(contaRepo, pix, uow,
            Substitute.For<ILogger<GerarPixQrParcelaReceberUseCase>>());
        return new Cenario(uc, parcela, pix, uow);
    }

    private static GerarPixQrParcelaReceberCommand Cmd(Cenario c) => new(Empresa, c.Parcela.Id);

    [Fact]
    public async Task Gera_cobranca_do_saldo_com_txid_de_conta_a_receber_e_associa_na_parcela()
    {
        var c = Montar();

        var r = await c.Uc.ExecuteAsync(Cmd(c));

        r.Should().NotBeNull();
        r!.Valor.Should().Be(100m);
        r.Txid.Should().StartWith("cr").And.HaveLength(31);
        c.Parcela.EfiTxid.Should().Be(r.Txid);
        await c.Pix.Received(1).CriarCobrancaAsync(r.Txid, 100m, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await c.Uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Segunda_chamada_com_pix_valido_devolve_o_mesmo_sem_nova_cobranca()
    {
        var c = Montar();

        var primeiro = await c.Uc.ExecuteAsync(Cmd(c));
        var segundo = await c.Uc.ExecuteAsync(Cmd(c));

        segundo!.Txid.Should().Be(primeiro!.Txid);
        await c.Pix.Received(1).CriarCobrancaAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // #3759 (checkout-pedido-2): baixa manual depois do QR muda o saldo; o QR antigo (R$ 100) nao pode voltar com Valor=70,
    // e o txid novo evita o PUT /v2/cob/{txid} em cobranca que a Efi ja conhece com outro valor.
    [Fact]
    public async Task Saldo_mudou_depois_do_qr_gera_cobranca_nova_do_saldo_atual()
    {
        var c = Montar();
        var primeiro = await c.Uc.ExecuteAsync(Cmd(c));
        c.Parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 30m, "pix",
            DateTime.UtcNow, "Manual", null, null, null, null), DateTime.UtcNow);

        var segundo = await c.Uc.ExecuteAsync(Cmd(c));

        segundo!.Valor.Should().Be(70m);
        segundo.Txid.Should().NotBe(primeiro!.Txid);
        await c.Pix.Received(1).CriarCobrancaAsync(segundo.Txid, 70m, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    private static void MudarSaldo(Cenario c) =>
        c.Parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 30m, "pix",
            DateTime.UtcNow, "Manual", null, null, null, null), DateTime.UtcNow);

    // #3759: o QR antigo continua pagavel na Efi; sem remove-lo, o dinheiro entra sem a parcela reconhecer o txid.
    [Fact]
    public async Task Anterior_ativa_e_saldo_mudou_remove_a_antiga_antes_de_criar_a_nova()
    {
        var c = Montar();
        var primeiro = await c.Uc.ExecuteAsync(Cmd(c));
        MudarSaldo(c);

        var segundo = await c.Uc.ExecuteAsync(Cmd(c));

        Received.InOrder(() =>
        {
            c.Pix.CancelarCobrancaAsync(primeiro!.Txid, Arg.Any<CancellationToken>());
            c.Pix.CriarCobrancaAsync(segundo!.Txid, 70m, Arg.Any<string>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Anterior_concluida_nao_gera_outra_e_mantem_o_txid()
    {
        var c = Montar();
        var primeiro = await c.Uc.ExecuteAsync(Cmd(c));
        MudarSaldo(c);
        c.Pix.ConsultarCobrancaAsync(primeiro!.Txid, Arg.Any<CancellationToken>())
            .Returns(new EfiCobrancaStatusResult(primeiro.Txid, EfiCobrancaStatus.Concluida));

        var act = () => c.Uc.ExecuteAsync(Cmd(c));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Message.Should().Be(CobrancaPixEfi.MensagemJaPago);
        c.Parcela.EfiTxid.Should().Be(primeiro.Txid);
        await c.Pix.Received(1).CriarCobrancaAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await c.Pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
    }

    [Fact]
    public async Task Cancelamento_falha_nao_gera_outra_e_mantem_o_txid()
    {
        var c = Montar();
        var primeiro = await c.Uc.ExecuteAsync(Cmd(c));
        MudarSaldo(c);
        c.Pix.CancelarCobrancaAsync(primeiro!.Txid, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("Efi 500")));

        var act = () => c.Uc.ExecuteAsync(Cmd(c));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        c.Parcela.EfiTxid.Should().Be(primeiro.Txid);
        await c.Pix.Received(1).CriarCobrancaAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Consulta_da_anterior_falha_nao_gera_outra()
    {
        var c = Montar();
        var primeiro = await c.Uc.ExecuteAsync(Cmd(c));
        MudarSaldo(c);
        c.Pix.ConsultarCobrancaAsync(primeiro!.Txid, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<EfiCobrancaStatusResult>(new HttpRequestException("Efi fora")));

        var act = () => c.Uc.ExecuteAsync(Cmd(c));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        c.Parcela.EfiTxid.Should().Be(primeiro.Txid);
        await c.Pix.Received(1).CriarCobrancaAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // #3833: Pix pago e estornado pelo fluxo de dominio mantem o txid na parcela; o saldo volta ao mesmo valor, o QR antigo
    // ainda esta no prazo e a Efi responde Concluida. O QR ja pago nao pode voltar nem travar o gerar.
    [Fact]
    public async Task Txid_pago_e_estornado_gera_cobranca_nova_sem_consultar_nem_devolver_o_qr_antigo()
    {
        var c = Montar();
        var gerado = await c.Uc.ExecuteAsync(Cmd(c));
        // O txid leva o minuto da geracao: o pago e de minutos antes do estorno, mesmo prefixo (mesmo saldo).
        var primeiro = gerado! with { Txid = gerado.Txid[..^5] + "00000" };
        c.Parcela.AssociarPix(primeiro.Txid, primeiro.PixCopiaCola, primeiro.QrCodeBase64, primeiro.ExpiraEm);
        var pago = PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 100m, "pix",
            DateTime.UtcNow, "EfiPix", primeiro.Txid);
        c.Parcela.RegistrarPagamento(pago, DateTime.UtcNow);
        pago.Estornar(null, "teste");
        c.Parcela.ContaReceber!.ReavaliarParcelaAposEstorno(c.Parcela, DateTime.UtcNow);
        c.Parcela.Saldo.Should().Be(100m);
        c.Parcela.EfiTxid.Should().Be(primeiro.Txid);
        c.Parcela.PixExpiraEm.Should().BeAfter(DateTime.UtcNow.AddMinutes(5));
        c.Pix.ConsultarCobrancaAsync(primeiro.Txid, Arg.Any<CancellationToken>())
            .Returns(new EfiCobrancaStatusResult(primeiro.Txid, EfiCobrancaStatus.Concluida));
        c.Pix.ClearReceivedCalls();

        var segundo = await c.Uc.ExecuteAsync(Cmd(c));

        segundo!.Txid.Should().NotBe(primeiro.Txid);
        segundo.Valor.Should().Be(100m);
        await c.Pix.Received(1).CriarCobrancaAsync(segundo.Txid, 100m, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await c.Pix.DidNotReceive().ConsultarCobrancaAsync(primeiro.Txid, Arg.Any<CancellationToken>());
    }

    // #3833: a Efi responde 404 para o txid antigo (NaoEncontrada): nada a cancelar, o QR novo nasce.
    [Fact]
    public async Task Txid_nao_encontrado_na_efi_nao_trava_o_gerar()
    {
        var c = Montar();
        var primeiro = await c.Uc.ExecuteAsync(Cmd(c));
        MudarSaldo(c);
        c.Pix.ConsultarCobrancaAsync(primeiro!.Txid, Arg.Any<CancellationToken>())
            .Returns(new EfiCobrancaStatusResult(primeiro.Txid, EfiCobrancaStatus.NaoEncontrada));

        var segundo = await c.Uc.ExecuteAsync(Cmd(c));

        segundo!.Valor.Should().Be(70m);
        await c.Pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
    }

    [Fact]
    public async Task Anterior_removida_segue_sem_cancelar_de_novo()
    {
        var c = Montar();
        var primeiro = await c.Uc.ExecuteAsync(Cmd(c));
        MudarSaldo(c);
        c.Pix.ConsultarCobrancaAsync(primeiro!.Txid, Arg.Any<CancellationToken>())
            .Returns(new EfiCobrancaStatusResult(primeiro.Txid, EfiCobrancaStatus.RemovidaPeloUsuario));

        var segundo = await c.Uc.ExecuteAsync(Cmd(c));

        segundo!.Valor.Should().Be(70m);
        await c.Pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
    }

    [Fact]
    public async Task Parcela_sem_pix_anterior_nao_consulta_nem_cancela()
    {
        var c = Montar();

        await c.Uc.ExecuteAsync(Cmd(c));

        await c.Pix.DidNotReceiveWithAnyArgs().ConsultarCobrancaAsync(default!, default);
        await c.Pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
    }

    [Fact]
    public async Task Pix_perto_de_expirar_gera_cobranca_nova()
    {
        var c = Montar();
        c.Parcela.AssociarPix("cr-antigo", "x", "y", DateTime.UtcNow.AddMinutes(2));

        var r = await c.Uc.ExecuteAsync(Cmd(c));

        r!.Txid.Should().NotBe("cr-antigo");
        await c.Pix.Received(1).CriarCobrancaAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Parcela_cancelada_recusa_sem_chamar_o_provedor()
    {
        var c = Montar();
        c.Parcela.Cancelar();

        var act = () => c.Uc.ExecuteAsync(Cmd(c));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        await c.Pix.DidNotReceiveWithAnyArgs().CriarCobrancaAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task Parcela_inexistente_devolve_nulo()
    {
        var c = Montar();

        var r = await c.Uc.ExecuteAsync(new GerarPixQrParcelaReceberCommand(Empresa, Guid.NewGuid()));

        r.Should().BeNull();
    }
}
