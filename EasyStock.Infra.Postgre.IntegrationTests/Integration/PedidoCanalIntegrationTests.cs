using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Application.UseCases.Operacao.Impressao;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Integration;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EasyStock.Infra.Postgre.IntegrationTests.Integration;

/// <summary>
/// F1.4 (#3860) em Postgres real: o índice único (empresa, canal, id externo), a policy das três tabelas novas, o
/// expurgo de 1 ano (D20), o item de canal e a conexão do iFood que só olha pedido com id externo.
/// </summary>
public class PedidoCanalIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly DateTime Agora = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private static async Task<EasyStockDbContext> ContextoAsync(PostgreSqlDatabaseFixture f, Guid empresa)
    {
        var db = f.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        if (!await db.Empresas.IgnoreQueryFilters().AnyAsync(e => e.Id == empresa))
        {
            var e = Empresa.Criar($"Empresa {empresa:N}", null);
            e.Id = empresa;
            db.Empresas.Add(e);
            await db.SaveChangesAsync();
        }
        return db;
    }

    private static async Task<(Pedido Pedido, PedidoCanal Canal)> PedidoDeCanalAsync(
        EasyStockDbContext db, Guid empresa, string idExterno, DateTime? criadoEm = null)
    {
        var pedido = Pedido.Criar(empresa);
        pedido.Canal = "ifood";
        db.Pedidos.Add(pedido);
        var canal = PedidoCanal.Criar(empresa, pedido.Id, "ifood", idExterno, criadoEm ?? Agora,
            displayId: "9876", documentoNota: "12345678909", jsonBruto: "{\"id\":\"x\"}", troco: 7m);
        await new PedidoCanalRepository(db).AdicionarAsync(canal);
        await db.SaveChangesAsync();
        return (pedido, canal);
    }

    [SkippableFact]
    public async Task Pedido_externo_repetido_viola_indice()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        var idExterno = "ped-" + Guid.NewGuid().ToString("N");
        await using var db = await ContextoAsync(fixture, empresa);
        await PedidoDeCanalAsync(db, empresa, idExterno);

        var act = () => PedidoDeCanalAsync(db, empresa, idExterno);

        var erro = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        var pg = erro.InnerException.Should().BeOfType<PostgresException>().Which;
        pg.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        pg.ConstraintName.Should().Be("ix_pedido_canal_empresa_canal_id_externo");
    }

    [SkippableFact]
    public async Task Mesmo_id_externo_em_outra_empresa_e_permitido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var idExterno = "ped-" + Guid.NewGuid().ToString("N");
        foreach (var empresa in new[] { Guid.NewGuid(), Guid.NewGuid() })
        {
            await using var db = await ContextoAsync(fixture, empresa);
            await PedidoDeCanalAsync(db, empresa, idExterno);
        }
    }

    [SkippableFact]
    public async Task Dois_pedidos_de_canal_para_o_mesmo_pedido_violam_o_um_para_um()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, empresa);
        var (pedido, _) = await PedidoDeCanalAsync(db, empresa, "a-" + Guid.NewGuid().ToString("N"));

        // Outro contexto: no mesmo, o EF trata o 1:1 como troca do dependente e apaga o primeiro em vez de violar o índice.
        await using var outro = await ContextoAsync(fixture, empresa);
        await new PedidoCanalRepository(outro).AdicionarAsync(
            PedidoCanal.Criar(empresa, pedido.Id, "ifood", "b-" + Guid.NewGuid().ToString("N"), Agora));
        var act = () => outro.SaveChangesAsync();

        var erro = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        erro.InnerException.Should().BeOfType<PostgresException>().Which.ConstraintName
            .Should().Be("ix_pedido_canal_pedido_id");
    }

    [SkippableFact]
    public async Task Segundo_pedido_de_canal_no_mesmo_contexto_viola_o_indice_e_preserva_o_primeiro()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, empresa);
        var (pedido, primeiro) = await PedidoDeCanalAsync(db, empresa, "a-" + Guid.NewGuid().ToString("N"));

        // Mesmo contexto, primeiro ainda rastreado: com WithOne o EF trocaria o dependente e apagaria a linha original.
        await new PedidoCanalRepository(db).AdicionarAsync(
            PedidoCanal.Criar(empresa, pedido.Id, "ifood", "b-" + Guid.NewGuid().ToString("N"), Agora));
        var act = () => db.SaveChangesAsync();

        var erro = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        erro.InnerException.Should().BeOfType<PostgresException>().Which.ConstraintName.Should().Be("ix_pedido_canal_pedido_id");
        await using var leitura = await ContextoAsync(fixture, empresa);
        var existente = await leitura.PedidosCanal.AsNoTracking().SingleAsync(c => c.PedidoId == pedido.Id);
        existente.Id.Should().Be(primeiro.Id);
        existente.IdExterno.Should().Be(primeiro.IdExterno);
    }

    [SkippableFact]
    public async Task Policy_esconde_as_tres_tabelas_de_outra_empresa_sob_login_sem_bypass()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        foreach (var empresa in new[] { a, b })
        {
            await using var db = await ContextoAsync(fixture, empresa);
            var (pedido, canal) = await PedidoDeCanalAsync(db, empresa, "p-" + Guid.NewGuid().ToString("N"));
            var item = new PedidoItem
            {
                Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Pastel", Quantidade = 1, PrecoUnitario = 5m, Subtotal = 5m,
                EhDeCanal = true, CriadoEm = Agora,
            };
            db.Add(item);
            db.Add(PedidoItemComplemento.Criar(empresa, item.Id, "Cheddar", "Adicionais", 1m, 2m, "CHD"));
            db.Add(PedidoCanalAcao.Registrar(empresa, canal.Id, "aceitar", Agora));
            await db.SaveChangesAsync();
        }

        await using var cliente = fixture.CreateRlsClientDbContext();
        await cliente.Database.OpenConnectionAsync();
        await cliente.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {a.ToString()}, false)");

        foreach (var tabela in new[] { "pedido_canal", "pedido_item_complementos", "pedido_canal_acoes" })
        {
#pragma warning disable EF1002 // nome de tabela constante da lista acima; só os ids são interpolados, e são Guid
            var deB = await cliente.Database
                .SqlQueryRaw<int>($"SELECT COUNT(*)::int AS \"Value\" FROM {tabela} WHERE empresa_id = '{b}'").SingleAsync();
            var deA = await cliente.Database
                .SqlQueryRaw<int>($"SELECT COUNT(*)::int AS \"Value\" FROM {tabela} WHERE empresa_id = '{a}'").SingleAsync();
#pragma warning restore EF1002
            deB.Should().Be(0, tabela);
            deA.Should().Be(1, tabela);
        }
    }

    [SkippableFact]
    public async Task Pedido_de_canal_de_uma_empresa_nao_aponta_para_o_pedido_de_outra()
    {
        // #3970 (C1-6): a FK é composta (pedido, empresa). Antes só valia o pedido_id e a policy olhava a linha.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await using var dbA = await ContextoAsync(fixture, a);
        // Pedido de A sem pedido_canal: assim o único erro possível é a FK, não o índice do 1:1.
        var pedidoDeA = Pedido.Criar(a);
        dbA.Pedidos.Add(pedidoDeA);
        await dbA.SaveChangesAsync();
        var (_, canalDeA) = await PedidoDeCanalAsync(dbA, a, "a-" + Guid.NewGuid().ToString("N"));
        await using var dbB = await ContextoAsync(fixture, b);

        dbB.PedidosCanal.Add(PedidoCanal.Criar(b, pedidoDeA.Id, "ifood", "b-" + Guid.NewGuid().ToString("N"), Agora));
        var cruzado = () => dbB.SaveChangesAsync();
        var erro = (await cruzado.Should().ThrowAsync<DbUpdateException>("o pedido é da empresa A e a linha diz empresa B")).Which;
        var pg = erro.InnerException.Should().BeOfType<PostgresException>().Subject;
        pg.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
        pg.ConstraintName.Should().Be("FK_pedido_canal_pedidos_pedido_id_empresa_id");

        dbB.ChangeTracker.Clear();
        dbB.PedidoCanalAcoes.Add(PedidoCanalAcao.Registrar(b, canalDeA.Id, "aceitar", Agora));
        var acaoCruzada = () => dbB.SaveChangesAsync();
        var erroAcao = (await acaoCruzada.Should().ThrowAsync<DbUpdateException>("o pedido de canal é da empresa A e a ação diz empresa B")).Which;
        var pgAcao = erroAcao.InnerException.Should().BeOfType<PostgresException>().Subject;
        pgAcao.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
        pgAcao.ConstraintName.Should().Be("FK_pedido_canal_acoes_pedido_canal_pedido_canal_id_empresa_id");
    }

    [SkippableFact]
    public async Task Backfill_do_canal_manual_renomeia_ifood_antigo_e_preserva_o_da_integracao()
    {
        // #3970 (C1-4, D-1): o SQL da migration em Postgres real.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, empresa);
        var (daIntegracao, _) = await PedidoDeCanalAsync(db, empresa, "i-" + Guid.NewGuid().ToString("N"));
        var manual = Pedido.Criar(empresa);
        manual.Canal = " iFood ";
        var outro = Pedido.Criar(empresa);
        outro.Canal = "whatsapp";
        db.Pedidos.AddRange(manual, outro);
        var mobileIfood = NovoMobileOrder(empresa, " iFood ");
        var mobileOutro = NovoMobileOrder(empresa, "telefone");
        db.Set<EasyStock.Domain.Entities.Mobile.Order>().AddRange(mobileIfood, mobileOutro);
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlRawAsync(EasyStock.Infra.Postgre.Migrations.PedidoCanalEmpresaDoPedido3970.SqlBackfillCanalManual);

        db.ChangeTracker.Clear();
        (await db.Pedidos.AsNoTracking().SingleAsync(p => p.Id == manual.Id)).Canal.Should().Be("ifood-manual");
        (await db.Pedidos.AsNoTracking().SingleAsync(p => p.Id == daIntegracao.Id)).Canal.Should().Be("ifood");
        (await db.Pedidos.AsNoTracking().SingleAsync(p => p.Id == outro.Id)).Canal.Should().Be("whatsapp");
        var mobile = db.Set<EasyStock.Domain.Entities.Mobile.Order>().AsNoTracking();
        (await mobile.SingleAsync(o => o.Id == mobileIfood.Id)).Channel.Should().Be("ifood-manual");
        (await mobile.SingleAsync(o => o.Id == mobileOutro.Id)).Channel.Should().Be("telefone");
    }

    private static EasyStock.Domain.Entities.Mobile.Order NovoMobileOrder(Guid empresa, string canal) => new()
    {
        Id = "m-" + Guid.NewGuid().ToString("N"), ClientSnapshotName = "Cliente", Total = 10m, Status = "aguardando",
        EmpresaId = empresa, Channel = canal,
    };

    [SkippableFact]
    public async Task Expurgo_apaga_documento_e_bruto_apos_um_ano_e_mantem_valores()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, empresa);
        var (_, velho) = await PedidoDeCanalAsync(db, empresa, "v-" + Guid.NewGuid().ToString("N"), Agora.AddYears(-1).AddDays(-1));
        var (_, novo) = await PedidoDeCanalAsync(db, empresa, "n-" + Guid.NewGuid().ToString("N"), Agora.AddYears(-1).AddDays(1));

        var apagados = await new PedidoCanalRepository(db).ExpurgarAsync(Agora);

        apagados.Should().Be(1);
        db.ChangeTracker.Clear();
        var v = await db.PedidosCanal.AsNoTracking().SingleAsync(c => c.Id == velho.Id);
        v.DocumentoNota.Should().BeNull();
        v.JsonBruto.Should().BeNull();
        v.DisplayId.Should().Be("9876");
        v.Troco.Should().Be(7m);
        var n = await db.PedidosCanal.AsNoTracking().SingleAsync(c => c.Id == novo.Id);
        n.DocumentoNota.Should().Be("12345678909");
        n.JsonBruto.Should().NotBeNull();

        (await new PedidoCanalRepository(db).ExpurgarAsync(Agora)).Should().Be(0, "a segunda rodada não tem o que apagar");
    }

    [SkippableFact]
    public async Task Item_de_canal_grava_a_marca_e_o_item_comum_le_falso()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, empresa);
        var pedido = Pedido.Criar(empresa);
        db.Pedidos.Add(pedido);
        var deCanal = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Do canal", Quantidade = 1, PrecoUnitario = 5m, Subtotal = 5m, EhDeCanal = true, CriadoEm = Agora };
        var comum = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Comum", Quantidade = 1, PrecoUnitario = 5m, Subtotal = 5m, CriadoEm = Agora };
        db.AddRange(deCanal, comum);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var lidos = await db.Set<PedidoItem>().AsNoTracking().Where(i => i.PedidoId == pedido.Id).ToListAsync();

        lidos.Single(i => i.Id == deCanal.Id).EhProduto.Should().BeTrue();
        lidos.Single(i => i.Id == comum.Id).EhDeCanal.Should().BeFalse();
        lidos.Single(i => i.Id == comum.Id).EhProduto.Should().BeFalse();
    }

    private static PedidoItem Linha(Guid pedidoId, string nome, int segundo, bool deCanal = false, Guid? produtoId = null, string? linha = null) => new()
    {
        Id = Guid.NewGuid(), PedidoId = pedidoId, Nome = nome, Quantidade = 2, PrecoUnitario = 5m, Subtotal = 10m,
        EhDeCanal = deCanal, ProdutoId = produtoId, LinhaSnapshot = linha, CriadoEm = Agora.AddSeconds(segundo),
    };

    private async Task<(IPedidoImpressoQueries Queries, Guid Empresa, Guid Pedido)> PedidoParaImprimirAsync(bool comItemDeCanal)
    {
        var empresa = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, empresa);
        var pedido = Pedido.Criar(empresa);
        db.Pedidos.Add(pedido);
        db.Add(Linha(pedido.Id, "Kibe", 1, linha: "paraServir"));
        db.Add(Linha(pedido.Id, "Entrega — Centro", 2));
        if (comItemDeCanal) db.Add(Linha(pedido.Id, "Pastel do iFood", 3, deCanal: true));
        await db.SaveChangesAsync();
        return (new PedidoImpressoQueries(await ContextoAsync(fixture, empresa)), empresa, pedido.Id);
    }

    [SkippableFact]
    public async Task Item_de_canal_sem_produto_sai_na_comanda()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (queries, empresa, pedido) = await PedidoParaImprimirAsync(comItemDeCanal: true);

        var comanda = await new MontarComandaUseCase(queries, TimeProvider.System).ExecuteAsync(new MontarComandaInput(empresa, pedido));

        comanda!.Grupos.SelectMany(g => g.Itens).Select(i => i.Nome).Should().BeEquivalentTo("Kibe", "Pastel do iFood");
    }

    [SkippableFact]
    public async Task Item_de_canal_sem_produto_conta_nos_volumes_do_pedido_impresso()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (queries, empresa, pedido) = await PedidoParaImprimirAsync(comItemDeCanal: true);

        var impresso = await new MontarPedidoImpressoUseCase(queries, TimeProvider.System).ExecuteAsync(new MontarPedidoImpressoInput(empresa, pedido));

        impresso!.QuantidadeItens.Should().Be(4, "2 do kibe + 2 do pastel; o frete não é volume");
    }

    [SkippableFact]
    public async Task Comanda_e_volumes_de_pedido_comum_nao_mudam()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (queries, empresa, pedido) = await PedidoParaImprimirAsync(comItemDeCanal: false);

        var comanda = await new MontarComandaUseCase(queries, TimeProvider.System).ExecuteAsync(new MontarComandaInput(empresa, pedido));
        var impresso = await new MontarPedidoImpressoUseCase(queries, TimeProvider.System).ExecuteAsync(new MontarPedidoImpressoInput(empresa, pedido));

        comanda!.Grupos.SelectMany(g => g.Itens).Select(i => i.Nome).Should().Equal("Kibe");
        impresso!.QuantidadeItens.Should().Be(2);
    }

    [SkippableFact]
    public async Task Pedido_marcado_a_mao_com_canal_ifood_nao_conta_como_aberto_do_canal()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, empresa);
        var aMao = Pedido.Criar(empresa);
        aMao.Canal = "ifood";
        aMao.Status = StatusPedidoMapper.Aguardando;
        db.Pedidos.Add(aMao);
        await db.SaveChangesAsync();
        var repo = new ConexaoIntegracaoRepository(db);
        (await repo.ExistePedidoAbertoDoCanalAsync(empresa, "ifood")).Should().BeFalse();

        var (pedido, _) = await PedidoDeCanalAsync(db, empresa, "r-" + Guid.NewGuid().ToString("N"));
        pedido.Status = StatusPedidoMapper.Preparando;
        await db.SaveChangesAsync();
        (await repo.ExistePedidoAbertoDoCanalAsync(empresa, "ifood")).Should().BeTrue();

        pedido.Status = StatusPedidoMapper.Entregue;
        await db.SaveChangesAsync();
        (await repo.ExistePedidoAbertoDoCanalAsync(empresa, "ifood")).Should().BeFalse();
    }
}
