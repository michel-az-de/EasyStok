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
        tenantQuery.Query<Pedido>().Returns(_ => _db.Pedidos.Where(p => p.EmpresaId == Empresa));
        tenantQuery.Query<Loja>().Returns(_ => _db.Lojas.Where(l => l.EmpresaId == Empresa));
        var escopo = Substitute.For<IReportExecutionScope>();
        escopo.EmpresaId.Returns(Empresa);
        _handler = new VendasPorPeriodoHandler(_db, tenantQuery, escopo);
    }

    private void Venda(decimal valor, bool cancelada, string? obs = null, NaturezaMovimentacaoEstoque natureza = NaturezaMovimentacaoEstoque.Venda, DateTime? quando = null)
    {
        var venda = new Venda
        {
            Id = Guid.NewGuid(), EmpresaId = Empresa, Canal = CanalVenda.LojaPropria, Natureza = natureza,
            DataVenda = quando ?? Dia, ValorTotal = Dinheiro.FromDecimal(valor), Observacoes = obs, CriadoEm = Dia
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

    // #3758 relatorios-2: o dashboard e a receita so contam Natureza = Venda (#2844); o CSV tem que fechar com eles.
    [Theory]
    [InlineData(NaturezaMovimentacaoEstoque.Doacao)]
    [InlineData(NaturezaMovimentacaoEstoque.Perda)]
    [InlineData(NaturezaMovimentacaoEstoque.Ajuste)]
    public async Task Venda_de_outra_natureza_nao_entra_no_relatorio(NaturezaMovimentacaoEstoque natureza)
    {
        Venda(60m, cancelada: false);
        Venda(25m, cancelada: false, natureza: natureza);
        await _db.SaveChangesAsync();

        var linhas = await Listar();

        linhas.Select(l => l.ValorTotal).Should().Equal(60m);
    }

    // #3758 relatorios-3: venda as 22h30 de Brasilia (01h30 UTC do dia seguinte) sai com a hora de Brasilia.
    [Fact]
    public async Task Data_hora_sai_em_horario_de_Brasilia()
    {
        Venda(60m, cancelada: false, quando: new DateTime(2026, 9, 11, 1, 30, 0, DateTimeKind.Utc));
        await _db.SaveChangesAsync();

        var linhas = await Listar();

        linhas.Single().DataVenda.Should().Be(new DateTime(2026, 9, 10, 22, 30, 0));
    }

    private async Task<List<VendasPorPeriodoRow>> Listar()
    {
        var linhas = new List<VendasPorPeriodoRow>();
        await foreach (var l in _handler.StreamAsync(new VendasPorPeriodoParams(new DateOnly(2026, 9, 9), new DateOnly(2026, 9, 11)), CancellationToken.None))
            linhas.Add(l);
        return linhas;
    }
}
