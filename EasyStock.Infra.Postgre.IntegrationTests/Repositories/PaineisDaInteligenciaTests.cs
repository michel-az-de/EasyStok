using EasyStock.Application.Common;
using EasyStock.Application.UseCases.Caixa;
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

    // Validade é data civil de Brasília (meia-noite UTC), como o produto compara; com UtcNow o teste falha entre 21h e 00h em SP (#3949).
    private static readonly DateTime HojeBrasil = HorarioBrasil.HojeInstanteUtc();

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
            ValidadeEm = l.DiasValidade is { } v ? Validade.From(HojeBrasil.AddDays(v)) : null,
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

    [SkippableFact]
    public async Task ProximoVencimento_Com_dez_vencidos_e_um_a_vencer_a_inteligencia_mostra_o_a_vencer_e_a_producao_segue_com_os_vencidos()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var vencidos = Enumerable.Range(1, 10).Select(n => ($"VENCIDO-{n}", 1m, (int?)1, 200, (int?)-n)).ToArray();
        var empresaId = await SemearAsync([.. vencidos, ("A-VENCER", 1m, 1, 200, 3)]);

        await using var db = CriarContexto(empresaId);
        var repositorio = new ItemEstoqueRepository(db);

        var (daInteligencia, totalInteligencia) = await repositorio.GetProximoVencimentoAsync(empresaId, 30, 1, 10, null, incluirVencidos: false);
        var (daProducao, totalProducao) = await repositorio.GetProximoVencimentoAsync(empresaId, 30, 1, 10);

        daInteligencia.Should().ContainSingle().Which.CodigoInterno.Should().Be("A-VENCER");
        totalInteligencia.Should().Be(1);
        daProducao.Should().OnlyContain(i => i.CodigoInterno!.StartsWith("VENCIDO-"), "a Producao segue vendo o vencido primeiro");
        totalProducao.Should().Be(11);
    }

    [SkippableFact]
    public async Task Parado_e_um_criterio_so_nas_quatro_leituras_e_o_lote_nunca_movido_conta_pela_entrada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync(
            ("NUNCA-HOJE", 1m, null, 0, null), ("NUNCA-40", 1m, null, 40, null), ("P70", 1m, 70, 200, null), ("ATIVO", 1m, 1, 200, null));

        await using var db = CriarContexto(empresaId);
        var analytics = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));

        var dashboard = await analytics.GetDashboardResumoAsync(empresaId);
        var (detalhados, total) = await analytics.GetItensParadosDetalhadosAsync(empresaId, 30);
        var doSino = await new ItemEstoqueRepository(db).GetItensParadosComSaldoAsync(empresaId, 30, null, null, 100);

        dashboard.AlertasItensParados.Should().Be(2, "o lote recebido hoje e nunca movido não é parado");
        total.Should().Be(2);
        detalhados.Select(d => (d.DiasSemMovimentacao)).Should().Equal(70, 40);
        doSino.Should().HaveCount(2).And.OnlyContain(l => l.CodigoInterno == "P70" || l.CodigoInterno == "NUNCA-40");
    }

    [SkippableFact]
    public async Task Inteligencia_das_lojas_conta_parado_como_o_dashboard_lote_nunca_movido_pela_entrada_e_sem_saldo_fora()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync(
            ("NUNCA-100", 1m, null, 100, null), ("NUNCA-HOJE", 1m, null, 0, null), ("P120", 1m, 120, 200, null),
            ("ZERADO", 0m, 120, 200, null), ("ATIVO", 1m, 1, 200, null));
        var lojaId = Guid.NewGuid();
        await using var db = CriarContexto(empresaId);
        db.Lojas.Add(new Loja { Id = lojaId, EmpresaId = empresaId, Nome = "Loja", Ativa = true, CriadoEm = Agora, AlteradoEm = Agora });
        await db.SaveChangesAsync();
        await db.ItensEstoque.Where(i => i.EmpresaId == empresaId).ExecuteUpdateAsync(s => s.SetProperty(i => i.LojaId, lojaId));
        var analytics = new AnalyticsRepository(db, new CaixaSaldoCalculator(new CaixaRepository(db)));

        var comparacao = (await analytics.GetComparacaoLojasAsync(empresaId)).Single(l => l.LojaId == lojaId);
        var resumo = await analytics.GetResumoInteligenciaLojaAsync(empresaId, lojaId);

        comparacao.ItensParados.Should().Be(2, "NUNCA-HOJE entrou hoje e ZERADO não tem saldo");
        resumo!.HealthScore.Should().Be(comparacao.HealthScore);
    }
}
