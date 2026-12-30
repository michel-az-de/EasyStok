using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #1717-5: o pedido pago e cancelado pelo console não registrava a devolução a fazer. O cancelamento grava na
/// trilha quanto há a devolver e a consulta de devoluções (Ficha › Devoluções) devolve o mesmo valor. Nada é
/// estornado sozinho: é o registro do que falta acertar com o cliente.
/// </summary>
public class CancelamentoComRecebidoTests
{
    [Fact]
    public async Task Cancelar_com_recebido_registra_a_devolucao_a_fazer_e_a_consulta_mostra_o_valor()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.AdicionarPagamento("pix-direto", 25m);

        await Cancelar(f).ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id, Motivo: "Cliente desistiu",
            NivelSolicitante: NivelAcesso.Gerente));

        var evento = f.Eventos.Should().ContainSingle(e => e.Tipo == CancelarPedidoUseCase.EventoDevolucaoAFazer).Subject;
        evento.Detalhes.Should().Contain(25m.ToString("C", Cultura.PtBr));
        (await Consultar(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id)).ADevolver.Should().Be(25m);
    }

    /// <summary>#3802: baixa na conta a receber é dinheiro do pedido: cancelar exige o nível de quem cancela pedido com dinheiro.</summary>
    [Theory]
    [InlineData(NivelAcesso.Operador, true)]
    [InlineData(NivelAcesso.Gerente, false)]
    public async Task Pedido_so_com_baixa_na_conta_conta_como_pedido_com_pagamento_ao_cancelar(NivelAcesso nivel, bool recusa)
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns([]);
        f.ContasDoSaldo.RecebidoDaContaDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(10m);

        var cancelar = () => Cancelar(f).ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id, NivelSolicitante: nivel));

        if (recusa) await cancelar.Should().ThrowAsync<UnauthorizedAccessException>();
        else await cancelar.Should().NotThrowAsync();
        f.Eventos.Should().NotContain(e => e.Tipo == CancelarPedidoUseCase.EventoDevolucaoAFazer,
            "a baixa da conta não é dinheiro que o pedido recebeu: não há o que devolver por ele");
    }

    [Fact]
    public async Task Sem_saldos_a_devolucao_do_ifood_nao_e_descontada_duas_vezes_do_que_a_loja_devolve()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.AdicionarPagamento("IFOOD-1", 60m, metodo: "ifood");
        f.AdicionarPagamento(null, 40m, metodo: "dinheiro");
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns([new PedidoEstornoManual { Id = Guid.NewGuid(), EmpresaId = f.EmpresaId, PedidoId = f.Pedido.Id,
                PagamentoId = f.Pedido.Pagamentos.First(p => p.Metodo == "ifood").Id, Valor = 60m, Metodo = "ifood", Motivo = "iFood devolveu" }]);

        await Cancelar(f).ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id, NivelSolicitante: NivelAcesso.Gerente));

        (await new ConsultarEstornosManuaisUseCase(f.PedidoRepo, f.CobrancaRepo, SaldoComBaixaDaConta.SemEstorno()).ExecuteAsync(f.EmpresaId, f.Pedido.Id)).ADevolver.Should().Be(40m);
    }

    [Fact]
    public async Task Cancelar_desconta_o_que_ja_foi_devolvido()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.AdicionarPagamento("pix-direto", 25m);
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns([new PedidoEstornoManual { Id = Guid.NewGuid(), EmpresaId = f.EmpresaId, PedidoId = f.Pedido.Id,
                PagamentoId = f.Pedido.Pagamentos.Single().Id, Valor = 10m, Metodo = "pix", Motivo = "parcial" }]);

        await Cancelar(f).ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id, NivelSolicitante: NivelAcesso.Gerente));

        f.Eventos.Should().ContainSingle(e => e.Tipo == CancelarPedidoUseCase.EventoDevolucaoAFazer)
            .Which.Detalhes.Should().Contain(15m.ToString("C", Cultura.PtBr));
        (await Consultar(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id)).ADevolver.Should().Be(15m);
    }

    [Fact]
    public async Task Cancelar_sem_recebido_nao_registra_devolucao()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns([]);

        await Cancelar(f).ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id));

        f.Eventos.Should().NotContain(e => e.Tipo == CancelarPedidoUseCase.EventoDevolucaoAFazer);
        (await Consultar(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id)).ADevolver.Should().Be(0m);
    }

    [Fact]
    public async Task Pedido_ativo_com_recebido_nao_tem_devolucao_a_fazer()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.AdicionarPagamento("pix-direto", 25m);
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns([]);

        (await Consultar(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id)).ADevolver.Should().Be(0m);
    }

    [Fact]
    public async Task Cancelar_nao_manda_devolver_o_que_o_ifood_recebeu()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.AdicionarPagamento("IFOOD-9", 40m, metodo: "ifood");
        f.AdicionarPagamento("pix-direto", 25m);
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns([]);

        await Cancelar(f).ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id, NivelSolicitante: NivelAcesso.Gerente));

        f.Eventos.Should().ContainSingle(e => e.Tipo == CancelarPedidoUseCase.EventoDevolucaoAFazer)
            .Which.Detalhes.Should().Contain(25m.ToString("C", Cultura.PtBr));
        var consulta = await Consultar(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id);
        consulta.ADevolver.Should().Be(25m);
        consulta.Pagamentos.Single(p => p.Metodo == "ifood").Should().Match<PagamentoParaDevolucao>(p => !p.Manual && p.Disponivel == 0m);
    }

    [Fact]
    public async Task Cancelar_pedido_so_do_ifood_nao_registra_devolucao()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.AdicionarPagamento("IFOOD-9", 40m, metodo: "ifood");
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns([]);

        await Cancelar(f).ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id, NivelSolicitante: NivelAcesso.Gerente));

        f.Eventos.Should().NotContain(e => e.Tipo == CancelarPedidoUseCase.EventoDevolucaoAFazer);
        (await Consultar(f).ExecuteAsync(f.EmpresaId, f.Pedido.Id)).ADevolver.Should().Be(0m);
    }

    [Fact]
    public async Task Cancelar_com_conta_paga_devolve_o_aviso_e_grava_o_evento()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.AdicionarPagamento("pix-direto", 25m);
        var conta = ContaReceber.Criar(f.EmpresaId, null, Guid.NewGuid(), "Pedido", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: f.Pedido.Id);
        // A baixa da conta (40) não é o pagamento do pedido (25): o aviso mede a da conta e manda ao Financeiro, não às Devoluções.
        var parcela = conta.AdicionarParcela(1, 40m, DateTime.UtcNow.AddDays(1));
        conta.Emitir();
        parcela.RegistrarPagamento(
            PagamentoParcela.CriarConfirmado(f.EmpresaId, TipoLadoFinanceiro.Receber, 40m, "pix", DateTime.UtcNow), DateTime.UtcNow);
        conta.AtualizarStatusPorParcelas();
        var contas = Substitute.For<IContaReceberRepository>();
        contas.GetByOrigemAsync(f.EmpresaId, OrigemContaFinanceira.Pedido, f.Pedido.Id).Returns(conta);

        var resultado = await Cancelar(f, contas).ExecuteAsync(new CancelarPedidoCommand(f.EmpresaId, f.Pedido.Id,
            Motivo: "Cliente desistiu", NivelSolicitante: NivelAcesso.Gerente));

        resultado!.Status.Should().Be(StatusPedidoMapper.Cancelado);
        var aviso = resultado.Avisos.Should().ContainSingle().Subject;
        aviso.Should().Contain(40m.ToString("C", Cultura.PtBr)).And.Contain("Financeiro").And.NotContain("Devoluções");
        f.Eventos.Should().ContainSingle(e => e.Tipo == EfeitosCancelamentoPedido.EventoAvisoCancelamento)
            .Which.Should().Match<PedidoEvento>(e => e.Detalhes == aviso && e.Origem == "sistema");
    }

    private static SaldoFinanceiroPedido Saldos(CobrancaPedidoFixture f) =>
        new(f.PedidoRepo, Substitute.For<IEstornoOnlineRepository>(), f.Creditos, f.ContasDoSaldo);

    private static ConsultarEstornosManuaisUseCase Consultar(CobrancaPedidoFixture f) => new(f.PedidoRepo, f.CobrancaRepo, Saldos(f));

    private static CancelarPedidoUseCase Cancelar(CobrancaPedidoFixture f, IContaReceberRepository? contas = null)
    {
        f.Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<PedidoResult?>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<PedidoResult?>>>()(ci.Arg<CancellationToken>()));
        var estoque = new PedidoEstoqueIntegrationService(Substitute.For<IItemEstoqueRepository>(),
            Substitute.For<IMovimentacaoEstoqueRepository>(), f.Publicador, Options.Create(new PedidoEstoqueOptions()),
            NullLogger<PedidoEstoqueIntegrationService>.Instance);
        return new CancelarPedidoUseCase(f.PedidoRepo, estoque,
            new EfeitosCancelamentoPedido(contas ?? Substitute.For<IContaReceberRepository>(), f.VagaRepo, NullLogger<EfeitosCancelamentoPedido>.Instance, SaldoComBaixaDaConta.SemEstorno()),
            f.Uow, NullLogger<CancelarPedidoUseCase>.Instance, f.CobrancaRepo, f.Publicador, f.OperacaoEventos, Saldos(f));
    }
}
