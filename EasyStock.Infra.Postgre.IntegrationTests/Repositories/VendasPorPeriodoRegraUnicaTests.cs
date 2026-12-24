using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Reporting;
using EasyStock.Application.Reporting.Definitions.VendasPorPeriodo;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Reporting;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Async.Reporting;
using EasyStock.Infra.Async.Reporting.Handlers;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Reporting;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Pedido = EasyStock.Domain.Entities.Pedido;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3809: o relatório exportado "Vendas por período" lista pedido entregue e venda avulsa, pela regra única do faturamento.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class VendasPorPeriodoRegraUnicaTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateOnly Dia = new(2026, 3, 10);
    private static readonly DateTime Meio = new(2026, 3, 10, 15, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task Lista_pedido_entregue_e_venda_avulsa_e_a_soma_fecha_com_o_faturamento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);

        var pedido = NovoPedido(db, empresaId, 57m, Meio);
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Prato", Quantidade = 2m, Subtotal = 50m });
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = PedidoItem.PrefixoDoFrete + "Centro", Quantidade = 1m, Subtotal = 7m });
        // O menor pagamento tem o menor Id: é o primeiro que volta do banco.
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() }.OrderBy(g => g.ToString()).ToArray();
        pedido.Pagamentos.Add(new PedidoPagamento { Id = ids[0], PedidoId = pedido.Id, Metodo = "dinheiro", Valor = 7m, PagoEm = Meio });
        pedido.Pagamentos.Add(new PedidoPagamento { Id = ids[1], PedidoId = pedido.Id, Metodo = "pix", Valor = 50m, PagoEm = Meio });
        NovaVenda(db, empresaId, 30m, Meio.AddMinutes(1), forma: "dinheiro");
        await db.SaveChangesAsync();

        var todas = await ListarAsync(db, empresaId);
        var (ini, fim) = HorarioBrasil.JanelaPeriodoUtc(Dia, Dia);
        var faturado = (await db.FaturamentoAsync(empresaId, ini, fim)).Total();

        using var escopo = new AssertionScope();
        todas.Select(l => (l.ValorTotal, l.FormaPagamentoPrincipal, l.QtdItens)).Should().Equal((57m, "pix", 1), (30m, "dinheiro", 0));
        todas.Sum(l => l.ValorTotal).Should().Be(faturado).And.Be(87m);
        (await ListarAsync(db, empresaId, forma: "pix")).Select(l => l.ValorTotal).Should().Equal(57m);
        (await ListarAsync(db, empresaId, forma: "dinheiro")).Select(l => l.ValorTotal).Should().Equal(30m);
    }

    [SkippableFact]
    public async Task Venda_ligada_a_pedido_sai_uma_vez_e_nao_entregue_ou_cancelado_nao_sai()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);

        var daVenda = NovaVenda(db, empresaId, 40m, Meio);
        NovoPedido(db, empresaId, 40m, Meio).VendaId = daVenda.Id;
        NovoPedido(db, empresaId, 11m, null, status: "pronto");
        NovoPedido(db, empresaId, 12m, Meio, status: "cancelado");
        NovaVenda(db, empresaId, 13m, Meio).Cancelar(Meio);
        await db.SaveChangesAsync();

        (await ListarAsync(db, empresaId)).Select(l => l.ValorTotal).Should().Equal(40m);
    }

    [SkippableFact]
    public async Task Nada_de_outra_empresa_sai_no_arquivo_nem_o_nome_da_loja_dela()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        var outraId = await NovaEmpresaAsync(db);
        var lojaDaOutra = new Loja { Id = Guid.NewGuid(), EmpresaId = outraId, Nome = "Loja alheia", Ativa = true, CriadoEm = Meio, AlteradoEm = Meio };
        db.Add(lojaDaOutra);
        NovoPedido(db, outraId, 98m, Meio);
        NovaVenda(db, outraId, 99m, Meio);
        NovaVenda(db, empresaId, 30m, Meio).LojaId = lojaDaOutra.Id; // referência torta: o nome não pode vazar
        await db.SaveChangesAsync();

        var linhas = await ListarAsync(db, empresaId);

        linhas.Select(l => (l.ValorTotal, l.LojaNome)).Should().Equal((30m, null));
    }

    [SkippableFact]
    public async Task Os_lancamentos_filtram_a_empresa_mesmo_com_o_builder_sem_filtro()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        var outraId = await NovaEmpresaAsync(db);
        NovaVenda(db, empresaId, 30m, Meio);
        NovoPedido(db, outraId, 98m, Meio);
        NovaVenda(db, outraId, 99m, Meio);
        await db.SaveChangesAsync();

        var semFiltro = Substitute.For<ITenantScopedQueryBuilder>();
        semFiltro.Query<Venda>().Returns(_ => db.Vendas.IgnoreQueryFilters());
        semFiltro.Query<Pedido>().Returns(_ => db.Pedidos.IgnoreQueryFilters());
        semFiltro.Query<Loja>().Returns(_ => db.Lojas.IgnoreQueryFilters());

        (await ListarAsync(db, empresaId, builder: semFiltro)).Select(l => l.ValorTotal).Should().Equal(30m);
    }

    [SkippableFact]
    public async Task As_colunas_de_venda_e_pedido_vem_do_builder_da_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        NovaVenda(db, empresaId, 30m, Meio);
        NovoPedido(db, empresaId, 57m, Meio);
        await db.SaveChangesAsync();

        // Segunda barreira: se o builder não enxerga o registro, a linha não sai.
        var vazio = Substitute.For<ITenantScopedQueryBuilder>();
        vazio.Query<Venda>().Returns(_ => db.Vendas.Where(v => false));
        vazio.Query<Pedido>().Returns(_ => db.Pedidos.Where(p => false));
        vazio.Query<Loja>().Returns(_ => db.Lojas.Where(l => false));

        (await ListarAsync(db, empresaId, builder: vazio)).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task O_dia_e_o_de_Brasilia()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        var vespera = new DateTime(2026, 3, 10, 2, 30, 0, DateTimeKind.Utc); // 23h30 do dia 9
        var noite = new DateTime(2026, 3, 11, 2, 30, 0, DateTimeKind.Utc);   // 23h30 do dia 10
        var depois = new DateTime(2026, 3, 11, 3, 30, 0, DateTimeKind.Utc);  // 00h30 do dia 11
        NovoPedido(db, empresaId, 1m, vespera);
        NovaVenda(db, empresaId, 2m, vespera);
        NovoPedido(db, empresaId, 3m, noite);
        NovaVenda(db, empresaId, 4m, noite);
        NovoPedido(db, empresaId, 5m, depois);
        NovaVenda(db, empresaId, 6m, depois);
        await db.SaveChangesAsync();

        (await ListarAsync(db, empresaId)).Select(l => l.ValorTotal).Should().BeEquivalentTo([3m, 4m]);
    }

    [SkippableFact]
    public async Task Filtro_de_vendedor_traz_so_as_vendas_dele()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        var vendedor = Usuario.Criar("Vendedora Ficticia", $"v-{Guid.NewGuid():N}@exemplo.test", "hash-de-teste");
        db.Add(vendedor);
        Vincular(db, vendedor, empresaId, ativo: false); // desligado: a venda dele continua com o nome
        NovaVenda(db, empresaId, 30m, Meio).VendedorId = vendedor.Id;
        NovaVenda(db, empresaId, 20m, Meio);
        NovoPedido(db, empresaId, 57m, Meio);
        await db.SaveChangesAsync();

        var linhas = await ListarAsync(db, empresaId, vendedor: vendedor.Id);

        linhas.Select(l => (l.ValorTotal, l.VendedorNome)).Should().Equal((30m, "Vendedora Ficticia"));
    }

    [SkippableFact]
    public async Task Vendedor_so_de_outra_empresa_sai_sem_nome_e_a_venda_continua()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        var outraId = await NovaEmpresaAsync(db);
        var daqui = Usuario.Criar("Vendedora Daqui", $"d-{Guid.NewGuid():N}@exemplo.test", "hash-de-teste");
        var deLa = Usuario.Criar("Vendedora Alheia", $"a-{Guid.NewGuid():N}@exemplo.test", "hash-de-teste");
        db.AddRange(daqui, deLa);
        Vincular(db, daqui, empresaId);
        Vincular(db, deLa, outraId);
        NovaVenda(db, empresaId, 30m, Meio).VendedorId = deLa.Id; // venda antiga com referência torta
        NovaVenda(db, empresaId, 20m, Meio.AddMinutes(1)).VendedorId = daqui.Id;
        await db.SaveChangesAsync();

        var linhas = await ListarAsync(db, empresaId);

        linhas.Select(l => (l.ValorTotal, l.VendedorNome)).Should().Equal((30m, null), (20m, "Vendedora Daqui"));
    }

    [SkippableFact]
    public async Task Filtro_de_loja_traz_so_a_loja_pedida()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        var lojaA = NovaLoja(db, empresaId, "Loja A");
        var lojaB = NovaLoja(db, empresaId, "Loja B");
        NovoPedido(db, empresaId, 57m, Meio).LojaId = lojaA.Id;
        NovoPedido(db, empresaId, 41m, Meio).LojaId = lojaB.Id;
        NovaVenda(db, empresaId, 30m, Meio).LojaId = lojaB.Id;
        await db.SaveChangesAsync();

        var linhas = await ListarAsync(db, empresaId, loja: lojaA.Id);

        linhas.Select(l => (l.ValorTotal, l.LojaNome)).Should().Equal((57m, "Loja A"));
    }

    [SkippableFact]
    public async Task Pedido_sem_loja_entra_no_filtro_da_loja_unica()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        var loja = NovaLoja(db, empresaId, "Loja unica");
        NovoPedido(db, empresaId, 57m, Meio);
        await db.SaveChangesAsync();

        var linhas = await ListarAsync(db, empresaId, loja: loja.Id);
        var (ini, fim) = HorarioBrasil.JanelaPeriodoUtc(Dia, Dia);
        var daRegra = await db.LancamentosDeFaturamentoAsync(empresaId, ini, fim, loja.Id);

        using var escopo = new AssertionScope();
        daRegra.Select(l => l.Valor).Should().Equal(57m);
        linhas.Select(l => (l.ValorTotal, l.LojaNome)).Should().Equal((57m, null));
    }

    [SkippableFact]
    public async Task Estorno_parcial_sai_pelo_valor_liquido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        Estornar(db, NovaVenda(db, empresaId, 100m, Meio), 40m);
        await db.SaveChangesAsync();

        var linhas = await ListarAsync(db, empresaId);
        var (ini, fim) = HorarioBrasil.JanelaPeriodoUtc(Dia, Dia);
        var faturado = (await db.LancamentosDeFaturamentoAsync(empresaId, ini, fim, null)).Sum(l => l.Valor);

        using var escopo = new AssertionScope();
        linhas.Select(l => l.ValorTotal).Should().Equal(60m);
        linhas.Sum(l => l.ValorTotal).Should().Be(faturado);
    }

    [SkippableFact]
    public async Task Venda_toda_estornada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        Estornar(db, NovaVenda(db, empresaId, 100m, Meio), 100m);
        NovaVenda(db, empresaId, 20m, Meio);
        await db.SaveChangesAsync();

        var linhas = await ListarAsync(db, empresaId);
        var (ini, fim) = HorarioBrasil.JanelaPeriodoUtc(Dia, Dia);
        var daRegra = await db.LancamentosDeFaturamentoAsync(empresaId, ini, fim, null);

        using var escopo = new AssertionScope();
        daRegra.Select(l => l.Valor).Should().Equal(20m);
        linhas.Select(l => l.ValorTotal).Should().Equal(20m);
    }

    [SkippableFact]
    public async Task Pedido_com_desconto_sai_com_subtotal_desconto_e_total()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = NovoContexto();
        var empresaId = await NovaEmpresaAsync(db);
        NovoPedido(db, empresaId, 90m, Meio).AplicarDescontoDoCanal(subtotalDosPratos: 100m, valor: 10m);
        await db.SaveChangesAsync();

        var linhas = await ListarAsync(db, empresaId);

        linhas.Select(l => (l.Subtotal, l.ValorDesconto, l.ValorTotal)).Should().Equal((100m, 10m, 90m));
    }

    private static Loja NovaLoja(EasyStockDbContext db, Guid empresaId, string nome)
    {
        var loja = new Loja { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = nome, Ativa = true, CriadoEm = Meio, AlteradoEm = Meio };
        db.Add(loja);
        return loja;
    }

    // O estorno do Web marca so a saida da venda, e a saida pede produto e lote.
    private static void Estornar(EasyStockDbContext db, Venda venda, decimal valor)
    {
        var loja = NovaLoja(db, venda.EmpresaId, "Loja do lote");
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = venda.EmpresaId, Nome = "Categoria", CriadoEm = Meio, AlteradoEm = Meio };
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = venda.EmpresaId, CategoriaId = categoria.Id, Nome = "Produto", Tipo = TipoProduto.Fisico,
            SkuBase = CodigoSku.From("SKU" + Guid.NewGuid().ToString("N")[..8]), Status = StatusProduto.Ativo, CriadoEm = Meio, AlteradoEm = Meio
        };
        var item = new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = venda.EmpresaId, ProdutoId = produto.Id, LojaId = loja.Id,
            QuantidadeAtual = Quantidade.From(10), QuantidadeInicial = Quantidade.From(10),
            CustoUnitario = Dinheiro.FromDecimal(5m), PrecoVendaSugerido = Dinheiro.FromDecimal(10m),
            EntradaEm = Meio, Status = StatusItemEstoque.Ok, CriadoEm = Meio, AlteradoEm = Meio
        };
        db.AddRange(categoria, produto, item, new MovimentacaoEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = venda.EmpresaId, VendaId = venda.Id, ItemEstoqueId = item.Id, ProdutoId = produto.Id,
            Tipo = TipoMovimentacaoEstoque.Saida, Natureza = NaturezaMovimentacaoEstoque.Venda, Quantidade = Quantidade.From(1),
            ValorUnitario = Dinheiro.FromDecimal(valor), ValorTotal = Dinheiro.FromDecimal(valor), DataMovimentacao = Meio,
            EstornadaEm = Meio, CriadoEm = Meio
        });
    }

    private static void Vincular(EasyStockDbContext db, Usuario usuario, Guid empresaId, bool ativo = true) =>
        db.Add(new UsuarioEmpresa { Id = Guid.NewGuid(), UsuarioId = usuario.Id, EmpresaId = empresaId, Ativo = ativo, CriadoEm = Meio });

    // SuperAdmin desliga o filtro global e a conexão de teste não passa pela RLS: só o filtro explícito isola.
    private EasyStockDbContext NovoContexto()
    {
        var admin = Substitute.For<ICurrentUserAccessor>();
        admin.IsAuthenticated.Returns(true);
        admin.Nivel.Returns(NivelAcesso.SuperAdmin);
        return new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options, admin);
    }

    private static async Task<Guid> NovaEmpresaAsync(EasyStockDbContext db)
    {
        var id = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = id, Nome = "Exportado", Documento = id.ToString("N")[..14] });
        await db.SaveChangesAsync();
        return id;
    }

    private static Pedido NovoPedido(EasyStockDbContext db, Guid empresaId, decimal total, DateTime? entregue, string status = "entregue")
    {
        var pedido = Pedido.Criar(empresaId);
        (pedido.Status, pedido.Total, pedido.EntreguEm) = (status, Dinheiro.FromDecimal(total), entregue);
        db.Add(pedido);
        return pedido;
    }

    private static Venda NovaVenda(EasyStockDbContext db, Guid empresaId, decimal valor, DateTime quando, string? forma = null)
    {
        var venda = new Venda
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, Canal = CanalVenda.LojaPropria, Natureza = NaturezaMovimentacaoEstoque.Venda,
            DataVenda = quando, ValorTotal = Dinheiro.FromDecimal(valor), CriadoEm = quando, FormaPagamentoPrincipal = forma
        };
        db.Add(venda);
        return venda;
    }

    private static async Task<List<VendasPorPeriodoRow>> ListarAsync(
        EasyStockDbContext db, Guid empresaId, string? forma = null, Guid? vendedor = null, ITenantScopedQueryBuilder? builder = null, Guid? loja = null)
    {
        var scope = new ReportExecutionContext();
        using var _ = scope.Begin(empresaId, Guid.NewGuid(), ReportContexto.Tenant);
        var handler = new VendasPorPeriodoHandler(db, builder ?? new TenantScopedQueryBuilder(db, scope), scope);
        var linhas = new List<VendasPorPeriodoRow>();
        await foreach (var l in handler.StreamAsync(new VendasPorPeriodoParams(Dia, Dia, LojaId: loja, FormaPagamento: forma, VendedorId: vendedor), default))
            linhas.Add(l);
        return linhas;
    }
}
