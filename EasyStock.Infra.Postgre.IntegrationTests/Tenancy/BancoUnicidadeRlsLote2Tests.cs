using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using EasyStock.Infra.Postgre.Security;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EasyStock.Infra.Postgre.IntegrationTests.Tenancy;

/// <summary>
/// #3764, lote 2, em Postgres real: unicidade da movimentacao por variacao, pedido com dinheiro que nao se apaga,
/// RLS de vaga_ocupada pela mae (pedidos) e bypass de RLS que liga e desliga na hora, inclusive em transacao.
/// </summary>
public class BancoUnicidadeRlsLote2Tests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static Task Inserir(EasyStockDbContext ctx, string tabela, params (string, object)[] v) =>
        RlsTabelasFilhasTests.InserirAsync(ctx, tabela, v);

    private static async Task<Guid> SeedEmpresaAsync(EasyStockDbContext ctx)
    {
        var empresa = Guid.NewGuid();
        await Inserir(ctx, "empresas", ("Id", empresa), ("Nome", "E"), ("Documento", Random.Shared.NextInt64(10_000_000_000, 99_999_999_999).ToString()));
        return empresa;
    }

    private static async Task<Guid> SeedPedidoAsync(EasyStockDbContext ctx, Guid empresa)
    {
        var pedido = Guid.NewGuid();
        await Inserir(ctx, "pedidos", ("Id", pedido), ("EmpresaId", empresa), ("Status", "aguardando"));
        return pedido;
    }

    private static async Task InserirMovimentacaoAsync(EasyStockDbContext ctx, Guid empresa, Guid produto, Guid item, Guid? variacao, string doc)
    {
        var colunas = new List<(string, object)>
        {
            ("Id", Guid.NewGuid()), ("EmpresaId", empresa), ("ItemEstoqueId", item), ("ProdutoId", produto),
            ("Tipo", "Entrada"), ("Natureza", "Compra"), ("DocumentoReferencia", doc),
        };
        if (variacao is { } v) colunas.Add(("ProdutoVariacaoId", v));
        await Inserir(ctx, "movimentacoes_estoque", [.. colunas]);
    }

    [SkippableFact]
    public async Task Recebimento_com_duas_variacoes_do_mesmo_produto_grava_as_duas_e_barra_a_repeticao()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var ctx = fixture.CreateDbContext();
        var empresa = await SeedEmpresaAsync(ctx);
        var produto = Guid.NewGuid();
        var categoria = Guid.NewGuid();
        await Inserir(ctx, "categorias", ("Id", categoria), ("EmpresaId", empresa), ("Nome", "C"));
        await Inserir(ctx, "produtos", ("Id", produto), ("EmpresaId", empresa), ("Nome", "P"), ("CategoriaId", categoria));
        var v1 = Guid.NewGuid();
        var v2 = Guid.NewGuid();
        await Inserir(ctx, "produto_variacoes", ("Id", v1), ("EmpresaId", empresa), ("ProdutoId", produto));
        await Inserir(ctx, "produto_variacoes", ("Id", v2), ("EmpresaId", empresa), ("ProdutoId", produto));
        var item = Guid.NewGuid();
        await Inserir(ctx, "itens_estoque", ("Id", item), ("EmpresaId", empresa), ("ProdutoId", produto));
        var doc = "NF-" + Guid.NewGuid();

        await InserirMovimentacaoAsync(ctx, empresa, produto, item, v1, doc);
        await InserirMovimentacaoAsync(ctx, empresa, produto, item, v2, doc);

        var repetida = () => InserirMovimentacaoAsync(ctx, empresa, produto, item, v1, doc);
        (await repetida.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "23505")).Which.Should().NotBeNull();

        await InserirMovimentacaoAsync(ctx, empresa, produto, item, null, doc);
        var semVariacaoRepetida = () => InserirMovimentacaoAsync(ctx, empresa, produto, item, null, doc);
        (await semVariacaoRepetida.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "23505")).Which.Should().NotBeNull();
    }

    [SkippableFact]
    public async Task Pedido_com_pagamento_ou_evento_nao_se_apaga_e_sem_eles_apaga()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var ctx = fixture.CreateDbContext();
        var empresa = await SeedEmpresaAsync(ctx);
        var comPagamento = await SeedPedidoAsync(ctx, empresa);
        await Inserir(ctx, "pedido_pagamentos", ("Id", Guid.NewGuid()), ("PedidoId", comPagamento));
        var comEvento = await SeedPedidoAsync(ctx, empresa);
        await Inserir(ctx, "pedido_eventos", ("Id", Guid.NewGuid()), ("PedidoId", comEvento));
        var simples = await SeedPedidoAsync(ctx, empresa);
        await Inserir(ctx, "pedido_itens", ("Id", Guid.NewGuid()), ("PedidoId", simples), ("Nome", "I"));

        foreach (var id in new[] { comPagamento, comEvento })
        {
            var apagar = () => ctx.Database.ExecuteSqlAsync($"DELETE FROM pedidos WHERE \"Id\" = {id}");
            await apagar.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "23503");
        }
        (await ctx.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM pedido_pagamentos WHERE \"PedidoId\" = {comPagamento}").FirstAsync()).Should().Be(1);
        (await ctx.Database.ExecuteSqlAsync($"DELETE FROM pedidos WHERE \"Id\" = {simples}")).Should().Be(1);
    }

    [SkippableFact]
    public async Task Pagamento_tirado_da_colecao_do_pedido_e_apagado_pelo_EF_sem_excecao()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var ctx = fixture.CreateDbContext();
        var pedidoId = await SeedPedidoAsync(ctx, await SeedEmpresaAsync(ctx));
        await Inserir(ctx, "pedido_pagamentos", ("Id", Guid.NewGuid()), ("PedidoId", pedidoId));

        var pedido = await ctx.Pedidos.IgnoreQueryFilters().Include(p => p.Pagamentos).SingleAsync(p => p.Id == pedidoId);
        pedido.Pagamentos.Clear();
        await ctx.SaveChangesAsync();

        (await ctx.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM pedido_pagamentos WHERE \"PedidoId\" = {pedidoId}").FirstAsync()).Should().Be(0);
    }

    [SkippableFact]
    public async Task Vaga_ocupada_tem_RLS_pela_mae_e_uma_empresa_nao_le_nem_ocupa_vaga_da_outra()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var dono = fixture.CreateDbContext();
        var (empresaA, pedidoA, vagaA) = await SeedVagaAsync(dono, "a");
        var (_, pedidoB, vagaB) = await SeedVagaAsync(dono, "b");
        var janelaA = await dono.Database.SqlQuery<Guid>($"SELECT \"JanelaEntregaId\" AS \"Value\" FROM vaga_ocupada WHERE \"Id\" = {vagaA}").FirstAsync();

        await using var ctx = fixture.CreateRlsClientDbContext();
        await ctx.Database.OpenConnectionAsync();
        await RlsTabelasFilhasTests.SetTenantManualAsync(ctx, empresaA);

        (await ContarAsync(ctx, $"SELECT COUNT(*)::int AS \"Value\" FROM vaga_ocupada WHERE \"Id\" = '{vagaA}'")).Should().Be(1);
        (await ContarAsync(ctx, $"SELECT COUNT(*)::int AS \"Value\" FROM vaga_ocupada WHERE \"Id\" = '{vagaB}'")).Should().Be(0);

        var ocuparNoPedidoDeB = () => Inserir(ctx, "vaga_ocupada", ("Id", Guid.NewGuid()), ("JanelaEntregaId", janelaA), ("PedidoId", pedidoB));
        await ocuparNoPedidoDeB.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "42501");
        pedidoA.Should().NotBeEmpty();
    }

    private static async Task<Guid> SeedJanelaAsync(EasyStockDbContext ctx, Guid empresa)
    {
        var storefront = Guid.NewGuid();
        await Inserir(ctx, "storefront", ("Id", storefront), ("EmpresaId", empresa), ("Slug", $"p-{storefront:N}"), ("TituloPublico", "L"));
        var janela = Guid.NewGuid();
        await Inserir(ctx, "janela_entrega", ("Id", janela), ("StorefrontId", storefront), ("HoraInicio", "08:00"), ("HoraFim", "10:00"), ("CapacidadeMaxima", 10));
        return janela;
    }

    private static async Task<EasyStockDbContext> AbrirComoEmpresaAsync(PostgreSqlDatabaseFixture fixture, Guid empresa)
    {
        var ctx = fixture.CreateRlsClientDbContext();
        await ctx.Database.OpenConnectionAsync();
        await RlsTabelasFilhasTests.SetTenantManualAsync(ctx, empresa);
        return ctx;
    }

    [SkippableFact]
    public async Task Vaga_ocupada_empresa_ocupa_no_proprio_pedido_e_le_de_volta_inclusive_com_o_pedido_na_mesma_transacao()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var dono = fixture.CreateDbContext();
        var empresa = await SeedEmpresaAsync(dono);
        var pedidoExistente = await SeedPedidoAsync(dono, empresa);
        var janela = await SeedJanelaAsync(dono, empresa);

        await using var ctx = await AbrirComoEmpresaAsync(fixture, empresa);

        var vaga1 = Guid.NewGuid();
        await Inserir(ctx, "vaga_ocupada", ("Id", vaga1), ("JanelaEntregaId", janela), ("PedidoId", pedidoExistente));
        (await ContarAsync(ctx, $"SELECT COUNT(*)::int AS \"Value\" FROM vaga_ocupada WHERE \"Id\" = '{vaga1}'")).Should().Be(1);

        await ctx.ExecuteInTransactionAsync(async _ =>
        {
            var pedidoNovo = await SeedPedidoAsync(ctx, empresa);
            var vaga2 = Guid.NewGuid();
            await Inserir(ctx, "vaga_ocupada", ("Id", vaga2), ("JanelaEntregaId", janela), ("PedidoId", pedidoNovo));
            (await ContarAsync(ctx, $"SELECT COUNT(*)::int AS \"Value\" FROM vaga_ocupada WHERE \"Id\" = '{vaga2}'")).Should().Be(1);
        });
    }

    [SkippableFact]
    public async Task VagaOcupadaRepository_sob_RLS_ocupa_e_conta_por_janela_sem_somar_a_vaga_da_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var dono = fixture.CreateDbContext();
        var empresaA = await SeedEmpresaAsync(dono);
        var empresaB = await SeedEmpresaAsync(dono);
        var pedidoA = await SeedPedidoAsync(dono, empresaA);
        var pedidoB = await SeedPedidoAsync(dono, empresaB);
        var janelaA = await SeedJanelaAsync(dono, empresaA);
        var janelaB = await SeedJanelaAsync(dono, empresaB);
        var data = new DateOnly(2030, 1, 15);
        await Inserir(dono, "vaga_ocupada", ("Id", Guid.NewGuid()), ("JanelaEntregaId", janelaB), ("PedidoId", pedidoB), ("DataEntrega", "2030-01-15"));

        await using var ctx = await AbrirComoEmpresaAsync(fixture, empresaA);
        var repo = new VagaOcupadaRepository(ctx);

        var vaga = await repo.OcuparAsync(janelaA, data, pedidoA);

        vaga.PedidoId.Should().Be(pedidoA);
        var contagem = await repo.ContarPorJanelaPeriodoAsync([janelaA, janelaB], data, data);
        contagem.Should().ContainKey((janelaA, data)).WhoseValue.Should().Be(1);
        contagem.Should().NotContainKey((janelaB, data), "a vaga da empresa B nao entra na conta de A");
    }

    [SkippableFact]
    public async Task VagaOcupadaRepository_sob_RLS_libera_a_vaga_do_proprio_pedido_e_nao_a_da_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var dono = fixture.CreateDbContext();
        var (empresaA, pedidoA, vagaA) = await SeedVagaAsync(dono, "a");
        var (empresaB, pedidoB, vagaB) = await SeedVagaAsync(dono, "b");

        await using var ctx = await AbrirComoEmpresaAsync(fixture, empresaA);
        var repo = new VagaOcupadaRepository(ctx);

        (await repo.LiberarPorPedidoAsync(empresaA, pedidoA, "cancelado")).Should().BeTrue();
        await ctx.SaveChangesAsync();
        (await repo.LiberarPorPedidoAsync(empresaA, pedidoB, "cancelado")).Should().BeFalse("o pedido da empresa B nao e visivel a A");
        await ctx.SaveChangesAsync();
        (await repo.LiberarPorPedidoAsync(empresaB, pedidoB, "cancelado")).Should().BeFalse("informar a empresa de B nao abre a vaga de B a quem esta como A");

        (await ContarAsync(dono, $"SELECT COUNT(*)::int AS \"Value\" FROM vaga_ocupada WHERE \"Id\" = '{vagaA}' AND \"LiberadoEm\" IS NOT NULL")).Should().Be(1);
        (await ContarAsync(dono, $"SELECT COUNT(*)::int AS \"Value\" FROM vaga_ocupada WHERE \"Id\" = '{vagaB}' AND \"LiberadoEm\" IS NULL")).Should().Be(1);
    }

    [SkippableFact]
    public async Task Bypass_legado_vale_na_hora_em_transacao_e_desliga_ao_sair_do_using_mesmo_com_excecao()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using (var dono = fixture.CreateDbContext())
        {
            await SeedPedidoAsync(dono, await SeedEmpresaAsync(dono));
        }

        var opcoes = new DbContextOptionsBuilder<EasyStockDbContext>()
            .UseNpgsql(fixture.RlsClientConnectionString)
            .AddInterceptors(new SetTenantOnConnectionInterceptor())
            .Options;
        await using var ctx = new EasyStockDbContext(opcoes);
        var bypass = new RowLevelSecurityBypass(ctx);
        const string pedidos = "SELECT COUNT(*)::int AS \"Value\" FROM pedidos";

        await ctx.ExecuteInTransactionAsync(async ct =>
        {
            (await ContarAsync(ctx, pedidos)).Should().Be(0, "controle: sem bypass o RLS zera a leitura");

            using (bypass.Begin())
                (await ContarAsync(ctx, pedidos)).Should().BeGreaterThan(0, "o bypass vale na hora, dentro da transacao ja aberta");
            (await ContarAsync(ctx, pedidos)).Should().Be(0, "ao sair do using o RLS volta na hora, na mesma transacao");

            try
            {
                using (bypass.Begin())
                {
                    (await ContarAsync(ctx, pedidos)).Should().BeGreaterThan(0);
                    throw new InvalidOperationException("falha do bloco");
                }
            }
            catch (InvalidOperationException) { }
            (await ContarAsync(ctx, pedidos)).Should().Be(0, "o bloco que lanca tambem desliga o bypass");
        });
    }

    private static async Task<(Guid Empresa, Guid Pedido, Guid Vaga)> SeedVagaAsync(EasyStockDbContext ctx, string slug)
    {
        var empresa = await SeedEmpresaAsync(ctx);
        var pedido = await SeedPedidoAsync(ctx, empresa);
        var storefront = Guid.NewGuid();
        await Inserir(ctx, "storefront", ("Id", storefront), ("EmpresaId", empresa), ("Slug", $"{slug}-{storefront:N}"), ("TituloPublico", "L"));
        var janela = Guid.NewGuid();
        await Inserir(ctx, "janela_entrega", ("Id", janela), ("StorefrontId", storefront), ("HoraInicio", "08:00"), ("HoraFim", "10:00"));
        var vaga = Guid.NewGuid();
        await Inserir(ctx, "vaga_ocupada", ("Id", vaga), ("JanelaEntregaId", janela), ("PedidoId", pedido));
        return (empresa, pedido, vaga);
    }

    private static Task<int> ContarAsync(EasyStockDbContext ctx, string sql) => ctx.Database.SqlQueryRaw<int>(sql).FirstAsync();
}
