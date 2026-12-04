using System.Reflection;
using EasyStock.Api.BackgroundServices;
using EasyStock.Api.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Reporting;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using EasyStock.Infra.Postgre.Repositories.Atendimento;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3630: o EF avisa (10103 First sem OrderBy e sem filtro, 10102 Take/Skip sem OrderBy) e o log de produção enchia.
/// Aqui os dois avisos viram exceção, só neste contexto, e cada consulta apontada roda pelo método real.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ConsultasSemOrderByTests(PostgreSqlDatabaseFixture fixture)
{
    private EasyStockDbContext Contexto(Guid? empresa = null)
    {
        var db = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .EnableServiceProviderCaching(false)
            .ConfigureWarnings(w => w.Throw(
                CoreEventId.RowLimitingOperationWithoutOrderByWarning,
                CoreEventId.FirstWithoutOrderByAndFilterWarning))
            .Options);
        if (empresa.HasValue) db.SetMobileTenantContext(empresa.Value);
        return db;
    }

    private void Disponivel() => Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");

    [SkippableFact]
    public async Task Soma_de_turnos_do_agente_nao_dispara_First_sem_OrderBy()
    {
        Disponivel(); var empresa = Guid.NewGuid();
        await using var db = Contexto(empresa);
        var agora = DateTime.UtcNow;
        var act = () => new TurnoAgenteRepository(db).SomarAsync(empresa, agora.AddDays(-1), agora);
        await act.Should().NotThrowAsync();
    }

    [SkippableFact]
    public async Task Resumo_do_dia_nao_dispara_First_sem_OrderBy()
    {
        Disponivel(); var empresa = Guid.NewGuid();
        await using var db = Contexto(empresa);
        var repo = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));
        var act = () => repo.GetResumoDiaAsync(empresa);
        await act.Should().NotThrowAsync();
    }

    [SkippableFact]
    public async Task Dashboard_resumo_e_kpis_nao_disparam_First_sem_OrderBy()
    {
        Disponivel(); var empresa = Guid.NewGuid();
        await using var db = Contexto(empresa);
        var repo = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));
        var resumo = () => repo.GetDashboardResumoAsync(empresa);
        var kpis = () => repo.GetDashboardKpisAsync(empresa, DateTime.UtcNow.AddDays(-7), DateTime.UtcNow);
        await resumo.Should().NotThrowAsync();
        await kpis.Should().NotThrowAsync();
    }

    [SkippableFact]
    public async Task Advisory_locks_do_relatorio_nao_disparam_First_sem_OrderBy()
    {
        Disponivel();
        await using var db = Contexto();
        var repo = new ReportRunRepository(db);
        var lockDaRun = () => repo.TryAcquireLockAsync(Guid.NewGuid(), CancellationToken.None);
        var watchdog = () => repo.ReclaimExpiredLeasesAsync(CancellationToken.None);
        await lockDaRun.Should().NotThrowAsync();
        await watchdog.Should().NotThrowAsync();
    }

    [SkippableFact]
    public async Task Telefone_compartilhado_ordena_antes_do_Take()
    {
        Disponivel(); var empresa = Guid.NewGuid();
        await using var db = Contexto(empresa);
        var act = () => new ClienteRepository(db).TemTelefoneCompartilhadoAsync(
            empresa, ["11999990000"], ["hash-inexistente"]);
        await act.Should().NotThrowAsync();
    }

    [SkippableFact]
    public async Task Configuracao_da_loja_unica_ordena_antes_do_Take()
    {
        Disponivel(); var empresa = Guid.NewGuid();
        await using var db = Contexto(empresa);
        var act = () => new ConfiguracaoLojaRepository(db).GetDaLojaAsync(empresa, null);
        await act.Should().NotThrowAsync();
    }

    [SkippableTheory]
    [InlineData("ProdutoDoPratoAsync")]
    [InlineData("PratoAvulsoPorNomeAsync")]
    public async Task Linker_de_produto_ordena_antes_do_Take_da_ambiguidade(string metodo)
    {
        Disponivel(); var empresa = Guid.NewGuid();
        await using var db = Contexto(empresa);
        var linker = new ProductLinker(db, null!, NullLogger<ProductLinker>.Instance, null!);
        var m = typeof(ProductLinker).GetMethod(metodo, BindingFlags.Instance | BindingFlags.NonPublic)!;
        var act = () => (Task)m.Invoke(linker, ["Prato de teste", empresa, "mobile-1"])!;
        await act.Should().NotThrowAsync();
    }

    // #3635: os três Take que ficaram fora da #3630.
    [SkippableFact]
    public async Task Alias_do_Gmail_ordena_antes_do_Take()
    {
        Disponivel();
        await using var db = Contexto();
        var act = () => new UsuarioRepository(db).ListarPorAliasGmailAsync("ninguem.3635");
        await act.Should().NotThrowAsync();
    }

    [SkippableFact]
    public async Task Busca_de_variacao_ordena_antes_do_Take()
    {
        Disponivel(); var empresa = Guid.NewGuid();
        await using var db = Contexto(empresa);
        var act = () => new ProdutoVariacaoRepository(db).SearchAsync(empresa, "camisa");
        await act.Should().NotThrowAsync();
    }

    [SkippableFact]
    public async Task Lotes_do_vencimento_ordenam_antes_do_Take()
    {
        Disponivel();
        var services = new ServiceCollection();
        services.AddScoped(_ => Contexto());
        await using var sp = services.BuildServiceProvider();
        // Avisos ligados: sem eles as coortes D-3 e D-1 nem são lidas.
        var job = new ContaFinanceiraVencimentoJob(sp, NullLogger<ContaFinanceiraVencimentoJob>.Instance,
            Options.Create(new BackgroundJobOptions { EnableContaFinanceiraNotificacoes = true }));
        var act = () => job.ProcessarAsync(CancellationToken.None);
        await act.Should().NotThrowAsync();
    }
}
