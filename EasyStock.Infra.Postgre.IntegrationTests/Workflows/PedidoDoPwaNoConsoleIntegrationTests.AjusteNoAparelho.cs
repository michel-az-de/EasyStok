using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.RemoverItemPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.ValueObjects.Pix;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>#3930: a quantidade ajustada no aparelho chega ao Pedido do ERP que nasceu nele.</summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    private List<OrderItemDto> Lasanhas(params int[] quantidades) =>
        quantidades.Select(q => new OrderItemDto(NoAparelho(Lasanha), Lasanha, null, "un", q, 30m)).ToList();

    private async Task<Pedido> PedidoComTudo(Semente s, Guid? id = null)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<Pedido>().AsNoTracking().Include(p => p.Itens).Include(p => p.Pagamentos).Include(p => p.Eventos).Include(p => p.Venda)
            .SingleAsync(p => id == null ? p.MobileOrderId == PedidoNoAparelho : p.Id == id);
    }

    [SkippableTheory]
    [InlineData(3, 2, "preparando")]
    [InlineData(3, 2, "pronto")]
    [InlineData(2, 3, "preparando")]
    [InlineData(2, 3, "pronto")]
    public async Task AjusteNoAparelho_PedidoPagamentoVendaEEstoqueAcompanham(int antes, int depois, string statusNoAjuste)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(antes));
        await AparelhoManda(provider, s, statusNoAjuste, Lasanhas(antes));

        await AparelhoManda(provider, s, statusNoAjuste, Lasanhas(depois));
        await AparelhoManda(provider, s, "entregue", Lasanhas(depois), metodo: "dinheiro");
        await AparelhoManda(provider, s, "entregue", Lasanhas(depois), metodo: "dinheiro");

        var pedido = await PedidoComTudo(s);
        var esperado = depois * 30m;
        using (new AssertionScope())
        {
            pedido.Total.Valor.Should().Be(esperado);
            pedido.Itens.Should().ContainSingle().Which.Quantidade.Should().Be(depois);
            pedido.Pagamentos.Sum(p => p.Valor).Should().Be(esperado);
            pedido.Venda!.ValorTotal.Valor.Should().Be(esperado);
            (await Saldo(s)).Should().Be(10m - depois, "sai do estoque o que a cliente levou");
        }
    }

    [SkippableFact]
    public async Task AjusteJuntoComAEntrega_NoMesmoEnvio_TambemAcompanha()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(3));

        await AparelhoManda(provider, s, "entregue", Lasanhas(2), metodo: "pix");

        var pedido = await PedidoComTudo(s);
        using (new AssertionScope())
        {
            pedido.Total.Valor.Should().Be(60m);
            pedido.Pagamentos.Sum(p => p.Valor).Should().Be(60m);
            pedido.Venda!.ValorTotal.Valor.Should().Be(60m);
            (await Saldo(s)).Should().Be(8m);
        }
    }

    [SkippableFact]
    public async Task ReenvioDoMesmoAjuste_NaoRepeteItemNemEvento()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(3));

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        var pedido = await PedidoComTudo(s);
        using (new AssertionScope())
        {
            pedido.Total.Valor.Should().Be(60m);
            pedido.Itens.Should().ContainSingle();
            pedido.Eventos.Where(e => e.Tipo is "item_added" or "item_removed").Should().ContainSingle()
                .Which.Detalhes.Should().StartWith("-1 Lasanha");
            (await Saldo(s)).Should().Be(8m);
        }
    }

    [SkippableFact]
    public async Task ItemZeradoNoAparelho_SaiDoPedido_EVoltaComOProduto()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await SemearProdutoAsync(provider, s, Pizza, estoque: 10m);
        List<OrderItemDto> Itens(int pizzas) => [.. Lasanhas(2), new OrderItemDto(NoAparelho(Pizza), Pizza, null, "un", pizzas, 40m)];
        await AparelhoManda(provider, s, "pronto", Itens(1));

        await AparelhoManda(provider, s, "pronto", Itens(0));
        var semPizza = await PedidoComTudo(s);
        semPizza.Total.Valor.Should().Be(60m);
        semPizza.Itens.Should().ContainSingle().Which.Nome.Should().Be(Lasanha);
        (await Saldo(s, Pizza)).Should().Be(10m);

        await AparelhoManda(provider, s, "pronto", Itens(2));
        var comPizza = await PedidoComTudo(s);
        comPizza.Total.Valor.Should().Be(140m);
        comPizza.Itens.Single(i => i.Nome == Pizza).ProdutoId.Should().Be(s.Produtos[Pizza]);
        (await Saldo(s, Pizza)).Should().Be(8m);

        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);
        (await Saldo(s, Pizza)).Should().Be(10m, "o cancelamento devolve o que saiu, uma vez só");
    }

    [SkippableFact]
    public async Task ItemZeradoAntesDoPrimeiroEnvio_NaoImpedeOPedidoNoErp()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await SemearProdutoAsync(provider, s, Pizza, estoque: 10m);

        await AparelhoManda(provider, s, "pronto", [.. Lasanhas(2), new OrderItemDto(NoAparelho(Pizza), Pizza, null, "un", 0, 40m)]);

        var pedido = await PedidoComTudo(s);
        pedido.Total.Valor.Should().Be(60m);
        pedido.Itens.Should().ContainSingle();
    }

    [SkippableFact]
    public async Task ItemQueOConsoleAcrescentou_FicaNoPedidoENoEstoqueDepoisDoAjuste()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(3));
        await ConsoleAcrescentaUmaLasanha(provider, s);
        (await Saldo(s)).Should().Be(6m);

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        var pedido = await PedidoComTudo(s);
        using (new AssertionScope())
        {
            pedido.Total.Valor.Should().Be(90m, "2 do aparelho e 1 do console");
            pedido.Itens.Select(i => i.Quantidade).Should().BeEquivalentTo([2m, 1m]);
            (await Saldo(s)).Should().Be(7m);
        }

        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task ConsoleBaixouPrimeiro_OAjusteDoAparelhoAcertaASaidaDaEsteira()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(3));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        (await Saldo(s)).Should().Be(7m);

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        (await Saldo(s)).Should().Be(8m);

        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task PedidoFinalizadoNoConsole_NaoMudaPeloAparelho()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(3));
        await ConsoleAvanca(provider, s, "entregue");

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        (await PedidoComTudo(s)).Total.Valor.Should().Be(90m);
        (await Saldo(s)).Should().Be(7m);
    }

    [SkippableFact]
    public async Task PedidoQueNasceuNoConsole_NaoMudaPeloAparelho()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var id = Guid.Empty;
        await Escopo(provider, s.EmpresaId, async sp => id = (await sp.GetRequiredService<CriarPedidoUseCase>().ExecuteAsync(new CriarPedidoCommand(
            EmpresaId: s.EmpresaId, LojaId: null, ClienteId: null, ClienteNomeAdHoc: "Ana", ClienteAptAdHoc: null, ClienteTelefoneAdHoc: null,
            Observacoes: null, Origem: "web", MobileOrderId: null,
            Itens: [new CriarPedidoItemInput(Lasanha, 3m, 30m, s.Produtos[Lasanha], null, "un", null)],
            CriadoPorUserId: null, CriadoPorNome: "Bia"))).Id);
        await AparelhoManda(provider, s, "aguardando", Lasanhas(3), id: id.ToString());

        await AparelhoManda(provider, s, "aguardando", Lasanhas(2), id: id.ToString());

        var pedido = await PedidoComTudo(s, id);
        pedido.Total.Valor.Should().Be(90m);
        pedido.Itens.Should().ContainSingle().Which.Quantidade.Should().Be(3m);
    }

    [SkippableFact]
    public async Task DoisAjustesNoMesmoLote_ValeOUltimo()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(4));

        await Escopo(provider, s.EmpresaId, async sp =>
        {
            foreach (var quantidade in new[] { 3, 2 })
            {
                var ts = ++_relogioDoAparelho;
                var pedido = new OrderDto(PedidoNoAparelho, null, new ClientSnapshotDto("Ana", null), Lasanhas(quantidade),
                    null, quantidade * 30m, "pronto", ts, ts);
                await sp.GetRequiredService<SyncMutationDispatcher>().ApplyMutationAsync(
                    new MutationDto($"m-{ts}", "dev-a", "order.upsert", JsonSerializer.SerializeToElement(pedido, Json), ts), "dev-a", "Thati", s.EmpresaId, null);
            }
            await sp.GetRequiredService<EasyStockDbContext>().SaveChangesAsync();
            await sp.GetRequiredService<OrderLinker>().ExecuteAsync([PedidoNoAparelho], s.EmpresaId);
        });

        var noErp = await PedidoComTudo(s);
        using (new AssertionScope())
        {
            noErp.Total.Valor.Should().Be(60m);
            noErp.Itens.Should().ContainSingle().Which.Quantidade.Should().Be(2m);
            (await Saldo(s)).Should().Be(8m);
        }
    }

    [SkippableFact]
    public async Task CobrancaPendente_AcompanhaONovoTotal()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(3));
        var pedidoId = await PedidoDoErp(s);
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(s.EmpresaId);
            seed.Set<CobrancaPedido>().Add(CobrancaPedido.CriarNaEntrega(s.EmpresaId, pedidoId, 90m, DateTime.UtcNow));
            await seed.SaveChangesAsync();
        }

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var cobranca = await db.Set<CobrancaPedido>().SingleAsync(c => c.PedidoId == pedidoId);
        cobranca.Status.Should().Be(StatusCobrancaPedido.Pendente);
        cobranca.Valor.Should().Be(60m);
    }

    [SkippableTheory]
    [InlineData(3, 2)]
    [InlineData(2, 3)]
    public async Task ConsoleBaixouEDepoisRemoveOItemAjustado_OEstoqueVoltaInteiro(int antes, int depois)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(antes));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");

        await AparelhoManda(provider, s, "pronto", Lasanhas(depois));
        (await Saldo(s)).Should().Be(10m - depois);
        await ConsoleRemoveOsItens(provider, s);

        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task LinhaQueOConsoleJaTrocou_NaoMudaNemNoPedidoNemNoEstoque()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(3));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await ConsoleRemoveOsItens(provider, s);
        await ConsoleAcrescentaUmaLasanha(provider, s);
        (await Saldo(s)).Should().Be(9m);

        await AparelhoManda(provider, s, "preparando", Lasanhas(2));

        var pedido = await PedidoComTudo(s);
        pedido.Total.Valor.Should().Be(30m);
        pedido.Itens.Should().ContainSingle().Which.Quantidade.Should().Be(1m);
        (await Saldo(s)).Should().Be(9m);
    }

    [SkippableFact]
    public async Task LoteBloqueadoDepoisDaVenda_OAjusteDevolveSoADiferenca()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(3));
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await db.Set<ItemEstoque>().ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, StatusItemEstoque.Bloqueado));
        }

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        (await Saldo(s)).Should().Be(8m);
        (await SaidasDeVendaAbertas(s)).Should().Be(1);
    }

    [SkippableFact]
    public async Task LinkEPixComOValorVelho_SaoCancelados()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(3));
        var pedidoId = await PedidoDoErp(s);
        var agora = DateTime.UtcNow;
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(s.EmpresaId);
            seed.Set<CobrancaPedido>().AddRange(
                CobrancaPedido.CriarOnline(s.EmpresaId, pedidoId, 90m, "pref-1", "https://exemplo.test/pagar", agora.AddDays(1), 1, agora),
                CobrancaPedido.CriarPixDireto(s.EmpresaId, pedidoId, 90m,
                    RecebedorPix.Criar(ChavePix.Criar(TipoChavePix.Email, "loja@exemplo.test"), "Loja", "Sao Paulo"), agora));
            await seed.SaveChangesAsync();
        }

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        (await db.Set<CobrancaPedido>().Where(c => c.PedidoId == pedidoId).Select(c => c.Status).ToListAsync())
            .Should().Equal(StatusCobrancaPedido.Cancelada, StatusCobrancaPedido.Cancelada);
    }

    /// <summary>#3936: o que o console acrescentou não conta como a baixa do item que voltou de zero no aparelho.</summary>
    [SkippableFact]
    public async Task ItemVoltaDeZero_ComOutroIgualDoConsole_SaiInteiroDoEstoque()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(1));
        await ConsoleAcrescentaUmaLasanha(provider, s);
        await AparelhoManda(provider, s, "pronto", Lasanhas(0));
        (await Saldo(s)).Should().Be(9m, "fica só a do console");

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        (await PedidoComTudo(s)).Itens.Sum(i => i.Quantidade).Should().Be(3m);
        (await Saldo(s)).Should().Be(7m, "2 do aparelho e 1 do console, uma vez só");
        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableTheory]
    [InlineData("aguardando")]
    [InlineData("pronto")]
    public async Task ItemVoltaDeZero_ComOConsoleJaEmPronto_SaiUmaVezSo(string statusQuandoVolta)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(1));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await AparelhoManda(provider, s, "aguardando", Lasanhas(0));
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, statusQuandoVolta, Lasanhas(2));
        (await Saldo(s)).Should().Be(8m);
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        (await Saldo(s)).Should().Be(8m, "a baixa do status não repete a saída");
        await AparelhoManda(provider, s, "pronto", Lasanhas(1));
        (await Saldo(s)).Should().Be(9m);

        await ConsoleRemoveOsItens(provider, s);
        (await Saldo(s)).Should().Be(10m);
        await AparelhoManda(provider, s, "pronto", Lasanhas(1));
        (await Saldo(s)).Should().Be(10m, "o reenvio não baixa o item que o console removeu");
    }

    [SkippableFact]
    public async Task ItemVoltaDeZero_EstornadoAMaoNoErp_NaoVoltaComOReenvio()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(1));
        await AparelhoManda(provider, s, "pronto", Lasanhas(0));
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        await EstornarAMaoAsync(provider, s, "contagem errada");

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        (await Saldo(s)).Should().Be(10m);
    }

    /// <summary>O cancelamento da esteira não é estorno à mão: se o aparelho entrega depois, a venda sai de novo.</summary>
    [SkippableFact]
    public async Task ConsoleBaixouECancelou_OAparelhoEntrega_SaiDeNovo()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(2));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "entregue", Lasanhas(2), metodo: "dinheiro");

        (await Saldo(s)).Should().Be(8m);
    }

    /// <summary>A remoção de um item no console não segura a saída do outro, do mesmo produto, que segue no pedido.</summary>
    [SkippableFact]
    public async Task ConsoleRemoveUmItemECancela_OAparelhoEntrega_ODeleSaiDeNovo()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        await ConsoleAcrescentaUmaLasanha(provider, s);
        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var pedido = await PedidoComTudo(s);
            await sp.GetRequiredService<RemoverItemPedidoUseCase>().ExecuteAsync(
                new RemoverItemPedidoCommand(s.EmpresaId, pedido.Id, pedido.Itens.Single(i => i.Quantidade == 1m).Id));
        });
        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "entregue", Lasanhas(2), metodo: "dinheiro");

        (await Saldo(s)).Should().Be(8m);
    }

    [SkippableFact]
    public async Task ItemNovoComVinculoPerdido_NaoSaiEmDobroQuandoOAparelhoFicaPronto()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(1));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await db.Set<EasyStock.Domain.Entities.Mobile.Order>().ExecuteUpdateAsync(u => u.SetProperty(o => o.ErpPedidoId, (Guid?)null));
        }

        await AparelhoManda(provider, s, "pronto",
            [.. Lasanhas(1), new OrderItemDto(NoAparelho(Lasanha), Lasanha, null, "un", 2, 35m)]);

        (await Saldo(s)).Should().Be(7m);
    }

    [SkippableFact]
    public async Task ItemVoltaDeZero_AntesDeOPedidoFicarPronto_EsperaABaixaDoStatus()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(1));
        await AparelhoManda(provider, s, "aguardando", Lasanhas(0));

        await AparelhoManda(provider, s, "aguardando", Lasanhas(2));
        (await Saldo(s)).Should().Be(10m);
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        (await Saldo(s)).Should().Be(8m);
    }

    private Task ConsoleRemoveOsItens(ServiceProvider provider, Semente s) =>
        Escopo(provider, s.EmpresaId, async sp =>
        {
            var pedido = await PedidoComTudo(s);
            foreach (var item in pedido.Itens)
                await sp.GetRequiredService<RemoverItemPedidoUseCase>().ExecuteAsync(new RemoverItemPedidoCommand(s.EmpresaId, pedido.Id, item.Id));
        });
}
