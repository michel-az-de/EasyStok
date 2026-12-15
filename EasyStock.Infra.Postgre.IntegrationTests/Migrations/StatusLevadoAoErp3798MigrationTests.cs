using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EasyStock.Infra.Postgre.IntegrationTests.Migrations;

/// <summary>
/// #3798: o pedido do aparelho que já chegou ao ERP sobe com o status atual marcado como levado, para o próximo reenvio
/// igual não repetir status, pagamento, venda e baixa. O que ainda não chegou fica sem marca. O Down tira só a coluna.
/// </summary>
public class StatusLevadoAoErp3798MigrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string Migracao = "StatusLevadoAoErp3798";

    [SkippableFact]
    public async Task Sobe_marcando_so_o_pedido_que_ja_chegou_ao_ERP_e_desce_sem_perder_linha()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var migracoes = db.Database.GetMigrations().ToList();
        var nova = migracoes.Single(m => m.EndsWith("_" + Migracao, StringComparison.Ordinal));
        var anterior = migracoes[migracoes.IndexOf(nova) - 1];
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(anterior);
        var ligado = $"o-{Guid.NewGuid():N}"[..20];
        var solto = $"o-{Guid.NewGuid():N}"[..20];
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO mobile_orders ("Id", client_snapshot_name, "Status", "Total", created_at, updated_at, erp_pedido_id)
            VALUES ({ligado}, 'Cliente', 'preparando', 10, now(), now(), {Guid.NewGuid()}),
                   ({solto}, 'Cliente', 'aguardando', 10, now(), now(), NULL)
            """);

        await migrator.MigrateAsync(nova);

        (await StatusLevadoAsync(db, ligado)).Should().Be("preparando", "o pedido que já está no ERP leva o status atual");
        (await StatusLevadoAsync(db, solto)).Should().BeNull("o pedido que não chegou ao ERP não tem o que repetir");

        await migrator.MigrateAsync(anterior);
        (await db.Database.SqlQuery<int>($"""SELECT count(*) AS "Value" FROM mobile_orders WHERE "Id" IN ({ligado}, {solto})""")
            .SingleAsync()).Should().Be(2);
        (await db.Database.SqlQuery<string>($"""
            SELECT column_name AS "Value" FROM information_schema.columns
            WHERE table_schema = current_schema() AND table_name = 'mobile_orders' AND column_name = 'status_levado_ao_erp'
            """).ToListAsync()).Should().BeEmpty("o Down tira a coluna");

        await db.Database.ExecuteSqlAsync($"""DELETE FROM mobile_orders WHERE "Id" IN ({ligado}, {solto})""");
        await db.Database.MigrateAsync();
        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
    }

    private static Task<string?> StatusLevadoAsync(DbContext db, string id) =>
        db.Database.SqlQuery<string?>($"""SELECT status_levado_ao_erp AS "Value" FROM mobile_orders WHERE "Id" = {id}""").SingleAsync();
}
