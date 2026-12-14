using EasyStock.Api.BackgroundServices;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Concurrency;
using EasyStock.Infra.Postgre.DependencyInjection;
using EasyStock.Infra.Postgre.Hosting;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Hosting;

/// <summary>
/// #1575: API e Worker registram os três serviços de <c>AddEasyStockPostgreInfrastructure</c>. Com a trava
/// detida por outra sessão (o outro host no meio da rodada), a rodada daqui pula sem fazer nada e sem
/// erro; com a trava livre, roda como antes. DI de produção.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class JobsEmDoisHostsIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task PedidosAbandonados_ComATravaDoOutroHost_PulaARodada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Jobs em dois hosts", null);
        var pedido = Pedido.Criar(empresa.Id, origem: "storefront-guest");
        pedido.Status = StatusPedidoMapper.AguardandoPagamento;
        // Bem antigo: entra no lote de 50 antes de qualquer sobra de outro teste da coleção.
        pedido.CriadoEm = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa.Id);
            seed.Empresas.Add(empresa);
            seed.Pedidos.Add(pedido);
            await seed.SaveChangesAsync();
        }
        var logger = Substitute.For<ILogger<CancelarPedidosAbandonadosBackgroundService>>();
        await using var provider = BuildProvider(fixture.RlsClientConnectionString);
        var varredura = new CancelarPedidosAbandonadosBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(), logger);

        await using (await DeterTravaAsync(LockKeys.PedidosAbandonados))
            await varredura.RodadaAsync(CancellationToken.None);

        (await StatusAsync(empresa.Id, pedido.Id)).Should().Be(StatusPedidoMapper.AguardandoPagamento, "o outro host está na rodada");
        logger.ReceivedCalls().Should().BeEmpty("pular a rodada não é erro");

        await varredura.RodadaAsync(CancellationToken.None);

        (await StatusAsync(empresa.Id, pedido.Id)).Should().Be(StatusPedidoMapper.Cancelado, "com a trava livre a rodada roda como antes");
    }

    [SkippableFact]
    public async Task RetencaoDeAuditoria_ComATravaDoOutroHost_PulaARodada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Retenção em dois hosts", null);
        var antiga = new EntityAlteracao
        {
            Id = Guid.NewGuid(), EmpresaId = empresa.Id, TipoEntidade = "Teste1575", EntidadeId = Guid.NewGuid(),
            Acao = "Update", AlteradoEm = DateTime.UtcNow.AddDays(-400),
        };
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa.Id);
            seed.Empresas.Add(empresa);
            seed.Set<EntityAlteracao>().Add(antiga);
            await seed.SaveChangesAsync();
        }
        var logger = Substitute.For<ILogger<EntityAlteracaoRetentionService>>();
        // Superuser: a prova é da trava, não do RLS da tabela.
        await using var provider = BuildProvider(fixture.ConnectionString);
        var retencao = new EntityAlteracaoRetentionService(provider, logger);

        await using (await DeterTravaAsync(LockKeys.RetencaoAuditoria))
            await retencao.RodadaAsync(CancellationToken.None);

        (await ExisteAsync(antiga.Id)).Should().BeTrue("o outro host está na rodada");
        logger.ReceivedCalls().Should().BeEmpty("pular a rodada não é erro");

        await retencao.RodadaAsync(CancellationToken.None);

        (await ExisteAsync(antiga.Id)).Should().BeFalse("com a trava livre a rodada roda como antes");
    }

    [SkippableFact]
    public async Task AlertaDeAparelho_ComATravaDoOutroHost_PulaARodada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var logger = Substitute.For<ILogger<MobileAlertService>>();
        await using var provider = BuildProvider(fixture.ConnectionString);
        var alerta = new MobileAlertService(provider.GetRequiredService<IServiceScopeFactory>(), logger);

        await using (await DeterTravaAsync(LockKeys.MobileAlerta))
            await alerta.RodadaAsync(CancellationToken.None);

        logger.ReceivedCalls().Should().BeEmpty("com a trava do outro host a rodada nem consulta nem avisa");

        await alerta.RodadaAsync(CancellationToken.None);

        logger.ReceivedCalls().Should().NotBeEmpty("com a trava livre a rodada roda e registra o resultado");
    }

    [SkippableFact]
    public async Task CobrancasVencidas_ComATravaDoOutroHost_PulaARodada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var cobrancas = Substitute.For<ICobrancaPedidoRepository>();
        cobrancas.ListarPendentesVencidasAsync(default, default, default, default).ReturnsForAnyArgs([]);
        await using var provider = BuildProvider(fixture.ConnectionString, s => ComCobrancas(s, cobrancas));
        var job = new CobrancaPedidoJob(provider, TimeProvider.System, Substitute.For<ILogger<CobrancaPedidoJob>>());

        await using (await DeterTravaAsync(CobrancaPedidoJob.LockKeyJob))
            await job.RodadaAsync(CancellationToken.None);

        cobrancas.ReceivedCalls().Should().BeEmpty("o outro host está na rodada");

        await job.RodadaAsync(CancellationToken.None);

        await cobrancas.ReceivedWithAnyArgs(1).ListarPendentesVencidasAsync(default, default, default, default);
    }

    [SkippableFact]
    public async Task CobrancasVencidas_CanceladaNoMeio_SoltaATravaParaOOutroHost()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        using var parada = new CancellationTokenSource();
        var cobrancas = Substitute.For<ICobrancaPedidoRepository>();
        cobrancas.ExisteAguardandoCredencialAsync(default).ReturnsForAnyArgs<Task<bool>>(_ =>
        {
            parada.Cancel();
            throw new OperationCanceledException(parada.Token);
        });
        await using var provider = BuildProvider(fixture.ConnectionString, s => ComCobrancas(s, cobrancas));
        var job = new CobrancaPedidoJob(provider, TimeProvider.System, Substitute.For<ILogger<CobrancaPedidoJob>>());

        var rodada = () => job.RodadaAsync(parada.Token);

        await rodada.Should().ThrowAsync<OperationCanceledException>();
        (await OutroHostConsegueATravaAsync(CobrancaPedidoJob.LockKeyJob)).Should().BeTrue("parar no meio da rodada não deixa a trava presa");
    }

    private static void ComCobrancas(IServiceCollection servicos, ICobrancaPedidoRepository cobrancas)
    {
        servicos.AddScoped(_ => cobrancas);
        servicos.AddSingleton(Substitute.For<IMercadoPagoClient>());
        servicos.AddScoped<RetomarCobrancasAguardandoCredencialUseCase>();
    }

    private async Task<bool> OutroHostConsegueATravaAsync(long chave)
    {
        await using var conexao = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false }.ConnectionString);
        await conexao.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@k)", conexao);
        cmd.Parameters.AddWithValue("k", chave);
        return (bool)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Outra sessão segurando a trava, como o outro host no meio da rodada. Sem pool, para a trava não ficar
    /// presa numa conexão ociosa.
    /// </summary>
    private async Task<TravaDeOutroHost> DeterTravaAsync(long chave)
    {
        var conexao = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false }.ConnectionString);
        await conexao.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_lock(@k)", conexao);
        cmd.Parameters.AddWithValue("k", chave);
        await cmd.ExecuteNonQueryAsync();
        return new TravaDeOutroHost(conexao, chave);
    }

    /// <summary>
    /// Solta a trava com <c>pg_advisory_unlock</c> antes de fechar. Fechar a conexão não espera o backend do
    /// PostgreSQL sair: a trava podia seguir presa alguns instantes e a rodada seguinte, com
    /// <c>pg_try_advisory_lock</c>, pulava sem registrar nada (CI da PR #1818, 14/10/2026).
    /// </summary>
    private sealed class TravaDeOutroHost(NpgsqlConnection conexao, long chave) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using (var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@k)", conexao))
            {
                cmd.Parameters.AddWithValue("k", chave);
                await cmd.ExecuteScalarAsync();
            }
            await conexao.DisposeAsync();
        }
    }

    private async Task<string> StatusAsync(Guid empresaId, Guid pedidoId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return (await db.Pedidos.AsNoTracking().SingleAsync(p => p.Id == pedidoId)).Status;
    }

    private async Task<bool> ExisteAsync(Guid alteracaoId)
    {
        await using var db = fixture.CreateDbContext();
        return await db.Set<EntityAlteracao>().IgnoreQueryFilters().AnyAsync(a => a.Id == alteracaoId);
    }

    private static ServiceProvider BuildProvider(string connectionString, Action<IServiceCollection>? trocar = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection([]).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>()); // sem JWT, como no job
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddEasyStockPostgreInfrastructure(connectionString, config);
        trocar?.Invoke(services);
        return services.BuildServiceProvider();
    }
}
