using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>#3759: a conta do pedido cancelada, reaberta ou ajustada grava o evento com o usuario e retira o Pix obsoleto.</summary>
public class ContaReceberDoPedidoPixTests
{
    private static readonly Guid Empresa = Guid.NewGuid();

    /// <summary>#3784: txid no tamanho maximo da Efi (35); a correlacao do aviso tem ate 64 caracteres.</summary>
    private const string TxidReal = "cr0123456789abcdef0123456789abcdefz";
    private static readonly Guid Usuario = Guid.NewGuid();

    private static (IContaReceberRepository Repo, ContaReceber Conta, Pedido Pedido, List<ContaFinanceiraEvento> Eventos) Montar(decimal pago, string? txid)
    {
        var pedido = Pedido.Criar(Empresa, lojaId: Guid.NewGuid());
        pedido.Total = Dinheiro.FromDecimal(100m);
        if (pago > 0m)
            pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "dinheiro", Valor = pago, PagoEm = DateTime.UtcNow });
        var conta = ContaReceber.Criar(Empresa, clienteId: null, Guid.NewGuid(), "Cliente", DateTime.UtcNow);
        conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(7));
        conta.Emitir();
        conta.Parcelas.First().EfiTxid = txid;
        var eventos = new List<ContaFinanceiraEvento>();
        var repo = Substitute.For<IContaReceberRepository>();
        repo.GetByOrigemAsync(Empresa, OrigemContaFinanceira.Pedido, pedido.Id, Arg.Any<CancellationToken>()).Returns(conta);
        repo.When(r => r.AddEventoAsync(Arg.Any<ContaFinanceiraEvento>(), Arg.Any<CancellationToken>()))
            .Do(ci => eventos.Add(ci.Arg<ContaFinanceiraEvento>()));
        return (repo, conta, pedido, eventos);
    }

    [Fact]
    public async Task Conta_cancelada_pelo_pedido_retira_o_pix_e_grava_o_evento_com_o_usuario()
    {
        var (repo, conta, pedido, eventos) = Montar(pago: 100m, txid: "cr-qr-50");
        var remover = new List<CobrancaPixObsoleta>();

        await ContaReceberDoPedido.AjustarAoSaldoAsync(repo, SaldoComBaixaDaConta.SemEstorno(), pedido, Usuario, remover, CancellationToken.None);

        conta.Status.Should().Be(StatusContaFinanceira.Cancelada);
        // #3784: a empresa e a parcela vao junto para o aviso de Pix pago sem registro.
        remover.Should().Equal(new CobrancaPixObsoleta(Empresa, conta.Parcelas.First().Id, "cr-qr-50"));
        conta.Parcelas.First().EfiTxid.Should().BeNull();
        eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Cancelada && e.UsuarioId == Usuario);
        eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.PixLimpado && e.Descricao!.Contains("cr-qr-50"));
    }

    [Fact]
    public async Task Parcela_ajustada_para_menos_retira_o_pix_do_valor_antigo_e_grava_o_evento_com_o_usuario()
    {
        var (repo, conta, pedido, eventos) = Montar(pago: 30m, txid: "cr-qr-100");
        var remover = new List<CobrancaPixObsoleta>();

        await ContaReceberDoPedido.AjustarAoSaldoAsync(repo, SaldoComBaixaDaConta.SemEstorno(), pedido, Usuario, remover, CancellationToken.None);

        conta.Parcelas.First().Valor.Should().Be(70m);
        remover.Select(r => r.Txid).Should().Equal("cr-qr-100");
        conta.Parcelas.First().EfiTxid.Should().BeNull();
        var ajuste = eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.ParcelaAjustada).Subject;
        (ajuste.UsuarioId, ajuste.ValorAntes, ajuste.ValorDepois).Should().Be((Usuario, "100.00", "70.00"));
    }

    [Fact]
    public async Task Conta_reaberta_grava_o_evento_com_o_usuario_e_nao_mexe_em_pix()
    {
        var (repo, conta, pedido, eventos) = Montar(pago: 0m, txid: null);
        conta.Cancelar(GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido, null);
        var remover = new List<CobrancaPixObsoleta>();

        await ContaReceberDoPedido.AjustarAoSaldoAsync(repo, SaldoComBaixaDaConta.SemEstorno(), pedido, Usuario, remover, CancellationToken.None);

        conta.Status.Should().NotBe(StatusContaFinanceira.Cancelada);
        remover.Should().BeEmpty();
        eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Reaberta && e.UsuarioId == Usuario);
    }

    [Fact]
    public async Task Conta_sem_pix_nao_pede_remocao()
    {
        var (repo, _, pedido, eventos) = Montar(pago: 100m, txid: null);
        var remover = new List<CobrancaPixObsoleta>();

        await ContaReceberDoPedido.AjustarAoSaldoAsync(repo, SaldoComBaixaDaConta.SemEstorno(), pedido, Usuario, remover, CancellationToken.None);

        remover.Should().BeEmpty();
        eventos.Should().NotContain(e => e.TipoEvento == TipoEventoContaFinanceira.PixLimpado);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // #3783: o prazo do HttpClient chega como TaskCanceledException
    public async Task Remocao_depois_do_commit_chama_a_efi_e_a_falha_nao_propaga(bool estourouOPrazo)
    {
        var pix = Substitute.For<IEfiPixService>();
        pix.ConsultarCobrancaAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => new EfiCobrancaStatusResult(ci.ArgAt<string>(0), EfiCobrancaStatus.Ativa));
        pix.CancelarCobrancaAsync("falha", Arg.Any<CancellationToken>()).Returns(Task.FromException(estourouOPrazo ? new TaskCanceledException() : new HttpRequestException("efi")));
        var remocao = RemocaoCobrancaPixTeste.Criar(pix);

        await remocao.RemoverAsync([Obsoleta("falha"), Obsoleta("ok")]);

        await pix.Received(1).CancelarCobrancaAsync("ok", Arg.Any<CancellationToken>());
    }

    /// <summary>#3784: a Efi que nao confirma o cancelamento deixa o QR pagavel, e o webhook nao acharia a parcela: a operacao recebe o aviso.</summary>
    [Fact]
    public async Task Remocao_que_a_Efi_nao_confirma_avisa_a_operacao_que_o_qr_segue_pagavel()
    {
        var pix = Substitute.For<IEfiPixService>();
        pix.ConsultarCobrancaAsync(TxidReal, Arg.Any<CancellationToken>()).Returns(new EfiCobrancaStatusResult(TxidReal, EfiCobrancaStatus.Ativa));
        pix.CancelarCobrancaAsync(TxidReal, Arg.Any<CancellationToken>()).Returns(Task.FromException(new HttpRequestException("efi")));
        var (notificador, uow, parcela) = (Substitute.For<INotificadorService>(), Substitute.For<IUnitOfWork>(), Guid.NewGuid());

        await RemocaoCobrancaPixTeste.Criar(pix, notificador: notificador, uow: uow).RemoverAsync([new(Empresa, parcela, TxidReal)]);

        await notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.AlertaOperacao, Empresa,
            Arg.Is<string>(p => p.Contains(CodigosAviso.PixPagoSemRegistro) && p.Contains(TxidReal) && p.Contains("cancelamento")), parcela,
            Arg.Any<CancellationToken>(), Arg.Is<string?>(c => c != null && c.Contains(":aberto-")));
        await uow.Received(1).CommitAsync();
    }

    /// <summary>
    /// #3783: a parcela que reabre pode trazer um Pix ja pago. Nao ha QR vivo: o alerta de erro fica para quando ha.
    /// #3784: o dinheiro entrou e a parcela perdeu o txid, entao a conciliacao nao acha onde lancar: a operacao recebe o aviso.
    /// </summary>
    [Fact]
    public async Task Remocao_de_pix_ja_pago_avisa_a_operacao_e_nao_diz_que_o_qr_segue_pagavel()
    {
        var pix = Substitute.For<IEfiPixService>();
        pix.ConsultarCobrancaAsync(TxidReal, Arg.Any<CancellationToken>()).Returns(new EfiCobrancaStatusResult(TxidReal, EfiCobrancaStatus.Concluida));
        var log = Substitute.For<ILogger<RemocaoCobrancaPix>>();
        var (notificador, uow, parcela) = (Substitute.For<INotificadorService>(), Substitute.For<IUnitOfWork>(), Guid.NewGuid());

        await RemocaoCobrancaPixTeste.Criar(pix, log, notificador, uow).RemoverAsync([new(Empresa, parcela, TxidReal)]);

        await pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
        log.ReceivedCalls().Select(c => c.GetArguments()[0]).Should().Equal(LogLevel.Warning);
        await notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.AlertaOperacao, Empresa,
            Arg.Is<string>(p => p.Contains(CodigosAviso.PixPagoSemRegistro) && p.Contains(TxidReal)), parcela,
            Arg.Any<CancellationToken>(), Arg.Is<string?>(c => c != null && c.Contains(":pago-")));
        await uow.Received(1).CommitAsync();
    }

    /// <summary>#3833: a Efi nao conhece o txid (404): nada a cancelar nem a avisar; so o log de aviso com o txid.</summary>
    [Fact]
    public async Task Remocao_de_pix_que_a_Efi_nao_encontra_nao_cancela_nem_avisa_a_operacao()
    {
        var pix = Substitute.For<IEfiPixService>();
        pix.ConsultarCobrancaAsync(TxidReal, Arg.Any<CancellationToken>()).Returns(new EfiCobrancaStatusResult(TxidReal, EfiCobrancaStatus.NaoEncontrada));
        var log = Substitute.For<ILogger<RemocaoCobrancaPix>>();
        var (notificador, uow, parcela) = (Substitute.For<INotificadorService>(), Substitute.For<IUnitOfWork>(), Guid.NewGuid());

        await RemocaoCobrancaPixTeste.Criar(pix, log, notificador, uow).RemoverAsync([new(Empresa, parcela, TxidReal)]);

        await pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
        await notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default, default);
        await uow.DidNotReceive().CommitAsync();
        log.ReceivedCalls().Select(c => c.GetArguments()[0]).Should().NotContain(LogLevel.Error);
    }

    /// <summary>#3784: a remocao roda depois do commit; a requisicao que caiu nao deixa o QR obsoleto pagavel.</summary>
    [Fact]
    public async Task Remocao_depois_do_commit_vai_ate_o_fim_com_a_requisicao_cancelada()
    {
        var pix = Substitute.For<IEfiPixService>();
        pix.ConsultarCobrancaAsync("cr-antigo", Arg.Any<CancellationToken>()).Returns(ci => ci.ArgAt<CancellationToken>(1).IsCancellationRequested
            ? Task.FromCanceled<EfiCobrancaStatusResult>(ci.ArgAt<CancellationToken>(1))
            : Task.FromResult(new EfiCobrancaStatusResult("cr-antigo", EfiCobrancaStatus.Ativa)));
        var quitacao = QuitacaoPedidoTeste.Criar(Substitute.For<IPedidoRepository>(), remocaoPix: RemocaoCobrancaPixTeste.Criar(pix));
        quitacao.CobrancasPixARemover.Add(Obsoleta("cr-antigo"));
        using var requisicao = new CancellationTokenSource();
        await requisicao.CancelAsync();

        await quitacao.PublicarAsync(Empresa, null, requisicao.Token);

        await pix.Received(1).CancelarCobrancaAsync("cr-antigo", Arg.Any<CancellationToken>());
    }

    private static CobrancaPixObsoleta Obsoleta(string txid) => new(Empresa, Guid.NewGuid(), txid);
}
