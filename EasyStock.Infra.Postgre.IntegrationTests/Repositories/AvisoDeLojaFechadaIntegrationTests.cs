using EasyStock.Application.Ports.Output.Persistence.Atendimento;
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

/// <summary>#3683: o índice único do lembrete é a trava do aviso de loja fechada, em Postgres real.</summary>
public class AvisoDeLojaFechadaIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task SegundaReivindicacaoDoMesmoPeriodo_NaoGravaENaoDerrubaOCommit()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = new DateTime(2026, 10, 9, 15, 0, 0, DateTimeKind.Utc);
        var casa = Empresa.Criar("Aviso loja fechada", null);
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

        // O primeiro chamador reivindica e grava.
        var escaladorA = Substitute.For<IEscaladorConversa>();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(casa.Id);
            var primeiro = await new AvisoDeLojaFechada(new LembreteRepository(db), expedientes, escaladorA, db)
                .ReivindicarAsync(casa.Id, conversa, agora, comitar: true);
            primeiro.Nasceu.Should().BeTrue();
        }

        // O segundo passou pela consulta antes do commit do primeiro (corrida): a consulta dele não vê nada e o índice recusa.
        var escaladorB = Substitute.For<IEscaladorConversa>();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(casa.Id);
            var real = new LembreteRepository(db);
            var cego = Substitute.For<ILembreteRepository>();
            cego.ListarAutomaticosExistentesAsync(default, default!, default).ReturnsForAnyArgs(new List<(Guid, string)>());
            cego.AddAsync(default!, default).ReturnsForAnyArgs(ci => real.AddAsync(ci.Arg<Lembrete>(), ci.Arg<CancellationToken>()));

            var segundo = await new AvisoDeLojaFechada(cego, expedientes, escaladorB, db)
                .ReivindicarAsync(casa.Id, conversa, agora, comitar: true);

            segundo.Nasceu.Should().BeFalse("quem perde a corrida trata o período como já avisado");
            segundo.LojaFechada.Should().BeTrue();
            db.ChangeTracker.HasChanges().Should().BeFalse("o pendente foi descartado");

            // O turno segue gravando no mesmo contexto depois do descarte real (a mensagem e o aviso saem depois da corrida).
            await real.AddAsync(Lembrete.Automatico(casa.Id, TipoLembrete.LojaFechadaRetomar,
                AvisoDeLojaFechada.Referencia(conversa.Id, agora.AddDays(1)), "depois da corrida", agora, conversaId: conversa.Id, venceEm: agora), default);
            await db.SaveChangesAsync();
        }

        await escaladorA.Received(1).AvisarAsync(casa.Id, conversa, AvisoDeLojaFechada.MotivoAvisoEquipe, agora, Arg.Any<CancellationToken>(), "loja_fechada");
        await escaladorB.DidNotReceiveWithAnyArgs().AvisarAsync(default, default!, default!, default, default, default);
        await using (var db = fixture.CreateDbContext())
        {
            var gravados = await db.Lembretes.IgnoreQueryFilters()
                .Where(l => l.EmpresaId == casa.Id && l.Tipo == TipoLembrete.LojaFechadaRetomar).ToListAsync();
            gravados.Select(l => l.Referencia).Should().BeEquivalentTo(
            [
                AvisoDeLojaFechada.Referencia(conversa.Id, loja.ControleAlteradoEm!.Value),
                AvisoDeLojaFechada.Referencia(conversa.Id, agora.AddDays(1)),
            ], "a corrida perdida não grava nada e a escrita seguinte do turno persiste");
        }
    }
}
