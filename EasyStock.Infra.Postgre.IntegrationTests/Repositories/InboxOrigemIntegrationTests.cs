using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3972: a inbox expõe a origem que a conversa já guarda; sem origem gravada, nulo; sempre dentro da empresa.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class InboxOrigemIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Inbox_TrazAOrigemDaConversa_ENulaQuandoNaoHa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = DateTime.UtcNow;
        var empresa = Empresa.Criar("Inbox origem", null);
        var outra = Empresa.Criar("Inbox origem outra", null);

        var organica = Nova(empresa.Id, "5511977770001", agora.AddMinutes(-1));
        organica.RegistrarOrigemAnuncio(OrigemAnuncio.DoSite(
            new OrigemAnuncio.Utms("instagram", "organico", null, null, null),
            new OrigemAnuncio.IdsDeClique(null, null, null, null), OrigemAnuncio.ViaSiteChat, false, new DateTimeOffset(agora))!);
        var anuncio = Nova(empresa.Id, "5511977770002", agora.AddMinutes(-2));
        anuncio.RegistrarOrigemAnuncio(OrigemAnuncio.DoAnuncioWhatsApp("123", "Fondue de Natal", "ctwa-segredo", new DateTimeOffset(agora)));
        var semOrigem = Nova(empresa.Id, "5511977770003", agora.AddMinutes(-3));
        var deOutraEmpresa = Nova(outra.Id, "5511977770004", agora.AddMinutes(-4));
        await using (var seed = fixture.CreateDbContext())
        {
            using var bypass = seed.UseRowLevelSecurityBypass();
            seed.Empresas.AddRange(empresa, outra);
            seed.AtendimentoConversas.AddRange(organica, anuncio, semOrigem, deOutraEmpresa);
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var itens = await new ConversaRepository(db).ListarInboxAsync(empresa.Id, null, null, null, 1, 10);

        itens.Should().HaveCount(3);
        var o = itens.Single(i => i.Id == organica.Id).Origem!;
        o.Should().BeEquivalentTo(new { Plataforma = "meta", Via = "site_chat", Fonte = "instagram", Meio = "organico", Campanha = (string?)null, TituloAnuncio = (string?)null, TemIdClique = false });
        var a = itens.Single(i => i.Id == anuncio.Id).Origem!;
        a.Should().BeEquivalentTo(new { Plataforma = "meta", Via = "anuncio_whatsapp", TituloAnuncio = "Fondue de Natal", TemIdClique = true });
        itens.Single(i => i.Id == semOrigem.Id).Origem.Should().BeNull();
        itens.Single(i => i.Id == organica.Id).IniciadaEm.Should().BeCloseTo(agora.AddMinutes(-1), TimeSpan.FromSeconds(1), "o cabeçalho mostra a hora do 1º contato");
    }

    private static Conversa Nova(Guid empresaId, string telefone, DateTime em)
    {
        var c = Conversa.Abrir(empresaId, telefone, em, "Contato de teste");
        c.RegistrarEntrada(em);
        return c;
    }
}
