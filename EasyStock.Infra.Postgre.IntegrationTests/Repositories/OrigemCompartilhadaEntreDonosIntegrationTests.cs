using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Application.UseCases.Common;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3972: a mesma instância de <see cref="OrigemAnuncio"/> (owned type do EF) não pode ficar em dois donos. Mede, em Postgres
/// real, que gravar o pedido ou a conversa com a origem de outro dono não zera nem derruba as colunas do primeiro.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class OrigemCompartilhadaEntreDonosIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTimeOffset Instante = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static OrigemAnuncio Cpc() => new CampanhaInput(
        UtmSource: "google", UtmMedium: "cpc", UtmCampaign: "natal-fondue", UtmContent: "anuncio-a", UtmTerm: "fondue")
        .ParaOrigem(OrigemAnuncio.ViaSiteChat, Instante)!;

    private static OrigemAnuncio Organica() => new CampanhaInput(UtmSource: "instagram", UtmMedium: "organico")
        .ParaOrigem(OrigemAnuncio.ViaSiteChat, Instante)!;

    private EasyStockDbContext Contexto(Guid empresa)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        return db;
    }

    private async Task<Guid> SemearEmpresaAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Origem copia 3972", null);
        await using var seed = fixture.CreateDbContext();
        using var bypass = seed.UseRowLevelSecurityBypass();
        seed.Empresas.Add(empresa);
        await seed.SaveChangesAsync();
        return empresa.Id;
    }

    private static StorefrontEntity Loja(Guid empresa) =>
        StorefrontEntity.Criar(empresa, $"loja-{Guid.NewGuid():N}"[..20], "Loja", 0m);

    private static Conversa NovaChatSite(Guid empresa, string contato)
    {
        var c = Conversa.Abrir(empresa, contato, DateTime.UtcNow, "Contato de teste", canal: CanalConversa.ChatSite);
        c.RegistrarEntrada(DateTime.UtcNow);
        return c;
    }

    [SkippableFact]
    public async Task ConversaChatSiteComAnuncio_PedidoDeCampanhaOrganica_ConversaEPedidoSaemComOAnuncio()
    {
        var empresa = await SemearEmpresaAsync();
        var anuncio = Cpc();
        var conversa = NovaChatSite(empresa, Guid.NewGuid().ToString("N"));
        conversa.RegistrarOrigemAnuncio(anuncio);
        await using (var seed = Contexto(empresa))
        {
            seed.AtendimentoConversas.Add(conversa);
            await seed.SaveChangesAsync();
        }

        var pedido = Pedido.Criar(empresa);
        await using (var db = Contexto(empresa))
        {
            var rastreada = await db.AtendimentoConversas.SingleAsync(c => c.Id == conversa.Id);
            var origemDoPedido = CampanhaInput.Resolver(
                new CampanhaInput(UtmSource: "instagram", UtmMedium: "organico"), rastreada.OrigemAnuncio,
                OrigemAnuncio.ViaSite, Instante);
            pedido.DefinirOrigemAnuncio(origemDoPedido);
            db.Pedidos.Add(pedido);
            await db.SaveChangesAsync();
        }

        await using var leitura = Contexto(empresa);
        var conversaLida = await leitura.AtendimentoConversas.AsNoTracking().SingleAsync(c => c.Id == conversa.Id);
        var pedidoLido = await leitura.Pedidos.AsNoTracking().SingleAsync(p => p.Id == pedido.Id);
        conversaLida.OrigemAnuncio.Should().Be(anuncio, "salvar o pedido não pode zerar as colunas do dono original");
        pedidoLido.OrigemAnuncio.Should().Be(anuncio);
    }

    [SkippableFact]
    public async Task ObterOuCriar_ConversaComAnuncioESessaoNovaOrganica_MantemOAnuncio()
    {
        var empresa = await SemearEmpresaAsync();
        var loja = Loja(empresa);
        var anuncio = Cpc();
        var antiga = SessaoChatSite.Abrir(empresa, loja.Id, AcessoChatSite.HashDoToken("tok-a-" + empresa), DateTime.UtcNow, anuncio);
        var conversa = NovaChatSite(empresa, antiga.ContatoIdExterno);
        conversa.RegistrarOrigemAnuncio(anuncio);
        antiga.VincularConversa(conversa.Id);
        var organica = Organica();
        var nova = SessaoChatSite.Abrir(empresa, loja.Id, AcessoChatSite.HashDoToken("tok-b-" + empresa), DateTime.UtcNow, organica);
        nova.VincularConversa(conversa.Id);
        await using (var seed = Contexto(empresa))
        {
            seed.Storefronts.Add(loja);
            seed.AtendimentoConversas.Add(conversa);
            seed.SessoesChatSite.AddRange(antiga, nova);
            await seed.SaveChangesAsync();
        }

        await using (var db = Contexto(empresa))
        {
            var sessao = await db.SessoesChatSite.SingleAsync(s => s.Id == nova.Id);
            var obtida = await new ConversaChatSiteService(new ConversaRepository(db), db, new SessaoChatSiteRepository(db))
                .ObterOuCriarAsync(sessao, null, DateTime.UtcNow);
            obtida.Id.Should().Be(conversa.Id);
        }

        await using var leitura = Contexto(empresa);
        (await leitura.AtendimentoConversas.AsNoTracking().SingleAsync(c => c.Id == conversa.Id)).OrigemAnuncio.Should().Be(anuncio);
        (await leitura.SessoesChatSite.AsNoTracking().SingleAsync(s => s.Id == nova.Id)).OrigemAnuncio.Should().Be(organica);
    }

    [SkippableFact]
    public async Task ObterOuCriar_ConversaSemOrigemESessaoComOrigem_GravaNaConversaEASessaoMantemASua()
    {
        var empresa = await SemearEmpresaAsync();
        var loja = Loja(empresa);
        var anuncio = Cpc();
        var sessaoSemente = SessaoChatSite.Abrir(empresa, loja.Id, AcessoChatSite.HashDoToken("tok-c-" + empresa), DateTime.UtcNow, anuncio);
        var conversa = NovaChatSite(empresa, sessaoSemente.ContatoIdExterno);
        sessaoSemente.VincularConversa(conversa.Id);
        await using (var seed = Contexto(empresa))
        {
            seed.Storefronts.Add(loja);
            seed.AtendimentoConversas.Add(conversa);
            seed.SessoesChatSite.Add(sessaoSemente);
            await seed.SaveChangesAsync();
        }

        await using (var db = Contexto(empresa))
        {
            var sessao = await db.SessoesChatSite.SingleAsync(s => s.Id == sessaoSemente.Id);
            await new ConversaChatSiteService(new ConversaRepository(db), db, new SessaoChatSiteRepository(db))
                .ObterOuCriarAsync(sessao, null, DateTime.UtcNow);
        }

        await using var leitura = Contexto(empresa);
        (await leitura.AtendimentoConversas.AsNoTracking().SingleAsync(c => c.Id == conversa.Id)).OrigemAnuncio.Should().Be(anuncio);
        (await leitura.SessoesChatSite.AsNoTracking().SingleAsync(s => s.Id == sessaoSemente.Id)).OrigemAnuncio.Should().Be(anuncio);
    }
}
