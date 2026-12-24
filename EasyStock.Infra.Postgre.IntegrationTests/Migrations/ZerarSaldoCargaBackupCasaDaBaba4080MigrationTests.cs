using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace EasyStock.Infra.Postgre.IntegrationTests.Migrations;

/// <summary>
/// #4080: o saldo da carga do backup do app na Casa da Baba é zerado por dado, com uma saída de ajuste por item, como
/// uma contagem em 0 deixaria. Item de fora da carga, de outra empresa ou de banco sem a loja não muda.
/// </summary>
public class ZerarSaldoCargaBackupCasaDaBaba4080MigrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string Migracao = "ZerarSaldoCargaBackupCasaDaBaba4080";
    private const string Carga = "backup-app-20261117";
    private const string Marcador = "migracao:4080";
    private static readonly Guid LojaDaCasa = new("40bdd35b-48ef-4536-acce-ceb38419a37c");
    private static readonly DateTime DataDaCarga = new(2026, 11, 18, 14, 46, 56, DateTimeKind.Utc);

    [SkippableFact]
    public async Task Zera_o_item_da_carga_e_grava_a_saida_de_ajuste()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var casa = await SemearCasaAsync(db);
        var item = await SemearItemAsync(db, casa, atual: 3m);
        var antes = DateTime.UtcNow.AddMinutes(-1);

        await ExecutarUpAsync(db, db);

        var zerado = await LerAsync(db, item.Id);
        zerado.QuantidadeAtual.Value.Should().Be(0m);
        zerado.QuantidadeInicial.Value.Should().Be(10m);
        zerado.Status.Should().Be(StatusItemEstoque.Esgotado);
        zerado.UltimaMovimentacaoEm.Should().BeAfter(antes);
        zerado.AlteradoEm.Should().BeAfter(antes);

        var saida = (await MarcadoresAsync(db, item.Id)).Should().ContainSingle().Subject;
        saida.Id.Should().NotBeEmpty();
        saida.EmpresaId.Should().Be(casa.EmpresaId);
        saida.ProdutoId.Should().Be(item.ProdutoId);
        saida.ProdutoVariacaoId.Should().BeNull();
        saida.VendaId.Should().BeNull();
        saida.Tipo.Should().Be(TipoMovimentacaoEstoque.Saida);
        saida.Natureza.Should().Be(NaturezaMovimentacaoEstoque.Ajuste);
        saida.Quantidade.Value.Should().Be(3m);
        saida.ValorUnitario!.Valor.Should().Be(12.34m);
        saida.ValorTotal!.Valor.Should().Be(37.02m);
        saida.Descricao.Should().Be("Saldo do cadastro antigo zerado (#4080)");
        saida.DataMovimentacao.Should().Be(zerado.UltimaMovimentacaoEm!.Value);
        saida.CriadoEm.Should().Be(saida.DataMovimentacao);
    }

    [SkippableTheory]
    [InlineData(StatusItemEstoque.Ok, 0.5, false)]
    [InlineData(StatusItemEstoque.Slow, 0, false)]
    [InlineData(StatusItemEstoque.Vencido, 0.5, true)]
    [InlineData(StatusItemEstoque.Bloqueado, 0, true)]
    [InlineData(StatusItemEstoque.Bloqueado, 0.5, false)]
    [InlineData(StatusItemEstoque.Descartado, 0, false)]
    public async Task Deixa_o_item_como_a_contagem_em_zero_do_dominio(StatusItemEstoque status, double velocidade, bool vencido)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var casa = await SemearCasaAsync(db);
        var item = await SemearItemAsync(db, casa, atual: 2m, ajustar: i =>
        {
            i.Status = status;
            i.VelocidadeSaidaDiaria = (decimal)velocidade;
            i.DiasSemMovimentacao = 36;
            i.PrevisaoZeramentoDias = 4;
            i.QuantidadeDescoberta = Quantidade.From(1);
            i.ValidadeEm = Validade.From(DateTime.UtcNow.Date.AddDays(vencido ? -5 : 5));
        });
        var dominio = await LerAsync(db, item.Id);
        var agora = DateTime.UtcNow;
        dominio.AplicarAjusteContagem(Quantidade.Zero, dominio.QuantidadeAtual, agora, agora);

        await ExecutarUpAsync(db, db);

        var zerado = await LerAsync(db, item.Id);
        zerado.Should().BeEquivalentTo(dominio, o => o.Excluding(i => i.UltimaMovimentacaoEm).Excluding(i => i.AlteradoEm));
        zerado.UltimaMovimentacaoEm.Should().BeCloseTo(agora, TimeSpan.FromMinutes(1));
    }

    [SkippableFact]
    public async Task Com_baixa_parcial_zera_so_o_resto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var casa = await SemearCasaAsync(db);
        var item = await SemearItemAsync(db, casa, atual: 1m);
        await SemearSaidaAsync(db, item, 2m, DataDaCarga.AddDays(3));

        await ExecutarUpAsync(db, db);

        (await LerAsync(db, item.Id)).QuantidadeAtual.Value.Should().Be(0m);
        (await MarcadoresAsync(db, item.Id)).Should().ContainSingle().Which.Quantidade.Value.Should().Be(1m);
    }

    [SkippableFact]
    public async Task Nao_toca_item_de_fora_da_carga_nem_de_outra_empresa_e_repetir_nao_muda_nada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var casa = await SemearCasaAsync(db);
        var daCarga = await SemearItemAsync(db, casa, atual: 1m);
        var loteNovo = await SemearItemAsync(db, casa, atual: 4m, referencia: null, ajustar: i => i.LojaId = LojaDaCasa);
        var deOutra = await SemearItemAsync(db, await SemearEmpresaAsync(db), atual: 5m);
        // Mesma referência da carga, mas não é a entrada de ajuste dela.
        var comSaida = await SemearItemAsync(db, casa, atual: 2m, referencia: null);
        var comProducao = await SemearItemAsync(db, casa, atual: 2m, referencia: null);
        db.MovimentacoesEstoque.AddRange(
            Movimento(comSaida, TipoMovimentacaoEstoque.Saida, NaturezaMovimentacaoEstoque.Ajuste, 1m, Carga, DataDaCarga),
            Movimento(comProducao, TipoMovimentacaoEstoque.Entrada, NaturezaMovimentacaoEstoque.Producao, 2m, Carga, DataDaCarga));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var fora = new[] { loteNovo.Id, deOutra.Id, comSaida.Id, comProducao.Id };
        var antes = await LerVariosAsync(db, fora);

        await ExecutarUpAsync(db, db);

        (await LerVariosAsync(db, fora)).Should().BeEquivalentTo(antes);
        (await db.MovimentacoesEstoque.IgnoreQueryFilters()
            .CountAsync(m => fora.Contains(m.ItemEstoqueId) && m.DocumentoReferencia == Marcador)).Should().Be(0);

        var depois = await LerAsync(db, daCarga.Id);
        var marcador = await MarcadoresAsync(db, daCarga.Id);
        await ExecutarUpAsync(db, db);
        (await LerAsync(db, daCarga.Id)).Should().BeEquivalentTo(depois);
        (await MarcadoresAsync(db, daCarga.Id)).Should().BeEquivalentTo(marcador);
    }

    [SkippableFact]
    public async Task Sem_a_loja_da_Casa_nada_muda()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        await ApagarLojaAsync(db);
        var item = await SemearItemAsync(db, await SemearEmpresaAsync(db), atual: 3m);
        var antes = await LerAsync(db, item.Id);

        await ExecutarUpAsync(db, db);

        (await LerAsync(db, item.Id)).Should().BeEquivalentTo(antes);
        (await MarcadoresAsync(db, item.Id)).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Down_devolve_so_o_item_sem_movimento_posterior_e_o_Up_zera_de_novo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var casa = await SemearCasaAsync(db);
        var intocado = await SemearItemAsync(db, casa, atual: 3m, ajustar: i =>
        {
            i.VelocidadeSaidaDiaria = 0.5m;
            i.Status = StatusItemEstoque.Warn;
        });
        var mexido = await SemearItemAsync(db, casa, atual: 2m);
        await ExecutarUpAsync(db, db);
        await SemearSaidaAsync(db, mexido, 1m, DateTime.UtcNow.AddSeconds(5));
        var mexidoAntes = await LerAsync(db, mexido.Id);

        await ExecutarDownAsync(db, db);

        var voltou = await LerAsync(db, intocado.Id);
        voltou.QuantidadeAtual.Value.Should().Be(3m);
        voltou.UltimaMovimentacaoEm.Should().Be(DataDaCarga);
        var esperado = await LerAsync(db, intocado.Id);
        esperado.RecalcularIndicadores(DateTime.UtcNow);
        voltou.Should().BeEquivalentTo(esperado);
        (await MarcadoresAsync(db, intocado.Id)).Should().BeEmpty();
        (await LerAsync(db, mexido.Id)).Should().BeEquivalentTo(mexidoAntes);
        (await MarcadoresAsync(db, mexido.Id)).Should().ContainSingle();

        await ExecutarUpAsync(db, db);

        (await LerAsync(db, intocado.Id)).QuantidadeAtual.Value.Should().Be(0m);
        (await MarcadoresAsync(db, intocado.Id)).Should().ContainSingle().Which.Quantidade.Value.Should().Be(3m);
    }

    [SkippableFact]
    public async Task Saldo_novo_depois_do_Up_sobrevive_ao_Down_e_a_um_novo_Up()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var casa = await SemearCasaAsync(db);
        var recontado = await SemearItemAsync(db, casa, atual: 3m);
        var semMovimento = await SemearItemAsync(db, casa, atual: 2m);
        var ids = new[] { recontado.Id, semMovimento.Id };
        await ExecutarUpAsync(db, db);
        db.MovimentacoesEstoque.Add(Movimento(recontado, TipoMovimentacaoEstoque.Entrada, NaturezaMovimentacaoEstoque.Ajuste,
            5m, null, DateTime.UtcNow.AddSeconds(5)));
        foreach (var item in await db.ItensEstoque.IgnoreQueryFilters().Where(i => ids.Contains(i.Id)).ToListAsync())
            item.QuantidadeAtual = Quantidade.From(5);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var antes = await LerVariosAsync(db, ids);

        await ExecutarDownAsync(db, db);
        await ExecutarUpAsync(db, db);

        (await LerVariosAsync(db, ids)).Should().BeEquivalentTo(antes);
        (await MarcadoresAsync(db, recontado.Id)).Should().ContainSingle();
        (await MarcadoresAsync(db, semMovimento.Id)).Should().ContainSingle();
    }

    /// <summary>Contar 0 num item já zerado não gera movimentação: só a data do item mostra que ele foi contado.</summary>
    [SkippableFact]
    public async Task Contagem_em_zero_depois_do_Up_sobrevive_ao_Down()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var contado = await SemearItemAsync(db, await SemearCasaAsync(db), atual: 3m);
        await ExecutarUpAsync(db, db);
        var item = await db.ItensEstoque.IgnoreQueryFilters().SingleAsync(i => i.Id == contado.Id);
        var agora = DateTime.UtcNow.AddSeconds(5);
        item.AplicarAjusteContagem(Quantidade.Zero, Quantidade.Zero, agora, agora);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var antes = await LerAsync(db, contado.Id);

        await ExecutarDownAsync(db, db);

        (await LerAsync(db, contado.Id)).Should().BeEquivalentTo(antes);
        (await MarcadoresAsync(db, contado.Id)).Should().ContainSingle();
    }

    /// <summary>Papel sem superuser e sem BYPASSRLS: o SQL enxerga as linhas e devolve o bypass como achou.</summary>
    [SkippableFact]
    public async Task Vale_para_papel_sujeito_a_RLS_e_restaura_o_bypass()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var casa = await SemearCasaAsync(db);
        var item = await SemearItemAsync(db, casa, atual: 3m);
        await using var sujeito = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.RlsClientConnectionString).Options);

        foreach (var (executar, saldo) in new (Func<DbContext, DbContext, Task>, decimal)[]
                 { (ExecutarUpAsync, 0m), (ExecutarDownAsync, 3m) })
        {
            await using var transacao = await sujeito.Database.BeginTransactionAsync();
            await sujeito.Database.ExecuteSqlRawAsync("SELECT set_config('app.bypass_rls', 'false', true)");
            await executar(db, sujeito);
            (await sujeito.Database.SqlQueryRaw<string>("SELECT current_setting('app.bypass_rls') AS \"Value\"")
                .ToListAsync()).Should().Equal("false");
            await transacao.CommitAsync();
            (await LerAsync(db, item.Id)).QuantidadeAtual.Value.Should().Be(saldo);
        }
    }

    [SkippableFact]
    public async Task Item_zerado_sai_das_consultas_do_gerador_de_alertas()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var db = fixture.CreateDbContext();
        var casa = await SemearCasaAsync(db);
        var item = await SemearItemAsync(db, casa, atual: 3m,
            ajustar: i => i.ValidadeEm = Validade.From(DateTime.UtcNow.Date.AddDays(3)));
        db.SetMobileTenantContext(casa.EmpresaId);
        var repositorio = new ItemEstoqueRepository(db);
        Task<IReadOnlyList<ItemEstoque>> Parados() => repositorio.GetItensParadosComSaldoAsync(casa.EmpresaId, 30, null, null, 100);
        Task<IReadOnlyList<ItemEstoque>> Vencendo() => repositorio.GetProximoVencimentoComSaldoAsync(casa.EmpresaId, 15, null, null, 100);
        (await Parados()).Select(i => i.Id).Should().Equal(item.Id);
        (await Vencendo()).Select(i => i.Id).Should().Equal(item.Id);

        await ExecutarUpAsync(db, db);

        (await Parados()).Should().BeEmpty();
        (await Vencendo()).Should().BeEmpty();
    }

    private static Task ExecutarUpAsync(DbContext modelo, DbContext alvo) =>
        ExecutarAsync(modelo, alvo, m => m.UpOperations);

    private static Task ExecutarDownAsync(DbContext modelo, DbContext alvo) =>
        ExecutarAsync(modelo, alvo, m => m.DownOperations);

    /// <summary>Roda o SQL da migração, sem o histórico do EF, na conexão de <paramref name="alvo"/>.</summary>
    private static async Task ExecutarAsync(
        DbContext modelo, DbContext alvo, Func<Migration, IReadOnlyList<MigrationOperation>> operacoes)
    {
        var assembly = modelo.GetService<IMigrationsAssembly>();
        var id = modelo.Database.GetMigrations().Single(m => m.EndsWith("_" + Migracao, StringComparison.Ordinal));
        var migracao = assembly.CreateMigration(assembly.Migrations[id], modelo.Database.ProviderName!);
        foreach (var operacao in operacoes(migracao).Cast<SqlOperation>())
            await alvo.Database.ExecuteSqlRawAsync(operacao.Sql);
    }

    private sealed record Cadastro(Guid EmpresaId, Guid CategoriaId);

    private static async Task<Cadastro> SemearEmpresaAsync(EasyStockDbContext db)
    {
        var agora = DateTime.UtcNow;
        var cadastro = new Cadastro(Guid.NewGuid(), Guid.NewGuid());
        db.Empresas.Add(new Empresa { Id = cadastro.EmpresaId, Nome = "Empresa", Documento = cadastro.EmpresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        db.Categorias.Add(new Categoria { Id = cadastro.CategoriaId, EmpresaId = cadastro.EmpresaId, Nome = "Massas", CriadoEm = agora, AlteradoEm = agora });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return cadastro;
    }

    private static async Task<Cadastro> SemearCasaAsync(EasyStockDbContext db)
    {
        await ApagarLojaAsync(db);
        var casa = await SemearEmpresaAsync(db);
        var agora = DateTime.UtcNow;
        db.Add(new Loja { Id = LojaDaCasa, EmpresaId = casa.EmpresaId, Nome = "Loja", Ativa = true, CriadoEm = agora, AlteradoEm = agora });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return casa;
    }

    /// <summary>Item sem loja com a entrada da carga (ou sem movimentação, com <paramref name="referencia"/> nula).</summary>
    private static async Task<ItemEstoque> SemearItemAsync(
        EasyStockDbContext db, Cadastro cadastro, decimal atual, string? referencia = Carga, Action<ItemEstoque>? ajustar = null)
    {
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = cadastro.EmpresaId, CategoriaId = cadastro.CategoriaId, Nome = $"Lasanha {Guid.NewGuid():N}",
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = DataDaCarga, AlteradoEm = DataDaCarga,
        };
        var item = new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = cadastro.EmpresaId, ProdutoId = produto.Id,
            QuantidadeInicial = Quantidade.From(10), QuantidadeAtual = Quantidade.From(atual),
            CustoUnitario = Dinheiro.FromDecimal(12.34m), EntradaEm = DataDaCarga, UltimaMovimentacaoEm = DataDaCarga,
            Status = StatusItemEstoque.Ok, CriadoEm = DataDaCarga, AlteradoEm = DataDaCarga,
        };
        ajustar?.Invoke(item);
        db.Produtos.Add(produto);
        db.ItensEstoque.Add(item);
        if (referencia is not null)
            db.MovimentacoesEstoque.Add(Movimento(item, TipoMovimentacaoEstoque.Entrada, NaturezaMovimentacaoEstoque.Ajuste, atual, referencia, DataDaCarga));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return item;
    }

    private static async Task SemearSaidaAsync(EasyStockDbContext db, ItemEstoque item, decimal quantidade, DateTime em)
    {
        db.MovimentacoesEstoque.Add(Movimento(item, TipoMovimentacaoEstoque.Saida, NaturezaMovimentacaoEstoque.Venda, quantidade, null, em));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static MovimentacaoEstoque Movimento(ItemEstoque item, TipoMovimentacaoEstoque tipo,
        NaturezaMovimentacaoEstoque natureza, decimal quantidade, string? referencia, DateTime em) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = item.EmpresaId, ItemEstoqueId = item.Id, ProdutoId = item.ProdutoId,
        Tipo = tipo, Natureza = natureza, Quantidade = Quantidade.From(quantidade),
        DocumentoReferencia = referencia, DataMovimentacao = em, CriadoEm = em,
    };

    private static Task<ItemEstoque> LerAsync(EasyStockDbContext db, Guid id) =>
        db.ItensEstoque.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == id);

    private static Task<List<ItemEstoque>> LerVariosAsync(EasyStockDbContext db, Guid[] ids) =>
        db.ItensEstoque.IgnoreQueryFilters().AsNoTracking().Where(i => ids.Contains(i.Id)).ToListAsync();

    private static Task<List<MovimentacaoEstoque>> MarcadoresAsync(EasyStockDbContext db, Guid itemId) =>
        db.MovimentacoesEstoque.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.ItemEstoqueId == itemId && m.DocumentoReferencia == Marcador).ToListAsync();

    private static Task ApagarLojaAsync(EasyStockDbContext db) =>
        db.Database.ExecuteSqlAsync($"""DELETE FROM lojas WHERE "Id" = {LojaDaCasa}""");
}
