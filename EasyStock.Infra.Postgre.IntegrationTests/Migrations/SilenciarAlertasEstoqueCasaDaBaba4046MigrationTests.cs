using EasyStock.Domain.Entities;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace EasyStock.Infra.Postgre.IntegrationTests.Migrations;

/// <summary>
/// #4046: o estoque da loja da Casa da Baba não é operado, então os três alertas calculados sobre ele são desligados
/// por dado, com ou sem linha em <c>configuracoes_loja</c>. Banco sem essa loja não muda.
/// </summary>
public class SilenciarAlertasEstoqueCasaDaBaba4046MigrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string Migracao = "SilenciarAlertasEstoqueCasaDaBaba4046";
    private static readonly Guid LojaDaCasa = new("40bdd35b-48ef-4536-acce-ceb38419a37c");

    [SkippableFact]
    public async Task Com_linha_desliga_so_os_tres_interruptores_repete_sem_efeito_e_o_Down_religa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        await SemearLojaAsync(db, LojaDaCasa);
        var original = ConfiguracaoLoja.CriarPadrao(LojaDaCasa);
        original.DiasAlertaParado = 45;
        original.KdsHabilitado = true;
        original.AlteradoEm = original.CriadoEm = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        db.Add(original);
        await db.SaveChangesAsync();
        var antes = await LerAsync(db);

        await ExecutarUpAsync(db, db);

        var depois = await LerAsync(db);
        depois.NotificarEstoqueCritico.Should().BeFalse();
        depois.NotificarReposicao.Should().BeFalse();
        depois.NotificarParado.Should().BeFalse();
        depois.AlteradoEm.Should().BeAfter(antes.AlteradoEm);
        depois.Should().BeEquivalentTo(antes, o => o.Excluding(c => c.NotificarEstoqueCritico)
            .Excluding(c => c.NotificarReposicao).Excluding(c => c.NotificarParado).Excluding(c => c.AlteradoEm));

        await ExecutarUpAsync(db, db);
        (await LerAsync(db)).Should().BeEquivalentTo(depois, "repetir não muda nada");

        await ExecutarDownAsync(db, db);
        var voltou = await LerAsync(db);
        voltou.Should().BeEquivalentTo(antes, o => o.Excluding(c => c.AlteradoEm));
    }

    [SkippableFact]
    public async Task Sem_linha_cria_a_configuracao_padrao_com_os_tres_desligados_uma_vez_so()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        await SemearLojaAsync(db, LojaDaCasa);

        await ExecutarUpAsync(db, db);

        var criada = await new ConfiguracaoLojaRepository(db).GetByLojaIdAsync(LojaDaCasa);
        var esperada = ConfiguracaoLoja.CriarPadrao(LojaDaCasa);
        esperada.NotificarEstoqueCritico = esperada.NotificarReposicao = esperada.NotificarParado = false;
        criada.Should().BeEquivalentTo(esperada, o => o.Excluding(c => c.Id).Excluding(c => c.CriadoEm).Excluding(c => c.AlteradoEm));
        criada!.Id.Should().NotBeEmpty();

        await ExecutarUpAsync(db, db);
        (await LerAsync(db)).Should().BeEquivalentTo(criada, "repetir não muda nada");
    }

    [SkippableFact]
    public async Task Sem_a_loja_da_Casa_nada_muda_e_nada_lanca()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var outra = Guid.NewGuid();
        await SemearLojaAsync(db, outra);
        db.Add(ConfiguracaoLoja.CriarPadrao(outra));
        await db.SaveChangesAsync();
        var antes = await db.ConfiguracoesLoja.AsNoTracking().ToListAsync();

        await ExecutarUpAsync(db, db);

        (await db.ConfiguracoesLoja.AsNoTracking().ToListAsync()).Should().BeEquivalentTo(antes);
    }

    /// <summary>Papel sem superuser e sem BYPASSRLS: prova que o SQL enxerga a loja com o RLS forçado.</summary>
    [SkippableFact]
    public async Task Vale_tambem_para_papel_sujeito_a_RLS()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        await SemearLojaAsync(db, LojaDaCasa);
        await using var sujeito = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.RlsClientConnectionString).Options);

        await ExecutarUpAsync(db, sujeito);
        ConferirInterruptores(await LerAsync(db), ligados: false);

        await ExecutarDownAsync(db, sujeito);
        ConferirInterruptores(await LerAsync(db), ligados: true);

        await ExecutarUpAsync(db, sujeito);
        ConferirInterruptores(await LerAsync(db), ligados: false);
    }

    private static void ConferirInterruptores(ConfiguracaoLoja configuracao, bool ligados) =>
        new[] { configuracao.NotificarEstoqueCritico, configuracao.NotificarReposicao, configuracao.NotificarParado }
            .Should().AllBeEquivalentTo(ligados);

    private static Task ExecutarUpAsync(DbContext modelo, DbContext alvo) =>
        ExecutarAsync(modelo, alvo, m => m.UpOperations);

    private static Task ExecutarDownAsync(DbContext modelo, DbContext alvo) =>
        ExecutarAsync(modelo, alvo, m => m.DownOperations);

    /// <summary>
    /// Roda o SQL da migração, sem o histórico do EF, na conexão de <paramref name="alvo"/>. O esquema fica no mais
    /// recente: voltar até a migração anterior desfaria também as posteriores.
    /// </summary>
    private static async Task ExecutarAsync(
        DbContext modelo, DbContext alvo, Func<Migration, IReadOnlyList<MigrationOperation>> operacoes)
    {
        var assembly = modelo.GetService<IMigrationsAssembly>();
        var id = modelo.Database.GetMigrations().Single(m => m.EndsWith("_" + Migracao, StringComparison.Ordinal));
        var migracao = assembly.CreateMigration(assembly.Migrations[id], modelo.Database.ProviderName!);
        foreach (var operacao in operacoes(migracao).Cast<SqlOperation>())
            await alvo.Database.ExecuteSqlRawAsync(operacao.Sql);
    }

    private static async Task SemearLojaAsync(EasyStockDbContext db, Guid lojaId)
    {
        await ApagarLojaAsync(db);
        var agora = DateTime.UtcNow;
        var empresaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Empresa", Documento = empresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        db.Add(new Loja { Id = lojaId, EmpresaId = empresaId, Nome = "Loja", Ativa = true, CriadoEm = agora, AlteradoEm = agora });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static Task<ConfiguracaoLoja> LerAsync(EasyStockDbContext db) =>
        db.ConfiguracoesLoja.AsNoTracking().SingleAsync(c => c.LojaId == LojaDaCasa);

    private static Task ApagarLojaAsync(EasyStockDbContext db) =>
        db.Database.ExecuteSqlAsync($"""DELETE FROM lojas WHERE "Id" = {LojaDaCasa}""");
}
