using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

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
    public async Task Loja_A_le_o_proprio_estado_sob_RLS()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresaA, conversaA) = await SemearAsync();

        await using var cliente = await ComoLojaAsync(fixture.CreateRlsClientDbContext(), empresaA);
        var lido = await new EstadoAssistenteConversaRepository(cliente).ObterAsync(empresaA, conversaA);

        lido.Should().NotBeNull();
        lido!.ConversaId.Should().Be(conversaA);
    }
}
