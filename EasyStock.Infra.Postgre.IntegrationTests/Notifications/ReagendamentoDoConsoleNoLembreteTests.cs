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

    private async Task AlterarAsync(Guid empresa, Guid pedido, DateTime? data)
    {
        await using var provider = _s.ConstruirProviderDaApi(papelRls: false, empresa);
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresa);
        var resultado = await scope.ServiceProvider.GetRequiredService<AlterarAgendamentoPedidoUseCase>()
            .ExecuteAsync(new AlterarAgendamentoPedidoCommand(empresa, pedido, data));
        resultado.Should().NotBeNull();
    }

    private async Task TickAsync(DateTime agoraUtc)
    {
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true);
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance,
            new RelogioManual(new DateTimeOffset(DateTime.SpecifyKind(agoraUtc, DateTimeKind.Utc))));
        await tick.ExecutarAsync(CancellationToken.None);
    }

    private async Task<(Guid Pedido, string Order)> SemearAsync(Guid empresa, DateTime entrega, bool ligarOrder = true)
    {
        var pedido = Pedido.Criar(empresa);
        pedido.AgendadoParaEm = entrega;
        pedido.MobileOrderId = $"ord-{Guid.NewGuid():N}";
        var order = new Order
        {
            Id = pedido.MobileOrderId, ClientSnapshotName = "Maria", Status = "aguardando", EmpresaId = empresa,
            ErpPedidoId = ligarOrder ? pedido.Id : null, ScheduledDeliveryAt = entrega, LastDeviceId = "aparelho-origem",
            AgendamentoNotificadoDiaEm = Carimbo, AgendamentoNotificado1hEm = Carimbo, AgendamentoNotificado10minEm = Carimbo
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
