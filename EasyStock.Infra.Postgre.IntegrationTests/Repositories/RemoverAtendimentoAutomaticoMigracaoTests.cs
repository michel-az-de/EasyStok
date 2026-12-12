using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Testcontainers.PostgreSql;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3745: a migração que tira o atendimento automático leva conversas em Automatica (1) para Assumida (2) e deixa o
/// INSERT novo de <see cref="ConfiguracaoAtendimento"/> passar sem as colunas que o modelo não grava mais.
/// </summary>
public class RemoverAtendimentoAutomaticoMigracaoTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string MigracaoAnterior = "20261211042735_ConcederLeituraBabaRoMedicao";
    private const string Migracao = "20261212155539_RemoverAtendimentoAutomatico";

    [SkippableFact]
    public async Task ConversaAutomaticaViraAssumidaEInsertNovoDeConfiguracaoPassa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        // Banco próprio: descer a migração no banco compartilhado quebraria os outros testes da classe.
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new EasyStockDbContext(options);
        await db.Database.MigrateAsync();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(MigracaoAnterior);

        var empresa = Guid.NewGuid();
        db.SetMobileTenantContext(empresa);
        db.Empresas.Add(new Empresa { Id = empresa, Nome = "Casa", Documento = empresa.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        var antiga = Conversa.Abrir(empresa, "5511999990001", DateTime.UtcNow);
        var assumida = Conversa.Abrir(empresa, "5511999990002", DateTime.UtcNow);
        db.AtendimentoConversas.AddRange(antiga, assumida);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("UPDATE atendimento_conversas SET \"Situacao\" = 1 WHERE \"Id\" = {0}", antiga.Id);

        await migrator.MigrateAsync(Migracao);

        var situacoes = await db.Database
            .SqlQueryRaw<int>("SELECT \"Situacao\" AS \"Value\" FROM atendimento_conversas WHERE \"EmpresaId\" = {0}", empresa)
            .ToListAsync();
        situacoes.Should().OnlyContain(s => s == (int)SituacaoConversa.Assumida);

        db.ChangeTracker.Clear();
        db.ConfiguracoesAtendimento.Add(ConfiguracaoAtendimento.CriarPadrao(empresa));
        await db.SaveChangesAsync();
        (await db.ConfiguracoesAtendimento.AsNoTracking().CountAsync(c => c.EmpresaId == empresa)).Should().Be(1);
    }
}
