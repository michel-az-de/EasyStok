using EasyStock.Application.UseCases.Common;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3972: origem orgânica não substitui origem já gravada na conversa; só preenche quando não há.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class OrigemOrganicaNaoSubstituiIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Conversa_comAnuncioCtwa_MantemOAnuncioDepoisDaVisitaDireta_ESemOrigemRecebeAOrganica()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = DateTime.UtcNow;
        var empresa = Empresa.Criar("Origem organica nao substitui", null);
        var direto = new CampanhaInput(UtmSource: "direto", UtmMedium: "Organico")
            .ParaOrigem(OrigemAnuncio.ViaSiteChat, new DateTimeOffset(agora))!;

        var comAnuncio = Nova(empresa.Id, "5511977771001", agora.AddMinutes(-1));
        comAnuncio.RegistrarOrigemAnuncio(OrigemAnuncio.DoAnuncioWhatsApp("123", "Fondue de Natal", "ctwa-x", new DateTimeOffset(agora)));
        comAnuncio.RegistrarOrigemAnuncio(direto);
        var semOrigem = Nova(empresa.Id, "5511977771002", agora.AddMinutes(-2));
        semOrigem.RegistrarOrigemAnuncio(direto);
        await using (var seed = fixture.CreateDbContext())
        {
            using var bypass = seed.UseRowLevelSecurityBypass();
            seed.Empresas.Add(empresa);
            seed.AtendimentoConversas.AddRange(comAnuncio, semOrigem);
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var itens = await new ConversaRepository(db).ListarInboxAsync(empresa.Id, null, null, null, 1, 10);

        var a = itens.Single(i => i.Id == comAnuncio.Id).Origem!;
        a.Via.Should().Be(OrigemAnuncio.ViaAnuncioWhatsApp);
        a.TituloAnuncio.Should().Be("Fondue de Natal");
        a.Meio.Should().BeNull();
        var o = itens.Single(i => i.Id == semOrigem.Id).Origem!;
        o.Meio.Should().Be(OrigemAnuncio.MeioOrganico, "utm_medium=Organico é gravado em minúsculas");
        o.Fonte.Should().Be("direto");
    }

    private static Conversa Nova(Guid empresaId, string telefone, DateTime em)
    {
        var c = Conversa.Abrir(empresaId, telefone, em, "Contato de teste");
        c.RegistrarEntrada(em);
        return c;
    }
}
