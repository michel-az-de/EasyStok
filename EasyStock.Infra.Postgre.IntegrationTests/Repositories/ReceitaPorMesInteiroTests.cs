using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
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

    /// <summary>#4146: o período do painel sai do relógio injetado, não do da máquina.</summary>
    [SkippableFact]
    public async Task Periodo_do_painel_sai_do_relogio_injetado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);

        var agora = new DateTime(2026, 3, 15, 15, 0, 0, DateTimeKind.Utc);
        var empresaId = Guid.NewGuid();
        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Painel de março", Documento = empresaId.ToString("N")[..14] });
        await db.SaveChangesAsync();
        db.AddRange(Venda(empresaId, 30m, agora.AddDays(-1)), new Cliente
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Cliente de março", CriadoEm = agora.AddDays(-1), AlteradoEm = agora
        });
        await db.SaveChangesAsync();

        db.SetMobileTenantContext(empresaId);
        var repo = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)), relogio: new RelogioFixo(agora));

        (await repo.GetReceitaPorPeriodoAsync(empresaId, meses: 1)).Should().ContainSingle(m => m.Ano == 2026 && m.Mes == 3);
        (await repo.GetDashboardResumoAsync(empresaId)).ReceitaEstimadaPeriodo.Should().Be(30m);
        (await repo.GetNovosClientesPorMesAsync(empresaId, meses: 1)).Should().Equal(new NovosClientesMes("03/2026", 1));
    }

    private sealed class RelogioFixo(DateTime agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(agora);
    }

    private static Venda Venda(Guid empresaId, decimal total, DateTime em) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, Canal = CanalVenda.LojaPropria, Natureza = NaturezaMovimentacaoEstoque.Venda,
        DataVenda = em, ValorTotal = Dinheiro.FromDecimal(total), CriadoEm = em
    };
}
