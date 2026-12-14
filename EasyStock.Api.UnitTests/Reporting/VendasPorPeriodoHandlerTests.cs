using EasyStock.Application.Ports.Output;
using EasyStock.Application.Reporting;
using EasyStock.Application.Reporting.Definitions.VendasPorPeriodo;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Async.Reporting.Handlers;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Reporting;

/// <summary>
/// #3754: a reentrega de um pedido cancelado deixa duas vendas (a cancelada e a nova, R$ 60 cada). O relatório
/// "Vendas por período" lista só a que vale; a venda legada, marcada só em Observacoes, continua aparecendo (sem backfill).
/// </summary>
public class VendasPorPeriodoHandlerTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly DateTime Dia = new(2026, 9, 10, 15, 0, 0, DateTimeKind.Utc);

    private readonly EasyStockDbContext _db;
    private readonly VendasPorPeriodoHandler _handler;

    public VendasPorPeriodoHandlerTests()
    {
        var bypass = Substitute.For<ICurrentUserAccessor>();
        bypass.IsAuthenticated.Returns(true);
        bypass.Nivel.Returns(NivelAcesso.SuperAdmin);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"vendas-periodo-{Guid.NewGuid()}").Options,
            bypass);
        var tenantQuery = Substitute.For<ITenantScopedQueryBuilder>();
        tenantQuery.Query<Venda>().Returns(_ => _db.Vendas.Where(v => v.EmpresaId == Empresa));
        _handler = new VendasPorPeriodoHandler(_db, tenantQuery);
    }

    private void Venda(decimal valor, bool cancelada, string? obs = null)
    {
        var venda = new Venda
        {
            Id = Guid.NewGuid(), EmpresaId = Empresa, Canal = CanalVenda.LojaPropria, Natureza = NaturezaMovimentacaoEstoque.Venda,
            DataVenda = Dia, ValorTotal = Dinheiro.FromDecimal(valor), Observacoes = obs, CriadoEm = Dia
        };
        if (cancelada) venda.Cancelar(Dia);
        _db.Vendas.Add(venda);
    }

    [Fact]
    public async Task Lista_so_a_venda_que_vale_e_a_legada_marcada_em_observacoes()
    {
        Venda(60m, cancelada: true);
        Venda(60m, cancelada: false);
        Venda(10m, cancelada: false, obs: "Venda cancelada (legado)");
        await _db.SaveChangesAsync();

        var linhas = new List<VendasPorPeriodoRow>();
        await foreach (var l in _handler.StreamAsync(new VendasPorPeriodoParams(new DateOnly(2026, 9, 9), new DateOnly(2026, 9, 11)), CancellationToken.None))
            linhas.Add(l);

        linhas.Select(l => l.ValorTotal).Should().BeEquivalentTo(new[] { 60m, 10m });
    }
}
