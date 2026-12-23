using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Integration;
using EasyStock.Infra.Postgre.Concurrency;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Hosting;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Hosting;

/// <summary>
/// #3970 (C1-2): o expurgo de 1 ano (D20) roda pelo serviço, como o job de produção: sem tenant, com a policy FORCE
/// do <c>pedido_canal</c> ligada. Roda como <c>rls_test_client</c> (NOSUPERUSER), senão a policy não provaria nada.
/// </summary>
public class PedidoCanalRetentionServiceTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly DateTime Agora = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private sealed class RelogioFixo(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    [SkippableFact]
    public async Task Rodada_apaga_documento_e_bruto_vencidos_de_todas_as_empresas_sob_RLS()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await fixture.ResetDatabaseAsync();
        var velhos = new List<Guid>();
        Guid novo;
        await using (var seed = fixture.CreateRlsClientDbContext())
        {
            await seed.Database.OpenConnectionAsync();
            await seed.Database.ExecuteSqlRawAsync("SET app.bypass_rls = 'true'");
            foreach (var nome in new[] { "A", "B" })
            {
                var e = Empresa.Criar($"Empresa {nome}", null);
                seed.Empresas.Add(e);
                var p = Pedido.Criar(e.Id);
                seed.Pedidos.Add(p);
                var c = PedidoCanal.Criar(e.Id, p.Id, "ifood", "v-" + nome, Agora.AddYears(-1).AddDays(-1),
                    documentoNota: "12345678909", jsonBruto: "{}");
                seed.PedidosCanal.Add(c);
                velhos.Add(c.Id);
            }
            var eN = Empresa.Criar("Empresa N", null);
            seed.Empresas.Add(eN);
            var pN = Pedido.Criar(eN.Id);
            seed.Pedidos.Add(pN);
            var cN = PedidoCanal.Criar(eN.Id, pN.Id, "ifood", "n", Agora.AddMonths(-3), documentoNota: "12345678909", jsonBruto: "{}");
            seed.PedidosCanal.Add(cN);
            novo = cN.Id;
            await seed.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddScoped(_ => new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>()
                .UseNpgsql(fixture.RlsClientConnectionString)
                .AddInterceptors(new SetTenantOnConnectionInterceptor())
                .Options,
            Substitute.For<ICurrentUserAccessor>()));
        services.AddScoped<IPedidoCanalRepository, PedidoCanalRepository>();
        services.AddScoped<PostgresAdvisoryLock>();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        var servico = new PedidoCanalRetentionService(provider, new RelogioFixo(Agora), NullLogger<PedidoCanalRetentionService>.Instance);

        await servico.RodadaAsync(CancellationToken.None);

        await using var leitura = fixture.CreateRlsClientDbContext();
        await leitura.Database.OpenConnectionAsync();
        await leitura.Database.ExecuteSqlRawAsync("SET app.bypass_rls = 'true'");
        var todos = await leitura.PedidosCanal.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        todos.Where(c => velhos.Contains(c.Id)).Should().OnlyContain(c => c.DocumentoNota == null && c.JsonBruto == null);
        todos.Single(c => c.Id == novo).DocumentoNota.Should().NotBeNull();
    }
}
