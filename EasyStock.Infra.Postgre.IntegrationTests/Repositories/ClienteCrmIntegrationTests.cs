using EasyStock.Application.UseCases.ClienteCrm;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// CRM leve (S24) em Postgres real: AvisosStatusAtivos=false sobrevive ao INSERT (sentinela do default
/// true), tag é única por cliente, nota só aceita pedido do próprio cliente e as tabelas novas têm RLS.
/// </summary>
public class ClienteCrmIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task PersisteBloqueioPreferenciasTagsENotas()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        var agora = new DateTime(2026, 9, 30, 12, 0, 0, DateTimeKind.Utc);
        var empresa = Empresa.Criar("Casa da Baba CRM", "11111111000191");
        var semAvisos = Cliente.Criar(empresa.Id, "Sem avisos");
        semAvisos.DefinirAvisosStatus(false, agora);
        semAvisos.Bloquear("golpe", agora);
        var padrao = Cliente.Criar(empresa.Id, "Padrão");

        await using (var db = fixture.CreateDbContext())
        {
            using var _ = db.UseRowLevelSecurityBypass();
            await db.Database.MigrateAsync();
            db.Empresas.Add(empresa);
            db.Clientes.AddRange(semAvisos, padrao);
            semAvisos.AdicionarTag("Sem Glúten", OrigemClienteTag.Dona, agora);
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresa.Id);
            var repo = new ClienteCrmRepository(db);

            var lido = await repo.ObterComTagsAsync(empresa.Id, semAvisos.Id);
            lido!.AvisosStatusAtivos.Should().BeFalse("false não pode virar o default true do banco");
            lido.Bloqueado.Should().BeTrue();
            lido.MotivoBloqueio.Should().Be("golpe");
            lido.Tags.Should().ContainSingle().Which.Tag.Should().Be("sem_gluten");
            (await repo.ObterComTagsAsync(empresa.Id, padrao.Id))!.AvisosStatusAtivos.Should().BeTrue();

            // Unicidade no banco, além do no-op do domínio.
            AdicionarTagDuplicada(db, lido);
            var duplicar = () => db.SaveChangesAsync();
            await duplicar.Should().ThrowAsync<DbUpdateException>();
        }

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresa.Id);
            var repo = new ClienteCrmRepository(db);

            (await repo.PedidoEhDoClienteAsync(empresa.Id, Guid.NewGuid(), semAvisos.Id)).Should().BeFalse();

            await repo.AdicionarNotaAsync(ClienteNota.Criar(empresa.Id, semAvisos.Id, "primeira", "Baba", agora));
            await repo.AdicionarNotaAsync(ClienteNota.Criar(empresa.Id, semAvisos.Id, "segunda", "agente", agora.AddMinutes(1)));
            await db.SaveChangesAsync();

            var notas = await repo.ListarNotasAsync(empresa.Id, semAvisos.Id, 10);
            notas.Select(n => n.Texto).Should().Equal("segunda", "primeira");

            var rls = await db.Database
                .SqlQueryRaw<bool>("""SELECT relrowsecurity AS "Value" FROM pg_class WHERE relname IN ('cliente_tags','cliente_notas')""")
                .ToListAsync();
            rls.Should().HaveCount(2).And.OnlyContain(ativo => ativo);
        }
    }

    /// <summary>#4073: a nota nasce na conversa e a ficha segue o vínculo, sem vazar para outra pessoa ou empresa.</summary>
    [SkippableFact]
    public async Task NotaDaConversaSegueOVinculoDoCliente()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        var agora = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        var empresa = Empresa.Criar("Casa da Baba notas", "22222222000191");
        var ana = Cliente.Criar(empresa.Id, "Ana");
        var bia = Cliente.Criar(empresa.Id, "Bia");
        var conversa = Conversa.Abrir(empresa.Id, "+55 11 97777-6666", agora, "Perfil");

        await using (var db = fixture.CreateDbContext())
        {
            using var _ = db.UseRowLevelSecurityBypass();
            await db.Database.MigrateAsync();
            db.Empresas.Add(empresa);
            db.Clientes.AddRange(ana, bia);
            db.Add(conversa);
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresa.Id);
            var repo = new ClienteCrmRepository(db);
            await repo.AdicionarNotaAsync(ClienteNota.Criar(empresa.Id, null, "sem cebola", "Baba", agora, conversaId: conversa.Id));
            await db.SaveChangesAsync();

            (await repo.ListarNotasDaConversaAsync(empresa.Id, conversa.Id, 10)).Should().ContainSingle();
            (await repo.ListarNotasDaConversaAsync(Guid.NewGuid(), conversa.Id, 10)).Should().BeEmpty();
            (await repo.ListarNotasAsync(empresa.Id, ana.Id, 10)).Should().BeEmpty();

            var lida = await db.Set<Conversa>().SingleAsync(c => c.Id == conversa.Id);
            lida.VincularCliente(ana.Id);
            await db.SaveChangesAsync();
            (await repo.ListarNotasAsync(empresa.Id, ana.Id, 10)).Should().ContainSingle();

            lida.CorrigirVinculoCliente(null, lida.VinculoRevisao);
            await db.SaveChangesAsync();
            (await repo.ListarNotasAsync(empresa.Id, ana.Id, 10)).Should().BeEmpty("vínculo desfeito tira da ficha");
            (await repo.ListarNotasDaConversaAsync(empresa.Id, conversa.Id, 10)).Should().ContainSingle()
                .Which.ClienteId.Should().BeNull();

            lida.CorrigirVinculoCliente(bia.Id, lida.VinculoRevisao);
            await db.SaveChangesAsync();
            (await repo.ListarNotasAsync(empresa.Id, bia.Id, 10)).Should().ContainSingle();
            (await repo.ListarNotasAsync(empresa.Id, ana.Id, 10)).Should().BeEmpty();

            var semDono = () => db.Database.ExecuteSqlRawAsync(
                """UPDATE cliente_notas SET "ClienteId" = NULL, "ConversaId" = NULL""");
            await semDono.Should().ThrowAsync<Npgsql.PostgresException>().Where(e => e.SqlState == "23514");
        }
    }

    /// <summary>#4073: com o login sujeito a RLS, o trigger leva a nota na loja dona e a outra loja não vê nem grava.</summary>
    [SkippableFact]
    public async Task NotaDaConversaSegueOVinculoSobRls()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        var agora = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var a = await SemearConversaAsync("33333333000191", agora);
        var b = await SemearConversaAsync("44444444000191", agora);

        await using (var db = await ComoLojaAsync(a.EmpresaId))
        {
            var repo = new ClienteCrmRepository(db);
            await repo.AdicionarNotaAsync(ClienteNota.Criar(a.EmpresaId, null, "sem cebola", "Baba", agora, conversaId: a.ConversaId));
            await db.SaveChangesAsync();
            (await db.Set<Conversa>().SingleAsync(c => c.Id == a.ConversaId)).VincularCliente(a.ClienteId);
            await db.SaveChangesAsync();
            (await repo.ListarNotasAsync(a.EmpresaId, a.ClienteId, 10)).Should().ContainSingle();
        }

        await using (var db = await ComoLojaAsync(b.EmpresaId))
        {
            (await db.Set<ClienteNota>().IgnoreQueryFilters().CountAsync()).Should().Be(0);
            db.Add(ClienteNota.Criar(a.EmpresaId, null, "de outra loja", "Bia", agora, conversaId: a.ConversaId));
            var gravar = () => db.SaveChangesAsync();
            (await gravar.Should().ThrowAsync<DbUpdateException>())
                .WithInnerException<Npgsql.PostgresException>().Which.SqlState.Should().Be("42501");
        }

        await using (var db = fixture.CreateRlsClientDbContext())
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SELECT set_config('app.bypass_rls', 'true', false)");
            using var _ = db.UseRowLevelSecurityBypass();
            // Sem empresa no contexto, o filtro do EF esconderia tudo; aqui quem decide é o banco.
            var conversa = await db.Set<Conversa>().IgnoreQueryFilters().SingleAsync(c => c.Id == a.ConversaId);
            conversa.CorrigirVinculoCliente(null, conversa.VinculoRevisao);
            await db.SaveChangesAsync();
            (await db.Set<ClienteNota>().IgnoreQueryFilters().SingleAsync(n => n.ConversaId == a.ConversaId)).ClienteId.Should().BeNull();
        }
    }

    /// <summary>#4073: o cadastro segura a trava da conversa; a nota espera e sai já com o cliente novo.</summary>
    [SkippableFact]
    public async Task NotaEsperaOCadastroESaiComOClienteNovo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        var agora = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var loja = await SemearConversaAsync("55555555000191", agora);

        await using var cadastro = fixture.CreateDbContext();
        await using var nota = fixture.CreateDbContext();
        cadastro.SetMobileTenantContext(loja.EmpresaId);
        nota.SetMobileTenantContext(loja.EmpresaId);

        await using var transacao = await cadastro.Database.BeginTransactionAsync();
        var conversa = (await new ConversaRepository(cadastro).ObterPorIdComLockAsync(loja.EmpresaId, loja.ConversaId))!;
        conversa.VincularCliente(loja.ClienteId);
        await cadastro.SaveChangesAsync();

        var gravacao = new AdicionarNotaConversaUseCase(
                new ConversaRepository(nota), new ClienteCrmRepository(nota), nota, TimeProvider.System)
            .ExecuteAsync(loja.EmpresaId, loja.ConversaId, "sem cebola", "Baba");
        await Task.WhenAny(gravacao, Task.Delay(TimeSpan.FromSeconds(2)));
        gravacao.IsCompleted.Should().BeFalse("a nota espera a trava do cadastro");
        await transacao.CommitAsync();
        await gravacao.WaitAsync(TimeSpan.FromSeconds(30));

        (await new ClienteCrmRepository(cadastro).ListarNotasAsync(loja.EmpresaId, loja.ClienteId, 10))
            .Should().ContainSingle("a nota não pode ficar sem dono");
    }

    private async Task<(Guid EmpresaId, Guid ClienteId, Guid ConversaId)> SemearConversaAsync(string documento, DateTime agora)
    {
        var empresa = Empresa.Criar($"Casa da Baba {documento}", documento);
        var cliente = Cliente.Criar(empresa.Id, "Ana");
        var conversa = Conversa.Abrir(empresa.Id, "+55 11 97777-6666", agora, "Perfil");
        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        await db.Database.MigrateAsync();
        db.Empresas.Add(empresa);
        db.Clientes.Add(cliente);
        db.Add(conversa);
        await db.SaveChangesAsync();
        return (empresa.Id, cliente.Id, conversa.Id);
    }

    private async Task<EasyStockDbContext> ComoLojaAsync(Guid empresa)
    {
        var db = fixture.CreateRlsClientDbContext();
        db.SetMobileTenantContext(empresa);
        await db.Database.OpenConnectionAsync();
        // O contexto de teste não leva o interceptor de tenant: a sessão da loja é posta na mão.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {empresa.ToString()}, false)");
        return db;
    }

    /// <summary>Contorna o no-op do domínio para provar o índice único do banco.</summary>
    private static void AdicionarTagDuplicada(DbContext db, Cliente cliente)
    {
        var copia = Cliente.Criar(cliente.EmpresaId, "rascunho");
        var tag = copia.AdicionarTag("sem_gluten", OrigemClienteTag.Sistema, DateTime.UtcNow)!;
        db.Add(tag);
        db.Entry(tag).Property(nameof(ClienteTag.ClienteId)).CurrentValue = cliente.Id;
    }
}
