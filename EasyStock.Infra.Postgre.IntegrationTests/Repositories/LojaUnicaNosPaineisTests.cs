using EasyStock.Application.Ports.Output;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3830: os painéis seguem a regra da loja única do faturamento. Com uma loja ativa, o lote e o pedido sem loja contam nela; com
/// duas, não contam em nenhuma; sem filtro de loja, tudo conta.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class LojaUnicaNosPaineisTests(PostgreSqlDatabaseFixture fixture)
{
    private sealed record Semente(Guid EmpresaId, Guid LojaA, Guid LojaB, Guid ProdutoSemLoja, Guid ProdutoDaLoja,
        Guid PendenteSemLoja, Guid PendenteDaLoja, DateTime MovimentoSemLoja, DateTime MovimentoDaLoja);

    private EasyStockDbContext ContextoSemFiltroDeEmpresa()
    {
        var admin = Substitute.For<ICurrentUserAccessor>();
        admin.IsAuthenticated.Returns(true);
        admin.Nivel.Returns(NivelAcesso.SuperAdmin);
        return new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options, admin);
    }

    private static AnalyticsRepository CriarRepo(EasyStockDbContext db) => new(db, new CaixaSaldoCalculator(new CaixaRepository(db)));

    /// <summary>Um lote e dois pedidos sem loja, o mesmo na loja A, com quantidades diferentes para saber quem entrou.</summary>
    private static async Task<Semente> SemearAsync(EasyStockDbContext db, bool? outraLojaAtiva)
    {
        var agora = DateTime.UtcNow;
        var empresaId = Guid.NewGuid();
        var (lojaA, lojaB) = (Guid.NewGuid(), Guid.NewGuid());
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Loja única", Documento = empresaId.ToString("N")[..14] });
        db.Lojas.Add(new Loja { Id = lojaA, EmpresaId = empresaId, Nome = "Loja A", Ativa = true });
        if (outraLojaAtiva is { } ativa) db.Lojas.Add(new Loja { Id = lojaB, EmpresaId = empresaId, Nome = "Loja B", Ativa = ativa });
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Categoria", CriadoEm = agora, AlteradoEm = agora };
        db.Categorias.Add(categoria);

        Guid Produto(string nome)
        {
            var p = new Produto
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoria.Id, Nome = nome,
                Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora
            };
            db.Produtos.Add(p);
            return p.Id;
        }

        ItemEstoque Lote(Guid produtoId, Guid? lojaId, int quantidade, decimal custo, StatusItemEstoque status, int paradoDias = 0,
            int minima = 1, DateTime? validade = null) // minima 0 vira o padrao do banco no insert
        {
            var i = new ItemEstoque
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produtoId, LojaId = lojaId,
                QuantidadeInicial = Quantidade.From(quantidade), QuantidadeAtual = Quantidade.From(quantidade), QuantidadeMinima = minima,
                CustoUnitario = Dinheiro.FromDecimal(custo), PrecoVendaSugerido = Dinheiro.FromDecimal(custo * 2), Status = status,
                ValidadeEm = validade is { } v ? Validade.From(v) : null,
                EntradaEm = agora.AddDays(-paradoDias), UltimaMovimentacaoEm = agora.AddDays(-paradoDias), CriadoEm = agora, AlteradoEm = agora
            };
            db.ItensEstoque.Add(i);
            return i;
        }

        void Movimento(ItemEstoque lote, TipoMovimentacaoEstoque tipo, int quantidade, decimal valor, DateTime em) =>
            db.MovimentacoesEstoque.Add(new MovimentacaoEstoque
            {
                Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = lote.ProdutoId, ItemEstoqueId = lote.Id, Tipo = tipo,
                Natureza = NaturezaMovimentacaoEstoque.Venda, Quantidade = Quantidade.From(quantidade),
                ValorTotal = Dinheiro.FromDecimal(valor), DataMovimentacao = em, CriadoEm = em
            });

        Guid Pedido(Guid? lojaId, string status, decimal total)
        {
            var cliente = Cliente.Criar(empresaId, "Cliente fictício");
            db.Clientes.Add(cliente);
            var p = Domain.Entities.Pedido.Criar(empresaId);
            (p.Status, p.Total, p.LojaId, p.ClienteId) = (status, Dinheiro.FromDecimal(total), lojaId, cliente.Id);
            db.Pedidos.Add(p);
            return p.Id;
        }

        var (produtoSemLoja, produtoDaLoja) = (Produto("Sem loja"), Produto("Da loja"));
        var semLoja = Lote(produtoSemLoja, null, 1, 10m, StatusItemEstoque.Critical, paradoDias: 100, minima: 5, validade: agora.AddDays(3));
        Lote(produtoSemLoja, null, 1, 10m, StatusItemEstoque.Vencido);
        var daLoja = Lote(produtoDaLoja, lojaA, 100, 1m, StatusItemEstoque.Ok);

        var (movimentoSemLoja, movimentoDaLoja) = (agora.AddMinutes(-1), agora.AddMinutes(-120));
        Movimento(semLoja, TipoMovimentacaoEstoque.Saida, 30, 300m, movimentoSemLoja);
        Movimento(semLoja, TipoMovimentacaoEstoque.Entrada, 4, 7m, movimentoSemLoja);
        Movimento(daLoja, TipoMovimentacaoEstoque.Saida, 60, 60m, movimentoDaLoja);
        Movimento(daLoja, TipoMovimentacaoEstoque.Entrada, 8, 5m, movimentoDaLoja);

        var pendenteSemLoja = Pedido(null, "pronto", 10m);
        var pendenteDaLoja = Pedido(lojaA, "pronto", 5m);
        Pedido(null, "entregue", 0m); // entregue sem venda
        Pedido(lojaA, "entregue", 0m);

        SemearOutraEmpresa(db, agora);

        await db.SaveChangesAsync();
        return new Semente(empresaId, lojaA, lojaB, produtoSemLoja, produtoDaLoja, pendenteSemLoja, pendenteDaLoja,
            movimentoSemLoja, movimentoDaLoja);
    }

    /// <summary>Outra empresa com loja ativa e lote sem loja: não entra nas listas nem vira a segunda loja da primeira.</summary>
    private static void SemearOutraEmpresa(EasyStockDbContext db, DateTime agora)
    {
        var empresaId = Guid.NewGuid();
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Outra empresa", Documento = empresaId.ToString("N")[..14] });
        db.Lojas.Add(new Loja { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Loja C", Ativa = true });
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Categoria", CriadoEm = agora, AlteradoEm = agora };
        db.Categorias.Add(categoria);
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoria.Id, Nome = "Alheio",
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora
        };
        db.Produtos.Add(produto);
        db.ItensEstoque.Add(new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produto.Id,
            QuantidadeInicial = Quantidade.From(1), QuantidadeAtual = Quantidade.From(1), QuantidadeMinima = 1,
            CustoUnitario = Dinheiro.FromDecimal(1m), PrecoVendaSugerido = Dinheiro.FromDecimal(2m), Status = StatusItemEstoque.Ok,
            ValidadeEm = Validade.From(agora.AddDays(3)),
            EntradaEm = agora.AddDays(-100), UltimaMovimentacaoEm = agora.AddDays(-100), CriadoEm = agora, AlteradoEm = agora
        });
    }

    /// <summary>As consultas com filtro de loja opcional, conferidas contra quem deveria entrar.</summary>
    private static async Task ConferirPaineisAsync(AnalyticsRepository repo, Semente s, Guid? lojaId, bool semLoja, bool daLoja)
    {
        var (de, ate) = (DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(1));
        decimal Soma(decimal doSemLoja, decimal daLojaA) => (semLoja ? doSemLoja : 0m) + (daLoja ? daLojaA : 0m);
        Guid[] Quem(Guid doSemLoja, Guid daLojaA) => [.. semLoja ? [doSemLoja] : Array.Empty<Guid>(), .. daLoja ? [daLojaA] : Array.Empty<Guid>()];
        var porque = $"loja {(lojaId is null ? "todas" : lojaId == s.LojaA ? "A" : "B")}";

        var resumo = await repo.GetDashboardResumoAsync(s.EmpresaId, 30, lojaId);
        resumo.TotalSkus.Should().Be((int)Soma(1, 1), porque);
        resumo.QuantidadeTotalEmEstoque.Should().Be(Soma(1, 100), porque);
        resumo.AlertasEstoqueBaixo.Should().Be((int)Soma(1, 0), porque);
        resumo.AlertasVencimento.Should().Be((int)Soma(1, 0), porque);
        resumo.AlertasItensParados.Should().Be((int)Soma(1, 0), porque);
        resumo.AlertasVencidos.Should().Be((int)Soma(1, 0), porque);
        resumo.MediaVendasDiaria.Should().Be(Soma(30, 60) / 30m, porque);

        // Só o lote sem loja está a vencer e parado: as listas da tela acompanham os cards.
        Guid[] nasListas = semLoja ? [s.ProdutoSemLoja] : [];
        var (aVencer, totalAVencer) = await repo.GetAlertasValidadeAsync(s.EmpresaId, lojaId: lojaId);
        aVencer.Select(i => i.ProdutoId).Should().Equal(nasListas, porque);
        totalAVencer.Should().Be(nasListas.Length, porque);
        var (parados, totalParados) = await repo.GetItensParadosDetalhadosAsync(s.EmpresaId, lojaId: lojaId);
        parados.Select(i => i.ProdutoId).Should().Equal(nasListas, porque);
        totalParados.Should().Be(nasListas.Length, porque);

        (await repo.GetPedidosPendentesAsync(s.EmpresaId, 30, lojaId)).Select(p => p.Id)
            .Should().BeEquivalentTo(Quem(s.PendenteSemLoja, s.PendenteDaLoja), porque);
        (await repo.GetEntreguesSemVendaCountAsync(s.EmpresaId, 30, lojaId)).Should().Be((int)Soma(1, 1), porque);
        (await repo.GetClientesAtivosCountAsync(s.EmpresaId, 30, lojaId)).Should().Be((int)Soma(2, 2), porque);
        (await repo.GetTopProdutosAsync(s.EmpresaId, de, ate, 5, lojaId)).Select(p => p.ProdutoId)
            .Should().BeEquivalentTo(Quem(s.ProdutoSemLoja, s.ProdutoDaLoja), porque);

        var semanas = await repo.GetEntradasSaidasSemanalAsync(s.EmpresaId, de, ate, lojaId);
        semanas.Sum(x => x.Saidas).Should().Be(Soma(300, 60), porque);
        semanas.Sum(x => x.Entradas).Should().Be(Soma(7, 5), porque);

        var movimentacoes = await repo.GetMovimentacoesResumoAsync(s.EmpresaId, de, ate, TipoMovimentacaoEstoque.Saida, lojaId);
        movimentacoes.Sum(m => m.QuantidadeTotal).Should().Be(Soma(30, 60), porque);
    }

    /// <summary>Inteligência de lojas: lista (comparação), detalhe e giro, que sempre pedem uma loja.</summary>
    private static async Task ConferirInteligenciaAsync(AnalyticsRepository repo, Semente s, Guid lojaId, bool semLoja, bool daLoja)
    {
        decimal Soma(decimal doSemLoja, decimal daLojaA) => (semLoja ? doSemLoja : 0m) + (daLoja ? daLojaA : 0m);
        var porque = $"inteligência da loja {(lojaId == s.LojaA ? "A" : "B")}";

        // A comparacao conta o lote vencido (1 unidade sem loja) no estoque, como ja fazia.
        var comparacao = (await repo.GetComparacaoLojasAsync(s.EmpresaId)).Single(l => l.LojaId == lojaId);
        comparacao.QuantidadeEstoque.Should().Be(Soma(2, 100), porque);
        comparacao.MediaVendasDiaria.Should().Be(Math.Round(Soma(30, 60) / 30m, 2), porque);

        var resumo = await repo.GetResumoInteligenciaLojaAsync(s.EmpresaId, lojaId);
        resumo!.QuantidadeTotalEmEstoque.Should().Be(Soma(1, 100), porque);
        resumo.ItensAbaixoMinimo.Should().Be((int)Soma(1, 0), porque);
        DateTime? ultima = semLoja ? s.MovimentoSemLoja : daLoja ? s.MovimentoDaLoja : null;
        if (ultima is { } em)
            resumo.UltimaMovimentacao.Should().BeCloseTo(em, TimeSpan.FromMilliseconds(1), porque);
        else
            resumo.UltimaMovimentacao.Should().BeNull(porque);

        (await repo.GetTopProdutosPorLojaAsync(s.EmpresaId, lojaId)).Sum(p => p.QuantidadeVendida).Should().Be(Soma(30, 60), porque);
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Com_uma_loja_ativa_o_que_nao_tem_loja_conta_nela(bool? outraLojaAtiva)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = ContextoSemFiltroDeEmpresa();
        var s = await SemearAsync(db, outraLojaAtiva);
        var repo = CriarRepo(db);

        using var _ = new AssertionScope();
        await ConferirPaineisAsync(repo, s, s.LojaA, semLoja: true, daLoja: true);
        await ConferirInteligenciaAsync(repo, s, s.LojaA, semLoja: true, daLoja: true);
        await ConferirPaineisAsync(repo, s, lojaId: null, semLoja: true, daLoja: true);
    }

    [SkippableFact]
    public async Task Com_duas_lojas_ativas_o_que_nao_tem_loja_nao_entra_em_nenhuma()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        await using var db = ContextoSemFiltroDeEmpresa();
        var s = await SemearAsync(db, outraLojaAtiva: true);
        var repo = CriarRepo(db);

        using var _ = new AssertionScope();
        await ConferirPaineisAsync(repo, s, s.LojaA, semLoja: false, daLoja: true);
        await ConferirInteligenciaAsync(repo, s, s.LojaA, semLoja: false, daLoja: true);
        await ConferirPaineisAsync(repo, s, s.LojaB, semLoja: false, daLoja: false);
        await ConferirInteligenciaAsync(repo, s, s.LojaB, semLoja: false, daLoja: false);
        await ConferirPaineisAsync(repo, s, lojaId: null, semLoja: true, daLoja: true);
    }
}
