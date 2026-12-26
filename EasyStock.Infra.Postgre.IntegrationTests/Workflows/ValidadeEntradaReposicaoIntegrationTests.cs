using EasyStock.Application.Ports.Output.Events;
using EasyStock.Application.UseCases.RegistrarEntradaEstoque;
using EasyStock.Application.UseCases.ReporEstoque;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #4058: validade é data civil (meia-noite UTC do dia) e a coluna é timestamptz, que recusa data sem fuso.
/// A rota manual de entrada e a reposição gravavam o que chegava do JSON.
/// </summary>
public class ValidadeEntradaReposicaoIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly DateTime Entrada = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Dia31 = new(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);

    [SkippableTheory]
    [InlineData("2026-12-31T00:00:00", DateTimeKind.Unspecified)] // JSON "2026-12-31"
    [InlineData("2026-12-31T00:00:00", DateTimeKind.Utc)]         // formato do Web: já gravava certo (guarda de regressão)
    [InlineData("2027-01-01T02:59:59", DateTimeKind.Utc)]         // 23:59 de 31/12 em Brasília
    public async Task Entrada_grava_a_validade_como_data_civil(string validade, DateTimeKind kind)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, produtoId) = await PrepararAsync();

        await EntrarAsync(empresaId, produtoId, DateTime.SpecifyKind(DateTime.Parse(validade), kind), "L4058");

        await using var db = Contexto(empresaId);
        (await db.ItensEstoque.SingleAsync()).ValidadeEm!.DataValidade.Should().Be(Dia31);
        // O lote guarda instante: 00:00 de 31/12 em Brasília, para a tela do lote mostrar 31/12.
        (await db.Set<LoteItem>().SingleAsync()).ExpiraEm.Should().Be(Dia31.AddHours(3));
    }

    [SkippableFact]
    public async Task Reposicao_grava_a_nova_validade_sem_fuso_como_data_civil()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, produtoId) = await PrepararAsync();
        var itemId = await EntrarAsync(empresaId, produtoId, null, null);

        await ReporAsync(empresaId, itemId, Entrada.AddDays(1), new DateTime(2026, 12, 31));

        await using var db = Contexto(empresaId);
        (await db.ItensEstoque.SingleAsync()).ValidadeEm!.DataValidade.Should().Be(Dia31);
    }

    [SkippableFact]
    public async Task Reposicao_aceita_a_data_da_reposicao_sem_fuso()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, produtoId) = await PrepararAsync();
        var itemId = await EntrarAsync(empresaId, produtoId, null, null);

        await ReporAsync(empresaId, itemId, new DateTime(2026, 12, 21, 12, 0, 0), null);

        var esperado = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        await using var db = Contexto(empresaId);
        (await db.ItensEstoque.SingleAsync()).UltimaMovimentacaoEm.Should().Be(esperado);
        (await db.MovimentacoesEstoque.SingleAsync(m => m.Natureza == NaturezaMovimentacaoEstoque.Reposicao))
            .DataMovimentacao.Should().Be(esperado);
    }

    private async Task<(Guid EmpresaId, Guid ProdutoId)> PrepararAsync()
    {
        await fixture.ResetDatabaseAsync();
        var (empresaId, produtoId) = (Guid.NewGuid(), Guid.NewGuid());
        await using var seed = fixture.CreateDbContext();
        await EstoqueWorkflowsIntegrationTests.SeedProdutoAsync(seed, empresaId, Guid.NewGuid(), produtoId);
        return (empresaId, produtoId);
    }

    private EasyStockDbContext Contexto(Guid empresaId)
    {
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return db;
    }

    private async Task<Guid> EntrarAsync(Guid empresaId, Guid produtoId, DateTime? validade, string? codigoLote)
    {
        await using var db = Contexto(empresaId);
        var useCase = new RegistrarEntradaEstoqueUseCase(
            new ProdutoRepository(db), new ProdutoVariacaoRepository(db), new ItemEstoqueRepository(db),
            new MovimentacaoEstoqueRepository(db), db, NullLogger<RegistrarEntradaEstoqueUseCase>.Instance,
            publicadorEventos: Substitute.For<IPublicadorEventos>(), loteRepository: new LoteRepository(db));

        var result = await useCase.ExecuteAsync(new RegistrarEntradaEstoqueCommand(
            empresaId, produtoId, null, 5, 10m, null, Entrada, NaturezaMovimentacaoEstoque.Compra,
            null, codigoLote, null, null, null, null, null, validade, null, null, null, null, null));
        return result.ItemEstoqueId;
    }

    private async Task ReporAsync(Guid empresaId, Guid itemId, DateTime dataReposicao, DateTime? novaValidade)
    {
        await using var db = Contexto(empresaId);
        var useCase = new ReporEstoqueUseCase(
            new ProdutoRepository(db), new ItemEstoqueRepository(db), new MovimentacaoEstoqueRepository(db), db);

        await useCase.ExecuteAsync(new ReporEstoqueCommand(
            empresaId, itemId, 1, null, null, dataReposicao, null, null, null, null, null, null, novaValidade));
    }
}
