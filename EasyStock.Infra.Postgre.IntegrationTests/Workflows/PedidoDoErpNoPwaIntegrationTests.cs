using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Common;
using EasyStock.Application.UseCases.AdicionarItemPedido;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Application.UseCases.RegistrarEntradaEstoque;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #1543: pedido que nasceu no ERP desce para o aparelho com o id do ERP, e o aparelho o devolve
/// quando avança ou cancela. Essa troca de status passa pela esteira do ERP (máquina de estados,
/// estoque pelos itens do pedido, evento), e não por um UPDATE direto na tabela, como era.
/// Contra Postgres real, com o <see cref="OrderLinker"/> resolvido pelo DI.
/// </summary>
public class PedidoDoErpNoPwaIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task AparelhoAvancaECancelaPedidoDoConsole_PelaEsteiraDoErp()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        // O aparelho recebeu o pedido do console e o pôs em preparo, depois deu como pronto.
        await EcoarDoAparelho(provider, s, "preparando");
        (await StatusDoPedido(s)).Should().Be("preparando");
        (await Saldo(s)).Should().Be(10m, "preparar ainda não baixa");

        await EcoarDoAparelho(provider, s, "pronto");
        (await StatusDoPedido(s)).Should().Be("pronto");
        (await Saldo(s)).Should().Be(8m, "a esteira baixou as 2 porções do pedido");

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var vendas = await db.Set<MovimentacaoEstoque>().Where(m => m.Natureza == NaturezaMovimentacaoEstoque.Venda).ToListAsync();
            vendas.Should().ContainSingle("o caminho do aparelho não baixa de novo o que a esteira já baixou")
                .Which.DocumentoReferencia.Should().Be($"{s.PedidoId}:{s.ItemId}", "a saída é a do pedido do ERP, por item");
            (await db.Set<PedidoEvento>().Where(e => e.PedidoId == s.PedidoId && e.Tipo == "status_changed").ToListAsync())
                .Should().HaveCount(2).And.OnlyContain(e => e.Origem == "mobile", "a troca fica na trilha do pedido, com a origem");
        }

        // Reenviar o mesmo status não faz nada.
        await EcoarDoAparelho(provider, s, "pronto");
        (await Saldo(s)).Should().Be(8m);

        // Cancelar no aparelho devolve pelo cancelamento do ERP.
        await EcoarDoAparelho(provider, s, "cancelado");
        (await StatusDoPedido(s)).Should().Be("cancelado");
        (await Saldo(s)).Should().Be(10m);

        // Transição que a máquina de estados não aceita: o ERP fica como está e o sync não quebra.
        await EcoarDoAparelho(provider, s, "preparando");
        (await StatusDoPedido(s)).Should().Be("cancelado");
        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task AparelhoMandaSoOUltimoStatus_AEsteiraPercorreOCaminho()
    {
        // O aparelho junta na fila os toques feitos sem rede: o pedido que o ERP tem em "aguardando"
        // chega de uma vez como "pronto". A esteira não aceita salto; sem percorrer o caminho, o
        // pedido ficava travado em "aguardando" e sem baixa, e todo reenvio era recusado de novo.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "pronto");

        (await StatusDoPedido(s)).Should().Be("pronto");
        (await Saldo(s)).Should().Be(8m);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        (await db.Set<PedidoEvento>().Where(e => e.PedidoId == s.PedidoId && e.Tipo == "status_changed")
                .OrderBy(e => e.OcorridoEm).Select(e => e.StatusNovo).ToListAsync())
            .Should().Equal(["preparando", "pronto"], "cada passo fica na trilha do pedido, na ordem em que aconteceu");
    }

    [SkippableFact]
    public async Task AparelhoEntregaEDepoisCancela_OErpAcompanha()
    {
        // Entregar no aparelho registra o recebimento sozinho. Cancelar pedido pago é do gerente no
        // ERP; sem tratar o recebimento que o próprio vínculo criou, o cancelamento do aparelho era
        // sempre recusado e o pedido ficava entregue e pago no ERP, com o aparelho dizendo cancelado.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "entregue");
        (await StatusDoPedido(s)).Should().Be("entregue", "aguardando → preparando → pronto → entregue, pela esteira");
        (await Saldo(s)).Should().Be(8m);
        (await Recebimentos(s)).Should().ContainSingle().Which.Should().Be(60m);
        (await ObservacoesDasVendas(s)).Should().ContainSingle("a Venda da entrega nasce no vínculo, depois que a esteira aceita")
            .Which.Should().NotStartWith("[CANCELADO");

        await EcoarDoAparelho(provider, s, "cancelado");
        (await StatusDoPedido(s)).Should().Be("cancelado");
        (await Saldo(s)).Should().Be(10m, "o cancelamento do ERP devolve o que a esteira baixou");
        (await ObservacoesDasVendas(s)).Should().ContainSingle().Which.Should().StartWith("[CANCELADO no mobile");

        await EcoarDoAparelho(provider, s, "cancelado");
        (await ObservacoesDasVendas(s)).Single().Should().NotContain("] [CANCELADO", "reenviar o cancelamento não marca a Venda de novo");
    }

    [SkippableFact]
    public async Task PedidoDoConsoleCom1_5Kg_EntregueNoAparelho_VendaERecebimentoSaemDoPedido()
    {
        // #2083: o aparelho guarda 1,5; o espelho do servidor fica com 1 (coluna inteira, #2707).
        // A Venda, o recebimento e a baixa saem do Pedido do console, não do espelho.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync(quantidade: 1.5m);
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "entregue", qtyNoEspelho: 1, totalNoEspelho: 45m);

        (await StatusDoPedido(s)).Should().Be("entregue");
        (await Recebimentos(s)).Should().ContainSingle().Which.Should().Be(45m);
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var pedido = await leitura.Set<Pedido>().Include(p => p.Itens).SingleAsync(p => p.Id == s.PedidoId);
        pedido.Itens.Single().Quantidade.Should().Be(1.5m, "o eco do aparelho não reescreve o item do console");
        pedido.Total.Valor.Should().Be(45m);
        var vendido = await leitura.Set<ItemVenda>().IgnoreQueryFilters().SingleAsync(i => i.ProdutoId == s.ProdutoId);
        vendido.Quantidade.Value.Should().Be(1.5m, "a Venda do pedido do console sai dos itens dele, não do espelho truncado");
        vendido.PrecoTotal.Valor.Should().Be(45m, "1,5 kg a R$ 30");
        (await leitura.Set<Venda>().SingleAsync(v => v.Id == vendido.VendaId)).ValorTotal.Valor.Should().Be(45m);
        // Medição da condição 5 (#2083): a esteira do ERP baixa pelo item do Pedido, uma vez só.
        (await Saldo(s)).Should().Be(8.5m, "a baixa sai do item do Pedido (1,5), uma vez, pela esteira");
    }

    [SkippableTheory]
    [InlineData(2)]
    [InlineData(0)]
    public async Task PedidoComSinalEntregueNoAparelho_GravaSoORestanteComAFormaDaEntrega(int diasDesdeOSinal)
    {
        // #2711: o vínculo saía cedo quando o pedido já tinha qualquer recebimento, e o restante pago
        // na entrega não virava PedidoPagamento. Pedido de R$ 100 com sinal de R$ 30.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var pedido = await db.Set<Pedido>().Include(p => p.Itens).SingleAsync(p => p.Id == s.PedidoId);
            pedido.Itens.Single().PrecoUnitario = 50m;
            pedido.Itens.Single().Subtotal = 100m;
            pedido.RecalcularTotal();
            db.Add(new PedidoPagamento
            {
                Id = Guid.NewGuid(), PedidoId = s.PedidoId, Metodo = "pix", Valor = 30m, Observacao = "Sinal",
                PagoEm = DateTime.UtcNow.AddDays(-diasDesdeOSinal), RegistradoPorNome = "Felipe"
            });
            // O aparelho entrega com a forma escolhida na entrega.
            var doAparelho = new Order
            {
                Id = s.PedidoId.ToString(), ClientSnapshotName = "Ana", Total = 100m, Metodo = "credito", LastDeviceId = "dev-a",
                LastOperatorName = "Thati", EmpresaId = s.EmpresaId
            };
            doAparelho.Items.Add(new OrderItem { OrderId = doAparelho.Id, ProductId = s.ProdutoId.ToString(), Name = "Lasanha", Qty = 2, UnitPrice = 50m });
            db.Add(doAparelho);
            await db.SaveChangesAsync();
        }
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "entregue");
        await EcoarDoAparelho(provider, s, "entregue");

        (await StatusDoPedido(s)).Should().Be("entregue");
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var recebimentos = await leitura.Set<PedidoPagamento>().Where(p => p.PedidoId == s.PedidoId)
            .OrderBy(p => p.Valor).Select(p => new { p.Valor, p.Metodo }).ToListAsync();
        recebimentos.Should().BeEquivalentTo(
            [new { Valor = 30m, Metodo = "pix" }, new { Valor = 70m, Metodo = "credito" }],
            o => o.WithStrictOrdering(),
            "o sinal fica como entrou e a entrega grava só o restante, uma vez, mesmo com o reenvio do eco");
        (await leitura.Set<Venda>().Where(v => v.EmpresaId == s.EmpresaId).Select(v => v.ValorTotal.Valor).ToListAsync())
            .Should().ContainSingle().Which.Should().Be(100m);
    }

    [SkippableFact]
    public async Task SinalNoDiaDEEntregaNoDiaSeguinte_CaixaContaCadaValorUmaVezNoSeuDia()
    {
        // #2711 + #2708: sinal de R$ 30 no dia D, entrega pelo PWA em D+1 (hoje) com o restante. O Caixa de D
        // fecha com 30, o de D+1 com 70, soma 100: nunca 130 (sinal na venda e no recebimento) nem 170 (70 em dobro).
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        var hoje = HorarioBrasil.Hoje();
        var diaDoSinal = hoje.AddDays(-1);
        var meioDiaDoSinal = HorarioBrasil.JanelaDiaUtc(diaDoSinal).IniUtc.AddHours(12);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var pedido = await db.Set<Pedido>().Include(p => p.Itens).SingleAsync(p => p.Id == s.PedidoId);
            pedido.Itens.Single().PrecoUnitario = 50m;
            pedido.Itens.Single().Subtotal = 100m;
            pedido.RecalcularTotal();
            db.Add(new PedidoPagamento
            {
                Id = Guid.NewGuid(), PedidoId = s.PedidoId, Metodo = "pix", Valor = 30m, Observacao = "Sinal",
                PagoEm = meioDiaDoSinal, RegistradoPorNome = "Felipe"
            });
            // Gaveta: abre com R$ 50 em D (e fecha) e em D+1.
            db.Add(Movimento(s.EmpresaId, "abertura", 50m, meioDiaDoSinal.AddHours(-3)));
            db.Add(Movimento(s.EmpresaId, "fechamento", 0m, meioDiaDoSinal.AddHours(8)));
            db.Add(Movimento(s.EmpresaId, "abertura", 50m, HorarioBrasil.JanelaDiaUtc(hoje).IniUtc.AddHours(9)));
            var doAparelho = new Order
            {
                Id = s.PedidoId.ToString(), ClientSnapshotName = "Ana", Total = 100m, Metodo = "dinheiro", LastDeviceId = "dev-a",
                LastOperatorName = "Thati", EmpresaId = s.EmpresaId
            };
            doAparelho.Items.Add(new OrderItem { OrderId = doAparelho.Id, ProductId = s.ProdutoId.ToString(), Name = "Lasanha", Qty = 2, UnitPrice = 50m });
            db.Add(doAparelho);
            await db.SaveChangesAsync();
        }
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "entregue");
        await EcoarDoAparelho(provider, s, "entregue");

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var caixa = new CaixaSaldoCalculator(new CaixaRepository(leitura));
        var noDiaDoSinal = await caixa.CalcularAsync(s.EmpresaId, diaDoSinal);
        var naEntrega = await caixa.CalcularAsync(s.EmpresaId, hoje);

        var recebidoD = noDiaDoSinal.TotalVendas + noDiaDoSinal.TotalPagamentosPedidos;
        var recebidoD1 = naEntrega.TotalVendas + naEntrega.TotalPagamentosPedidos;
        recebidoD.Should().Be(30m, "o sinal conta no dia em que entrou");
        recebidoD1.Should().Be(70m, "na entrega entra só o restante");
        (recebidoD + recebidoD1).Should().Be(100m);
        noDiaDoSinal.SaldoEsperado.Should().Be(80m, "saldo de D: abertura 50 + sinal 30");
        naEntrega.SaldoEsperado.Should().Be(120m, "saldo de D+1: abertura 50 + restante 70");
        var dinheiroNaGaveta = new List<decimal>();
        foreach (var dia in new[] { noDiaDoSinal, naEntrega })
        {
            var linhas = await caixa.GetLinhasExtrasAsync(s.EmpresaId, dia.JanelaInicioUtc, dia.JanelaFimUtc);
            linhas.Sum(l => l.Valor).Should().Be(dia.TotalVendas + dia.TotalPagamentosPedidos,
                $"as linhas de {dia.Data} somam o que o saldo conta");
            dinheiroNaGaveta.Add(linhas
                .Where(l => string.Equals(l.Metodo?.Trim(), "dinheiro", StringComparison.OrdinalIgnoreCase))
                .Sum(l => l.Valor));
        }
        dinheiroNaGaveta.Should().Equal([0m, 70m], "o sinal entrou em pix; na gaveta só os 70 em dinheiro da entrega");
    }

    [SkippableFact]
    public async Task SinalPixEEntregaEmDinheiroNoMesmoDia_CaixaSeparaCadaFormaPeloQueEntrou()
    {
        // #2711 + #2714: sinal de R$ 30 em Pix e entrega pelo PWA no mesmo dia, restante de R$ 70 em dinheiro.
        // O dia fecha com 100, e a gaveta só recebe os 70 em dinheiro: o Pix do sinal não entra nela.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        var hoje = HorarioBrasil.Hoje();
        var inicioDoDia = HorarioBrasil.JanelaDiaUtc(hoje).IniUtc;
        var agora = DateTime.UtcNow;
        var pagoEm = agora.AddMinutes(-1) < inicioDoDia ? inicioDoDia : agora.AddMinutes(-1);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var pedido = await db.Set<Pedido>().Include(p => p.Itens).SingleAsync(p => p.Id == s.PedidoId);
            pedido.Itens.Single().PrecoUnitario = 50m;
            pedido.Itens.Single().Subtotal = 100m;
            pedido.RecalcularTotal();
            db.Add(new PedidoPagamento
            {
                Id = Guid.NewGuid(), PedidoId = s.PedidoId, Metodo = "pix", Valor = 30m, Observacao = "Sinal",
                PagoEm = pagoEm, RegistradoPorNome = "Felipe"
            });
            db.Add(Movimento(s.EmpresaId, "abertura", 50m, inicioDoDia));
            var doAparelho = new Order
            {
                Id = s.PedidoId.ToString(), ClientSnapshotName = "Ana", Total = 100m, Metodo = "dinheiro", LastDeviceId = "dev-a",
                LastOperatorName = "Thati", EmpresaId = s.EmpresaId
            };
            doAparelho.Items.Add(new OrderItem { OrderId = doAparelho.Id, ProductId = s.ProdutoId.ToString(), Name = "Lasanha", Qty = 2, UnitPrice = 50m });
            db.Add(doAparelho);
            await db.SaveChangesAsync();
        }
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "entregue");
        await EcoarDoAparelho(provider, s, "entregue");

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var caixa = new CaixaSaldoCalculator(new CaixaRepository(leitura));
        var dia = await caixa.CalcularAsync(s.EmpresaId, hoje);
        var total = dia.TotalVendas + dia.TotalPagamentosPedidos;
        total.Should().Be(100m, "sinal e restante no mesmo dia somam o pedido, uma vez");

        var linhas = await caixa.GetLinhasExtrasAsync(s.EmpresaId, dia.JanelaInicioUtc, dia.JanelaFimUtc);
        linhas.Sum(l => l.Valor).Should().Be(total, "as linhas somam o que o saldo conta");
        decimal Forma(string metodo) => linhas
            .Where(l => string.Equals(l.Metodo?.Trim(), metodo, StringComparison.OrdinalIgnoreCase))
            .Sum(l => l.Valor);
        Forma("dinheiro").Should().Be(70m, "na gaveta só o restante pago em dinheiro na entrega");
        Forma("pix").Should().Be(30m, "o sinal fica na forma em que entrou");
    }

    private static MovimentoCaixa Movimento(Guid empresaId, string tipo, decimal valor, DateTime em) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, Tipo = tipo, Valor = valor, Metodo = "dinheiro",
        DataMovimento = em, CriadoEm = em, RegistradoPorNome = "Felipe", Origem = "web"
    };

    [SkippableFact]
    public async Task PedidoJaQuitadoAntesDaEntrega_NaoGravaRecebimentoNaEntrega()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            db.Add(new PedidoPagamento
            {
                Id = Guid.NewGuid(), PedidoId = s.PedidoId, Metodo = "pix", Valor = 60m, Observacao = "Pago adiantado",
                PagoEm = DateTime.UtcNow.AddDays(-1), RegistradoPorNome = "Felipe"
            });
            await db.SaveChangesAsync();
        }
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "entregue");

        (await Recebimentos(s)).Should().ContainSingle().Which.Should().Be(60m, "o recebido já cobre o total");
    }

    [SkippableTheory]
    [InlineData("Sinal recebido no balcão", false)]
    [InlineData(OrderLinker.MarcaDoRecebimentoAutomatico + " (texto digitado no console)", true)]
    public async Task CancelarNoAparelhoPedidoComRecebimentoLancadoNoErp_SegueARegraDoErp(string observacao, bool lancadoPorUsuario)
    {
        // O aparelho entregou (recebimento automático e Venda) e depois alguém lançou outro recebimento
        // no ERP. Aí o cancelamento do aparelho é recusado, e a Venda não é marcada como cancelada.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);
        await EcoarDoAparelho(provider, s, "entregue");
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            db.Add(new PedidoPagamento
            {
                Id = Guid.NewGuid(), PedidoId = s.PedidoId, Metodo = "pix", Valor = 30m, PagoEm = DateTime.UtcNow,
                RegistradoPorNome = "Bia", RegistradoPorUserId = lancadoPorUsuario ? Guid.NewGuid() : null, Observacao = observacao
            });
            await db.SaveChangesAsync();
        }

        await EcoarDoAparelho(provider, s, "cancelado");

        (await StatusDoPedido(s)).Should().Be("entregue", "dinheiro que alguém lançou no ERP só o gerente cancela");
        (await Saldo(s)).Should().Be(8m);
        (await ObservacoesDasVendas(s)).Should().ContainSingle().Which.Should().NotStartWith("[CANCELADO");
    }

    [SkippableFact]
    public async Task EsteiraRecusaAEntrega_NaoRegistraRecebimento()
    {
        // O pedido foi cancelado no console; o aparelho, desatualizado, manda "entregue".
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);
        await Escopo(provider, s.EmpresaId, sp => sp.GetRequiredService<CancelarPedidoUseCase>()
            .ExecuteAsync(new CancelarPedidoCommand(s.EmpresaId, s.PedidoId, Motivo: "cliente desistiu")));

        await EcoarDoAparelho(provider, s, "entregue");

        (await StatusDoPedido(s)).Should().Be("cancelado");
        (await Recebimentos(s)).Should().BeEmpty("pedido que o ERP não deu como entregue não recebe");
        (await ObservacoesDasVendas(s)).Should().BeEmpty("nem vira Venda");
        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task EsteiraFalhaNoMeioDaBaixa_OPedidoSeguinteNaoGravaAMetade()
    {
        // #1543 (item 4, no vínculo de pedido): a baixa da esteira mexe no lote do primeiro item e
        // estoura no segundo. A falha é engolida; sem descartar o que ficou no contexto, o SaveChanges
        // do pedido seguinte gravava a baixa do primeiro item num pedido que não ficou pronto.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        var nhoqueId = Guid.NewGuid();
        Guid seguinteId;
        await using (var db = fixture.CreateDbContext())
        {
            var agora = DateTime.UtcNow;
            var categoriaId = await db.Set<Categoria>().IgnoreQueryFilters().Where(c => c.EmpresaId == s.EmpresaId).Select(c => c.Id).SingleAsync();
            db.Set<Produto>().Add(new Produto
            {
                Id = nhoqueId, EmpresaId = s.EmpresaId, CategoriaId = categoriaId, Nome = "Nhoque", Status = StatusProduto.Ativo,
                CriadoEm = agora, AlteradoEm = agora
            });
            // Quantidade acima do teto da baixa: é este item, gravado depois do primeiro, que estoura.
            db.Add(new PedidoItem
            {
                Id = Guid.NewGuid(), PedidoId = s.PedidoId, ProdutoId = nhoqueId, Nome = "Nhoque", Quantidade = 100_000m,
                PrecoUnitario = 1m, Subtotal = 100_000m, CriadoEm = agora
            });
            var seguinte = Pedido.Criar(s.EmpresaId, cliente: null, lojaId: null, "console");
            seguinte.Itens.Add(new PedidoItem
            {
                Id = Guid.NewGuid(), PedidoId = seguinte.Id, ProdutoId = s.ProdutoId, Nome = "Lasanha", Quantidade = 1,
                PrecoUnitario = 30m, Subtotal = 30m, CriadoEm = agora
            });
            seguinte.RecalcularTotal();
            db.Pedidos.Add(seguinte);
            seguinteId = seguinte.Id;
            foreach (var (pedidoId, status) in new[] { (s.PedidoId, "pronto"), (seguinteId, "preparando") })
            {
                var doAparelho = new Order
                {
                    Id = pedidoId.ToString(), ClientSnapshotName = "Ana", Total = 60m, Status = status, LastDeviceId = "dev-a",
                    LastOperatorName = "Thati", EmpresaId = s.EmpresaId, UpdatedAt = agora
                };
                doAparelho.Items.Add(new OrderItem { OrderId = doAparelho.Id, ProductId = s.ProdutoId.ToString(), Name = "Lasanha", Qty = 1, UnitPrice = 30m });
                db.Add(doAparelho);
            }
            await db.SaveChangesAsync();
        }
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);
        await AbastecerAsync(provider, s with { ProdutoId = nhoqueId }, 5m);
        // O cenário depende de a lasanha baixar antes de o nhoque estourar. Os itens vêm sem ordem
        // declarada; se um dia vierem invertidos, o teste avisa em vez de passar sem exercitar nada.
        await Escopo(provider, s.EmpresaId, async sp =>
            (await sp.GetRequiredService<IPedidoRepository>().GetByIdWithDetailsAsync(s.EmpresaId, s.PedidoId))!
                .Itens.First().ProdutoId.Should().Be(s.ProdutoId, "o item que baixa tem de vir antes do que estoura"));

        await Escopo(provider, s.EmpresaId, sp => sp.GetRequiredService<OrderLinker>()
            .ExecuteAsync([s.PedidoId.ToString(), seguinteId.ToString()], s.EmpresaId));

        (await StatusDoPedido(s)).Should().Be("preparando", "o primeiro passo valeu; o segundo falhou na baixa");
        (await StatusDoPedido(s with { PedidoId = seguinteId })).Should().Be("preparando", "o pedido seguinte segue o seu caminho");
        (await Saldo(s)).Should().Be(10m, "a baixa que falhou no meio não vai ao banco com o pedido seguinte");
    }

    // pwa-mobile-1 (#3754): o fluxo real do console, com frete e desconto: as saídas do pedido ficam sem VendaId e sem
    // valor forçado. Só o cancelamento da Venda abate o caixa; a regra antiga (abate pelas saídas estornadas) abatia zero.
    [SkippableFact]
    public async Task PedidoDoConsoleComFreteEDesconto_CanceladoPeloAparelho_AbateOValorDaVendaUmaVez()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var pedido = await db.Pedidos.Include(p => p.Itens).SingleAsync(p => p.Id == s.PedidoId);
            db.Set<PedidoItem>().Add(new PedidoItem
            {
                Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = $"{PedidoItem.PrefixoDoFrete}Centro", Quantidade = 1m,
                PrecoUnitario = 8m, Subtotal = 8m, CriadoEm = DateTime.UtcNow
            });
            pedido.AplicarDescontoPrimeiroPedido(60m, 10m, "primeiro");
            pedido.RecalcularTotal(); // sem isto o pedido ficava em 60, um total que o checkout nunca grava (#3919)
            await db.SaveChangesAsync();
        }
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "entregue");
        var hoje = HorarioBrasil.DataOperacional(DateTime.UtcNow);
        (await Recebimentos(s)).Should().Equal([62m], "60 dos pratos + 8 de frete - 6 de desconto");
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(62m, "a Venda leva só os pratos (60), mas o caixa conta o recebido (#3919)");
        await using (var conferencia = fixture.CreateDbContext())
        {
            conferencia.SetMobileTenantContext(s.EmpresaId);
            (await conferencia.Set<MovimentacaoEstoque>().Where(m => m.Natureza == NaturezaMovimentacaoEstoque.Venda).ToListAsync())
                .Should().OnlyContain(m => m.VendaId == null, "no fluxo do console as saídas não são ligadas à Venda");
        }

        await EcoarDoAparelho(provider, s, "cancelado");
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(0m, "o cancelamento da Venda abate os R$ 62, mesmo sem saída ligada");

        await EcoarDoAparelho(provider, s, "cancelado");
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(0m, "reenviar o cancelamento não abate de novo");
    }

    // #3919: pratos 60. O que foi recebido fora da Venda (Pix, iFood) sai do total do pedido, não do bruto dos pratos.
    [SkippableTheory]
    [InlineData(10, 0, "pix", 54, 0, 54, 0)] // desconto 6 pago em Pix: a gaveta esperava 6 que nunca entraram
    [InlineData(10, 0, "ifood", 54, 0, 0, 54)] // desconto 6 pago no iFood: idem
    [InlineData(0, 8, "pix", 20, 48, 20, 0)] // frete 8, sinal em Pix e resto em dinheiro: faltavam 8
    public async Task PedidoDoConsoleComDescontoOuFrete_EntreguePeloAparelho_AGavetaContaSoODinheiroRecebido(
        decimal percentualDeDesconto, decimal frete, string metodo, decimal pago, decimal vendas, decimal pagamentos, decimal ifood)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var pedido = await db.Pedidos.Include(p => p.Itens).SingleAsync(p => p.Id == s.PedidoId);
            if (frete > 0m)
                db.Set<PedidoItem>().Add(new PedidoItem
                {
                    Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = $"{PedidoItem.PrefixoDoFrete}Centro", Quantidade = 1m,
                    PrecoUnitario = frete, Subtotal = frete, CriadoEm = DateTime.UtcNow
                });
            if (percentualDeDesconto > 0m) pedido.AplicarDescontoPrimeiroPedido(60m, percentualDeDesconto, "primeiro");
            pedido.RecalcularTotal();
            db.Set<PedidoPagamento>().Add(new PedidoPagamento
            {
                Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = metodo, Valor = pago, PagoEm = DateTime.UtcNow,
                Referencia = metodo == "ifood" ? "ifood-3919" : null
            });
            await db.SaveChangesAsync();
        }
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        await EcoarDoAparelho(provider, s, "entregue", ajuste: o => o.Metodo = "dinheiro");

        var caixa = await CaixaDeHoje(provider, s);
        caixa.TotalVendas.Should().Be(vendas);
        caixa.TotalPagamentosPedidos.Should().Be(pagamentos);
        caixa.PagoNoIfood.Should().Be(ifood);
        GavetaCaixa.DinheiroNaGaveta(caixa).Should().Be(vendas, "só o dinheiro recebido na entrega está na gaveta");
        caixa.LinhasExtras!.Sum(l => l.Valor).Should().Be(vendas + pagamentos, "a soma das linhas casa com o total");

        // Depois da entrega o pedido não muda mais de total: a comanda e o item avulso param na mesma guarda.
        await FluentActions.Awaiting(() => Escopo(provider, s.EmpresaId, sp => sp.GetRequiredService<AdicionarItemPedidoUseCase>()
                .ExecuteAsync(new AdicionarItemPedidoCommand(s.EmpresaId, s.PedidoId, "Suco", 1m, 9m))))
            .Should().ThrowAsync<UseCaseValidationException>();
        (await CaixaDeHoje(provider, s)).TotalVendas.Should().Be(vendas);
    }

    // #4149: o recebimento entrava com a hora do aparelho enquanto o fechamento somava o dia, e o retrato ficava sem ele.
    // Agora espera a trava; a Venda nasce com a hora do recebimento e os dois contam uma vez, no Caixa seguinte.
    [SkippableFact]
    public async Task PedidoDoConsoleEntregueNoAparelho_DuranteOFechamento_EntraDepoisDoRetratoUmaVez()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);

        FechamentoCaixa retrato = null!;
        var espera = await TravaDoCaixaTeste.SegurarDuranteAsync(fixture, s.EmpresaId, () => EcoarDoAparelho(provider, s, "entregue"),
            db => db.Add(retrato = FechamentoCaixa.Criar(s.EmpresaId, HorarioBrasil.Hoje(), 0m, 0m, 0m, 0m, 0m)));
        await espera.Operacao;

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var pedido = await leitura.Set<Pedido>().Include(p => p.Pagamentos).SingleAsync(p => p.Id == s.PedidoId);
        var pagamento = pedido.Pagamentos.Should().ContainSingle().Subject;
        pagamento.PagoEm.Should().BeOnOrAfter(retrato.FechadoEm, "o retrato do dia foi gravado sem este recebimento");
        var venda = await leitura.Set<Venda>().SingleAsync(v => v.EmpresaId == s.EmpresaId);
        pedido.VendaId.Should().Be(venda.Id);
        venda.DataVenda.Should().Be(pagamento.PagoEm, "a Venda soma no lugar do recebimento, no mesmo dia");
        espera.Esperou.Should().BeTrue("a entrega espera quem segura o Caixa do dia");
        espera.SeguravaLinha.Should().BeFalse("a trava do Caixa vem antes da linha do pedido e do estoque (#4032)");
    }

    private static async Task<CaixaDiaResult> CaixaDeHoje(ServiceProvider provider, Semente s)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
        return await scope.ServiceProvider.GetRequiredService<ObterCaixaDiaUseCase>()
            .ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, HorarioBrasil.DataOperacional(DateTime.UtcNow)));
    }

    // pwa-mobile-1 (#3754): cancelado é terminal no ERP (PedidoStateMachine, Cancelado → vazio). O pedido do console entregue,
    // cancelado e "entregue de novo" pelo aparelho é recusado pela esteira: não nasce Venda nova (o OrderLinker só cria Venda
    // quando a esteira aceita), o caixa segue em zero e o estoque não baixa outra vez. A reentrega com Venda nova só existe
    // para o pedido nascido no aparelho (MobileSaleSyncService).
    [SkippableFact]
    public async Task PedidoDoConsole_EntregueCanceladoEEntregueDeNovo_EsteiraRecusa_CaixaSegueEmZero()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using var provider = BuildProductionProvider();
        await AbastecerAsync(provider, s, 10m);
        var hoje = HorarioBrasil.DataOperacional(DateTime.UtcNow);

        await EcoarDoAparelho(provider, s, "entregue");
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(60m);
        await EcoarDoAparelho(provider, s, "cancelado");
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(0m);
        (await Saldo(s)).Should().Be(10m);

        await EcoarDoAparelho(provider, s, "entregue");

        (await StatusDoPedido(s)).Should().Be("cancelado", "cancelado é terminal no ERP");
        (await TotalVendasDoDia(provider, s, hoje)).Should().Be(0m, "sem entrega aceita não há venda nova no caixa");
        (await Saldo(s)).Should().Be(10m, "o estoque não baixa de novo");
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        (await db.Set<Venda>().Where(v => v.EmpresaId == s.EmpresaId).ToListAsync())
            .Should().ContainSingle().Which.CanceladaEm.Should().NotBeNull();
    }

    private async Task<decimal> TotalVendasDoDia(ServiceProvider provider, Semente s, DateOnly dia)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(s.EmpresaId);
        var caixa = await scope.ServiceProvider.GetRequiredService<ObterCaixaDiaUseCase>()
            .ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, dia));
        return caixa.TotalVendas;
    }

    private Task AbastecerAsync(ServiceProvider provider, Semente s, decimal quantidade) =>
        Escopo(provider, s.EmpresaId, sp => sp.GetRequiredService<RegistrarEntradaEstoqueUseCase>().ExecuteAsync(
            new RegistrarEntradaEstoqueCommand(s.EmpresaId, s.ProdutoId, null, quantidade, 4m, null, DateTime.UtcNow.AddDays(-1),
                NaturezaMovimentacaoEstoque.Compra, null, null, null, null, null, null, null, null, null, null, null, null, null)));

    private async Task<List<string>> ObservacoesDasVendas(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<Venda>().Where(v => v.EmpresaId == s.EmpresaId).Select(v => v.Observacoes ?? "").ToListAsync();
    }

    private async Task<List<decimal>> Recebimentos(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<PedidoPagamento>().Where(p => p.PedidoId == s.PedidoId).Select(p => p.Valor).ToListAsync();
    }

    private sealed record Semente(Guid EmpresaId, Guid ProdutoId, Guid PedidoId, Guid ItemId);

    private static readonly DateTime D1 = new(2026, 12, 20, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime D2 = new DateTime(2026, 12, 21, 18, 30, 0, 123, DateTimeKind.Utc).AddTicks(4567);
    private static readonly DateTime Carimbo = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private async Task AgendarPedidoAsync(Semente s, DateTime? data)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        await db.Pedidos.IgnoreQueryFilters().Where(p => p.Id == s.PedidoId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.AgendadoParaEm, data));
    }

    private async Task<Order> OrderDoEcoAsync(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<Order>().IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == s.PedidoId.ToString());
    }

    private static void ComAgendaDoAparelho(Order o, DateTime data)
    {
        o.ScheduledDeliveryAt = data;
        o.AgendamentoNotificadoDiaEm = Carimbo;
        o.AgendamentoNotificado1hEm = Carimbo;
        o.AgendamentoNotificado10minEm = Carimbo;
    }

    [SkippableFact]
    public async Task EcoDoAparelhoComDataVelha_PedidoDoConsoleReagendado_OrderAssumeADataDoPedidoEZeraCarimbos()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await AgendarPedidoAsync(s, D2);
        await using var provider = BuildProductionProvider();

        // #3895: o aparelho baixou D1, o console foi para D2 antes do 1o envio, e o eco sobe com D1.
        await EcoarDoAparelho(provider, s, "preparando", ajuste: o => ComAgendaDoAparelho(o, D1));

        var order = await OrderDoEcoAsync(s);
        order.ScheduledDeliveryAt.Should().BeCloseTo(D2, TimeSpan.FromMilliseconds(1));
        order.AgendamentoNotificadoDiaEm.Should().BeNull();
        order.AgendamentoNotificado1hEm.Should().BeNull();
        order.AgendamentoNotificado10minEm.Should().BeNull();
        order.LastDeviceId.Should().Be(Order.ReenvioDe("dev-a"), "o pull devolve a data ao aparelho de origem, sem conflito com o envio seguinte dele");
    }

    [SkippableFact]
    public async Task EcoComAMesmaDataDoPedido_NaoMexeNoOrderNemNosCarimbos()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await AgendarPedidoAsync(s, D1);
        await using var provider = BuildProductionProvider();

        await EcoarDoAparelho(provider, s, "preparando", ajuste: o => ComAgendaDoAparelho(o, D1));

        var order = await OrderDoEcoAsync(s);
        order.ScheduledDeliveryAt.Should().Be(D1);
        order.AgendamentoNotificadoDiaEm.Should().Be(Carimbo);
        order.LastDeviceId.Should().Be("dev-a");
    }

    [SkippableFact]
    public async Task ConsoleTiraAAgenda_EcoDoAparelhoComData_OrderPerdeADataEOsCarimbos()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await AgendarPedidoAsync(s, null);
        await using var provider = BuildProductionProvider();

        await EcoarDoAparelho(provider, s, "preparando", ajuste: o => ComAgendaDoAparelho(o, D1));

        var order = await OrderDoEcoAsync(s);
        order.ScheduledDeliveryAt.Should().BeNull();
        order.AgendamentoNotificado1hEm.Should().BeNull();
        order.LastDeviceId.Should().Be(Order.ReenvioDe("dev-a"));
    }

    [SkippableFact]
    public async Task PedidoQueNasceuNoAparelho_ComDataVencida_FicaIntacto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        var vencida = DateTime.UtcNow.AddDays(-2);
        var id = $"ord-{Guid.NewGuid():N}";
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var order = new Order
            {
                Id = id, ClientSnapshotName = "Ana", Total = 60m, Status = "aguardando", LastDeviceId = "dev-a", LastOperatorName = "Thati",
                EmpresaId = s.EmpresaId, ScheduledDeliveryAt = vencida
            };
            order.Items.Add(new OrderItem { OrderId = id, ProductId = s.ProdutoId.ToString(), Name = "Lasanha", Qty = 2, UnitPrice = 30m });
            db.Add(order);
            await db.SaveChangesAsync();
        }

        await using var provider = BuildProductionProvider();
        await Escopo(provider, s.EmpresaId, sp => sp.GetRequiredService<OrderLinker>().ExecuteAsync([id], s.EmpresaId));

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var gravado = await leitura.Set<Order>().IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == id);
        gravado.ErpPedidoId.Should().NotBeNull("o vínculo criou o Pedido");
        gravado.ScheduledDeliveryAt.Should().BeCloseTo(vencida, TimeSpan.FromMilliseconds(1));
        gravado.LastDeviceId.Should().Be("dev-a");
    }

    [SkippableFact]
    public async Task AplicarAgendaDoConsole_OrderTrocadoEntreALeituraEAEscrita_NaoESobrescrito()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await using var provider = BuildProductionProvider();
        await EcoarDoAparelho(provider, s, "aguardando", ajuste: o => o.ScheduledDeliveryAt = D1);
        var lidoAntes = D1;
        // Outro reagendamento chegou depois da leitura: o Order já não está em D1.
        var outraData = D1.AddDays(5);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await db.Set<Order>().IgnoreQueryFilters().Where(o => o.Id == s.PedidoId.ToString())
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.ScheduledDeliveryAt, outraData));
        }

        bool gravou;
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            gravou = await OrderLinker.AplicarAgendaDoConsoleAsync(db, s.PedidoId.ToString(), s.EmpresaId, lidoAntes, D2);
        }

        gravou.Should().BeFalse();
        (await OrderDoEcoAsync(s)).ScheduledDeliveryAt.Should().Be(outraData);
    }

    [SkippableFact]
    public async Task AlinharAgenda_GravaServerUpdatedAtNovo_ParaOPullDevolverADataComCursorAnterior()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await AgendarPedidoAsync(s, D2);
        await using var provider = BuildProductionProvider();
        await EcoarDoAparelho(provider, s, "aguardando", ajuste: o => o.ScheduledDeliveryAt = D2);
        // O eco ficou em D1 com o carimbo de 01/12 (o cursor do aparelho já passou dele); o alinhamento tem de carimbar de novo.
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await db.Set<Order>().IgnoreQueryFilters().Where(o => o.Id == s.PedidoId.ToString())
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.ScheduledDeliveryAt, D1).SetProperty(o => o.ServerUpdatedAt, Carimbo));
        }
        var antes = DateTime.UtcNow;

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await OrderLinker.AlinharAgendaAsync(db, s.PedidoId.ToString(), s.PedidoId, s.EmpresaId);
        }

        var order = await OrderDoEcoAsync(s);
        order.ScheduledDeliveryAt.Should().BeCloseTo(D2, TimeSpan.FromMilliseconds(1));
        order.ServerUpdatedAt.Should().BeOnOrAfter(antes);
    }

    [SkippableFact]
    public async Task AlinharAgenda_ConsoleGravaPedidoEOrderEntreAsLeituras_NaoDesfazADataNova()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        await AgendarPedidoAsync(s, D2);
        await using var provider = BuildProductionProvider();
        await EcoarDoAparelho(provider, s, "aguardando", ajuste: o => o.ScheduledDeliveryAt = D2);
        var d3 = D1.AddDays(9);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await db.Set<Order>().IgnoreQueryFilters().Where(o => o.Id == s.PedidoId.ToString())
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.ScheduledDeliveryAt, D1));
        }
        // O console grava Pedido e Order em D3 (num commit só) logo depois da primeira leitura do alinhamento.
        var console = new GravaNaPrimeiraLeitura(async () =>
        {
            await using var db = fixture.CreateDbContext();
            db.SetMobileTenantContext(s.EmpresaId);
            await db.Pedidos.IgnoreQueryFilters().Where(p => p.Id == s.PedidoId).ExecuteUpdateAsync(u => u.SetProperty(p => p.AgendadoParaEm, d3));
            await db.Set<Order>().IgnoreQueryFilters().Where(o => o.Id == s.PedidoId.ToString())
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.ScheduledDeliveryAt, d3));
        });
        await using (var db = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>()
                   .UseNpgsql(fixture.ConnectionString).AddInterceptors(console).Options))
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await OrderLinker.AlinharAgendaAsync(db, s.PedidoId.ToString(), s.PedidoId, s.EmpresaId);
        }

        console.Disparou.Should().BeTrue();
        (await OrderDoEcoAsync(s)).ScheduledDeliveryAt.Should().Be(d3, "a leitura velha do Pedido não pisa o que o console acabou de gravar");
    }

    private sealed class GravaNaPrimeiraLeitura(Func<Task> acao) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public bool Disparou { get; private set; }

        public override async ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData, System.Data.Common.DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (!Disparou && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Disparou = true;
                await acao();
            }
            return result;
        }
    }

    [SkippableFact]
    public async Task OrdersDoCelular_IncluiOEcoAindaSemVinculoComOIdDoPedido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = await SeedAsync();
        var id = s.PedidoId.ToString();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            db.Add(new Order { Id = id, ClientSnapshotName = "Ana", Status = "aguardando", LastDeviceId = "dev-a", EmpresaId = s.EmpresaId });
            await db.SaveChangesAsync();
        }

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var orders = await new PedidoRepository(leitura).GetOrdersDoCelularAsync(s.EmpresaId, s.PedidoId, mobileOrderId: null);

        orders.Should().ContainSingle().Which.Id.Should().Be(id);
    }

    /// <summary>O pedido do ERP volta do aparelho com o mesmo id e o status novo; depois roda o vínculo, como no sync.</summary>
    private async Task EcoarDoAparelho(ServiceProvider provider, Semente s, string status, int qtyNoEspelho = 2, decimal totalNoEspelho = 60m,
        Action<Order>? ajuste = null)
    {
        var id = s.PedidoId.ToString();
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var order = await db.Set<Order>().IgnoreQueryFilters().Include(o => o.Items).SingleOrDefaultAsync(o => o.Id == id);
            if (order is null)
            {
                order = new Order
                {
                    Id = id, ClientSnapshotName = "Ana", Total = totalNoEspelho, LastDeviceId = "dev-a", LastOperatorName = "Thati", EmpresaId = s.EmpresaId
                };
                order.Items.Add(new OrderItem { OrderId = id, ProductId = s.ProdutoId.ToString(), Name = "Lasanha", Qty = qtyNoEspelho, UnitPrice = 30m });
                db.Add(order);
            }
            order.Status = status;
            order.UpdatedAt = DateTime.UtcNow;
            ajuste?.Invoke(order);
            await db.SaveChangesAsync();
        }
        await Escopo(provider, s.EmpresaId, sp => sp.GetRequiredService<OrderLinker>().ExecuteAsync([id], s.EmpresaId));
    }

    private async Task<string?> StatusDoPedido(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<Pedido>().Where(p => p.Id == s.PedidoId).Select(p => p.Status).SingleAsync();
    }

    private async Task<decimal> Saldo(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return (await db.Set<ItemEstoque>().Where(i => i.ProdutoId == s.ProdutoId).ToListAsync()).Sum(i => i.QuantidadeAtual.Value);
    }

    private static async Task Escopo(ServiceProvider provider, Guid empresaId, Func<IServiceProvider, Task> acao)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresaId);
        await acao(scope.ServiceProvider);
    }

    private async Task<Semente> SeedAsync(decimal quantidade = 2m)
    {
        var (empresaId, categoriaId, produtoId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var agora = DateTime.UtcNow;
        await using var seed = fixture.CreateDbContext();
        seed.Set<Empresa>().Add(new Empresa
        {
            Id = empresaId, Nome = "Empresa PWA", Documento = $"{Random.Shared.Next(100000, 999999)}", CriadoEm = agora, AlteradoEm = agora
        });
        seed.Set<Categoria>().Add(new Categoria { Id = categoriaId, EmpresaId = empresaId, Nome = "Massas", CriadoEm = agora, AlteradoEm = agora });
        seed.Set<Produto>().Add(new Produto
        {
            Id = produtoId, EmpresaId = empresaId, CategoriaId = categoriaId, Nome = "Lasanha", Status = StatusProduto.Ativo,
            CriadoEm = agora, AlteradoEm = agora
        });
        var pedido = Pedido.Criar(empresaId, cliente: null, lojaId: null, "console");
        var item = new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, ProdutoId = produtoId, Nome = "Lasanha", Quantidade = quantidade,
            PrecoUnitario = 30m, Subtotal = 30m * quantidade, CriadoEm = agora
        };
        pedido.Itens.Add(item);
        pedido.RecalcularTotal();
        seed.Pedidos.Add(pedido);
        // O pull leva o item ao aparelho com o id do produto do ERP; o espelho dele no aparelho já vinculado.
        seed.Set<Product>().Add(new Product
        {
            Id = produtoId.ToString(), Name = "Lasanha", Category = "massa", EmpresaId = empresaId, ErpProductId = produtoId
        });
        await seed.SaveChangesAsync();
        return new Semente(empresaId, produtoId, pedido.Id, item.Id);
    }

    private ServiceProvider BuildProductionProvider()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.ICacheService>());
        services.AddEasyStockPostgreInfrastructure(fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        // Criar pedido registra o endereço de entrega; CEP e geocoding são registrados pela API (#1560).
        services.AddSingleton(Substitute.For<ICepLookupClient>());
        services.AddSingleton(Substitute.For<IGeocodingClient>());
        services.AddScoped<MobileSystemUserResolver>();
        services.AddScoped<MobileStockReconciler>();
        services.AddScoped<MobileSaleSyncService>();
        services.AddScoped<OrderLinker>();
        return services.BuildServiceProvider();
    }
}
