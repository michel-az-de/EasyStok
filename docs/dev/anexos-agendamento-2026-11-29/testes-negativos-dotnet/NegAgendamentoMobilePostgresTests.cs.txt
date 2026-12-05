using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Api.Services.Operacao;
using EasyStock.Application.Common;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Infra.Postgre.IntegrationTests.Storefront;

/// <summary>Sync do aparelho (dispatcher e OrderLinker reais) contra Postgres. Afirma o comportamento CORRETO.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class NegAgendamentoMobilePostgresTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static DateOnly Dia => HorarioBrasil.DataOperacional(DateTime.UtcNow).AddDays(3);

    [SkippableFact]
    public async Task N37_B01_cancelamento_pelo_celular_libera_a_vaga()
    {
        var (empresa, janela, id) = await SemearAsync();
        await using var provider = Provider();
        var ts = Ms(DateTime.UtcNow);
        await AparelhoAsync(provider, empresa, id, "aguardando", ts, null);
        var pedido = await PedidoAsync(empresa, id);
        pedido.Origem.Should().Be("mobile", "precondicao: pedido nascido no aparelho");
        await Escopo(provider, empresa, async sp => (await sp.GetRequiredService<TrocarJanelaPedidoUseCase>()
            .ExecuteAsync(new(empresa, pedido.Id, janela, Dia)))!.Alterado.Should().BeTrue("precondicao: o Console deu vaga"));
        await AparelhoAsync(provider, empresa, id, "cancelado", ts + 5000, null);
        (await PedidoAsync(empresa, id)).Status.Should().Be("cancelado", "precondicao: o cancelamento chegou ao ERP");
        await using var db = Db(empresa);
        (await db.VagasOcupadas.SingleAsync(v => v.PedidoId == pedido.Id)).LiberadoEm
            .Should().NotBeNull("I2: pedido cancelado nao pode segurar vaga");
    }

    [SkippableFact]
    public async Task N38_sync_com_agenda_passada_reenviado_nao_duplica()
    {
        var (empresa, _, id) = await SemearAsync();
        await using var provider = Provider();
        var ts = Ms(DateTime.UtcNow);
        for (var i = 0; i < 3; i++) await AparelhoAsync(provider, empresa, id, "aguardando", ts + i, DateTime.UtcNow.AddHours(-1));
        (await PedidoAsync(empresa, id)).AgendadoParaEm.Should().BeNull("agenda vencida nao agenda no ERP");
    }

    [SkippableFact]
    public async Task N39_reenvio_sem_o_campo_preserva_a_agenda()
    {
        var (empresa, _, id) = await SemearAsync();
        await using var provider = Provider();
        var ts = Ms(DateTime.UtcNow);
        var s1 = HorarioBrasil.InstanteUtc(Dia, new(14, 0));
        await AparelhoAsync(provider, empresa, id, "aguardando", ts, s1);
        await AparelhoAsync(provider, empresa, id, "aguardando", ts + 5000, null);
        (await PedidoAsync(empresa, id)).AgendadoParaEm.Should().Be(s1);
        (await EspelhoAsync(empresa, id)).Should().Be(s1);
    }

    [SkippableFact]
    public async Task N39_B08_reenvio_com_outra_data_atualiza_o_ERP()
    {
        var (empresa, _, id) = await SemearAsync();
        await using var provider = Provider();
        var ts = Ms(DateTime.UtcNow);
        var s1 = HorarioBrasil.InstanteUtc(Dia, new(14, 0));
        var s2 = s1.AddDays(2);
        await AparelhoAsync(provider, empresa, id, "aguardando", ts, s1);
        (await PedidoAsync(empresa, id)).AgendadoParaEm.Should().Be(s1, "precondicao: criado com S1");
        await AparelhoAsync(provider, empresa, id, "aguardando", ts + 5000, s2);
        (await EspelhoAsync(empresa, id)).Should().Be(s2, "precondicao: o espelho mobile aceitou S2");
        (await PedidoAsync(empresa, id)).AgendadoParaEm.Should().Be(s2, "o Pedido do ERP deve acompanhar");
    }

    private async Task<(Guid Empresa, Guid Janela, string Id)> SemearAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var sf = StorefrontEntity.Criar(empresa, $"neg-{Guid.NewGuid():N}", "Neg mobile", 0);
        sf.Ativar();
        var janela = JanelaEntrega.Criar(sf.Id, (int)Dia.DayOfWeek, new(15, 0), new(16, 0), 1, "Tarde");
        await using var db = Db(empresa);
        db.Empresas.Add(new Empresa { Id = empresa, Nome = "Neg mobile", Documento = empresa.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        db.Storefronts.Add(sf);
        db.JanelasEntrega.Add(janela);
        await db.SaveChangesAsync();
        return (empresa, janela.Id, "neg_" + Guid.NewGuid().ToString("N")[..20]);
    }

    private static Task AparelhoAsync(ServiceProvider provider, Guid empresa, string id, string status, long ts, DateTime? agenda) =>
        Escopo(provider, empresa, async sp =>
        {
            var pedido = new OrderDto(id, null, new ClientSnapshotDto("Ana", null),
                [new OrderItemDto("prod-neg", "Marmita", null, "un", 1, 10m)],
                null, 10m, status, ts, ts, ScheduledDeliveryAt: agenda is { } a ? Ms(a) : null);
            var mutation = new MutationDto($"m-{ts}-{Guid.NewGuid():N}", "dev-neg", "order.upsert", JsonSerializer.SerializeToElement(pedido, Json), ts);
            await sp.GetRequiredService<SyncMutationDispatcher>().ApplyMutationAsync(mutation, "dev-neg", "Neg", empresa, null);
            await sp.GetRequiredService<EasyStockDbContext>().SaveChangesAsync();
            await sp.GetRequiredService<OrderLinker>().ExecuteAsync([id], empresa);
        });

    private async Task<Pedido> PedidoAsync(Guid empresa, string id)
    {
        await using var db = Db(empresa);
        var lista = await db.Pedidos.AsNoTracking().Where(p => p.EmpresaId == empresa && p.MobileOrderId == id).ToListAsync();
        lista.Should().ContainSingle("o pedido do aparelho vira exatamente um Pedido do ERP");
        return lista[0];
    }

    private async Task<DateTime?> EspelhoAsync(Guid empresa, string id)
    {
        await using var db = Db(empresa);
        return await db.Set<Order>().IgnoreQueryFilters().Where(o => o.Id == id).Select(o => o.ScheduledDeliveryAt).SingleAsync();
    }

    private static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    private EasyStockDbContext Db(Guid empresa)
    {
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        return db;
    }

    private static async Task Escopo(ServiceProvider provider, Guid empresa, Func<IServiceProvider, Task> acao)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresa);
        await acao(scope.ServiceProvider);
    }

    private ServiceProvider Provider()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddEasyStockPostgreInfrastructure(fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        services.AddSingleton(Substitute.For<ICepLookupClient>());
        services.AddSingleton(Substitute.For<IGeocodingClient>());
        services.AddSingleton(Substitute.For<IRendererTemplate>());
        services.AddSingleton(Substitute.For<IOperacaoEventPublisher>());
        services.AddSingleton<OperacaoEventBroker>();
        services.AddScoped<MobileSystemUserResolver>();
        services.AddScoped<MobileStockReconciler>();
        services.AddScoped<MobileSaleSyncService>();
        services.AddScoped<LoteMobileEstadoReconciler>();
        services.AddScoped<SyncMutationDispatcher>();
        services.AddScoped<OrderLinker>();
        return services.BuildServiceProvider();
    }
}
