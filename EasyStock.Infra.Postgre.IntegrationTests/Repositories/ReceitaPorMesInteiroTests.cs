using EasyStock.Application.Common;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3809: a receita por mês começa no dia 1 (Brasília): o mês mais antigo da resposta sai inteiro.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ReceitaPorMesInteiroTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Um_mes_para_tras_traz_o_mes_passado_desde_o_dia_1()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);

        var hoje = HorarioBrasil.Hoje();
        var mesPassado = new DateOnly(hoje.Year, hoje.Month, 1).AddMonths(-1);
        var inicio = HorarioBrasil.InicioRealDoDiaUtc(mesPassado);
        var empresaId = Guid.NewGuid();

        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Mes inteiro", Documento = empresaId.ToString("N")[..14] });
        await db.SaveChangesAsync();
        db.AddRange(
            Venda(empresaId, 10m, inicio),                  // meia-noite do dia 1
            Venda(empresaId, 20m, inicio.AddDays(1)),       // dia 2
            Venda(empresaId, 400m, inicio.AddMinutes(-1))); // ultimo dia do retrasado: fora
        await db.SaveChangesAsync();

        // O fixture tem usuário sem empresa: o filtro global precisa do tenant.
        db.SetMobileTenantContext(empresaId);
        var repo = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));
        var meses = await repo.GetReceitaPorPeriodoAsync(empresaId, meses: 1);

        meses.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Ano = mesPassado.Year, Mes = mesPassado.Month, ReceitaBruta = 30m, TotalVendas = 2 });
    }

    private static Venda Venda(Guid empresaId, decimal total, DateTime em) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, Canal = CanalVenda.LojaPropria, Natureza = NaturezaMovimentacaoEstoque.Venda,
        DataVenda = em, ValorTotal = Dinheiro.FromDecimal(total), CriadoEm = em
    };
}
