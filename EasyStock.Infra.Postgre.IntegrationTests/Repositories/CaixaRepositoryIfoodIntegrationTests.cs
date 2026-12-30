using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// F1.6 (#3862): o dinheiro do iFood é repassado à loja, nunca passa pela gaveta. O pagamento "ifood" fica fora do total e
/// da lista de entradas, a Venda do pedido o desconta (senão entrava cheia) e o estorno da saída não tira da gaveta o que
/// nunca entrou. O valor aparece só em "Pago no iFood", sem pedido cancelado.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class CaixaRepositoryIfoodIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime Agora = DateTime.UtcNow;
    private static readonly DateTime Ini = Agora.AddHours(-1);
    private static readonly DateTime Fim = Agora.AddHours(1);

    private async Task<(EasyStockDbContext Db, CaixaRepository Repo, Guid EmpresaId)> NovoCenarioAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var db = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Empresa iFood", Documento = empresaId.ToString("N")[..14], CriadoEm = Agora, AlteradoEm = Agora });
        await db.SaveChangesAsync();
        return (db, new CaixaRepository(db), empresaId);
    }

    private static Pedido NovoPedido(Guid empresaId, string status = "aguardando", Venda? venda = null, decimal? total = null) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, Status = status, VendaId = venda?.Id,
        // O pedido ligado a uma Venda vale o que a Venda vale, salvo com desconto ou frete (#3919).
        Total = total is { } t ? Dinheiro.FromDecimal(t) : venda?.ValorTotal ?? Dinheiro.Zero, CriadoEm = Agora, AlteradoEm = Agora
    };

    private static Venda NovaVenda(Guid empresaId, decimal valor, string? forma = null) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, Canal = CanalVenda.LojaPropria, Natureza = NaturezaMovimentacaoEstoque.Venda,
        DataVenda = Agora, ValorTotal = Dinheiro.FromDecimal(valor), FormaPagamentoPrincipal = forma, CriadoEm = Agora
    };

    private static PedidoPagamento Pagamento(Guid pedidoId, decimal valor, string metodo, DateTime? pagoEm = null) => new()
    {
        Id = Guid.NewGuid(), PedidoId = pedidoId, Metodo = metodo, Valor = valor, PagoEm = pagoEm ?? Agora,
        Referencia = metodo == "ifood" ? "ifood-" + Guid.NewGuid().ToString("N")[..8] : null
    };

    private static (Produto Produto, ItemEstoque Item) AdicionarEstoque(EasyStockDbContext db, Guid empresaId)
    {
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Cat", CriadoEm = Agora, AlteradoEm = Agora };
        var loja = new Loja { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Loja", Ativa = true, CriadoEm = Agora, AlteradoEm = Agora };
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoria.Id, Nome = "Prod", Tipo = TipoProduto.Fisico,
            SkuBase = CodigoSku.From("SKU" + Guid.NewGuid().ToString("N")[..8]), Status = StatusProduto.Ativo, CriadoEm = Agora, AlteradoEm = Agora
        };
        var item = new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, ProdutoId = produto.Id, LojaId = loja.Id,
            QuantidadeAtual = Quantidade.From(10), QuantidadeInicial = Quantidade.From(10),
            CustoUnitario = Dinheiro.FromDecimal(5m), PrecoVendaSugerido = Dinheiro.FromDecimal(10m),
            EntradaEm = Agora, Status = StatusItemEstoque.Ok, CriadoEm = Agora, AlteradoEm = Agora
        };
        db.AddRange(categoria, loja);
        db.Produtos.Add(produto);
        db.ItensEstoque.Add(item);
        return (produto, item);
    }

    private static MovimentacaoEstoque SaidaEstornada(Guid empresaId, Guid vendaId, Produto produto, ItemEstoque item, decimal valor, DateTime estornadaEm) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, VendaId = vendaId, ItemEstoqueId = item.Id, ProdutoId = produto.Id,
        Tipo = TipoMovimentacaoEstoque.Saida, Natureza = NaturezaMovimentacaoEstoque.Venda, Quantidade = Quantidade.From(1),
        ValorUnitario = Dinheiro.FromDecimal(valor), ValorTotal = Dinheiro.FromDecimal(valor), DataMovimentacao = Agora,
        EstornadaEm = estornadaEm, CriadoEm = Agora
    };

    [SkippableFact]
    public async Task Pagamento_ifood_nao_soma_na_gaveta()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var online = NovoPedido(empresaId);
        var balcao = NovoPedido(empresaId);
        var cancelado = NovoPedido(empresaId, StatusPedidoMapper.Cancelado);
        db.Pedidos.AddRange(online, balcao, cancelado);
        db.Set<PedidoPagamento>().AddRange(Pagamento(online.Id, 50m, "ifood"), Pagamento(balcao.Id, 10m, "dinheiro"),
            Pagamento(cancelado.Id, 30m, "ifood"));
        await db.SaveChangesAsync();

        (await repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(10m);
        (await repo.GetPagamentosPedidosListaNoIntervaloAsync(empresaId, Ini, Fim)).Should().ContainSingle()
            .Which.Metodo.Should().Be("dinheiro");
        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(50m, "o pedido cancelado sai da linha do iFood");
        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Fim, Fim.AddHours(2))).Should().Be(0m, "fora da janela");
    }

    [SkippableFact]
    public async Task Pedido_entregue_com_VendaId_nao_soma_ifood_duas_vezes_mesmo_com_a_venda_sem_forma()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var venda = NovaVenda(empresaId, 50m, forma: null);
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda);
        db.Pedidos.Add(pedido);
        db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, 50m, "ifood"));
        await db.SaveChangesAsync();

        var vendas = await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim);
        var pagamentos = await repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, Ini, Fim);

        (vendas + pagamentos).Should().Be(0m, "o dinheiro do iFood não entra na gaveta por nenhuma das duas vias");
        (await repo.GetVendasNoIntervaloAsync(empresaId, Ini, Fim)).Should().BeEmpty();
        (await repo.GetPagamentosPedidosListaNoIntervaloAsync(empresaId, Ini, Fim)).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Dinheiro_na_entrega_soma_uma_vez_quando_o_ifood_pagou_o_resto()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var venda = NovaVenda(empresaId, 80m, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda);
        db.Pedidos.Add(pedido);
        db.Set<PedidoPagamento>().AddRange(Pagamento(pedido.Id, 50m, "ifood"), Pagamento(pedido.Id, 30m, "dinheiro"));
        await db.SaveChangesAsync();

        var vendas = await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim);
        var pagamentos = await repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, Ini, Fim);

        (vendas + pagamentos).Should().Be(30m, "só o dinheiro cobrado na entrega entra, uma vez");
    }

    [SkippableFact]
    public async Task Estorno_da_saida_nao_tira_da_gaveta_o_que_o_ifood_pagou()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var venda = NovaVenda(empresaId, 80m, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda);
        db.Pedidos.Add(pedido);
        db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, 50m, "ifood"));
        db.MovimentacoesEstoque.Add(SaidaEstornada(empresaId, venda.Id, produto, item, 80m, Agora));
        await db.SaveChangesAsync();

        var vendas = await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim);
        var estornos = await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim);

        vendas.Should().Be(0m, "a venda entra com 30 (80 menos o iFood) e o estorno só abate esses 30");
        estornos.Sum(e => e.Valor).Should().Be(30m);
    }

    [SkippableFact]
    public async Task Lista_e_soma_por_venda_batem_quando_o_ifood_pagou_parte_do_pedido()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var venda = NovaVenda(empresaId, 80m, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda);
        db.Pedidos.Add(pedido);
        db.Set<PedidoPagamento>().AddRange(Pagamento(pedido.Id, 50m, "ifood"), Pagamento(pedido.Id, 30m, "dinheiro"));
        await db.SaveChangesAsync();

        var total = await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim)
            + await repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, Ini, Fim);
        var linhas = (await repo.GetVendasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(v => v.ValorTotal!.Valor)
            + (await repo.GetPagamentosPedidosListaNoIntervaloAsync(empresaId, Ini, Fim)).Sum(p => p.Valor);

        total.Should().Be(30m);
        linhas.Should().Be(total, "a soma das linhas exibidas casa com o total");
        (await repo.GetVendasNoIntervaloAsync(empresaId, Ini, Fim)).Should().ContainSingle()
            .Which.ValorTotal!.Valor.Should().Be(30m, "a Venda entra sem o que o iFood pagou");
    }

    [SkippableFact]
    // Guarda do filtro compartilhado, não contrato do iFood: ele não tem cobrança no Mercado Pago nem devolução manual (409).
    // Prova só que o pago no iFood herda de PagamentosQueContam o filtro da cobrança estornada e o do pedido cancelado.
    public async Task Pedido_cancelado_e_pagamento_com_cobranca_estornada_ficam_fora_do_pago_no_ifood()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var ativo = NovoPedido(empresaId);
        var cancelado = NovoPedido(empresaId, StatusPedidoMapper.Cancelado);
        var estornado = NovoPedido(empresaId);
        db.Pedidos.AddRange(ativo, cancelado, estornado);
        var pgAtivo = Pagamento(ativo.Id, 40m, "ifood");
        var pgCancelado = Pagamento(cancelado.Id, 30m, "ifood");
        var pgEstornado = Pagamento(estornado.Id, 25m, "ifood");
        db.Set<PedidoPagamento>().AddRange(pgAtivo, pgCancelado, pgEstornado);
        var cobranca = CobrancaPedido.CriarOnline(empresaId, estornado.Id, 25m, "pref-" + estornado.Id, "https://ifood.test/link", Agora.AddHours(1), 1, Agora);
        cobranca.MarcarPaga(pgEstornado.Referencia!, 25m, "ifood", Agora);
        cobranca.MarcarEstornada("estorno pelo iFood", Agora);
        db.CobrancasPedido.Add(cobranca);
        await db.SaveChangesAsync();

        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(40m);
    }

    [SkippableFact]
    public async Task Pix_do_site_e_dinheiro_continuam_entrando_na_gaveta_e_na_lista()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var pix = NovoPedido(empresaId);
        var dinheiro = NovoPedido(empresaId);
        db.Pedidos.AddRange(pix, dinheiro);
        var pagamentoPix = Pagamento(pix.Id, 20m, "pix");
        pagamentoPix.Referencia = "mp-" + Guid.NewGuid().ToString("N")[..8];
        db.Set<PedidoPagamento>().AddRange(pagamentoPix, Pagamento(dinheiro.Id, 10m, "dinheiro"));
        await db.SaveChangesAsync();

        (await repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(30m);
        (await repo.GetPagamentosPedidosListaNoIntervaloAsync(empresaId, Ini, Fim)).Select(p => p.Metodo)
            .Should().BeEquivalentTo("pix", "dinheiro");
        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(0m);
    }

    [SkippableFact]
    public async Task Estorno_manual_de_pagamento_ifood_e_recusado_e_nao_tira_da_gaveta()
    {
        var (db, _, empresaId) = await NovoCenarioAsync();
        await using var _db = db;
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Cancelado);
        var pagamento = Pagamento(pedido.Id, 50m, "ifood");
        db.Pedidos.Add(pedido);
        db.Set<PedidoPagamento>().Add(pagamento);
        await db.SaveChangesAsync();
        var pedidos = new PedidoRepository(db);
        var cobrancas = new CobrancaPedidoRepository(db);

        var consulta = await new ConsultarEstornosManuaisUseCase(pedidos, cobrancas, SaldoDeTeste.Real(db)).ExecuteAsync(empresaId, pedido.Id);
        var pedidoCompleto = await pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id);
        pedidoCompleto!.Pagamentos.Should().ContainSingle("o pagamento do iFood está no pedido");
        consulta.Pagamentos.Should().ContainSingle().Which.Should().Match<PagamentoParaDevolucao>(p => !p.Manual && p.Disponivel == 0m);
        consulta.ADevolver.Should().Be(0m, "quem devolve é o iFood");

        var registrar = () => new RegistrarEstornoManualUseCase(pedidos, cobrancas, new CaixaRepository(db), db, TimeProvider.System, SaldoDeTeste.Real(db))
            .ExecuteAsync(new RegistrarEstornoManualInput(empresaId, pedido.Id, Guid.NewGuid(), pagamento.Id, 50m, "dinheiro",
                "Desistência", null, true, Guid.NewGuid(), "Dona teste", NivelAcesso.Admin));
        (await registrar.Should().ThrowAsync<CobrancaPedidoConflitoException>()).Which.Codigo.Should().Be("estorno_ifood");
        (await db.MovimentosCaixa.CountAsync(m => m.EmpresaId == empresaId)).Should().Be(0, "nada saiu da gaveta");
    }

    [SkippableFact]
    public async Task Estorno_de_venda_sem_ifood_abate_o_valor_inteiro_como_antes_mesmo_com_sinal_pix_de_outro_dia()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var venda = NovaVenda(empresaId, 100m, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda);
        db.Pedidos.Add(pedido);
        var sinal = Pagamento(pedido.Id, 30m, "pix", Agora.AddDays(-1));
        sinal.Referencia = "mp-" + Guid.NewGuid().ToString("N")[..8];
        db.Set<PedidoPagamento>().Add(sinal);
        db.MovimentacoesEstoque.Add(SaidaEstornada(empresaId, venda.Id, produto, item, 100m, Agora));
        await db.SaveChangesAsync();

        (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(e => e.Valor)
            .Should().Be(100m, "sem iFood o abatimento é o do master, para não mexer em dia já fechado");
    }

    [SkippableFact]
    public async Task Estorno_de_venda_com_ifood_e_sinal_pix_de_outro_dia_abate_so_o_que_a_venda_pos_na_gaveta()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var venda = NovaVenda(empresaId, 100m, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda);
        db.Pedidos.Add(pedido);
        var sinal = Pagamento(pedido.Id, 30m, "pix", Agora.AddDays(-1));
        sinal.Referencia = "mp-" + Guid.NewGuid().ToString("N")[..8];
        db.Set<PedidoPagamento>().AddRange(Pagamento(pedido.Id, 40m, "ifood"), sinal);
        db.MovimentacoesEstoque.Add(SaidaEstornada(empresaId, venda.Id, produto, item, 100m, Agora));
        await db.SaveChangesAsync();

        (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(e => e.Valor)
            .Should().Be(30m, "a Venda pôs 100 - 40 (iFood) - 30 (sinal de outro dia) na gaveta; o estorno não tira mais que isso");
    }

    [SkippableFact]
    public async Task Estorno_de_venda_com_desconto_sem_ifood_abate_a_soma_das_saidas_como_antes()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var venda = NovaVenda(empresaId, 80m, forma: "dinheiro");
        db.Vendas.Add(venda);
        db.MovimentacoesEstoque.Add(SaidaEstornada(empresaId, venda.Id, produto, item, 100m, Agora));
        await db.SaveChangesAsync();

        (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(e => e.Valor).Should().Be(100m);
    }

    [SkippableFact]
    public async Task Estorno_em_dois_dias_nao_tira_da_gaveta_mais_que_a_venda_pos_depois_do_ifood()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var venda = NovaVenda(empresaId, 80m, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda);
        db.Pedidos.Add(pedido);
        db.Set<PedidoPagamento>().AddRange(Pagamento(pedido.Id, 50m, "ifood"), Pagamento(pedido.Id, 30m, "dinheiro"));
        db.MovimentacoesEstoque.AddRange(SaidaEstornada(empresaId, venda.Id, produto, item, 40m, Agora),
            SaidaEstornada(empresaId, venda.Id, produto, item, 40m, Fim.AddMinutes(30)));
        await db.SaveChangesAsync();

        (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(e => e.Valor).Should().Be(30m);
        (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Fim, Fim.AddHours(2))).Sum(e => e.Valor)
            .Should().Be(0m, "a gaveta só recebeu 30: o segundo dia não abate de novo");
    }

    [SkippableFact]
    public async Task Venda_cancelada_de_pedido_pago_em_parte_pelo_ifood_abate_so_o_que_entrou_na_gaveta()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var venda = NovaVenda(empresaId, 60m, forma: "dinheiro");
        venda.Cancelar(Agora);
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Cancelado, venda);
        db.Pedidos.Add(pedido);
        db.Set<PedidoPagamento>().AddRange(Pagamento(pedido.Id, 40m, "ifood"), Pagamento(pedido.Id, 20m, "dinheiro"));
        await db.SaveChangesAsync();

        var entrou = (await repo.GetVendasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(v => v.ValorTotal!.Valor)
            + (await repo.GetPagamentosPedidosListaNoIntervaloAsync(empresaId, Ini, Fim)).Sum(p => p.Valor);
        var estornos = await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim);
        var total = await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim)
            + await repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, Ini, Fim);

        entrou.Should().Be(20m, "só o dinheiro da entrega entrou na gaveta");
        estornos.Should().ContainSingle().Which.Valor.Should().Be(20m, "o cancelamento tira da gaveta só os 20 que entraram");
        total.Should().Be(0m, "20 que entraram menos 20 que saíram; o total e a soma das linhas batem");
        total.Should().Be(entrou - estornos.Sum(e => e.Valor));
        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(0m, "pedido cancelado sai do Pago no iFood");
    }

    [SkippableFact]
    public async Task Pago_no_ifood_respeita_a_loja()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var lojaA = new Loja { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "A", Ativa = true, CriadoEm = Agora, AlteradoEm = Agora };
        var lojaB = new Loja { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "B", Ativa = true, CriadoEm = Agora, AlteradoEm = Agora };
        db.AddRange(lojaA, lojaB);
        var pedidoA = NovoPedido(empresaId);
        pedidoA.LojaId = lojaA.Id;
        var pedidoB = NovoPedido(empresaId);
        pedidoB.LojaId = lojaB.Id;
        db.Pedidos.AddRange(pedidoA, pedidoB);
        db.Set<PedidoPagamento>().AddRange(Pagamento(pedidoA.Id, 40m, "ifood"), Pagamento(pedidoB.Id, 25m, "ifood"));
        await db.SaveChangesAsync();

        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Fim, lojaA.Id)).Should().Be(40m);
        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Fim, lojaB.Id)).Should().Be(25m);
        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(65m);
    }

    [SkippableFact]
    public async Task Pagamento_ifood_depois_do_fechamento_fica_fora_da_janela_do_dia_fechado()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var antes = NovoPedido(empresaId);
        var depois = NovoPedido(empresaId);
        db.Pedidos.AddRange(antes, depois);
        db.Set<PedidoPagamento>().AddRange(
            Pagamento(antes.Id, 20m, "ifood", Agora.AddMinutes(-10)),
            Pagamento(depois.Id, 30m, "ifood", Agora.AddMinutes(10)));
        await db.SaveChangesAsync();

        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Agora)).Should().Be(20m, "o pago depois do fechamento não entra no dia fechado");
        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(50m, "dia aberto segue a janela inteira");
    }

    // #3919: a Venda do pedido entregue soma só os pratos; a gaveta conta o total do pedido (pratos + frete - desconto).
    [SkippableTheory]
    [InlineData(60, 54, "pix", 54, 0)] // desconto 6, tudo em Pix: contava 6
    [InlineData(60, 54, "ifood", 54, 0)] // desconto 6, tudo no iFood: contava 6
    [InlineData(60, 68, "pix", 20, 48)] // frete 8, sinal em Pix: contava 40
    [InlineData(60, 62, null, 0, 62)] // frete 8 e desconto 6, tudo na forma da Venda: contava 60
    [InlineData(60, 0, null, 0, 0)] // desconto de 100%: contava 60
    public async Task Venda_de_pedido_com_desconto_ou_frete_conta_o_total_do_pedido_no_total_na_lista_e_no_cancelamento(
        decimal pratos, decimal totalDoPedido, string? metodoFora, decimal pagoFora, decimal naGaveta)
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var venda = NovaVenda(empresaId, pratos, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda, totalDoPedido);
        db.Pedidos.Add(pedido);
        if (metodoFora is not null) db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, pagoFora, metodoFora));
        await db.SaveChangesAsync();

        (await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(naGaveta);
        (await repo.GetVendasNoIntervaloAsync(empresaId, Ini, Fim)).Select(v => v.ValorTotal!.Valor)
            .Should().Equal(naGaveta == 0m ? [] : [naGaveta], "a linha leva o mesmo valor do total, e a de zero não aparece");

        venda.Cancelar(Agora);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(e => e.Valor)
            .Should().Be(naGaveta, "o cancelamento abate o que a Venda pôs na gaveta");
        (await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(0m);
    }

    // #3919: 3 x 30 no aparelho viram 2 x 30 antes da entrega. A Venda nasce com 60 e o Pedido do ERP segue com 90.
    [SkippableTheory]
    [InlineData(0, 60)]
    [InlineData(20, 40)] // sinal em Pix
    public async Task Venda_do_pedido_que_nasceu_no_aparelho_conta_o_ajustado_nele_e_nao_o_total_velho_do_pedido(decimal pagoFora, decimal naGaveta)
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var venda = NovaVenda(empresaId, 60m, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda, 90m);
        pedido.Origem = Pedido.OrigemDoAparelho;
        db.Pedidos.Add(pedido);
        if (pagoFora > 0m) db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, pagoFora, "pix"));
        await db.SaveChangesAsync();

        (await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(naGaveta);
        (await repo.GetVendasNoIntervaloAsync(empresaId, Ini, Fim)).Single().ValorTotal!.Valor.Should().Be(naGaveta);

        venda.Cancelar(Agora);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(e => e.Valor).Should().Be(naGaveta);
    }

    [SkippableTheory]
    [InlineData(72, 30)] // desconto 8: 72 - 42 do iFood; o teto era 38
    [InlineData(90, 48)] // frete 10: 90 - 42 do iFood; o teto era 38
    public async Task Estorno_da_saida_tem_como_teto_o_total_do_pedido_menos_o_ifood(decimal totalDoPedido, decimal teto)
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var venda = NovaVenda(empresaId, 80m, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda, totalDoPedido);
        db.Pedidos.Add(pedido);
        db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, 42m, "ifood"));
        db.MovimentacoesEstoque.Add(SaidaEstornada(empresaId, venda.Id, produto, item, 80m, Agora));
        await db.SaveChangesAsync();

        (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini, Fim)).Sum(e => e.Valor).Should().Be(teto);
        (await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(0m, "entrou e saiu o mesmo valor");
    }

    [SkippableFact]
    public async Task Venda_avulsa_e_venda_duplicada_do_mesmo_pedido_seguem_pelo_proprio_valor()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var doPedido = NovaVenda(empresaId, 60m, forma: "dinheiro");
        var avulsa = NovaVenda(empresaId, 35m, forma: "dinheiro");
        var duplicada = NovaVenda(empresaId, 61m, forma: "dinheiro");
        db.Vendas.AddRange(doPedido, avulsa, duplicada);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, doPedido, 54m);
        db.Pedidos.Add(pedido);
        // A duplicada: um segundo Order do aparelho aponta para o mesmo pedido, que segue ligado à primeira Venda.
        db.Add(new EasyStock.Domain.Entities.Mobile.Order
        {
            Id = "ord-" + Guid.NewGuid().ToString("N"), ClientSnapshotName = "Ana", Status = "entregue", EmpresaId = empresaId,
            ErpPedidoId = pedido.Id, ErpVendaId = duplicada.Id
        });
        await db.SaveChangesAsync();

        (await repo.GetVendasNoIntervaloAsync(empresaId, Ini, Fim)).ToDictionary(v => v.Id, v => v.ValorTotal!.Valor)
            .Should().BeEquivalentTo(new Dictionary<Guid, decimal> { [doPedido.Id] = 54m, [avulsa.Id] = 35m, [duplicada.Id] = 61m });
        (await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini, Fim)).Should().Be(150m);
    }

    // C2-8 (#3996): o teto do estorno de saída é o do instante do estorno (PagoEm <= EstornadaEm), não o de hoje.
    // O dia de cada cenário é Agora + n dias, com janela de uma hora para cada lado.
    private static DateTime Dia(int n, int minutos = 0) => Agora.AddDays(n).AddMinutes(minutos);

    private async Task<(decimal Lista, decimal Total)> MedirDiaAsync(CaixaRepository repo, Guid empresaId, int dia)
    {
        var lista = (await repo.GetVendasEstornadasNoIntervaloAsync(empresaId, Ini.AddDays(dia), Fim.AddDays(dia))).Sum(e => e.Valor);
        var total = await repo.GetTotalVendasNoIntervaloAsync(empresaId, Ini.AddDays(dia), Fim.AddDays(dia));
        return (lista, total);
    }

    private static (Venda Venda, Pedido Pedido) VendaEntregue(EasyStockDbContext db, Guid empresaId, decimal valor)
    {
        var venda = NovaVenda(empresaId, valor, forma: "dinheiro");
        db.Vendas.Add(venda);
        var pedido = NovoPedido(empresaId, StatusPedidoMapper.Entregue, venda);
        db.Pedidos.Add(pedido);
        return (venda, pedido);
    }

    [SkippableFact]
    public async Task Ifood_pago_depois_do_estorno_em_outro_dia_nao_muda_o_dia_do_estorno_e_lista_e_total_batem()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var (venda, pedido) = VendaEntregue(db, empresaId, 100m);
        db.MovimentacoesEstoque.Add(SaidaEstornada(empresaId, venda.Id, produto, item, 100m, Dia(1)));
        await db.SaveChangesAsync();

        var dia1Antes = await MedirDiaAsync(repo, empresaId, 1);
        db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, 40m, "ifood", Dia(2)));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var dia1 = await MedirDiaAsync(repo, empresaId, 1);
        var dia2 = await MedirDiaAsync(repo, empresaId, 2);
        dia1Antes.Lista.Should().Be(100m);
        dia1.Should().Be(dia1Antes, "o iFood chegou no dia 2: o estorno do dia 1 não pode mudar");
        dia1.Total.Should().Be(-dia1.Lista, "lista e total vêm da mesma base");
        dia2.Should().Be((0m, 0m), "nada foi estornado nem vendido no dia 2, e o iFood não passa pela gaveta");
        (await repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, Ini.AddDays(2), Fim.AddDays(2))).Should().Be(40m);
    }

    // Guarda de regressão, não prova a correção do C2-8: o limite só desce com o tempo (cada PagoEm a mais diminui o
    // ValorNoCaixa), então o acumulado capado já cobre o limite do dia 2 e somar o bruto daria o mesmo número.
    [SkippableFact]
    public async Task Estorno_capado_no_dia_1_nao_abate_de_novo_no_dia_2()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var (venda, pedido) = VendaEntregue(db, empresaId, 100m);
        db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, 20m, "ifood", Dia(0, -30)));
        db.MovimentacoesEstoque.AddRange(SaidaEstornada(empresaId, venda.Id, produto, item, 100m, Dia(1)),
            SaidaEstornada(empresaId, venda.Id, produto, item, 50m, Dia(2)));
        await db.SaveChangesAsync();

        (await MedirDiaAsync(repo, empresaId, 1)).Lista.Should().Be(80m, "o iFood já estava lá: teto 100 - 20");
        (await MedirDiaAsync(repo, empresaId, 2)).Lista.Should().Be(0m, "o dia 1 já abateu os 80 que a gaveta recebeu: nada sobra para o dia 2");
    }

    [SkippableFact]
    public async Task Dois_estornos_no_mesmo_dia_com_ifood_pago_entre_eles_so_capam_o_depois()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var (venda, pedido) = VendaEntregue(db, empresaId, 100m);
        db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, 70m, "ifood", Dia(1, 15)));
        db.MovimentacoesEstoque.AddRange(SaidaEstornada(empresaId, venda.Id, produto, item, 60m, Dia(1, 5)),
            SaidaEstornada(empresaId, venda.Id, produto, item, 60m, Dia(1, 30)));
        await db.SaveChangesAsync();

        var dia1 = await MedirDiaAsync(repo, empresaId, 1);
        dia1.Lista.Should().Be(60m, "o primeiro saiu sem iFood (60); o segundo passa do teto 30 e não abate");
        dia1.Total.Should().Be(-60m);
    }

    [SkippableFact]
    public async Task Pagamento_ifood_no_mesmo_instante_do_estorno_ja_conta_no_teto()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var (venda, pedido) = VendaEntregue(db, empresaId, 100m);
        db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, 40m, "ifood", Agora));
        db.MovimentacoesEstoque.Add(SaidaEstornada(empresaId, venda.Id, produto, item, 100m, Agora));
        await db.SaveChangesAsync();

        (await MedirDiaAsync(repo, empresaId, 0)).Lista.Should().Be(60m, "PagoEm == EstornadaEm: PagoEm <= EstornadaEm vale");
    }

    // Guarda de regressão, não prova a correção do C2-8: sem iFood antes do estorno parcial o abatido bruto e o capado
    // coincidem (40), então o resto do cancelamento seria o mesmo no código anterior.
    [SkippableFact]
    public async Task Venda_cancelada_depois_de_estorno_parcial_e_ifood_tardio_abate_so_o_resto_da_gaveta()
    {
        var (db, repo, empresaId) = await NovoCenarioAsync();
        await using var _ = db;
        var (produto, item) = AdicionarEstoque(db, empresaId);
        var (venda, pedido) = VendaEntregue(db, empresaId, 100m);
        db.Set<PedidoPagamento>().Add(Pagamento(pedido.Id, 30m, "ifood", Dia(2)));
        db.MovimentacoesEstoque.Add(SaidaEstornada(empresaId, venda.Id, produto, item, 40m, Dia(1)));
        await db.SaveChangesAsync();
        venda.Cancelar(Dia(2, 30));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        (await MedirDiaAsync(repo, empresaId, 1)).Lista.Should().Be(40m, "o iFood só chegou no dia 2");
        var dia2 = await MedirDiaAsync(repo, empresaId, 2);
        dia2.Lista.Should().Be(30m, "teto 100 - 30 de iFood, menos os 40 que o dia 1 já abateu");
        dia2.Total.Should().Be(-30m);
    }
}
