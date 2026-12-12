using EasyStock.Domain.Entities.Notifications;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Infra.Postgre.Repositories.Notifications;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Notifications;

/// <summary>
/// #3739: o marcador de repetição (<c>lembrete:{id}:{n}</c>) sai do outbox em uma consulta só, com a data de cada
/// evento, e só da empresa pedida. Em Postgres real.
/// </summary>
public class EventoNotificacaoRepositoryIntegrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private readonly MotorNotificacoesSuporte _s = new(fixture);

    private static EventoNotificacao Evento(Guid empresaId, string correlationId) =>
        EventoNotificacao.Criar(TipoEventoNotificacao.LembreteVencido, empresaId, "{}", correlationId: correlationId);

    private async Task SalvarAsync(params EventoNotificacao[] eventos)
    {
        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        db.NotifEventos.AddRange(eventos);
        await db.SaveChangesAsync();
    }

    [SkippableFact]
    public async Task ListarOcorridosPorCorrelacao_DevolveSoAChaveDaEmpresaPedida()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = await _s.SemearEmpresaAsync();
        var b = await _s.SemearEmpresaAsync();
        var chave = $"lembrete:{Guid.NewGuid():N}:2";
        var doA = Evento(a, chave);
        await SalvarAsync(doA, Evento(b, chave));

        await using var leitura = fixture.CreateDbContext();
        using var semRls = leitura.UseRowLevelSecurityBypass();
        var achados = await new EventoNotificacaoRepository(leitura).ListarOcorridosPorCorrelacaoAsync([(a, chave)]);

        achados.Should().ContainSingle();
        achados[0].EmpresaId.Should().Be(a);
        achados[0].CorrelationId.Should().Be(chave);
        achados[0].OcorridoEm.Should().BeCloseTo(doA.OcorridoEm, TimeSpan.FromSeconds(1));
    }

    [SkippableFact]
    public async Task ListarOcorridosPorCorrelacao_SemPedidosNaoConsulta()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        await using var leitura = fixture.CreateDbContext();
        using var semRls = leitura.UseRowLevelSecurityBypass();

        (await new EventoNotificacaoRepository(leitura).ListarOcorridosPorCorrelacaoAsync([])).Should().BeEmpty();
    }
}
