using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// Link do cardápio da conversa (S48) em Postgres real: a requisição anônima acha o link pelo hash sem
/// tenant, o uso é atômico (um pedido só), o uso volta quando o pedido é recusado e a tabela tem RLS.
/// </summary>
public class LinkCardapioConversaIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    /// <summary>
    /// #3509: o envio do agente gera a comanda dentro da transação do turno. Se o canal lançar, o rollback
    /// devolve a validade do link anterior. Falha assíncrona de entrega (webhook) fica fora deste teste.
    /// </summary>
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnvioDoAgenteQueFalhaMantemOLinkAnteriorValido(bool comImagem)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        var conversa = Conversa.Abrir(empresa, "5511999998888", agora);
        // Falta 1 h: perto de vencer, então o envio gera link novo e vence este dentro da transação.
        var anterior = LinkCardapioConversa.Gerar(empresa, conversa.Id,
            AcessoChatSite.HashDoToken(AcessoChatSite.NovoToken()), agora.AddHours(-23));
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa);
            seed.AtendimentoConversas.Add(conversa);
            seed.LinksCardapioConversa.Add(anterior);
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        var storefront = StorefrontEntity.Criar(empresa, "loja-teste", "Loja Teste", 0m);
        if (comImagem) typeof(StorefrontEntity).GetProperty("CardapioImagemUrl")!.SetValue(storefront, "https://cdn.test/cardapio.png");
        var storefronts = Substitute.For<IStorefrontRepository>();
        storefronts.GetByEmpresaAsync(empresa, Arg.Any<CancellationToken>()).Returns(storefront);
        var linksDuranteOEnvio = 0;
        Task<EnvioWhatsAppResult> Falhar()
        {
            linksDuranteOEnvio = db.LinksCardapioConversa.AsNoTracking().Count(l => l.ConversaId == conversa.Id);
            throw new HttpRequestException("canal fora");
        }
        var canal = Substitute.For<IWhatsAppCloudClient>();
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ => Falhar());
        canal.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ => Falhar());
        var conversas = new ConversaRepository(db);
        var servico = new LinkCardapioConversaService(new LinkCardapioConversaRepository(db),
            new SaudacaoAtendimento(storefronts, new ConfigurationBuilder().Build()), db, conversas);
        var envioCardapio = new EnvioCardapioConversaService(storefronts, servico, canal, conversas);
        var ferramenta = new EnviarCardapioImagemFerramenta(envioCardapio, servico, conversas);
        var atual = (await conversas.ObterPorIdAsync(empresa, conversa.Id))!;

        var envio = () => db.ExecuteInTransactionSemRetryAsync(t => ferramenta.ExecutarAsync(
            new ContextoTurnoAgente(empresa, atual, agora), JsonSerializer.SerializeToElement(new { }), t));

        await envio.Should().ThrowAsync<HttpRequestException>();
        linksDuranteOEnvio.Should().Be(2, "o link novo já existia na transação quando o canal falhou");
        if (comImagem) await canal.ReceivedWithAnyArgs(1).EnviarImagemAsync(default!, default!, default, default);
        else await canal.ReceivedWithAnyArgs(1).EnviarTextoAsync(default!, default!, default, default);

        await using var depois = fixture.CreateDbContext();
        depois.SetMobileTenantContext(empresa);
        var restante = await depois.LinksCardapioConversa.AsNoTracking().SingleAsync(l => l.ConversaId == conversa.Id);
        restante.Id.Should().Be(anterior.Id);
        restante.EstaValido(agora).Should().BeTrue();
    }

    [SkippableFact]
    public async Task HashSemTenantUsoAtomicoERls()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        var hash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var hashVencido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

        var conversa = Conversa.Abrir(empresa, "5511999998888", agora);
        var link = LinkCardapioConversa.Gerar(empresa, conversa.Id, hash, agora);
        var vencido = LinkCardapioConversa.Gerar(empresa, conversa.Id, hashVencido, agora.AddDays(-2));
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresa);
            db.AtendimentoConversas.Add(conversa);
            db.LinksCardapioConversa.AddRange(link, vencido);
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateDbContext())
        {
            // Requisição anônima: nenhum tenant ligado.
            var achado = await new LinkCardapioConversaRepository(db).ObterPorTokenHashAsync(hash);
            achado!.Id.Should().Be(link.Id);
            achado.EmpresaId.Should().Be(empresa);
        }

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresa);
            var repo = new LinkCardapioConversaRepository(db);
            (await repo.TentarConsumirAsync(empresa, link.Id, agora)).Should().BeTrue();
            (await repo.TentarConsumirAsync(empresa, link.Id, agora)).Should().BeFalse("o link serve para um pedido só");
            await repo.LiberarAsync(empresa, link.Id);
            (await repo.TentarConsumirAsync(empresa, link.Id, agora)).Should().BeTrue("pedido recusado devolve o uso");
            (await repo.TentarConsumirAsync(empresa, vencido.Id, agora)).Should().BeFalse("venceu");
            (await repo.TentarConsumirAsync(Guid.NewGuid(), link.Id, agora)).Should().BeFalse("outra empresa");
        }

        await using (var db = fixture.CreateDbContext())
        {
            using var _ = db.UseRowLevelSecurityBypass();
            (await db.Database
                .SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM pg_policies WHERE policyname = 'tenant_isolation' AND tablename = 'links_cardapio_conversa'")
                .SingleAsync())
                .Should().Be(1);
        }
    }
}
