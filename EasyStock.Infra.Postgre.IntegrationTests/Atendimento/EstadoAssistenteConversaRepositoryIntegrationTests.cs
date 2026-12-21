using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Atendimento;

/// <summary>
/// Estado da assistente por conversa (#3900) contra Postgres REAL: grava, lê e prova, com o login comum
/// (NOSUPERUSER, NOBYPASSRLS), que a loja B não lê nem altera o estado da conversa da loja A.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class EstadoAssistenteConversaRepositoryIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime Agora = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private async Task<(Guid Empresa, Guid Conversa)> SemearAsync()
    {
        var empresa = Guid.NewGuid();
        var conversa = Conversa.Abrir(empresa, "5511999990000", Agora);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.AtendimentoConversas.Add(conversa);
        var estado = EstadoAssistenteConversa.Criar(empresa, conversa.Id, Agora);
        estado.AgendarTurno(Agora.AddSeconds(30), Agora);
        estado.GuardarRascunho("Oi! Em que posso ajudar?", Agora);
        estado.RegistrarProposta("""{"item":"pizza"}""", Agora);
        await new EstadoAssistenteConversaRepository(db).AdicionarAsync(estado);
        await db.SaveChangesAsync();
        return (empresa, conversa.Id);
    }

    private static async Task<EasyStockDbContext> ComoLojaAsync(EasyStockDbContext cliente, Guid empresa)
    {
        cliente.SetMobileTenantContext(empresa);
        await cliente.Database.OpenConnectionAsync();
        // O contexto de teste não leva o interceptor de tenant: a sessão da loja é posta na mão, como em produção.
        await cliente.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {empresa.ToString()}, false)");
        return cliente;
    }

    [SkippableFact]
    public async Task Grava_e_le_o_estado_da_conversa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresa, conversa) = await SemearAsync();

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        var lido = await new EstadoAssistenteConversaRepository(db).ObterAsync(empresa, conversa);

        lido.Should().NotBeNull();
        lido!.RascunhoTexto.Should().Be("Oi! Em que posso ajudar?");
        lido.RespostasSeguidas.Should().Be(1);
        lido.TurnoDevidoEm.Should().Be(Agora.AddSeconds(30));
        lido.Desligada.Should().BeFalse();
        lido.PropostasJson.Should().Contain("pizza");
    }

    [SkippableFact]
    public async Task Loja_B_nao_le_o_estado_da_conversa_da_loja_A()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresaA, conversaA) = await SemearAsync();
        var empresaB = Guid.NewGuid();

        await using var cliente = await ComoLojaAsync(fixture.CreateRlsClientDbContext(), empresaB);
        var repo = new EstadoAssistenteConversaRepository(cliente);

        (await repo.ObterAsync(empresaB, conversaA)).Should().BeNull();
        (await repo.ObterAsync(empresaA, conversaA)).Should().BeNull("a policy esconde a linha mesmo com o EmpresaId certo no WHERE");
        var linhas = await cliente.Database.SqlQuery<int>(
            $"SELECT COUNT(*)::int AS \"Value\" FROM atendimento_assistente_estado WHERE conversa_id = {conversaA}").SingleAsync();
        linhas.Should().Be(0, "a policy tenant_isolation esconde a linha da loja A");
    }

    [SkippableFact]
    public async Task Loja_B_nao_altera_nem_apaga_o_estado_da_loja_A()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresaA, conversaA) = await SemearAsync();
        var empresaB = Guid.NewGuid();

        await using (var cliente = await ComoLojaAsync(fixture.CreateRlsClientDbContext(), empresaB))
        {
            var alteradas = await cliente.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE atendimento_assistente_estado SET desligada = true WHERE conversa_id = {conversaA}");
            var apagadas = await cliente.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM atendimento_assistente_estado WHERE conversa_id = {conversaA}");
            alteradas.Should().Be(0);
            apagadas.Should().Be(0);

            // WITH CHECK: com a sessão na loja B, gravar estado de empresa A é recusado.
            cliente.EstadosAssistenteConversa.Add(EstadoAssistenteConversa.Criar(empresaA, Guid.NewGuid(), Agora));
            var gravar = () => cliente.SaveChangesAsync();
            await gravar.Should().ThrowAsync<DbUpdateException>();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaA);
        var intacto = await new EstadoAssistenteConversaRepository(db).ObterAsync(empresaA, conversaA);
        intacto.Should().NotBeNull();
        intacto!.Desligada.Should().BeFalse();
    }

    [SkippableFact]
    public async Task Sem_RLS_e_sem_filtro_global_o_EmpresaId_explicito_ainda_barra_a_outra_loja()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresaA, conversaA) = await SemearAsync();
        var empresaB = Guid.NewGuid();
        // Pior caso do Worker: SuperAdmin desliga o filtro global e o superusuário do banco ignora a RLS.
        var worker = NSubstitute.Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>();
        worker.IsAuthenticated.Returns(true);
        worker.Nivel.Returns(EasyStock.Domain.Enums.NivelAcesso.SuperAdmin);
        await using var db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options, worker);
        var repo = new EstadoAssistenteConversaRepository(db);

        (await repo.ObterAsync(empresaA, conversaA)).Should().NotBeNull("o controle prova que a linha está visível nesta conexão");
        (await repo.ObterAsync(empresaB, conversaA)).Should().BeNull();
    }

    [SkippableFact]
    public async Task Turno_reagendado_por_outra_gravacao_derruba_a_conclusao_feita_com_a_data_antiga()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresa, conversa) = await SemearAsync();
        await using var doTurno = fixture.CreateDbContext();
        doTurno.SetMobileTenantContext(empresa);
        var lidoPeloTurno = await new EstadoAssistenteConversaRepository(doTurno).ObterAsync(empresa, conversa);

        await using (var daMensagemNova = fixture.CreateDbContext())
        {
            daMensagemNova.SetMobileTenantContext(empresa);
            var lido = await new EstadoAssistenteConversaRepository(daMensagemNova).ObterAsync(empresa, conversa);
            lido!.AgendarTurno(Agora.AddMinutes(5), Agora.AddMinutes(4));
            await daMensagemNova.SaveChangesAsync();
        }

        lidoPeloTurno!.ConcluirTurno(Agora.AddMinutes(4));
        var gravar = () => doTurno.SaveChangesAsync();

        await gravar.Should().ThrowAsync<DbUpdateConcurrencyException>();
        await using var conferir = fixture.CreateDbContext();
        conferir.SetMobileTenantContext(empresa);
        var noBanco = await new EstadoAssistenteConversaRepository(conferir).ObterAsync(empresa, conversa);
        noBanco!.TurnoDevidoEm.Should().Be(Agora.AddMinutes(5));
    }

    [SkippableFact]
    public async Task Hora_com_fracao_menor_que_o_microssegundo_nao_vira_conflito_nas_gravacoes_seguintes()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        var conversa = Conversa.Abrir(empresa, "5511999990001", Agora);
        // O banco guarda 6 casas de segundo e o relógio do .NET tem 7.
        var quebrado = Agora.AddTicks(1234567);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.AtendimentoConversas.Add(conversa);
        var estado = EstadoAssistenteConversa.Criar(empresa, conversa.Id, Agora);
        estado.AgendarTurno(quebrado, Agora);
        await new EstadoAssistenteConversaRepository(db).AdicionarAsync(estado);
        await db.SaveChangesAsync();

        estado.AdiarTurno(quebrado.AddTicks(11), Agora);
        await db.SaveChangesAsync();
        estado.ConcluirTurno(Agora);
        var gravar = () => db.SaveChangesAsync();

        await gravar.Should().NotThrowAsync();
    }

    [SkippableFact]
    public async Task Tabela_criada_depois_do_fixture_nasce_com_permissao_para_o_login_sob_RLS()
    {
        // Teste de migração derruba e recria as tabelas mais novas; a que nasce depois precisa da mesma permissão.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var dono = fixture.CreateDbContext();
        await dono.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS zz_permissao_login_rls_3900; CREATE TABLE zz_permissao_login_rls_3900 (id int);");
        try
        {
            await using var cliente = fixture.CreateRlsClientDbContext();
            var ler = () => cliente.Database.ExecuteSqlRawAsync("SELECT 1 FROM zz_permissao_login_rls_3900");

            await ler.Should().NotThrowAsync();
        }
        finally
        {
            await dono.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS zz_permissao_login_rls_3900");
        }
    }

    [SkippableFact]
    public async Task Loja_A_le_o_proprio_estado_sob_RLS()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresaA, conversaA) = await SemearAsync();

        await using var cliente = await ComoLojaAsync(fixture.CreateRlsClientDbContext(), empresaA);
        var lido = await new EstadoAssistenteConversaRepository(cliente).ObterAsync(empresaA, conversaA);

        lido.Should().NotBeNull();
        lido!.ConversaId.Should().Be(conversaA);
    }

    [SkippableFact]
    public async Task Listagem_dos_turnos_devidos_atravessa_as_empresas_so_com_o_bypass_e_devolve_so_ids()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresaA, conversaA) = await SemearAsync();
        var (empresaB, conversaB) = await SemearAsync();
        var (empresaC, conversaC) = await SemearAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaC);
            var repo = new EstadoAssistenteConversaRepository(db);
            (await repo.ObterAsync(empresaC, conversaC))!.ConcluirTurno(Agora);
            await db.SaveChangesAsync();
        }

        var vence = Agora.AddMinutes(1);

        // Sem bypass, a loja B só enxerga o turno da própria conversa.
        await using (var cliente = await ComoLojaAsync(fixture.CreateRlsClientDbContext(), empresaB))
        {
            var proprios = await new EstadoAssistenteConversaRepository(cliente).ListarTurnosDevidosAsync(vence, 1000);
            proprios.Should().OnlyContain(t => t.EmpresaId == empresaB);
        }

        // O Worker (login comum, NOBYPASSRLS) com o bypass ligado enxerga as empresas todas.
        await using var worker = fixture.CreateRlsClientDbContext();
        await worker.Database.OpenConnectionAsync();
        await worker.Database.ExecuteSqlRawAsync("SELECT set_config('app.bypass_rls', 'true', false)");
        var devidos = await new EstadoAssistenteConversaRepository(worker).ListarTurnosDevidosAsync(vence, 1000);

        devidos.Should().Contain(new TurnoDevido(empresaA, conversaA));
        devidos.Should().Contain(new TurnoDevido(empresaB, conversaB));
        devidos.Should().NotContain(t => t.ConversaId == conversaC, "turno concluído não é devido");
        (await new EstadoAssistenteConversaRepository(worker).ListarTurnosDevidosAsync(Agora, 1000))
            .Should().NotContain(t => t.ConversaId == conversaA, "o turno de A só vence 30 s depois");
        (await new EstadoAssistenteConversaRepository(worker).ListarTurnosDevidosAsync(vence, 1)).Should().HaveCount(1);
    }
}
