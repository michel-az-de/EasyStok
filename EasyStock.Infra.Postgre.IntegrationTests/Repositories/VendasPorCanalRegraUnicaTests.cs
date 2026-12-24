using EasyStock.Application.Ports.Output;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3809: as vendas por canal seguem a regra única do faturamento: pedido entregue mais venda avulsa.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class VendasPorCanalRegraUnicaTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Pedido_entregue_e_venda_avulsa_entram_cada_um_no_seu_canal()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        var admin = Substitute.For<ICurrentUserAccessor>();
        admin.IsAuthenticated.Returns(true);
        admin.Nivel.Returns(NivelAcesso.SuperAdmin);
        await using var db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options, admin);
        var empresaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Canais", Documento = empresaId.ToString("N")[..14] });
        await db.SaveChangesAsync();
        var outraEmpresaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = outraEmpresaId, Nome = "Outra", Documento = outraEmpresaId.ToString("N")[..14] });
        await db.SaveChangesAsync();
        // Segundo cheio: o timestamptz guarda microssegundo e as bordas da janela precisam bater.
        var agora = new DateTime(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc).AddMinutes(-5);
        var (ini, fim) = (agora.AddDays(-1), agora.AddDays(1));

        void Pedido(decimal total, string? canal, Guid? vendaId = null, Guid? empresa = null, DateTime? em = null)
        {
            var p = Domain.Entities.Pedido.Criar(empresa ?? empresaId);
            (p.Status, p.Total, p.EntreguEm, p.Canal, p.VendaId) = ("entregue", Dinheiro.FromDecimal(total), em ?? agora, canal, vendaId);
            db.Add(p);
        }

        Guid Venda(decimal total, CanalVenda canal, Guid? empresa = null)
        {
            var v = new Venda
            {
                Id = Guid.NewGuid(), EmpresaId = empresa ?? empresaId, Canal = canal, Natureza = NaturezaMovimentacaoEstoque.Venda,
                DataVenda = agora, ValorTotal = Dinheiro.FromDecimal(total), CriadoEm = agora
            };
            db.Add(v);
            return v.Id;
        }

        Pedido(50m, "whatsapp");
        Venda(30m, CanalVenda.Instagram);
        Pedido(20m, canal: null);
        Pedido(7m, "ifood-manual");
        Pedido(11m, "instagram", vendaId: Venda(11m, CanalVenda.LojaPropria)); // a venda do pedido não conta de novo
        Pedido(100m, "whatsapp", empresa: outraEmpresaId);
        Venda(200m, CanalVenda.Instagram, outraEmpresaId);
        Pedido(3m, "whatsapp", em: ini); // a janela é [ini, fim)
        Pedido(400m, "whatsapp", em: fim);
        await db.SaveChangesAsync();

        var repo = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));
        var canais = await repo.GetVendasPorCanalAsync(empresaId, ini, fim);
        var semVendas = await repo.GetVendasPorCanalAsync(empresaId, ini.AddDays(-10), ini.AddDays(-9));

        canais.Select(c => (c.Canal, c.TotalVendas, c.ReceitaTotal)).Should().BeEquivalentTo(new[]
        {
            (CanalVenda.WhatsApp, 2, 53m),
            (CanalVenda.Instagram, 2, 41m),
            (CanalVenda.Outro, 2, 27m)
        });
        semVendas.Should().BeEmpty();
    }
}
