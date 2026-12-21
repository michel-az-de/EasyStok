using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3745: a migração que tira o atendimento automático leva conversas em Automatica (1) para Assumida (2) e deixa o
/// INSERT novo de <see cref="ConfiguracaoAtendimento"/> e de <see cref="ExpedienteLoja"/> passar sem as colunas que o modelo não grava mais. Se a imagem
/// anterior voltar ao ar e gravar 1 de novo, a conversa segue lida como da equipe, porque a migração não roda outra vez.
/// </summary>
public class RemoverAtendimentoAutomaticoMigracaoTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string MigracaoAnterior = "20261214085022_AddUnicidadeVariacaoRestrictPedidoRlsVaga3764";
    private const string Migracao = "20261214172902_RemoverAtendimentoAutomatico";

    [SkippableFact]
    public async Task ConversaAutomaticaViraAssumidaEInsertNovoDeConfiguracaoEExpedientePassa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        // Banco próprio: parar antes da migração no banco compartilhado quebraria os outros testes.
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        // Como em produção: o dono das tabelas obedece à RLS forçada, e quem migra liga o bypass (StartupMigrationsAndSeed).
        await postgres.ExecScriptAsync("CREATE ROLE dono LOGIN PASSWORD 'dono' NOSUPERUSER NOBYPASSRLS; ALTER DATABASE postgres OWNER TO dono; ALTER SCHEMA public OWNER TO dono;");
        var conexao = new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Username = "dono", Password = "dono" }.ConnectionString;
        await using var db = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(conexao)
            .AddInterceptors(new SetTenantOnConnectionInterceptor()).Options);
        using var _ = db.UseRowLevelSecurityBypass();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(MigracaoAnterior);

        var agora = DateTime.UtcNow;
        var empresa = Guid.NewGuid();
        db.SetMobileTenantContext(empresa);
        db.Empresas.Add(new Empresa { Id = empresa, Nome = "Casa", Documento = empresa.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        var antiga = Conversa.Abrir(empresa, "5511999990001", agora.AddMinutes(-10));
        var assumida = Conversa.Abrir(empresa, "5511999990002", agora.AddMinutes(-10));
        db.AtendimentoConversas.AddRange(antiga, assumida);
        db.AtendimentoMensagens.Add(Mensagem.Entrada(empresa, antiga.Id, agora.AddMinutes(-3), TipoConteudoMensagem.Texto, "oi?"));
        await db.SaveChangesAsync();
        Task VoltarParaAutomaticaAsync() =>
            db.Database.ExecuteSqlRawAsync("UPDATE atendimento_conversas SET \"Situacao\" = 1 WHERE \"Id\" = {0}", antiga.Id);
        await VoltarParaAutomaticaAsync();

        await migrator.MigrateAsync(Migracao);

        var situacoes = await db.Database
            .SqlQueryRaw<int>("SELECT \"Situacao\" AS \"Value\" FROM atendimento_conversas WHERE \"EmpresaId\" = {0}", empresa)
            .ToListAsync();
        situacoes.Should().OnlyContain(s => s == (int)SituacaoConversa.Assumida);

        // O insert usa o modelo de hoje: leva o banco até a última migração, senão toda coluna nova da configuração derruba este teste (#3900).
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        db.ConfiguracoesAtendimento.Add(ConfiguracaoAtendimento.CriarPadrao(empresa));
        db.ExpedientesLoja.Add(ExpedienteLoja.CriarPadrao(empresa));
        await db.SaveChangesAsync();
        // A versão anterior lê estas colunas como obrigatórias: se ela voltar ao ar, a linha nova não pode trazer nulo.
        (await db.Database.SqlQueryRaw<int>("""
            SELECT num_nulls("Ativo", "FraseEspera", "MensagemEncaminhamento", "MensagemEscalada", "NivelSugestao",
                "SaudacaoPrimeiroContato", "SaudacaoRetorno", "Tom") AS "Value" FROM configuracoes_atendimento WHERE "EmpresaId" = {0}
            UNION ALL SELECT num_nulls("MensagemForaDoHorario") FROM expedientes_loja WHERE "EmpresaId" = {0}
            """, empresa).ToListAsync()).Should().Equal(0, 0);

        await VoltarParaAutomaticaAsync();
        db.ChangeTracker.Clear();
        (await db.AtendimentoConversas.AsNoTracking().SingleAsync(c => c.Id == antiga.Id)).Situacao.Should().Be(SituacaoConversa.Assumida);
        (await new ConversaRepository(db).ContarAguardandoAtendimentoAsync(empresa)).Quantidade.Should().Be(2);
        (await new CandidatosLembreteQuery(db).ListarConversasSemRespostaAsync(agora)).Should().Contain(c => c.ConversaId == antiga.Id);
    }
}
