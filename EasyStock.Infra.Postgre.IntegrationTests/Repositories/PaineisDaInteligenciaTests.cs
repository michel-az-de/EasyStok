using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3916: os painéis mostram os primeiros da lista, então zerado não entra e o pior caso vem na frente.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class PaineisDaInteligenciaTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime Agora = DateTime.UtcNow;

    private EasyStockDbContext CriarContexto(Guid empresaId)
    {
        var db = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options);
        db.SetMobileTenantContext(empresaId);
        return db;
    }

    private async Task<Guid> SemearAsync(params (string Codigo, decimal Saldo, int? DiasMovimentacao, int DiasEntrada, int? DiasValidade)[] lotes)
    {
        var empresaId = Guid.NewGuid();
        await using var db = CriarContexto(empresaId);
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Paineis", Documento = empresaId.ToString("N")[..14], CriadoEm = Agora, AlteradoEm = Agora });
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Categoria", CriadoEm = Agora, AlteradoEm = Agora };
        db.Categorias.Add(categoria);
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoria.Id, Nome = "Queijo",
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = Agora, AlteradoEm = Agora
        };
        db.Produtos.Add(produto);
        db.ItensEstoque.AddRange(lotes.Select(l => new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produto.Id, CodigoInterno = l.Codigo,
            QuantidadeInicial = Quantidade.From(9m), QuantidadeAtual = Quantidade.From(l.Saldo),
            CustoUnitario = Dinheiro.FromDecimal(10m), Status = StatusItemEstoque.Ok,
            EntradaEm = Agora.AddDays(-l.DiasEntrada),
            UltimaMovimentacaoEm = l.DiasMovimentacao is { } d ? Agora.AddDays(-d) : null,
            ValidadeEm = l.DiasValidade is { } v ? Validade.From(Agora.AddDays(v)) : null,
            CriadoEm = Agora, AlteradoEm = Agora
        }));
        await db.SaveChangesAsync();
        return empresaId;
    }

    [SkippableFact]
    public async Task Parados_SoComSaldo_DoMaisAntigoAoMaisRecente_ComONomeDoProduto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync(
            ("P70", 2m, 70, 200, null), ("P90", 0.4m, 90, 200, null), ("ZERADO", 0m, 120, 200, null),
            ("NUNCA-80", 1m, null, 80, null), ("NUNCA-HOJE", 1m, null, 0, null), ("ATIVO", 1m, 1, 200, null));

        await using var db = CriarContexto(empresaId);
        var (itens, total) = await new ItemEstoqueRepository(db).GetItensParadosAsync(empresaId, 60, 1, 10);

        itens.Select(i => i.CodigoInterno).Should().Equal("P90", "NUNCA-80", "P70");
        total.Should().Be(3);
        itens.Should().OnlyContain(i => i.Produto!.Nome == "Queijo");
    }

    [SkippableFact]
    public async Task ProximoVencimento_SoComSaldo_DoQueVencePrimeiro_ComONomeDoProduto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync(
            ("V20", 2m, 1, 5, 20), ("VENCIDO", 0.4m, 1, 5, -2), ("ZERADO", 0m, 1, 5, 1), ("V90", 1m, 1, 5, 90), ("SEM-VALIDADE", 1m, 1, 5, null));

        await using var db = CriarContexto(empresaId);
        var (itens, total) = await new ItemEstoqueRepository(db).GetProximoVencimentoAsync(empresaId, 30, 1, 10);

        itens.Select(i => i.CodigoInterno).Should().Equal("VENCIDO", "V20");
        total.Should().Be(2);
        itens.Should().OnlyContain(i => i.Produto!.Nome == "Queijo");
    }

    [SkippableFact]
    public async Task As_duas_consultas_nao_trazem_lote_de_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync(("MEU", 1m, 70, 200, 5));
        await SemearAsync(("ALHEIO", 1m, 90, 200, 1));

        await using var db = CriarContexto(empresaId);
        var repositorio = new ItemEstoqueRepository(db);

        (await repositorio.GetItensParadosAsync(empresaId, 60, 1, 10)).Items.Should().ContainSingle().Which.CodigoInterno.Should().Be("MEU");
        (await repositorio.GetProximoVencimentoAsync(empresaId, 30, 1, 10)).Items.Should().ContainSingle().Which.CodigoInterno.Should().Be("MEU");
    }
}
