using EasyStock.Application.Reporting;
using EasyStock.Application.Reporting.Definitions.EstoquePosicaoAtual;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Fiscal;
using EasyStock.Domain.Reporting;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Async.Reporting;
using EasyStock.Infra.Async.Reporting.Handlers;
using EasyStock.Infra.Async.Reporting.Handlers.Fiscal;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Reporting;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Tenancy;

/// <summary>
/// Os relatórios exportados com o <see cref="TenantScopedQueryBuilder"/> real e duas empresas (#4082).
/// O contexto é o superusuário do contêiner (ignora RLS) e o builder chama <c>IgnoreQueryFilters</c>, que vale para a
/// consulta inteira: a única barreira que sobra é o filtro explícito por empresa (builder e subconsultas).
/// </summary>
public sealed class RelatoriosExportadosPorEmpresaTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly Empresa A = new("A", Guid.NewGuid(), 10m, "5102", 1001);
    private static readonly Empresa B = new("B", Guid.NewGuid(), 70m, "5405", 2001);

    private sealed record Empresa(string Sigla, Guid Id, decimal Valor, string Cfop, long Numero);

    private sealed record Semente(Categoria Categoria, Produto Produto, ProdutoVariacao Variacao, Loja Loja, Venda Venda);

    [SkippableFact]
    public async Task Builder_devolve_so_as_linhas_da_empresa_do_escopo()
    {
        await using var db = await PrepararAsync();
        await SemearAsync(db, A);
        await SemearAsync(db, B);

        foreach (var empresa in new[] { A, B })
        {
            var contexto = new ReportExecutionContext();
            using var escopo = contexto.Begin(empresa.Id, Guid.NewGuid(), ReportContexto.Tenant);
            var builder = new TenantScopedQueryBuilder(db, contexto);

            (await builder.Query<Venda>().Select(v => v.EmpresaId).ToListAsync())
                .Should().Equal([empresa.Id]);
            (await builder.Query<ItemEstoque>().Select(i => i.EmpresaId).ToListAsync())
                .Should().Equal([empresa.Id]);
            (await builder.Query<NfeDocumento>().Select(n => n.EmpresaId).ToListAsync())
                .Should().Equal([empresa.Id, empresa.Id]);
        }
    }

    [SkippableTheory]
    [InlineData("vendas.por-periodo")]
    [InlineData("estoque.posicao-atual")]
    [InlineData("nfce.cancelamentos-inutilizacoes")]
    [InlineData("nfce.livro-saidas")]
    [InlineData("nfce.map-mensal")]
    [InlineData("nfce.totalizadores")]
    [InlineData("nfce.xml-bulk-download")]
    public async Task Relatorio_roda_e_traz_so_a_empresa_do_escopo(string relatorio)
    {
        await using var db = await PrepararAsync();
        await SemearAsync(db, A);
        await SemearAsync(db, B);

        var contexto = new ReportExecutionContext();
        using var escopo = contexto.Begin(A.Id, Guid.NewGuid(), ReportContexto.Tenant);
        var builder = new TenantScopedQueryBuilder(db, contexto);
        var de = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
        var ate = de.AddDays(4);

        switch (relatorio)
        {
            case "vendas.por-periodo":
            {
                await using var leitura = ContextoDoWorker(contexto);
                var venda = (await LerAsync(new VendasPorPeriodoHandler(leitura, new TenantScopedQueryBuilder(leitura, contexto), contexto)
                        .StreamAsync(new(de, ate), default)))
                    .Should().ContainSingle().Subject;
                venda.NumeroNotaFiscal.Should().Be("NF-A");
                venda.LojaNome.Should().Be("Loja A");
                venda.VendedorNome.Should().Be("Vendedor A", "vínculo inativo continua valendo, como na escrita");
                break;
            }
            case "estoque.posicao-atual":
                var posicao = (await LerAsync(new EstoquePosicaoAtualHandler(db, builder)
                    .StreamAsync(new EstoquePosicaoAtualParams(), default))).Should().ContainSingle().Subject;
                posicao.Sku.Should().Be("VAR-A");
                posicao.Nome.Should().Contain("Produto A").And.Contain("Variacao A");
                posicao.Categoria.Should().Be("Categoria A");
                posicao.LojaNome.Should().Be("Loja A");
                break;
            case "nfce.cancelamentos-inutilizacoes":
                (await LerAsync(new CancelamentosInutilizacoesHandler(db, builder).StreamAsync(new(de, ate), default)))
                    .Should().ContainSingle().Which.Numero.Should().Be(A.Numero + 1);
                break;
            case "nfce.livro-saidas":
                (await LerAsync(new LivroSaidasHandler(db, builder).StreamAsync(new(de, ate), default)))
                    .Select(l => l.Numero).Should().BeEquivalentTo([A.Numero, A.Numero + 1]);
                break;
            case "nfce.map-mensal":
                var mapa = await LerAsync(new MapMensalHandler(db, builder).StreamAsync(new(de, ate), default));
                mapa.Sum(l => l.TotalAutorizadas).Should().Be(A.Valor);
                mapa.Sum(l => l.TotalCanceladas).Should().Be(A.Valor);
                break;
            case "nfce.totalizadores":
                (await LerAsync(new TotalizadoresFiscaisHandler(db, builder).StreamAsync(new(de, ate), default)))
                    .Should().ContainSingle().Which.Cfop.Should().Be(A.Cfop);
                break;
            case "nfce.xml-bulk-download":
                (await LerAsync(new XmlBulkDownloadHandler(builder).StreamAsync(new(de, ate), default)))
                    .Should().ContainSingle().Which.Numero.Should().Be(A.Numero);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(relatorio), relatorio, "Relatório sem caso de teste.");
        }
    }

    [SkippableTheory]
    [InlineData(false, new[] { 10 })]
    [InlineData(true, new[] { 0, 10 })]
    public async Task Posicao_de_estoque_filtra_o_zerado_e_so_traz_a_empresa_do_escopo(bool incluirSemEstoque, int[] esperadas)
    {
        await using var db = await PrepararAsync();
        foreach (var empresa in new[] { A, B })
        {
            var semente = await SemearAsync(db, empresa);
            db.ItensEstoque.Add(Item(empresa.Id, semente.Produto.Id, null, semente.Loja.Id, quantidade: 0));
        }
        await db.SaveChangesAsync();

        var contexto = new ReportExecutionContext();
        using var escopo = contexto.Begin(A.Id, Guid.NewGuid(), ReportContexto.Tenant);
        var handler = new EstoquePosicaoAtualHandler(db, new TenantScopedQueryBuilder(db, contexto));

        var linhas = await LerAsync(handler.StreamAsync(new(IncluirSemEstoque: incluirSemEstoque), default));

        linhas.Select(l => (int)l.QtdAtual).Should().BeEquivalentTo(esperadas);
        linhas.Should().OnlyContain(l => l.LojaNome == "Loja A" && l.Categoria == "Categoria A");
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Posicao_de_estoque_nao_traz_cadastro_de_outra_empresa(bool incluirSemEstoque)
    {
        await using var db = await PrepararAsync();
        var daOutra = await SemearAsync(db, B);
        var daCasa = await SemearAsync(db, A);
        // Itens de A com referências de B: só o filtro das subconsultas separa.
        var deBComCategoriaDeA = NovoProduto(B.Id, daCasa.Categoria.Id, "Produto B cruzado", "SKU-BX");
        var deAComCategoriaDeB = NovoProduto(A.Id, daOutra.Categoria.Id, "Produto A cruzado", "SKU-AX");
        db.Produtos.AddRange(deBComCategoriaDeA, deAComCategoriaDeB);
        db.ItensEstoque.AddRange(
            Item(A.Id, daOutra.Produto.Id, null, daOutra.Loja.Id),
            Item(A.Id, daCasa.Produto.Id, daOutra.Variacao.Id, daCasa.Loja.Id),
            Item(A.Id, deBComCategoriaDeA.Id, null, daCasa.Loja.Id),
            Item(A.Id, deAComCategoriaDeB.Id, null, daCasa.Loja.Id));
        await db.SaveChangesAsync();

        var contexto = new ReportExecutionContext();
        using var escopo = contexto.Begin(A.Id, Guid.NewGuid(), ReportContexto.Tenant);
        var handler = new EstoquePosicaoAtualHandler(db, new TenantScopedQueryBuilder(db, contexto));

        var linhas = await LerAsync(handler.StreamAsync(new(IncluirSemEstoque: incluirSemEstoque), default));

        linhas.Select(l => (l.Sku, l.Nome, l.Categoria, l.LojaNome)).Should().BeEquivalentTo(new (string, string, string, string?)[]
        {
            ("VAR-A", "Produto A — Variacao A", "Categoria A", "Loja A"),
            ("-", "-", "Sem categoria", null),
            ("SKU-A", "Produto A", "Categoria A", "Loja A"),
            ("-", "-", "Sem categoria", "Loja A"),
            ("SKU-AX", "Produto A cruzado", "Sem categoria", "Loja A"),
        });
        (await LerAsync(handler.StreamAsync(new(CategoriaId: daOutra.Categoria.Id, IncluirSemEstoque: incluirSemEstoque), default)))
            .Select(l => l.Sku).Should().Equal(["SKU-AX"], "só o produto de A aponta para essa categoria; o produto de B não entra");
    }

    [SkippableFact]
    public async Task Vendas_nao_trazem_loja_nem_vendedor_de_outra_empresa()
    {
        await using var db = await PrepararAsync();
        var daOutra = await SemearAsync(db, B);
        var daCasa = await SemearAsync(db, A);
        daCasa.Venda.LojaId = daOutra.Loja.Id;
        daCasa.Venda.VendedorId = daOutra.Venda.VendedorId;
        await db.SaveChangesAsync();

        var contexto = new ReportExecutionContext();
        using var escopo = contexto.Begin(A.Id, Guid.NewGuid(), ReportContexto.Tenant);
        await using var leitura = ContextoDoWorker(contexto);
        var handler = new VendasPorPeriodoHandler(leitura, new TenantScopedQueryBuilder(leitura, contexto), contexto);
        var de = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);

        var linha = (await LerAsync(handler.StreamAsync(new(de, de.AddDays(4)), default)))
            .Should().ContainSingle().Subject;

        linha.NumeroNotaFiscal.Should().Be("NF-A");
        linha.LojaNome.Should().BeNull();
        linha.VendedorNome.Should().BeNull();
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Builder_recusa_escopo_sem_empresa(string? empresa)
    {
        await using var db = await PrepararAsync();
        var contexto = new ReportExecutionContext();
        using var escopo = contexto.Begin(empresa is null ? null : Guid.Parse(empresa), Guid.NewGuid(), ReportContexto.Tenant);
        var builder = new TenantScopedQueryBuilder(db, contexto);

        // Venda tem EmpresaId Guid; AuditLog tem Guid? e viraria "EmpresaId IS NULL".
        FluentActions.Invoking(() => builder.Query<Venda>())
            .Should().Throw<InvalidOperationException>().WithMessage("*sem empresa*");
        FluentActions.Invoking(() => builder.Query<AuditLog>())
            .Should().Throw<InvalidOperationException>().WithMessage("*sem empresa*");
    }

    // Como o worker monta: o filtro global lê a empresa do escopo da execução e a regra única do faturamento depende dele.
    private EasyStockDbContext ContextoDoWorker(IReportExecutionScope escopo) =>
        new(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options,
            new WorkerCurrentUserAccessor(null, escopo));

    private async Task<EasyStockDbContext> PrepararAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        await fixture.ResetDatabaseAsync();
        var db = fixture.CreateDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica"); // empresas e pedidos fictícios
        return db;
    }

    private static async Task<Semente> SemearAsync(EasyStockDbContext db, Empresa empresa)
    {
        var agora = DateTime.UtcNow;
        var sigla = empresa.Sigla;
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresa.Id, Nome = $"Categoria {sigla}", CriadoEm = agora, AlteradoEm = agora };
        var produto = NovoProduto(empresa.Id, categoria.Id, $"Produto {sigla}", $"SKU-{sigla}");
        var variacao = new ProdutoVariacao
        {
            Id = Guid.NewGuid(), EmpresaId = empresa.Id, ProdutoId = produto.Id, Nome = $"Variacao {sigla}",
            Sku = CodigoSku.From($"VAR-{sigla}"), Ativa = true, CriadoEm = agora, AlteradoEm = agora,
        };
        var loja = Loja.Criar(empresa.Id, $"Loja {sigla}");
        var vendedor = Usuario.Criar($"Vendedor {sigla}", $"vendedor.{sigla.ToLowerInvariant()}@exemplo.test", "hash-ficticio");
        db.AddRange(categoria, produto, variacao, loja, vendedor);
        db.UsuariosEmpresas.Add(new UsuarioEmpresa
        {
            Id = Guid.NewGuid(), UsuarioId = vendedor.Id, EmpresaId = empresa.Id, Ativo = false, CriadoEm = agora,
        });
        db.ItensEstoque.Add(Item(empresa.Id, produto.Id, variacao.Id, loja.Id));
        var venda = new Venda
        {
            LojaId = loja.Id, VendedorId = vendedor.Id,
            Id = Guid.NewGuid(), EmpresaId = empresa.Id, Canal = CanalVenda.LojaPropria,
            Natureza = NaturezaMovimentacaoEstoque.Venda, DataVenda = agora, NumeroNotaFiscal = $"NF-{sigla}",
            ValorTotal = Dinheiro.FromDecimal(empresa.Valor), CriadoEm = agora,
        };
        db.Vendas.Add(venda);

        var autorizada = Nota(empresa, empresa.Numero);
        var cancelada = Nota(empresa, empresa.Numero + 1);
        cancelada.Cancelar("motivo ficticio");
        db.NfeDocumentos.AddRange(autorizada, cancelada);

        await db.SaveChangesAsync();
        return new Semente(categoria, produto, variacao, loja, venda);
    }

    private static Produto NovoProduto(Guid empresaId, Guid categoriaId, string nome, string sku) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoriaId, Nome = nome,
        Tipo = TipoProduto.Fisico, SkuBase = CodigoSku.From(sku), Status = StatusProduto.Ativo,
        CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow,
    };

    private static ItemEstoque Item(Guid empresaId, Guid produtoId, Guid? variacaoId, Guid lojaId, int quantidade = 10)
    {
        var agora = DateTime.UtcNow;
        return new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produtoId, ProdutoVariacaoId = variacaoId,
            LojaId = lojaId, QuantidadeAtual = Quantidade.From(quantidade), QuantidadeInicial = Quantidade.From(10),
            CustoUnitario = Dinheiro.FromDecimal(5m), EntradaEm = agora, Status = StatusItemEstoque.Ok,
            CriadoEm = agora, AlteradoEm = agora,
        };
    }

    private static NfeDocumento Nota(Empresa empresa, long numero)
    {
        var nota = NfeDocumento.Criar(empresa.Id, Guid.NewGuid(), 1, numero,
            new DadosEmissor($"Emitente {empresa.Sigla}"), null, Dinheiro.FromDecimal(empresa.Valor));
        nota.AdicionarItem($"Item {empresa.Sigla}", 1m, Dinheiro.FromDecimal(empresa.Valor), "UN", cfop: empresa.Cfop);
        nota.MarcarEnviada();
        nota.MarcarAutorizada(numero.ToString("D44"), $"prot-{numero}", $"xml/{numero}.xml");
        return nota;
    }

    private static async Task<List<T>> LerAsync<T>(IAsyncEnumerable<T> linhas)
    {
        var lidas = new List<T>();
        await foreach (var linha in linhas)
            lidas.Add(linha);
        return lidas;
    }
}
