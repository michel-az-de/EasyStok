using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3972: origem orgânica (Instagram, Google sem anúncio) não é anúncio e fica fora do relatório de pedidos por anúncio.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class PedidosPorAnuncioOrganicoTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task PedidosPorAnuncio_ignoraOrigemOrganica()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = DateTime.UtcNow;
        var empresaId = Guid.NewGuid();
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Anuncio organico", Documento = empresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        Pedido Novo(string meio, decimal total)
        {
            var p = Pedido.Criar(empresaId);
            p.Status = "aguardando";
            p.Total = Dinheiro.FromDecimal(total);
            p.DefinirOrigemAnuncio(OrigemAnuncio.DoSite(
                new OrigemAnuncio.Utms("google", meio, "natal", null, null),
                new OrigemAnuncio.IdsDeClique(null, null, null, null),
                OrigemAnuncio.ViaSite, true, new DateTimeOffset(agora))!);
            return p;
        }
        db.Pedidos.AddRange(Novo("cpc", 40m), Novo(OrigemAnuncio.MeioOrganico, 70m));
        await db.SaveChangesAsync();

        var r = await new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)))
            .GetPedidosPorAnuncioAsync(empresaId, agora.AddDays(-1), agora.AddDays(1));

        var linha = r.Should().ContainSingle().Which;
        linha.TotalPedidos.Should().Be(1);
        linha.ValorTotal.Should().Be(40m);
    }
}
