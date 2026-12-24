using System.Collections.Concurrent;
using System.Reflection;
using EasyStock.Api.BackgroundServices;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Relatorios;

/// <summary>
/// #3809: o job do relatório mensal roda sem usuário. Sob um login NOBYPASSRLS (como em produção), cada empresa lê o próprio
/// faturamento do mês anterior, e só o dela.
/// </summary>
public sealed class RelatorioMensalPorEmpresaIntegrationTests : IAsyncLifetime
{
    private readonly BancoDeTeste _pg = new();
    private string? _semDocker;

    public async Task InitializeAsync()
    {
        try { await _pg.StartAsync(); }
        catch (DotNet.Testcontainers.Builders.DockerUnavailableException ex) { _semDocker = ex.Message; }
    }

    public async Task DisposeAsync() => await _pg.DisposeAsync();

    [SkippableFact]
    public async Task Cada_empresa_recebe_o_relatorio_com_o_proprio_faturamento_do_mes_anterior()
    {
        Skip.If(_semDocker is not null, _semDocker);

        var hoje = HorarioBrasil.Hoje();
        var mesPassado = new DateOnly(hoje.Year, hoje.Month, 1).AddMonths(-1);
        var vendidoEm = HorarioBrasil.InstanteUtc(mesPassado.AddDays(1), new TimeOnly(12, 0));
        var (empresaA, empresaB) = (Guid.NewGuid(), Guid.NewGuid());
        await SemearAsync(vendidoEm, (empresaA, 111m), (empresaB, 222m));

        var relatorios = new ConcurrentDictionary<string, string>();
        var storage = Substitute.For<IStorageService>();
        storage.UploadAsync("relatorios", Arg.Any<string>(), Arg.Any<Stream>(), "text/html").Returns(chamada =>
        {
            relatorios[chamada.ArgAt<string>(1)] = new StreamReader(chamada.ArgAt<Stream>(2)).ReadToEnd();
            return Task.FromResult("memoria://relatorio");
        });
        await using var provedor = ConstruirProvedor(await CriarLoginDoAppAsync(), storage);

        await (Task)typeof(RelatorioMensalJob)
            .GetMethod("GerarRelatoriosMensaisAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(new RelatorioMensalJob(provedor, NullLogger<RelatorioMensalJob>.Instance), [DateTime.UtcNow, CancellationToken.None])!;

        var nome = (Guid id) => $"relatorio-{id}-{mesPassado.Year}-{mesPassado.Month:00}.html";
        relatorios.Should().ContainKeys(nome(empresaA), nome(empresaB));
        relatorios[nome(empresaA)].Should().Contain("Receita Bruta:</strong> R$ 111,00</div>").And.NotContain("222,00");
        relatorios[nome(empresaB)].Should().Contain("Receita Bruta:</strong> R$ 222,00</div>").And.NotContain("111,00");
    }

    private async Task SemearAsync(DateTime em, params (Guid Id, decimal Total)[] empresas)
    {
        await using var db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(_pg.GetConnectionString()).Options);
        foreach (var (id, _) in empresas)
            db.Empresas.Add(new Empresa { Id = id, Nome = "Loja teste", Documento = id.ToString("N")[..14] });
        await db.SaveChangesAsync();
        foreach (var (id, total) in empresas)
            db.Add(new Venda
            {
                Id = Guid.NewGuid(), EmpresaId = id, Canal = CanalVenda.LojaPropria, Natureza = NaturezaMovimentacaoEstoque.Venda,
                DataVenda = em, ValorTotal = Dinheiro.FromDecimal(total), CriadoEm = em
            });
        await db.SaveChangesAsync();
    }

    private async Task<string> CriarLoginDoAppAsync()
    {
        var papel = $"relatorio_app_{Guid.NewGuid():N}";
        const string senha = "senha-de-teste-descartavel";
        await using var admin = new NpgsqlConnection(_pg.GetConnectionString());
        await admin.OpenAsync();
        await using var cmd = new NpgsqlCommand($"""
            CREATE ROLE {papel} LOGIN PASSWORD '{senha}' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA public TO {papel};
            GRANT ALL ON ALL TABLES IN SCHEMA public TO {papel};
            GRANT ALL ON ALL SEQUENCES IN SCHEMA public TO {papel};
            """, admin);
        await cmd.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(_pg.GetConnectionString()) { Username = papel, Password = senha }.ConnectionString;
    }

    /// <summary>A infraestrutura real (contexto, interceptor de tenant e repositórios), sem usuário, como no job.</summary>
    private static ServiceProvider ConstruirProvedor(string conexao, IStorageService storage)
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddEasyStockPostgreInfrastructure(conexao, config);
        services.AddScoped<ICaixaSaldoCalculator, CaixaSaldoCalculator>();
        services.AddSingleton(storage);
        return services.BuildServiceProvider();
    }
}
