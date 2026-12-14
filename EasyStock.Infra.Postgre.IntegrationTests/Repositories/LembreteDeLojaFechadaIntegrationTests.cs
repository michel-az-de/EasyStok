using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Storefront;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3683: o lembrete interno da loja fechada nasce uma vez por conversa e período, em Postgres real.</summary>
public class LembreteDeLojaFechadaIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task SegundoRegistroDoMesmoPeriodo_NaoGravaOutroELojaSegueFechada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = new DateTime(2026, 10, 9, 15, 0, 0, DateTimeKind.Utc);
        var casa = Empresa.Criar("Lembrete loja fechada", null);
        var conversa = Conversa.Abrir(casa.Id, "5511999990123", agora, "Cliente fechada");
        var loja = ExpedienteLoja.CriarPadrao(casa.Id);
        loja.DefinirControle(ControleManualLoja.ForcarFechada, null, agora.AddHours(-1));
        var expedientes = Substitute.For<IExpedienteLojaRepository>();
        expedientes.GetByEmpresaIdAsync(casa.Id, Arg.Any<CancellationToken>()).Returns(loja);
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.Add(casa);
            db.AtendimentoConversas.Add(conversa);
            await db.SaveChangesAsync();
        }

        for (var tentativa = 0; tentativa < 2; tentativa++)
        {
            await using var db = fixture.CreateDbContext();
            db.SetMobileTenantContext(casa.Id);
            var fechada = await new LembreteDeLojaFechada(new LembreteRepository(db), expedientes)
                .RegistrarAsync(casa.Id, conversa, agora);
            fechada.Should().BeTrue();
            await db.SaveChangesAsync();
        }

        await using var conferir = fixture.CreateDbContext();
        var gravados = await conferir.Lembretes.IgnoreQueryFilters()
            .Where(l => l.EmpresaId == casa.Id && l.Tipo == TipoLembrete.LojaFechadaRetomar).ToListAsync();
        gravados.Should().ContainSingle().Which.Referencia
            .Should().Be(LembreteDeLojaFechada.Referencia(conversa.Id, loja.ControleAlteradoEm!.Value));
        gravados[0].Texto.Should().Be("Cliente escreveu com a loja fechada; retome na abertura");
    }

    [SkippableFact]
    public async Task LojaAberta_NaoCriaLembreteEDevolveFalso()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = new DateTime(2026, 10, 9, 15, 0, 0, DateTimeKind.Utc); // 12:00 em São Paulo
        var casa = Empresa.Criar("Lembrete loja aberta", null);
        var conversa = Conversa.Abrir(casa.Id, "5511999990124", agora, "Cliente aberta");
        var expedientes = Substitute.For<IExpedienteLojaRepository>();
        expedientes.GetByEmpresaIdAsync(casa.Id, Arg.Any<CancellationToken>()).Returns(ExpedienteLoja.CriarPadrao(casa.Id));
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.Add(casa);
            db.AtendimentoConversas.Add(conversa);
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(casa.Id);
            (await new LembreteDeLojaFechada(new LembreteRepository(db), expedientes).RegistrarAsync(casa.Id, conversa, agora))
                .Should().BeFalse();
            await db.SaveChangesAsync();
        }

        await using var conferir = fixture.CreateDbContext();
        (await conferir.Lembretes.IgnoreQueryFilters().AnyAsync(l => l.EmpresaId == casa.Id)).Should().BeFalse();
    }
}
