using EasyStock.Domain.Entities.Operacao;
using EasyStock.Domain.Enums.Operacao;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Operacao;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3612: o repositório do deck em Postgres real. Prova o que o fake em memória não prova: o SqlState real da
/// violação do índice único (idempotência), o UPDATE condicional de resposta e entrega (uma linha só, antes de
/// <c>ExpiraEm</c>) e o isolamento por empresa.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class DeckMensagemRepositoryIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly DateTime Agora = new(2026, 12, 3, 15, 0, 0, DateTimeKind.Utc);

    private EasyStockDbContext Contexto(Guid empresa)
    {
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        return db;
    }

    private static DeckMensagem Nova(Guid empresa, string? chave = null, int? expiraEmMinutos = null) =>
        DeckMensagem.Criar(empresa, "agente-backup", "Backup falhou", "Rodar de novo?", NivelDeckMensagem.Aviso,
            ["Sim", "Depois"], expiraEmMinutos, chave, Agora);

    [SkippableFact]
    public async Task Duas_insercoes_com_a_mesma_chave_na_mesma_empresa_a_segunda_nao_lanca_e_a_primeira_e_localizavel()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var primeira = Nova(empresa, "chave-repetida");
        var segunda = Nova(empresa, "chave-repetida");

        await using (var db = Contexto(empresa))
            (await new DeckMensagemRepository(db).AdicionarAsync(primeira)).Should().BeTrue();

        await using (var db = Contexto(empresa))
        {
            var repo = new DeckMensagemRepository(db);
            (await repo.AdicionarAsync(segunda)).Should().BeFalse("a violação do índice único vira false, não exceção");
            var vencedora = await repo.ObterPorChaveAsync(empresa, "chave-repetida");
            vencedora.Should().NotBeNull();
            vencedora!.Id.Should().Be(primeira.Id);
        }

        // A mesma chave em outra empresa é outra mensagem: o índice é por empresa.
        var outra = Guid.NewGuid();
        await using var dbOutra = Contexto(outra);
        (await new DeckMensagemRepository(dbOutra).AdicionarAsync(Nova(outra, "chave-repetida"))).Should().BeTrue();
    }

    [SkippableFact]
    public async Task Duas_respostas_a_mesma_mensagem_so_uma_grava()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var msg = Nova(empresa);
        await using (var db = Contexto(empresa))
            await new DeckMensagemRepository(db).AdicionarAsync(msg);

        await using var dbA = Contexto(empresa);
        await using var dbB = Contexto(empresa);
        (await new DeckMensagemRepository(dbA).ResponderAsync(empresa, msg.Id, "Sim", Agora.AddMinutes(1))).Should().BeTrue();
        (await new DeckMensagemRepository(dbB).ResponderAsync(empresa, msg.Id, "Depois", Agora.AddMinutes(2))).Should().BeFalse();

        await using var conferir = Contexto(empresa);
        var gravada = await new DeckMensagemRepository(conferir).ObterAsync(empresa, msg.Id);
        gravada!.Estado.Should().Be(EstadoDeckMensagem.Respondida);
        gravada.OpcaoEscolhida.Should().Be("Sim");
    }

    [SkippableFact]
    public async Task Resposta_e_entrega_depois_de_ExpiraEm_nao_gravam()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var msg = Nova(empresa, expiraEmMinutos: 10);
        await using (var db = Contexto(empresa))
            await new DeckMensagemRepository(db).AdicionarAsync(msg);

        var vencido = Agora.AddMinutes(11);
        await using var dbOp = Contexto(empresa);
        var repo = new DeckMensagemRepository(dbOp);
        (await repo.MarcarEntregueAsync(empresa, msg.Id, vencido)).Should().BeFalse();
        (await repo.ResponderAsync(empresa, msg.Id, "Sim", vencido)).Should().BeFalse();

        await using var conferir = Contexto(empresa);
        var intacta = await new DeckMensagemRepository(conferir).ObterAsync(empresa, msg.Id);
        intacta!.Estado.Should().Be(EstadoDeckMensagem.Pendente);
        intacta.EntregueEm.Should().BeNull();
        intacta.OpcaoEscolhida.Should().BeNull();

        // Dentro do prazo as duas gravam: o teste acima falha pelo prazo, não por outro motivo.
        (await repo.MarcarEntregueAsync(empresa, msg.Id, Agora.AddMinutes(5))).Should().BeTrue();
        (await repo.ResponderAsync(empresa, msg.Id, "Sim", Agora.AddMinutes(6))).Should().BeTrue();
    }

    [SkippableFact]
    public async Task Outra_empresa_nao_enxerga_leitura_nem_listagem_nem_grava()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var dona = Guid.NewGuid();
        var outra = Guid.NewGuid();
        var msg = Nova(dona, "chave-da-dona");
        await using (var db = Contexto(dona))
            await new DeckMensagemRepository(db).AdicionarAsync(msg);

        await using var dbOutra = Contexto(outra);
        var repo = new DeckMensagemRepository(dbOutra);
        (await repo.ObterAsync(outra, msg.Id)).Should().BeNull();
        (await repo.ObterPorChaveAsync(outra, "chave-da-dona")).Should().BeNull();
        (await repo.ListarAbertasAsync(outra, Agora, 10)).Should().BeEmpty();
        (await repo.ContarAbertasAsync(outra, Agora)).Should().Be(0);
        (await repo.MarcarEntregueAsync(outra, msg.Id, Agora)).Should().BeFalse();
        (await repo.ResponderAsync(outra, msg.Id, "Sim", Agora)).Should().BeFalse();

        await using var dbDona = Contexto(dona);
        var intacta = await new DeckMensagemRepository(dbDona).ObterAsync(dona, msg.Id);
        intacta!.Estado.Should().Be(EstadoDeckMensagem.Pendente);
        (await new DeckMensagemRepository(dbDona).ListarAbertasAsync(dona, Agora, 10)).Should().ContainSingle();
    }

    // O Contexto() acima é superusuário e ignora o RLS: estes dois usam o papel sujeito à policy tenant_isolation.
    private async Task<EasyStockDbContext> ContextoRlsAsync(Guid empresa)
    {
        var db = fixture.CreateRlsClientDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {empresa.ToString()}, false)");
        return db;
    }

    [SkippableFact]
    public async Task Policy_esconde_a_outra_empresa_mesmo_sem_o_filtro_da_aplicacao()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await using (var db = Contexto(a))
            await new DeckMensagemRepository(db).AdicionarAsync(Nova(a));
        await using (var db = Contexto(b))
            await new DeckMensagemRepository(db).AdicionarAsync(Nova(b));

        await using var rls = await ContextoRlsAsync(a);
        (await rls.DeckMensagens.IgnoreQueryFilters().Select(m => m.EmpresaId).Distinct().ToListAsync()).Should().Equal(a);
    }

    [SkippableFact]
    public async Task Policy_recusa_inserir_linha_de_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        await using var rls = await ContextoRlsAsync(a);
        rls.DeckMensagens.Add(Nova(b));
        await FluentActions.Invoking(() => rls.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
    }
}
