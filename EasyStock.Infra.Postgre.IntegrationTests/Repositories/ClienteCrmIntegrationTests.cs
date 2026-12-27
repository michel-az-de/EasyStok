using EasyStock.Application.UseCases.ClienteCrm;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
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

    /// <summary>
    /// #4096: quem volta sem cadastro vê a nota da conversa anterior (mesmo canal e contato), o vínculo a leva para a
    /// ficha e o desvínculo a devolve. Os vínculos ignoram o RLS para o filtro de empresa do gatilho trabalhar sozinho.
    /// </summary>
    [SkippableFact]
    public async Task NotaDaConversaAnteriorAcompanhaOContatoSobRls()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        var a = await SemearConversaAsync("66666666000191", Agora);
        var b = await SemearConversaAsync("77777777000191", Agora);
        var bia = Cliente.Criar(a.EmpresaId, "Bia");
        var anterior = Contato(a.EmpresaId, "ig-1", encerrada: true);
        var nova = Contato(a.EmpresaId, "ig-1");
        var outroCanal = Contato(a.EmpresaId, "ig-1", canal: CanalConversa.Messenger);
        var outroContato = Contato(a.EmpresaId, "ig-2");
        var outraLoja = Contato(b.EmpresaId, "ig-1");
        // O mesmo contato com cadastro na outra loja não torna o desta "ambíguo".
        await SemearAsync(bia, anterior, nova, outroCanal, outroContato, outraLoja,
            Contato(b.EmpresaId, "ig-1", b.ClienteId, encerrada: true));
        await SemearAsync(Nota(anterior, "de ontem"), Nota(outroCanal, "outro canal"),
            Nota(outroContato, "outro contato"), Nota(outraLoja, "outra loja"));

        (await NasNotasDaConversaAsync(a.EmpresaId, nova)).Should().Equal("de ontem");
        (await NasNotasDaConversaAsync(a.EmpresaId, outroCanal)).Should().Equal("outro canal");
        (await NasNotasDaConversaAsync(a.EmpresaId, outroContato)).Should().Equal("outro contato");
        (await NasNotasDaConversaAsync(b.EmpresaId, outraLoja)).Should().Equal("outra loja");
        (await NasNotasDaConversaAsync(b.EmpresaId, nova)).Should().BeEmpty("a outra loja não lê a nota desta");

        await VincularSemRlsAsync(nova, a.ClienteId);
        (await NaFichaAsync(a.EmpresaId, a.ClienteId)).Should().Equal("de ontem");

        await VincularSemRlsAsync(nova, null);
        (await NaFichaAsync(a.EmpresaId, a.ClienteId)).Should().BeEmpty("o vínculo errado leva a nota herdada de volta");
        (await NasNotasDaConversaAsync(a.EmpresaId, nova)).Should().Equal("de ontem");

        await VincularSemRlsAsync(nova, bia.Id);
        (await NaFichaAsync(a.EmpresaId, bia.Id)).Should().Equal("de ontem");
        (await NaFichaAsync(a.EmpresaId, a.ClienteId)).Should().BeEmpty();

        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        (await db.Set<ClienteNota>().IgnoreQueryFilters()
                .Where(n => n.Texto == "outro canal" || n.Texto == "outro contato" || n.Texto == "outra loja")
                .Select(n => n.ClienteId).ToListAsync())
            .Should().HaveCount(3).And.OnlyContain(id => id == null);
    }

    /// <summary>#4096: contato com dois cadastros, ou de quem a equipe já o retirou, não leva nota para ficha alguma.</summary>
    [SkippableFact]
    public async Task NotaDaConversaAnteriorNaoEntraEmFichaDuvidosaSobRls()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        var a = await SemearConversaAsync("88888888000191", Agora);
        var bia = Cliente.Criar(a.EmpresaId, "Bia");

        // Dois cadastros no mesmo contato.
        var semDono = Contato(a.EmpresaId, "ig-3", encerrada: true);
        await SemearAsync(bia, Contato(a.EmpresaId, "ig-3", a.ClienteId, encerrada: true), semDono);
        await SemearAsync(Nota(semDono, "de quem?"));
        await SemearAsync(Contato(a.EmpresaId, "ig-3", bia.Id));
        (await NaFichaAsync(a.EmpresaId, bia.Id)).Should().BeEmpty();

        // Nota herdada sai da ficha no desvínculo, mesmo com outra conversa do contato ainda ligada.
        var antiga = Contato(a.EmpresaId, "ig-4", encerrada: true);
        await SemearAsync(antiga);
        await SemearAsync(Nota(antiga, "antiga"));
        await SemearAsync(Contato(a.EmpresaId, "ig-4", a.ClienteId, encerrada: true));
        var corrigida = Contato(a.EmpresaId, "ig-4", a.ClienteId);
        await SemearAsync(corrigida);
        (await NaFichaAsync(a.EmpresaId, a.ClienteId)).Should().Equal("antiga");
        await VincularSemRlsAsync(corrigida, null);
        (await NaFichaAsync(a.EmpresaId, a.ClienteId)).Should().BeEmpty();

        // Vínculo automático (e-mail, WhatsApp) não desfaz o que a equipe corrigiu.
        await SemearAsync(Nota(corrigida, "recusada"));
        await AlterarSemRlsAsync(corrigida, c => c.Encerrar(Agora));
        var automatica = Contato(a.EmpresaId, "ig-4", a.ClienteId);
        await SemearAsync(automatica);
        (await NaFichaAsync(a.EmpresaId, a.ClienteId)).Should().BeEmpty();

        // Confirmado pela equipe, entra o que nunca foi recusado.
        await AlterarSemRlsAsync(automatica, c => c.Encerrar(Agora));
        var confirmada = Contato(a.EmpresaId, "ig-4");
        await SemearAsync(confirmada);
        await VincularSemRlsAsync(confirmada, a.ClienteId);
        (await NaFichaAsync(a.EmpresaId, a.ClienteId)).Should().Equal("antiga");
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

    private static readonly DateTime Agora = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private static Conversa Contato(Guid empresa, string contato, Guid? cliente = null,
        CanalConversa canal = CanalConversa.Instagram, bool encerrada = false)
    {
        var conversa = Conversa.Abrir(empresa, contato, Agora, "Perfil", cliente, canal);
        if (encerrada) conversa.Encerrar(Agora);
        return conversa;
    }

    private static ClienteNota Nota(Conversa conversa, string texto) =>
        ClienteNota.Criar(conversa.EmpresaId, null, texto, "Baba", Agora, conversaId: conversa.Id);

    private async Task SemearAsync(params object[] entidades)
    {
        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        db.AddRange(entidades);
        await db.SaveChangesAsync();
    }

    private async Task<IEnumerable<string>> NasNotasDaConversaAsync(Guid loja, Conversa conversa)
    {
        await using var db = await ComoLojaAsync(loja);
        return (await new ClienteCrmRepository(db).ListarNotasDaConversaAsync(conversa.EmpresaId, conversa.Id, 10))
            .Select(n => n.Texto).ToList();
    }

    private async Task<IEnumerable<string>> NaFichaAsync(Guid loja, Guid cliente)
    {
        await using var db = await ComoLojaAsync(loja);
        return (await new ClienteCrmRepository(db).ListarNotasAsync(loja, cliente, 10)).Select(n => n.Texto).ToList();
    }

    private Task VincularSemRlsAsync(Conversa alvo, Guid? cliente) =>
        AlterarSemRlsAsync(alvo, c => c.CorrigirVinculoCliente(cliente, c.VinculoRevisao));

    private async Task AlterarSemRlsAsync(Conversa alvo, Action<Conversa> acao)
    {
        await using var db = fixture.CreateRlsClientDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT set_config('app.bypass_rls', 'true', false)");
        using var _ = db.UseRowLevelSecurityBypass();
        acao(await db.Set<Conversa>().IgnoreQueryFilters().SingleAsync(c => c.Id == alvo.Id));
        await db.SaveChangesAsync();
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
