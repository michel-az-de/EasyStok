using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Reporting;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Reporting;
using EasyStock.Application.UseCases.Reports;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Reporting;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Repositories.Reporting;
using EasyStock.Infra.Postgre.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Tenancy;

/// <summary>
/// #4082: a run do SuperAdmin passou a gravar a empresa do token. Ele continua achando, baixando e cancelando a
/// propria run, e quem e de outra empresa nao a enxerga. Roda como <c>rls_test_client</c>.
/// </summary>
public sealed class RelatorioPorEmpresaDoSuperAdminRlsTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string Chave = "vendas.teste";

    private static ICurrentUserAccessor Usuario(NivelAcesso nivel, Guid usuarioId, Guid empresaId)
    {
        var usuario = Substitute.For<ICurrentUserAccessor>();
        usuario.Nivel.Returns(nivel);
        usuario.UsuarioId.Returns(usuarioId);
        usuario.EmpresaId.Returns(empresaId);
        return usuario;
    }

    private EasyStockDbContext Db(ICurrentUserAccessor usuario) =>
        new(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.RlsClientConnectionString)
            .AddInterceptors(new SetTenantOnConnectionInterceptor()).Options, usuario);

    /// <summary>Sem RLS (superuser), para provar o filtro do repositorio e nao a politica do banco.</summary>
    [SkippableFact]
    public async Task Listagem_nao_traz_run_de_outro_solicitante_da_mesma_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        await fixture.ResetDatabaseAsync();

        var empresa = EasyStock.Domain.Entities.Empresa.Criar("Empresa Ficticia do Relatorio", null);
        ReportRun Run(Guid solicitante) => ReportRun.Enqueue(
            empresa.Id, solicitante, Chave, ReportCategoria.Vendas, ReportContexto.Tenant, "{}", "hash",
            ReportFormat.Csv, "1.0.0", TimeSpan.FromDays(7));
        var eu = Guid.NewGuid();
        var minha = Run(eu);
        var doColega = Run(Guid.NewGuid());

        await using var db = fixture.CreateDbContext();
        db.AddRange(empresa, minha, doColega);
        await db.SaveChangesAsync();

        var repo = new ReportRunRepository(db);
        Task<IReadOnlyList<ReportRun>> Listar(Guid? empresaId) =>
            repo.ListMineAsync(empresaId, eu, new ReportListFilter(), 0, 10, CancellationToken.None);

        using var _ = new FluentAssertions.Execution.AssertionScope();
        (await Listar(empresa.Id)).Select(r => r.Id).Should().BeEquivalentTo([minha.Id], "usuario comum");
        (await Listar(null)).Select(r => r.Id).Should().BeEquivalentTo([minha.Id], "SuperAdmin");
    }

    [SkippableFact]
    public async Task Run_com_a_empresa_do_SuperAdmin_segue_dele_e_invisivel_para_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        await fixture.ResetDatabaseAsync();

        var empresa = EasyStock.Domain.Entities.Empresa.Criar("Empresa Ficticia do Relatorio", null);
        await using (var seed = fixture.CreateDbContext())
        {
            seed.Add(empresa);
            await seed.SaveChangesAsync();
        }

        var definicao = Substitute.For<IReportDefinition>();
        definicao.Key.Returns(Chave);
        definicao.Contexto.Returns(ReportContexto.Tenant);
        definicao.Categoria.Returns(ReportCategoria.Vendas);
        definicao.FormatosSuportados.Returns([ReportFormat.Csv]);
        definicao.Retencao.Returns(TimeSpan.FromDays(7));
        definicao.MaxTentativas.Returns(3);
        definicao.SemanticVersion.Returns("1.0.0");
        var registry = new ReportRegistry([definicao]);

        var superAdmin = Usuario(NivelAcesso.SuperAdmin, Guid.NewGuid(), empresa.Id);
        await using var db = Db(superAdmin);
        var repo = new ReportRunRepository(db);
        var rls = new RowLevelSecurityBypass(db);
        var enfileirar = new EnqueueReportRunUseCase(repo, registry, superAdmin, rls);

        var pronta = (await enfileirar.ExecuteAsync(new EnqueueReportRunCommand(Chave, "{}", ReportFormat.Csv, "c1"))).Run;
        var pendente = (await enfileirar.ExecuteAsync(
            new EnqueueReportRunCommand(Chave, "{\"a\":1}", ReportFormat.Csv))).Run;
        (await enfileirar.ExecuteAsync(new EnqueueReportRunCommand(Chave, "{}", ReportFormat.Csv, "c1")))
            .JaExistia.Should().BeTrue("a idempotencia procura pela empresa que foi gravada");

        await using (var worker = fixture.CreateDbContext())
        {
            var run = await worker.ReportRuns.SingleAsync(r => r.Id == pronta.Id);
            run.EmpresaId.Should().Be(empresa.Id);
            run.TryStart(TimeSpan.FromMinutes(5));
            run.MarkSucceeded("chave/ficticia.csv", 1, "sha", 1);
            await worker.SaveChangesAsync();
        }

        var lista = await new ListMyReportRunsUseCase(repo, registry, superAdmin, rls).ExecuteAsync(
            new ListMyReportRunsQuery(new ReportListFilter()));
        lista.Select(r => r.Id).Should().BeEquivalentTo([pronta.Id, pendente.Id]);

        var link = Substitute.For<IRelatorioDownloadLink>();
        link.CriarAsync(default!, default!, default, default).ReturnsForAnyArgs(new Uri("https://exemplo.test/x"));
        (await new GetReportRunUseCase(repo, registry, link, superAdmin, rls)
            .ExecuteAsync(new GetReportRunQuery(pronta.Id)))!.CanDownload.Should().BeTrue();

        // Download e anonimo: o tenant vem do token do link, sem bypass.
        link.Validar("token").Returns(new RelatorioDownloadAutorizado(empresa.Id, pronta.Id, "chave/ficticia.csv"));
        var storage = Substitute.For<IFileStorage>();
        storage.DownloadStreamAsync(default!, default).ReturnsForAnyArgs(new MemoryStream([1]));
        await using (var anonimo = Db(Usuario(NivelAcesso.Operador, Guid.Empty, Guid.Empty)))
        {
            var artefato = await new BaixarArtefatoRelatorioUseCase(
                    link, new TenantContextAccessor(anonimo), new ReportRunRepository(anonimo), storage)
                .ExecuteAsync("token", CancellationToken.None);
            artefato.Should().NotBeNull();
        }

        // Mesmo usuario solicitante, outra empresa.
        var deFora = Usuario(NivelAcesso.Admin, superAdmin.UsuarioId, Guid.NewGuid());
        await using (var dbDeFora = Db(deFora))
        {
            var repoDeFora = new ReportRunRepository(dbDeFora);
            (await new GetReportRunUseCase(repoDeFora, registry, link, deFora)
                .ExecuteAsync(new GetReportRunQuery(pronta.Id))).Should().BeNull();
            (await new ListMyReportRunsUseCase(repoDeFora, registry, deFora).ExecuteAsync(
                new ListMyReportRunsQuery(new ReportListFilter()))).Should().BeEmpty();
            (await new CancelReportRunUseCase(repoDeFora, deFora)
                .ExecuteAsync(new CancelReportRunCommand(pendente.Id))).Should().BeFalse();
        }

        // Sem RLS (superuser): o proprio filtro da listagem tem de separar as empresas.
        await using (var semRls = fixture.CreateDbContext())
        {
            var repoSemRls = new ReportRunRepository(semRls);
            (await repoSemRls.ListMineAsync(
                Guid.NewGuid(), superAdmin.UsuarioId, new ReportListFilter(), 0, 10, CancellationToken.None))
                .Should().BeEmpty();
            (await repoSemRls.ListMineAsync(
                empresa.Id, superAdmin.UsuarioId, new ReportListFilter(), 0, 10, CancellationToken.None))
                .Should().HaveCount(2);
        }

        // Cada requisicao HTTP tem o proprio contexto: sem isto a run enfileirada segue rastreada neste.
        db.ChangeTracker.Clear();
        (await new CancelReportRunUseCase(repo, superAdmin, rls)
            .ExecuteAsync(new CancelReportRunCommand(pendente.Id))).Should().BeTrue();
    }
}
