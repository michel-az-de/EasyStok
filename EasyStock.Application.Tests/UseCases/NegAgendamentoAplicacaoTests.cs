using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Application.UseCases.RemoverPagamentoPedido;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>Bateria negativa do agendamento. Cada teste afirma o comportamento CORRETO (vermelho = bug).</summary>
public class NegAgendamentoAplicacaoTests
{
    private static readonly DateOnly Dia = new(2026, 12, 10);
    private readonly IPedidoRepository _pedidos = Substitute.For<IPedidoRepository>();

    private AlterarAgendamentoPedidoUseCase Alterar(IPedidoRepository repo) => new(repo,
        Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<PedidoResult?>(),
        Substitute.For<ILogger<AlterarAgendamentoPedidoUseCase>>(),
        new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()),
        Substitute.For<IVagaOcupadaRepository>());

    private static JanelaEntrega Janela(DateOnly data, TimeOnly inicio, TimeOnly fim) =>
        JanelaEntrega.Criar(Guid.NewGuid(), (int)data.DayOfWeek, inicio, fim, 5, "Neg");

    private Pedido PedidoNoRepo()
    {
        var p = Pedido.Criar(Guid.NewGuid());
        _pedidos.GetByIdWithDetailsAsync(p.EmpresaId, p.Id).Returns(p);
        return p;
    }

    [Fact]
    public void N01_agora_exatamente_no_fim_da_janela_ja_passou() =>
        Janela(Dia, new(14, 0), new(18, 0)).MotivoDeTempoEm(Dia, HorarioBrasil.InstanteUtc(Dia, new(18, 0)), 0)
            .Should().Be(DisponibilidadeDaJanela.JaPassou);

    [Fact]
    public void N02_borda_do_prazo_minimo()
    {
        var j = Janela(Dia, new(14, 0), new(18, 0));
        j.MotivoDeTempoEm(Dia, HorarioBrasil.InstanteUtc(Dia, new(13, 0)), 60).Should().Be(DisponibilidadeDaJanela.Atende);
        j.MotivoDeTempoEm(Dia, HorarioBrasil.InstanteUtc(Dia, new(13, 1)), 60).Should().Be(DisponibilidadeDaJanela.AbaixoDoPrazo);
    }

    [Fact]
    public void N03_avalia_pelo_dia_de_Sao_Paulo_e_nao_pelo_UTC()
    {
        var agora = new DateTime(2026, 12, 10, 2, 30, 0, DateTimeKind.Utc); // 23:30 de 09/12 em SP
        Janela(Dia, new(8, 0), new(9, 0)).MotivoDeTempoEm(Dia, agora, 480).Should().Be(DisponibilidadeDaJanela.Atende);
        var vespera = Dia.AddDays(-1);
        Janela(vespera, new(8, 0), new(9, 0)).MotivoDeTempoEm(vespera, agora, 0).Should().Be(DisponibilidadeDaJanela.JaPassou);
    }

    [Fact]
    public void N04_sinal_exige_dois_dias_de_Sao_Paulo()
    {
        var agora = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        PlanoPagamentoEncomenda.TemSinal(HorarioBrasil.InstanteUtc(Dia.AddDays(1), new(23, 59)), agora).Should().BeFalse();
        PlanoPagamentoEncomenda.TemSinal(HorarioBrasil.InstanteUtc(Dia.AddDays(2), new(0, 0)), agora).Should().BeTrue();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task N06_alterar_para_o_passado_mantem_a_data_anterior(int minutos)
    {
        var p = PedidoNoRepo();
        var anterior = DateTime.UtcNow.AddDays(3);
        p.AgendadoParaEm = anterior;
        await FluentActions.Invoking(() => Alterar(_pedidos).ExecuteAsync(new(p.EmpresaId, p.Id, DateTime.UtcNow.AddMinutes(minutos))))
            .Should().ThrowAsync<UseCaseValidationException>().WithMessage("*futuro*");
        p.AgendadoParaEm.Should().Be(anterior);
        await _pedidos.DidNotReceive().UpdateAsync(Arg.Any<Pedido>());
    }

    [Fact]
    public async Task N07_data_sem_fuso_vale_como_UTC_contrato_atual()
    {
        var p = PedidoNoRepo();
        var data = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(10).AddHours(14), DateTimeKind.Unspecified);
        await Alterar(_pedidos).ExecuteAsync(new(p.EmpresaId, p.Id, data));
        p.AgendadoParaEm.Should().Be(DateTime.SpecifyKind(data, DateTimeKind.Utc));
    }

    [Fact]
    public async Task N08_alterar_para_2099_e_recusado()
    {
        var p = PedidoNoRepo();
        await FluentActions.Invoking(() => Alterar(_pedidos).ExecuteAsync(
                new(p.EmpresaId, p.Id, new DateTime(2099, 1, 1, 15, 0, 0, DateTimeKind.Utc))))
            .Should().ThrowAsync<UseCaseValidationException>("data de 2099 e erro de digitacao (M-03)");
    }

    [Fact]
    public async Task N42_B06_historico_mostra_a_hora_de_Brasilia()
    {
        var p = PedidoNoRepo();
        PedidoEvento? evento = null;
        await _pedidos.AddEventoAsync(Arg.Do<PedidoEvento>(e => evento = e));
        var dia = HorarioBrasil.DataOperacional(DateTime.UtcNow).AddDays(10);
        await Alterar(_pedidos).ExecuteAsync(new(p.EmpresaId, p.Id, HorarioBrasil.InstanteUtc(dia, new(14, 0))));
        evento.Should().NotBeNull();
        evento!.Detalhes.Should().Contain($"{dia:dd/MM/yyyy} 14:00", "o operador escolheu 14:00 de Sao Paulo");
    }

    [Fact]
    public async Task N32_B03_sinal_manual_depois_de_reagendar_para_amanha_vai_a_fila()
    {
        var f = Encomenda();
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        await ReagendarAsync(f, f.Pedido.CriadoEm.AddDays(1));
        await Pagar(f).ExecuteAsync(new(f.EmpresaId, f.Pedido.Id, "pix", PlanoPagamentoEncomenda.Sinal(f.Pedido.Total.Valor)));
        f.Pedido.TotalPago.Should().Be(PlanoPagamentoEncomenda.Sinal(f.Pedido.Total.Valor));
        f.Pedido.Status.Should().Be(StatusPedidoMapper.Aguardando, "o cliente pagou o sinal combinado");
    }

    [Fact]
    public async Task N33_B03_remover_sinal_depois_de_reagendar_volta_a_aguardar_pagamento()
    {
        var f = Encomenda();
        await Pagar(f).ExecuteAsync(new(f.EmpresaId, f.Pedido.Id, "pix", PlanoPagamentoEncomenda.Sinal(f.Pedido.Total.Valor)));
        f.Pedido.Status.Should().Be(StatusPedidoMapper.Aguardando, "precondicao: o sinal leva a fila");
        await ReagendarAsync(f, f.Pedido.CriadoEm.AddDays(1));
        var remover = new RemoverPagamentoPedidoUseCase(f.PedidoRepo, f.CobrancaRepo, f.Uow, NullLogger<RemoverPagamentoPedidoUseCase>.Instance,
            QuitacaoPedidoTeste.Criar(f.PedidoRepo, f.CobrancaRepo, f.ConversaRepo, f.ImpressaoRepo, f.Publicador, f.OperacaoEventos, f.PrazoQueries),
            f.CaixaRepo);
        await remover.ExecuteAsync(new RemoverPagamentoPedidoCommand(f.EmpresaId, f.Pedido.Id, f.Pedido.Pagamentos.Single().Id));
        f.Pedido.TotalPago.Should().Be(0m);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento, "sem nada pago a encomenda sai da fila");
    }

    private static CobrancaPedidoFixture Encomenda()
    {
        var f = new CobrancaPedidoFixture();
        f.Pedido.CriadoEm = DateTime.UtcNow;
        f.Pedido.AgendadoParaEm = f.Pedido.CriadoEm.AddDays(5);
        f.AdicionarNaEntrega();
        return f;
    }

    private async Task ReagendarAsync(CobrancaPedidoFixture f, DateTime novaData)
    {
        f.PedidoRepo.GetByIdWithDetailsAsync(f.EmpresaId, f.Pedido.Id).Returns(f.Pedido);
        await Alterar(f.PedidoRepo).ExecuteAsync(new(f.EmpresaId, f.Pedido.Id, novaData));
        f.Pedido.AgendadoParaEm.Should().Be(novaData, "precondicao: reagendado");
    }

    private static RegistrarPagamentoPedidoUseCase Pagar(CobrancaPedidoFixture f) =>
        new(f.PedidoRepo, f.Uow, NullLogger<RegistrarPagamentoPedidoUseCase>.Instance,
            new CalculadoraInicioPrevistoPedido(f.PrazoQueries),
            QuitacaoPedidoTeste.Criar(f.PedidoRepo, f.CobrancaRepo, f.ConversaRepo, f.ImpressaoRepo, f.Publicador, f.OperacaoEventos, f.PrazoQueries));
}
