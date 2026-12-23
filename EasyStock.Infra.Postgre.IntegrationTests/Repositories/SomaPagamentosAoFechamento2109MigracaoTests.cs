using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Domain.Entities;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Migrations;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #4045: o fechamento importado de 21/09/2026 foi gravado zerado, segundos antes dos dois pagamentos do dia. A migração
/// soma os R$ 104,00 só naquela linha, leva o FechadoEm para depois do segundo pagamento (para o dia listar as duas
/// linhas), só com os totais antigos, e não sofre efeito em banco sem ela.
/// </summary>
public class SomaPagamentosAoFechamento2109MigracaoTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string MigracaoAnterior = "20261222230645_PedidoCanalEmpresaDoPedido3970";
    private const string Migracao = "20261223220237_SomaPagamentosAoFechamento21094045";
    private static readonly Guid Fechamento = Guid.Parse("cd304ae1-f3c7-597c-9032-d1b82e327bb2");
    private static readonly DateOnly Dia = new(2026, 9, 21);
    private static readonly DateTime FechadoEm = new DateTime(2026, 9, 22, 0, 42, 55, 641, DateTimeKind.Utc);
    private static readonly DateTime FechadoEmNovo = new DateTime(2026, 9, 22, 0, 43, 52, DateTimeKind.Utc);

    [SkippableFact]
    public async Task SomaOsPagamentosSoNaLinhaDoFechamentoDe2109()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        // Banco próprio: parar antes da migração no banco compartilhado quebraria os outros testes.
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        // Como em produção: o dono das tabelas obedece à RLS forçada.
        await postgres.ExecScriptAsync("CREATE ROLE dono LOGIN PASSWORD 'dono' NOSUPERUSER NOBYPASSRLS; ALTER DATABASE postgres OWNER TO dono; ALTER SCHEMA public OWNER TO dono;");
        var conexao = new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Username = "dono", Password = "dono" }.ConnectionString;
        EasyStockDbContext Contexto() => new(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(conexao)
            .AddInterceptors(new SetTenantOnConnectionInterceptor()).Options);
        await using var db = Contexto();
        using var _ = db.UseRowLevelSecurityBypass();
        // Migra sem bypass de fora: quem enxerga a linha sob a RLS forçada tem de ser o próprio SQL.
        await using var semBypass = Contexto();
        var migrator = semBypass.GetService<IMigrator>();
        await migrator.MigrateAsync(MigracaoAnterior);

        var empresa = Guid.NewGuid();
        db.SetMobileTenantContext(empresa);
        db.Empresas.Add(new Empresa { Id = empresa, Nome = "Casa", Documento = empresa.ToString("N")[..14], CriadoEm = FechadoEm, AlteradoEm = FechadoEm });
        var vizinho = FechamentoZerado(Guid.NewGuid(), empresa, Dia.AddDays(-1));
        db.FechamentosCaixa.Add(vizinho);
        await db.SaveChangesAsync();

        // Banco sem a linha: não lança e não toca em nada.
        await migrator.MigrateAsync(Migracao);
        (await Totais(db, vizinho.Id)).Should().Be((0m, 0m, FechadoEm));
        await migrator.MigrateAsync(MigracaoAnterior);

        db.FechamentosCaixa.Add(FechamentoZerado(Fechamento, empresa, Dia));
        Pagar("cf2500c6-1543-54ac-b050-317a6b94fd58", 66m, new DateTime(2026, 9, 22, 0, 43, 22, 165, DateTimeKind.Utc));
        Pagar("0fe2b755-f6cb-5ae0-ba8b-0551df483a0a", 38m, new DateTime(2026, 9, 22, 0, 43, 51, 320, DateTimeKind.Utc));
        await db.SaveChangesAsync();

        await migrator.MigrateAsync(Migracao);

        (await Totais(db, Fechamento)).Should().Be((104m, 104m, FechadoEmNovo));
        (await Totais(db, vizinho.Id)).Should().Be((0m, 0m, FechadoEm));
        db.ChangeTracker.Clear(); // sem isto o caixa leria o fechamento zerado que o próprio teste semeou
        var repo = new CaixaRepository(db);
        var dia = await new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(repo), repo)
            .ExecuteAsync(new ObterCaixaDiaQuery(empresa, Dia));
        (dia.PosFechamento, dia.Fechamento!.DinheiroPosFechamento).Should().Be((0m, 0m));
        dia.LinhasExtras!.Select(l => l.Valor).Should().Equal(66m, 38m);
        (await db.Set<PedidoPagamento>().AsNoTracking().CountAsync(p => p.PagoEm > dia.Fechamento.FechadoEm)).Should().Be(0);

        // Reaplicar o mesmo SQL não muda nada.
        var sql = new SomaPagamentosAoFechamento21094045().UpOperations.OfType<SqlOperation>().Single().Sql;
        await semBypass.Database.ExecuteSqlRawAsync(sql);
        (await Totais(db, Fechamento)).Should().Be((104m, 104m, FechadoEmNovo));

        await migrator.MigrateAsync(MigracaoAnterior);
        (await Totais(db, Fechamento)).Should().Be((0m, 0m, FechadoEm));

        void Pagar(string id, decimal valor, DateTime em)
        {
            var pedido = Pedido.Criar(empresa);
            (pedido.Status, pedido.Total, pedido.EntreguEm, pedido.Origem) = ("entregue", Domain.ValueObjects.Dinheiro.FromDecimal(valor), em, "mobile-import");
            pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.Parse(id), Metodo = "outro", Valor = valor, PagoEm = em });
            db.Pedidos.Add(pedido);
        }
    }

    private static FechamentoCaixa FechamentoZerado(Guid id, Guid empresa, DateOnly data) =>
        new() { Id = id, EmpresaId = empresa, Data = data, FechadoEm = FechadoEm };

    private static async Task<(decimal, decimal, DateTime)> Totais(EasyStockDbContext db, Guid id)
    {
        var f = await db.FechamentosCaixa.AsNoTracking().SingleAsync(x => x.Id == id);
        return (f.TotalPagamentosPedidos, f.SaldoFinal, f.FechadoEm);
    }
}
