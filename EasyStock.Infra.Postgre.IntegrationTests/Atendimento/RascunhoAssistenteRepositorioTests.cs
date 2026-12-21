using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using NSubstitute;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Atendimento;

/// <summary>
/// #3900, rascunho para a dona: a consulta "última mensagem de cliente ou equipe" e o descarte do rascunho contra Postgres
/// REAL, com duas lojas e o login comum (NOSUPERUSER, NOBYPASSRLS): uma loja não vê a conversa da outra nem mexe no rascunho dela.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class RascunhoAssistenteRepositorioTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime T0 = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private async Task<(Guid Empresa, Guid Conversa)> SemearAsync(DateTime? clienteEm = null)
    {
        var empresa = Guid.NewGuid();
        var conversa = Conversa.Abrir(empresa, "5511999990000", T0);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.AtendimentoConversas.Add(conversa);
        db.AtendimentoMensagens.Add(Mensagem.Entrada(empresa, conversa.Id, clienteEm ?? T0, TipoConteudoMensagem.Texto, "oi"));
        var estado = EstadoAssistenteConversa.Criar(empresa, conversa.Id, T0);
        estado.GuardarRascunho($"rascunho da {empresa}", T0.AddMinutes(1));
        await new EstadoAssistenteConversaRepository(db).AdicionarAsync(estado);
        await db.SaveChangesAsync();
        return (empresa, conversa.Id);
    }

    private async Task AcrescentarAsync(Guid empresa, Mensagem mensagem)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.AtendimentoMensagens.Add(mensagem);
        await db.SaveChangesAsync();
    }

    private static async Task<EasyStockDbContext> ComoLojaAsync(EasyStockDbContext cliente, Guid empresa)
    {
        cliente.SetMobileTenantContext(empresa);
        await cliente.Database.OpenConnectionAsync();
        await cliente.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {empresa.ToString()}, false)");
        return cliente;
    }

    [SkippableFact]
    public async Task Ultima_mensagem_de_pessoa_ignora_sistema_e_programada_e_pega_a_da_equipe()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresa, conversa) = await SemearAsync();
        await AcrescentarAsync(empresa, Mensagem.Saida(empresa, conversa, AutorMensagem.Dona, T0.AddMinutes(2), TipoConteudoMensagem.Texto, "da dona"));
        await AcrescentarAsync(empresa, Mensagem.Saida(empresa, conversa, AutorMensagem.Sistema, T0.AddMinutes(3), TipoConteudoMensagem.Texto, "nota"));
        var programada = Mensagem.Saida(empresa, conversa, AutorMensagem.Atendente, T0.AddMinutes(4), TipoConteudoMensagem.Texto, "programada");
        programada.MarcarComoProgramada();
        await AcrescentarAsync(empresa, programada);
        await AcrescentarAsync(empresa, Mensagem.Saida(empresa, conversa, AutorMensagem.Agente, T0.AddMinutes(5), TipoConteudoMensagem.Texto, "agente"));

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        var ultima = await new ConversaRepository(db).ObterInstanteDaUltimaMensagemDePessoaAsync(empresa, conversa);

        ultima.Should().Be(T0.AddMinutes(2));
    }

    [SkippableFact]
    public async Task Ultima_mensagem_de_pessoa_da_loja_B_nao_enxerga_a_conversa_da_loja_A()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresaA, conversaA) = await SemearAsync();
        var (empresaB, conversaB) = await SemearAsync(T0.AddMinutes(9));

        await using var cliente = await ComoLojaAsync(fixture.CreateRlsClientDbContext(), empresaB);
        var repo = new ConversaRepository(cliente);

        (await repo.ObterInstanteDaUltimaMensagemDePessoaAsync(empresaB, conversaA)).Should().BeNull();
        (await repo.ObterInstanteDaUltimaMensagemDePessoaAsync(empresaA, conversaA)).Should().BeNull("a policy esconde a linha mesmo com o EmpresaId certo");
        (await repo.ObterInstanteDaUltimaMensagemDePessoaAsync(empresaB, conversaB)).Should().Be(T0.AddMinutes(9));

        await using var semRls = fixture.CreateDbContext();
        semRls.SetMobileTenantContext(empresaB);
        (await new ConversaRepository(semRls).ObterInstanteDaUltimaMensagemDePessoaAsync(empresaB, conversaA))
            .Should().BeNull("o EmpresaId explicito barra a outra loja mesmo sem RLS");
    }

    [SkippableFact]
    public async Task Descartar_numa_loja_nao_altera_o_rascunho_da_outra()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresaA, conversaA) = await SemearAsync();
        var (empresaB, conversaB) = await SemearAsync();

        await using (var cliente = await ComoLojaAsync(fixture.CreateRlsClientDbContext(), empresaB))
        {
            var repo = new EstadoAssistenteConversaRepository(cliente);
            (await repo.ObterAsync(empresaB, conversaA)).Should().BeNull("a loja B não lê o estado da conversa da A");
            (await repo.ObterAsync(empresaB, conversaB))!.DescartarRascunho(T0.AddMinutes(10));
            await cliente.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaA);
        var repoA = new EstadoAssistenteConversaRepository(db);
        (await repoA.ObterAsync(empresaA, conversaA))!.RascunhoTexto.Should().Be($"rascunho da {empresaA}");

        await using var dbB = fixture.CreateDbContext();
        dbB.SetMobileTenantContext(empresaB);
        (await new EstadoAssistenteConversaRepository(dbB).ObterAsync(empresaB, conversaB))!.RascunhoTexto
            .Should().BeNull("o descarte da loja B valeu para a B");
    }

    [SkippableFact]
    public async Task Sem_RLS_e_sem_filtro_global_o_EmpresaId_explicito_barra_a_outra_loja_na_ultima_mensagem()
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
        var repo = new ConversaRepository(db);

        (await repo.ObterInstanteDaUltimaMensagemDePessoaAsync(empresaA, conversaA)).Should().Be(T0, "o controle prova que a linha está visível");
        (await repo.ObterInstanteDaUltimaMensagemDePessoaAsync(empresaB, conversaA)).Should().BeNull();
    }
}
