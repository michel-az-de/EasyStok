using System.Text.Json;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Notifications.Agendamento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Notifications;

/// <summary>
/// #3892: o console reagenda ou desagenda o pedido e o lembrete do celular (que lê o <c>Order</c> ligado ao pedido)
/// segue a data nova, de ponta a ponta com o caso de uso real e o tick.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ReagendamentoDoConsoleNoLembreteTests(PostgreSqlDatabaseFixture fixture)
{
    private readonly MotorNotificacoesSuporte _s = new(fixture);
    private static readonly DateTime Carimbo = new(2026, 3, 9, 12, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task Reagendar_no_console_leva_a_data_ao_Order_e_o_tick_manda_o_lembrete_da_data_nova()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var nova = DateTime.UtcNow.Date.AddDays(4).AddHours(15).AddMinutes(30);
        var (pedido, orderId) = await SemearAsync(empresa, antiga);

        await AlterarAsync(empresa, pedido, nova);
        await TickAsync(nova.AddMinutes(-30));

        var eventos = await _s.LerEventosDaEmpresaAsync(empresa);
        eventos.Select(e => e.Tipo).Should().BeEquivalentTo([TipoEventoNotificacao.PedidoAgendadoEm1Hora]);
        eventos.Single().PayloadJson.Should().Contain($"{nova:yyyy-MM-ddTHH:mm:ss}", "o lembrete é da data nova");
        var order = await LerOrderAsync(orderId);
        order.ScheduledDeliveryAt.Should().Be(nova);
        order.LastDeviceId.Should().Be(Order.AlteradoPeloConsole, "o pull do aparelho de origem traz a data nova");
        order.AgendamentoNotificado1hEm.Should().Be(nova.AddMinutes(-30), "o carimbo novo veio do tick, não da data velha");
    }

    [SkippableFact]
    public async Task Tirar_o_agendamento_no_console_desliga_os_lembretes_do_Order()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedido, orderId) = await SemearAsync(empresa, antiga);

        await AlterarAsync(empresa, pedido, null);
        await TickAsync(antiga.AddMinutes(-30));

        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().BeEmpty("sem data não há lembrete");
        (await LerOrderAsync(orderId)).ScheduledDeliveryAt.Should().BeNull();
    }

    [SkippableFact]
    public async Task Salvar_o_console_sem_mudar_a_data_nao_atropela_o_reagendamento_do_celular()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var agendado = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedido, orderId) = await SemearAsync(empresa, agendado);
        var reagendadoNoCelular = agendado.AddDays(1);
        await using (var db = fixture.CreateDbContext())
        {
            var o = await db.Set<Order>().IgnoreQueryFilters().SingleAsync(x => x.Id == orderId);
            o.Reagendar(reagendadoNoCelular);
            await db.SaveChangesAsync();
        }

        await AlterarAsync(empresa, pedido, agendado);

        (await LerOrderAsync(orderId)).ScheduledDeliveryAt.Should().Be(reagendadoNoCelular);
    }

    [SkippableFact]
    public async Task Order_ainda_nao_ligado_recebe_a_data_pelo_MobileOrderId()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var nova = antiga.AddDays(1);
        var (pedido, orderId) = await SemearAsync(empresa, antiga, ligarOrder: false);

        await AlterarAsync(empresa, pedido, nova);

        (await LerOrderAsync(orderId)).ScheduledDeliveryAt.Should().Be(nova);
    }

    [SkippableFact]
    public async Task Order_com_o_MobileOrderId_mas_ligado_a_outro_pedido_fica_intacto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var antiga = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedido, orderId) = await SemearAsync(empresa, antiga, ligarOrder: false);
        await using (var db = fixture.CreateDbContext())
        {
            var o = await db.Set<Order>().IgnoreQueryFilters().SingleAsync(x => x.Id == orderId);
            o.ErpPedidoId = Guid.NewGuid();
            await db.SaveChangesAsync();
        }

        await AlterarAsync(empresa, pedido, antiga.AddDays(1));

        var order = await LerOrderAsync(orderId);
        order.ScheduledDeliveryAt.Should().Be(antiga);
        order.AgendamentoNotificado1hEm.Should().Be(Carimbo);
        order.LastDeviceId.Should().Be("aparelho-origem");
    }

    [SkippableTheory]
    [InlineData("pronto")]
    [InlineData("saiu_para_entrega")]
    [InlineData("entregue")]
    [InlineData("cancelado")]
    public async Task Pedido_que_o_console_encerrou_nao_recebe_lembrete_e_reativado_volta_a_receber(string status)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        // #3918: o console só grava o status no Pedido; o Order ligado segue "aguardando".
        var empresa = await _s.SemearEmpresaAsync();
        var entrega = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedido, orderId) = await SemearAsync(empresa, entrega, carimbado: false);
        await GravarStatusDoPedidoAsync(pedido, status);

        await TickAsync(entrega.AddMinutes(-40));

        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().BeEmpty($"o console já pôs o pedido em {status}");
        var order = await LerOrderAsync(orderId);
        order.AgendamentoNotificadoDiaEm.Should().BeNull("sem carimbo, o pedido reativado ainda é lembrado");
        order.AgendamentoNotificado1hEm.Should().BeNull();

        await GravarStatusDoPedidoAsync(pedido, "preparando");
        await TickAsync(entrega.AddMinutes(-30));

        (await _s.LerEventosDaEmpresaAsync(empresa)).Select(e => e.Tipo)
            .Should().BeEquivalentTo([TipoEventoNotificacao.PedidoAgendadoEm1Hora]);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Order_ainda_nao_ligado_nao_recebe_lembrete_do_pedido_encerrado_no_console(bool eco)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        // #3918: sem ErpPedidoId, o Pedido é achado pelo MobileOrderId ou, no eco do pull, pelo próprio id.
        var empresa = await _s.SemearEmpresaAsync();
        var entrega = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedido, _) = await SemearAsync(empresa, entrega, ligarOrder: false, carimbado: false, eco: eco);
        await GravarStatusDoPedidoAsync(pedido, "cancelado");

        await TickAsync(entrega.AddMinutes(-40));
        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().BeEmpty("o console cancelou o pedido");

        await GravarStatusDoPedidoAsync(pedido, "preparando");
        await TickAsync(entrega.AddMinutes(-30));
        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().ContainSingle("o pedido ativo sem vínculo continua sendo lembrado");
    }

    [SkippableFact]
    public async Task O_lembrete_leva_a_hora_da_entrega_em_Brasilia()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var entrega = DateTime.UtcNow.Date.AddDays(3).AddHours(18).AddMinutes(30);
        await SemearAsync(empresa, entrega, carimbado: false);

        await TickAsync(entrega.AddMinutes(-30));

        var payload = JsonDocument.Parse((await _s.LerEventosDaEmpresaAsync(empresa)).Single().PayloadJson).RootElement;
        payload.TryGetProperty("horaEntrega", out var hora).Should().BeTrue("o template mostra a hora local, não o instante UTC");
        hora.GetString().Should().Be("15:30");
    }

    [SkippableFact]
    public async Task Lembrete_cujo_carimbo_se_perdeu_nao_repete_a_mensagem_e_a_data_nova_manda_outra()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await _s.SemearCatalogoGlobalAsync(TipoEventoNotificacao.PedidoAgendadoEm1Hora, CanalNotificacao.Push);
        var empresa = await _s.SemearEmpresaAsync();
        var entrega = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedido, orderId) = await SemearAsync(empresa, entrega, carimbado: false);
        await TickAsync(entrega.AddMinutes(-40));
        (await _s.LerMensagensDaEmpresaAsync(empresa)).Should().HaveCount(1);

        // #3918: o evento foi gravado e o UPDATE do carimbo falhou.
        await using (var db = fixture.CreateDbContext())
            await db.Set<Order>().IgnoreQueryFilters().Where(o => o.Id == orderId)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.AgendamentoNotificado1hEm, (DateTime?)null));
        await TickAsync(entrega.AddMinutes(-39));

        (await _s.LerMensagensDaEmpresaAsync(empresa)).Should().HaveCount(1, "é o mesmo aviso da mesma entrega");
        (await LerOrderAsync(orderId)).AgendamentoNotificado1hEm.Should().Be(entrega.AddMinutes(-39), "a repetição refaz o carimbo");

        await AlterarAsync(empresa, pedido, entrega.AddHours(2));
        await TickAsync(entrega.AddHours(2).AddMinutes(-30));

        (await _s.LerMensagensDaEmpresaAsync(empresa)).Should().HaveCount(2, "a entrega reagendada tem o próprio aviso");
    }

    [SkippableTheory]
    [InlineData("reagendado")]
    [InlineData("cancelado no console")]
    [InlineData("cancelado no celular")]
    public async Task Pedido_que_muda_durante_a_rodada_nao_recebe_o_lembrete_da_leitura_velha(string mudanca)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        // #3918: dois candidatos lidos juntos; enquanto o aviso do primeiro sai, os dois mudam. O segundo não pode sair.
        var empresa = await _s.SemearEmpresaAsync();
        var entrega = DateTime.UtcNow.Date.AddDays(3).AddHours(15);
        var (pedidoA, _) = await SemearAsync(empresa, entrega, carimbado: false);
        var (pedidoB, _) = await SemearAsync(empresa, entrega, carimbado: false);
        Guid[] pedidos = [pedidoA, pedidoB];
        var avisos = 0;
        var notificador = Substitute.For<INotificadorService>();
        notificador.PublicarEventoAsync(default, default, default, default!).ReturnsForAnyArgs(async chamada =>
        {
            if (chamada.ArgAt<Guid>(1) != empresa || ++avisos > 1) return;
            await using var db = fixture.CreateDbContext();
            var orders = db.Set<Order>().IgnoreQueryFilters().Where(o => pedidos.Contains(o.ErpPedidoId!.Value));
            if (mudanca == "reagendado") await orders.ExecuteUpdateAsync(s => s.SetProperty(o => o.ScheduledDeliveryAt, entrega.AddDays(5)));
            else if (mudanca == "cancelado no celular") await orders.ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "cancelado"));
            else foreach (var pedido in pedidos) await GravarStatusDoPedidoAsync(pedido, "cancelado");
        });

        await TickAsync(entrega.AddMinutes(-30), s => s.AddScoped(_ => notificador));

        avisos.Should().Be(1, $"o segundo pedido foi {mudanca} antes do disparo dele");
    }

    private async Task GravarStatusDoPedidoAsync(Guid pedido, string status)
    {
        await using var db = fixture.CreateDbContext();
        await db.Pedidos.IgnoreQueryFilters().Where(p => p.Id == pedido)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, status));
    }

    private async Task AlterarAsync(Guid empresa, Guid pedido, DateTime? data)
    {
        await using var provider = _s.ConstruirProviderDaApi(papelRls: false, empresa);
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresa);
        var resultado = await scope.ServiceProvider.GetRequiredService<AlterarAgendamentoPedidoUseCase>()
            .ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresa, pedido, data));
        resultado.Should().NotBeNull();
    }

    private async Task TickAsync(DateTime agoraUtc, Action<IServiceCollection>? ajustar = null)
    {
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true, ajustar: ajustar);
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance,
            new RelogioManual(new DateTimeOffset(DateTime.SpecifyKind(agoraUtc, DateTimeKind.Utc))));
        await tick.ExecutarAsync(CancellationToken.None);
    }

    private async Task<(Guid Pedido, string Order)> SemearAsync(Guid empresa, DateTime entrega, bool ligarOrder = true, bool carimbado = true, bool eco = false)
    {
        var pedido = Pedido.Criar(empresa);
        pedido.AgendadoParaEm = entrega;
        pedido.MobileOrderId = eco ? null : $"ord-{Guid.NewGuid():N}";
        DateTime? carimbo = carimbado ? Carimbo : null;
        var order = new Order
        {
            Id = pedido.MobileOrderId ?? pedido.Id.ToString(), ClientSnapshotName = "Maria", Status = "aguardando", EmpresaId = empresa,
            ErpPedidoId = ligarOrder ? pedido.Id : null, ScheduledDeliveryAt = entrega, LastDeviceId = "aparelho-origem",
            AgendamentoNotificadoDiaEm = carimbo, AgendamentoNotificado1hEm = carimbo, AgendamentoNotificado10minEm = carimbo
        };
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.Pedidos.Add(pedido);
        db.Set<Order>().Add(order);
        await db.SaveChangesAsync();
        return (pedido.Id, order.Id);
    }

    private async Task<Order> LerOrderAsync(string id)
    {
        await using var db = fixture.CreateDbContext();
        return await db.Set<Order>().AsNoTracking().IgnoreQueryFilters().SingleAsync(o => o.Id == id);
    }
}
