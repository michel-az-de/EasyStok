using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3962: pedido de canal ainda não aceito não é pedido válido por anúncio (como cancelado e rascunho).</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class PedidosPorAnuncioSemAceiteTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task PedidosPorAnuncio_ignoraPedidoDeCanalSemAceite()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = DateTime.UtcNow;
        var empresaId = Guid.NewGuid();
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Anuncio sem aceite", Documento = empresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        Pedido Novo(string status, decimal total)
        {
            var p = Pedido.Criar(empresaId);
            p.Status = status;
            p.Total = Dinheiro.FromDecimal(total);
            p.DefinirOrigemAnuncio(OrigemAnuncio.DoSite(
                new OrigemAnuncio.Utms("google", "cpc", "natal", null, null),
                new OrigemAnuncio.IdsDeClique(null, null, null, null),
                OrigemAnuncio.ViaSite, true, new DateTimeOffset(agora))!);
            return p;
        }
        db.Pedidos.AddRange(Novo("aguardando", 40m), Novo("aguardando_aceite_canal", 55m));
        await db.SaveChangesAsync();

        var r = await new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)))
            .GetPedidosPorAnuncioAsync(empresaId, agora.AddDays(-1), agora.AddDays(1));

        var linha = r.Should().ContainSingle().Which;
        linha.TotalPedidos.Should().Be(1);
        linha.ValorTotal.Should().Be(40m);
    }
}
