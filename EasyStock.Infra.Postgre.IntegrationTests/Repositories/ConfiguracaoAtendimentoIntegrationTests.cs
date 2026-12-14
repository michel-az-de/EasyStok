using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #1889: a configuração padrão do atendimento grava e volta do Postgres com os valores da entidade, sem o EF tratá-los como "não informado".
/// </summary>
public class ConfiguracaoAtendimentoIntegrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task PadraoPersisteComOsValoresPadrao()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresa);
            db.Empresas.Add(new Empresa { Id = empresa, Nome = "Casa", Documento = empresa.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
            db.ConfiguracoesAtendimento.Add(ConfiguracaoAtendimento.CriarPadrao(empresa));
            await db.SaveChangesAsync();
        }

        await using var conferir = fixture.CreateDbContext();
        conferir.SetMobileTenantContext(empresa);
        var salva = await conferir.ConfiguracoesAtendimento.AsNoTracking().SingleAsync(c => c.EmpresaId == empresa);
        salva.SlaRespostaMinutos.Should().Be(ConfiguracaoAtendimento.SlaRespostaPadraoMinutos);
        salva.TempoPreparoPadraoMinutos.Should().Be(60);
        salva.RespiroMinutos.Should().Be(40);
    }

}
