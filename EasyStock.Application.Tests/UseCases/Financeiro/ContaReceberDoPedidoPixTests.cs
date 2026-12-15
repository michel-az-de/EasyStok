using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>#3759: a conta do pedido cancelada, reaberta ou ajustada grava o evento com o usuario e retira o Pix obsoleto.</summary>
public class ContaReceberDoPedidoPixTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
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
        var remover = new List<string>();

        await ContaReceberDoPedido.AjustarAoSaldoAsync(repo, null, pedido, Usuario, remover, CancellationToken.None);

        conta.Status.Should().Be(StatusContaFinanceira.Cancelada);
        remover.Should().Equal("cr-qr-50");
        conta.Parcelas.First().EfiTxid.Should().BeNull();
        eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Cancelada && e.UsuarioId == Usuario);
        eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.PixLimpado && e.Descricao!.Contains("cr-qr-50"));
    }

    [Fact]
    public async Task Parcela_ajustada_para_menos_retira_o_pix_do_valor_antigo_e_grava_o_evento_com_o_usuario()
    {
        var (repo, conta, pedido, eventos) = Montar(pago: 30m, txid: "cr-qr-100");
        var remover = new List<string>();

        await ContaReceberDoPedido.AjustarAoSaldoAsync(repo, null, pedido, Usuario, remover, CancellationToken.None);

        conta.Parcelas.First().Valor.Should().Be(70m);
        remover.Should().Equal("cr-qr-100");
        conta.Parcelas.First().EfiTxid.Should().BeNull();
        var ajuste = eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.ParcelaAjustada).Subject;
        (ajuste.UsuarioId, ajuste.ValorAntes, ajuste.ValorDepois).Should().Be((Usuario, "100.00", "70.00"));
    }

    [Fact]
    public async Task Conta_reaberta_grava_o_evento_com_o_usuario_e_nao_mexe_em_pix()
    {
        var (repo, conta, pedido, eventos) = Montar(pago: 0m, txid: null);
        conta.Cancelar(GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido, null);
        var remover = new List<string>();

        await ContaReceberDoPedido.AjustarAoSaldoAsync(repo, null, pedido, Usuario, remover, CancellationToken.None);

        conta.Status.Should().NotBe(StatusContaFinanceira.Cancelada);
        remover.Should().BeEmpty();
        eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Reaberta && e.UsuarioId == Usuario);
    }

    [Fact]
    public async Task Conta_sem_pix_nao_pede_remocao()
    {
        var (repo, _, pedido, eventos) = Montar(pago: 100m, txid: null);
        var remover = new List<string>();

        await ContaReceberDoPedido.AjustarAoSaldoAsync(repo, null, pedido, Usuario, remover, CancellationToken.None);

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
        var remocao = new RemocaoCobrancaPix(pix, NullLogger<RemocaoCobrancaPix>.Instance);

        await remocao.RemoverAsync(["falha", "ok"], CancellationToken.None);

        await pix.Received(1).CancelarCobrancaAsync("ok", Arg.Any<CancellationToken>());
    }

    /// <summary>#3783: a parcela que reabre pode trazer um Pix ja pago. Nao ha QR vivo: o alerta de erro fica para quando ha.</summary>
    [Fact]
    public async Task Remocao_de_pix_ja_pago_pede_para_conferir_a_baixa_e_nao_diz_que_o_qr_segue_pagavel()
    {
        var pix = Substitute.For<IEfiPixService>();
        pix.ConsultarCobrancaAsync("pago", Arg.Any<CancellationToken>()).Returns(new EfiCobrancaStatusResult("pago", EfiCobrancaStatus.Concluida));
        var log = Substitute.For<ILogger<RemocaoCobrancaPix>>();

        await new RemocaoCobrancaPix(pix, log).RemoverAsync(["pago"], CancellationToken.None);

        await pix.DidNotReceiveWithAnyArgs().CancelarCobrancaAsync(default!, default);
        log.ReceivedCalls().Select(c => c.GetArguments()[0]).Should().Equal(LogLevel.Warning);
    }
}
