using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>#3935: o link que o ajuste no aparelho cancela para de aceitar pagamento no Mercado Pago.</summary>
[Collection("MobileE2E")]
public class SyncAjusteExpiraLinkE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _pedidoNoAparelho = "o-" + Guid.NewGuid().ToString("N");
    private readonly string _preferencia = "pref-" + Guid.NewGuid().ToString("N");

    [SkippableFact]
    public async Task AjusteComLinkPendente_ExpiraAPreferenciaDepoisDoCommit()
    {
        StatusCobrancaPedido? gravadoQuandoExpirou = null;
        var (mercadoPago, enviar) = await PedidoComLinkAsync();
        mercadoPago.ExpirarPreferenciaAsync(_preferencia, Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(async _ => gravadoQuandoExpirou = await StatusDoLinkAsync());

        (await enviar(2)).Should().Be(HttpStatusCode.OK);
        (await enviar(2)).Should().Be(HttpStatusCode.OK);

        await mercadoPago.Received(1).ExpirarPreferenciaAsync(_preferencia, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        gravadoQuandoExpirou.Should().Be(StatusCobrancaPedido.Cancelada, "outra conexão já enxerga o cancelamento");
    }

    [SkippableFact]
    public async Task ProvedorForaDoAr_NaoDerrubaOEnvio()
    {
        var (mercadoPago, enviar) = await PedidoComLinkAsync();
        mercadoPago.ExpirarPreferenciaAsync(default!, default, default).ReturnsForAnyArgs(Task.FromException(new HttpRequestException("fora do ar")));

        (await enviar(2)).Should().Be(HttpStatusCode.OK);

        await mercadoPago.ReceivedWithAnyArgs(1).ExpirarPreferenciaAsync(default!, default, default);
        (await StatusDoLinkAsync()).Should().Be(StatusCobrancaPedido.Cancelada);
    }

    [SkippableFact]
    public async Task LoteDesfeito_NaoExpiraNada_EOReenvioExpira()
    {
        var falha = new FalhaAoCancelarCobranca();
        var (mercadoPago, enviar) = await PedidoComLinkAsync(falha);

        falha.Ligada = true;
        (await enviar(2)).Should().Be(HttpStatusCode.ServiceUnavailable);
        await mercadoPago.DidNotReceiveWithAnyArgs().ExpirarPreferenciaAsync(default!, default, default);
        (await StatusDoLinkAsync()).Should().Be(StatusCobrancaPedido.Pendente);

        falha.Ligada = false;
        (await enviar(2)).Should().Be(HttpStatusCode.OK);
        await mercadoPago.Received(1).ExpirarPreferenciaAsync(_preferencia, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Pedido de 3 lasanhas enviado pelo aparelho, com link de pagamento pendente. Devolve o envio por quantidade.</summary>
    private async Task<(IMercadoPagoClient, Func<int, Task<HttpStatusCode>>)> PedidoComLinkAsync(IInterceptor? interceptor = null)
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var mercadoPago = Substitute.For<IMercadoPagoClient>();
        var api = fixture.Factory!.WithWebHostBuilder(b => b.ConfigureTestServices(servicos =>
        {
            servicos.AddScoped(_ => mercadoPago);
            if (interceptor is not null) servicos.ConfigureDbContext<EasyStockDbContext>(o => o.AddInterceptors(interceptor));
        }));
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var credencial = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        var http = api.CreateClient();
        http.DefaultRequestHeaders.Add("X-Mobile-Api-Key", credencial.ApiKey);
        var criadoEm = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var envios = 0;

        async Task<HttpStatusCode> Enviar(int quantidade)
        {
            var ts = criadoEm + ++envios;
            var payload = JsonSerializer.SerializeToElement(new
            {
                id = _pedidoNoAparelho, clientId = (string?)null, clientSnapshot = new { name = "Ana", @ref = (string?)null },
                items = new[] { new { productId = "", name = "Lasanha", emoji = (string?)null, unit = "un", qty = quantidade, unitPrice = 30m } },
                notes = (string?)null, total = quantidade * 30m, status = "aguardando", createdAt = criadoEm, updatedAt = ts,
                scheduledDeliveryAt = (long?)null
            }, Json);
            return (await http.PostAsJsonAsync("/api/mobile/sync", new
            {
                deviceId = credencial.DeviceId, operatorName = "Thati",
                mutations = new[] { new { id = "mut_" + Guid.NewGuid(), deviceId = credencial.DeviceId, type = "order.upsert", payload, ts } }
            }, Json)).StatusCode;
        }

        (await Enviar(3)).Should().Be(HttpStatusCode.OK);
        await NoBancoAsync(async db =>
        {
            var pedidoId = await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.MobileOrderId == _pedidoNoAparelho).Select(p => p.Id).SingleAsync();
            var agora = DateTime.UtcNow;
            db.Add(CobrancaPedido.CriarOnline(empresaId, pedidoId, 90m, _preferencia, "https://exemplo.test/pagar", agora.AddDays(1), 1, agora));
            return await db.SaveChangesAsync();
        });
        return (mercadoPago, Enviar);
    }

    private Task<StatusCobrancaPedido> StatusDoLinkAsync() => NoBancoAsync(db =>
        db.Set<CobrancaPedido>().IgnoreQueryFilters().AsNoTracking().Where(c => c.ReferenciaExterna == _preferencia).Select(c => c.Status).SingleAsync());

    private async Task<T> NoBancoAsync<T>(Func<EasyStockDbContext, Task<T>> acao)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass(); // teste semeia e confere sem o login do aparelho
        return await acao(db);
    }

    private sealed class FalhaAoCancelarCobranca : SaveChangesInterceptor
    {
        public bool Ligada { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            Ligada && eventData.Context!.ChangeTracker.Entries<CobrancaPedido>().Any(e => e.State == EntityState.Modified)
                ? throw new TimeoutException("Falha sintética ao gravar o lote")
                : ValueTask.FromResult(result);
    }
}
