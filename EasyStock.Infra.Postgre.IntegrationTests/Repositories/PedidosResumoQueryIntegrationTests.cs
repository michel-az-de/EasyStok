using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3294: os indicadores da tela Pedidos rodam no Postgres sobre os mesmos filtros da lista. Vendido, a receber,
/// atrasados, primeira compra e ordem da compra nunca somam outra empresa, nem quando o pedido alheio aponta o
/// mesmo cliente; e o resumo bate com a soma das linhas da lista paginada.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class PedidosResumoQueryIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime Agora = new(2026, 11, 24, 18, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task ResumoSinaisEListaBatemSemMisturarEmpresas()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");
        var empresa = Empresa.Criar("Resumo #3294", Documento());
        var outra = Empresa.Criar("Resumo alheio #3294", Documento());
        var ana = Cliente.Criar(empresa.Id, "Ana Resumo 3294");
        var bia = Cliente.Criar(empresa.Id, "Bia Resumo 3294");
        var zeca = Cliente.Criar(outra.Id, "Zeca Resumo 3294");

        var p1 = NovoPedido(empresa.Id, ana, StatusPedidoMapper.Entregue, 100m, Agora.AddDays(-10), pago: 100m, itens: [("Bolo", 2m)]);
        var p2 = NovoPedido(empresa.Id, ana, StatusPedidoMapper.Preparando, 50m, Agora.AddDays(-2), pago: 20m, agendado: Agora.AddHours(-1), itens: [("Bolo", 1m), ("Torta", 1m)]);
        p2.Eventos.Add(Evento(p2, StatusPedidoMapper.Aguardando, Agora.AddDays(-1)));
        p2.Eventos.Add(Evento(p2, StatusPedidoMapper.Preparando, Agora.AddHours(-3)));
        var p3 = NovoPedido(empresa.Id, ana, StatusPedidoMapper.AguardandoPagamento, 40m, Agora.AddDays(-1));
        var p4 = NovoPedido(empresa.Id, bia, StatusPedidoMapper.Aguardando, 80m, Agora.AddHours(-1), agendado: Agora.AddHours(2));
        var p5 = NovoPedido(empresa.Id, bia, StatusPedidoMapper.Cancelado, 60m, Agora.AddDays(-3));
        var p6 = NovoPedido(empresa.Id, null, StatusPedidoMapper.Entregue, 30m, Agora.AddHours(-5), pago: 30m, itens: [("Quiche", 5m), (PedidoItem.PrefixoDoFrete + "Centro", 1m)]);
        var p7 = NovoPedido(empresa.Id, bia, StatusPedidoMapper.Entregue, 70m, Agora.AddDays(-20));
        p7.MarcarQuitadoHistorico(Agora.AddDays(-19));
        var p8 = NovoPedido(empresa.Id, null, StatusPedidoMapper.AguardandoAprovacaoBaba, 90m, Agora.AddHours(-4));
        var p9 = NovoPedido(empresa.Id, null, StatusPedidoMapper.Rascunho, 10m, Agora.AddHours(-6), agendado: Agora.AddHours(-5));
        // #3962: pedido de canal ainda não aceito conta como pedido, mas nunca como venda, a receber, atraso nem compra.
        var p10 = NovoPedido(empresa.Id, bia, StatusPedidoMapper.AguardandoAceiteCanal, 55m, Agora.AddHours(-7), agendado: Agora.AddHours(-6));
        // Alheios: compra antiga apontando a Ana (não pode virar a primeira compra dela) e uma venda grande.
        var alheioDaAna = NovoPedido(outra.Id, ana, StatusPedidoMapper.Entregue, 500m, Agora.AddDays(-30), itens: [("Bolo", 50m)]);
        var alheio = NovoPedido(outra.Id, zeca, StatusPedidoMapper.Preparando, 999m, Agora.AddDays(-1), agendado: Agora.AddHours(-2));

        await using (var gravar = fixture.CreateDbContext())
        {
            using var bypass = gravar.UseRowLevelSecurityBypass();
            await gravar.Database.MigrateAsync();
            gravar.Empresas.AddRange(empresa, outra);
            gravar.Clientes.AddRange(ana, bia, zeca);
            gravar.Pedidos.AddRange(p1, p2, p3, p4, p5, p6, p7, p8, p9, p10, alheioDaAna, alheio);
            await gravar.SaveChangesAsync();
        }
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var consulta = new PedidosResumoQuery(db);
        var todos = new FiltroDosPedidos(empresa.Id);

        var r = await consulta.ResumirAsync(todos, Agora);

        r.Pedidos.Should().Be(10);
        r.Vendas.Should().Be(6, "cancelado, rascunho e aguardando pagamento não são compra");
        r.Vendido.Should().Be(420m);
        r.AReceberValor.Should().Be(200m, "30 + 80 + 90; o quitado pelo histórico não deve nada");
        r.AReceberPedidos.Should().Be(3);
        r.AguardandoPagamento.Should().Be(1);
        r.AguardandoAprovacao.Should().Be(1);
        r.EmAndamento.Should().Be(2);
        r.Atrasados.Should().Be(1, "o rascunho e o pedido de canal sem aceite vencidos não contam e o agendado de Bia ainda não venceu");
        r.CanceladosPedidos.Should().Be(1);
        r.CanceladosValor.Should().Be(60m);
        r.PrimeiraCompra.Should().Be(2, "a compra alheia com a Ana não tira a primeira compra dela aqui");
        r.Recompra.Should().Be(2);
        r.MaisVendidos.Select(i => (i.Nome, i.Quantidade)).Should().Equal(("Quiche", 5m), ("Bolo", 3m), ("Torta", 1m));

        var daAna = await consulta.ResumirAsync(todos with { Search = "ana resumo" }, Agora);
        daAna.Pedidos.Should().Be(3);
        daAna.Vendido.Should().Be(150m);

        var recentes = await consulta.VendasAsync(todos with { Desde = Agora.AddDays(-3), Ate = Agora });
        recentes.Should().Be(new VendasDoPeriodo(4, 250m));

        var sinais = await consulta.SinaisAsync(empresa.Id, [p1.Id, p2.Id, p3.Id, p4.Id, p7.Id, alheio.Id]);
        sinais.Should().NotContainKey(alheio.Id, "pedido de outra empresa não entra nem pelo id");
        sinais[p1.Id].CompraDoCliente.Should().Be(1);
        sinais[p2.Id].CompraDoCliente.Should().Be(2);
        sinais[p3.Id].CompraDoCliente.Should().BeNull("aguardando pagamento não é compra");
        sinais[p7.Id].CompraDoCliente.Should().Be(1);
        sinais[p4.Id].CompraDoCliente.Should().Be(2);
        sinais[p2.Id].SituacaoDesde.Should().BeCloseTo(Agora.AddHours(-3), TimeSpan.FromMilliseconds(1));
        sinais[p1.Id].SituacaoDesde.Should().BeCloseTo(p1.CriadoEm, TimeSpan.FromMilliseconds(1));

        // A faixa bate com as linhas: as três páginas da lista somam o mesmo vendido e a mesma quantidade.
        var repo = new PedidoRepository(db);
        var linhas = new List<Pedido>();
        for (var pagina = 1; pagina <= 3; pagina++) linhas.AddRange((await repo.GetByEmpresaAsync(empresa.Id, pagina, 4)).items);
        linhas.Should().HaveCount(r.Pedidos);
        linhas.Where(p => RegraDeCompra.EhCompra(p.Status)).Sum(p => p.Total.Valor).Should().Be(r.Vendido);
    }

    // #3802: o "a receber" do cabeçalho bate com a linha da lista, que desconta a baixa da conta a receber do pedido.
    [SkippableFact]
    public async Task AReceberDoResumoDescontaABaixaDaContaDoPedidoSemSomarContaDeOutraEmpresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");
        var empresa = Empresa.Criar("Resumo #3802", Documento());
        var outra = Empresa.Criar("Resumo alheio #3802", Documento());
        var quitadoPelaConta = NovoPedido(empresa.Id, null, StatusPedidoMapper.Entregue, 100m, Agora.AddDays(-1), pago: 60m);
        var devendo = NovoPedido(empresa.Id, null, StatusPedidoMapper.Entregue, 100m, Agora.AddDays(-1));
        await using (var gravar = fixture.CreateDbContext())
        {
            using var bypass = gravar.UseRowLevelSecurityBypass();
            await gravar.Database.MigrateAsync();
            gravar.Empresas.AddRange(empresa, outra);
            gravar.Pedidos.AddRange(quitadoPelaConta, devendo);
            ContaDoPedidoComBaixa.Semear(gravar, empresa.Id, quitadoPelaConta.Id, 40m);
            ContaDoPedidoComBaixa.Semear(gravar, empresa.Id, devendo.Id, 25m);
            ContaDoPedidoComBaixa.Semear(gravar, outra.Id, devendo.Id, 30m); // mesmo OrigemRefId, outra empresa
            await gravar.SaveChangesAsync();
        }
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);

        var r = await new PedidosResumoQuery(db).ResumirAsync(new FiltroDosPedidos(empresa.Id), Agora);

        r.AReceberValor.Should().Be(75m, "o quitado pela baixa da conta não deve nada; o outro deve 100 menos os 25 da conta dele, não os 30 da alheia");
        r.AReceberPedidos.Should().Be(1);
    }

    [SkippableFact]
    public async Task SinaisDizemCobrancaPagaESaldoDoPedido()
    {
        // #3611: a lista decide "cancelar exige gerência" pela regra do cancelamento (pago, cobrança paga ou alocado).
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");
        var empresa = Empresa.Criar("Sinais pagamento #3611", Documento());
        var cliente = Cliente.Criar(empresa.Id, "Cris Sinais 3611");
        var origem = NovoPedido(empresa.Id, cliente, StatusPedidoMapper.Entregue, 40m, Agora.AddDays(-5), pago: 40m);
        var soCupom = NovoPedido(empresa.Id, cliente, StatusPedidoMapper.Aguardando, 30m, Agora.AddHours(-3));
        var devolvido = NovoPedido(empresa.Id, cliente, StatusPedidoMapper.Aguardando, 30m, Agora.AddHours(-2));
        var comCobranca = NovoPedido(empresa.Id, cliente, StatusPedidoMapper.Aguardando, 30m, Agora.AddHours(-1));
        // #3615: pago e devolvido à mão: nada fica alocado, falta o total de novo.
        var estornado = NovoPedido(empresa.Id, cliente, StatusPedidoMapper.Aguardando, 30m, Agora.AddHours(-1), pago: 30m);
        var cupom = CreditoClienteComanda.Criar(empresa.Id, cliente.Id, origem.Id, Guid.NewGuid(), 20m, Agora.AddDays(-4));
        cupom.Usar(soCupom.Id, 13m, Agora.AddHours(-3));
        // Cupom usado no pedido e devolvido como crédito dele na alteração da comanda: o alocado não sobe.
        var credito = CreditoClienteComanda.Criar(empresa.Id, cliente.Id, devolvido.Id, Guid.NewGuid(), 7m, Agora.AddHours(-1));
        cupom.Usar(devolvido.Id, 7m, Agora.AddHours(-2));
        var paga = CobrancaPedido.CriarNaEntrega(empresa.Id, comCobranca.Id, 30m, Agora.AddHours(-1));
        paga.MarcarPaga("pg-3611", 30m, "dinheiro", Agora);

        await using (var gravar = fixture.CreateDbContext())
        {
            using var bypass = gravar.UseRowLevelSecurityBypass();
            await gravar.Database.MigrateAsync();
            gravar.Empresas.Add(empresa);
            gravar.Clientes.Add(cliente);
            gravar.Pedidos.AddRange(origem, soCupom, devolvido, comCobranca, estornado);
            var saida = MovimentoCaixa.Criar(empresa.Id, "saida", 30m);
            gravar.Set<MovimentoCaixa>().Add(saida);
            gravar.Set<PedidoEstornoManual>().Add(new() { Id = saida.Id, EmpresaId = empresa.Id, PedidoId = estornado.Id,
                PagamentoId = estornado.Pagamentos.Single().Id, Valor = 30m, Metodo = "pix", Motivo = "Fixture local",
                Referencia = "teste", UsuarioId = Guid.NewGuid(), RegistradoEm = Agora });
            gravar.Set<CreditoClienteComanda>().AddRange(cupom, credito);
            gravar.Set<CobrancaPedido>().Add(paga);
            await gravar.SaveChangesAsync();
        }
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);

        var sinais = await new PedidosResumoQuery(db).SinaisAsync(empresa.Id, [origem.Id, soCupom.Id, devolvido.Id, comCobranca.Id, estornado.Id]);

        sinais[soCupom.Id].Saldo!.Alocado.Should().Be(13m);
        sinais[soCupom.Id].CobrancaPaga.Should().BeFalse();
        sinais[devolvido.Id].Saldo!.Alocado.Should().Be(0m, "7 usados menos 7 devolvidos como crédito");
        sinais[origem.Id].Saldo!.ConvertidoEmCupom.Should().Be(20m, "o pedido de origem emitiu o cupom");
        sinais[origem.Id].Saldo!.Recebido.Should().Be(40m);
        sinais[estornado.Id].Saldo!.Recebido.Should().Be(30m);
        sinais[estornado.Id].Saldo!.Devolvido.Should().Be(30m);
        sinais[estornado.Id].Saldo!.Alocado.Should().Be(0m, "o que entrou voltou à mão");
        sinais[comCobranca.Id].CobrancaPaga.Should().BeTrue();
    }

    private static string Documento() => Guid.NewGuid().ToString("N")[..14];

    private static Pedido NovoPedido(Guid empresaId, Cliente? cliente, string status, decimal total, DateTime criadoEm,
        decimal pago = 0m, DateTime? agendado = null, (string Nome, decimal Quantidade)[]? itens = null)
    {
        var p = EasyStock.Domain.Entities.Pedido.Criar(empresaId, cliente, origem: "whatsapp");
        p.Status = status;
        p.Total = Dinheiro.FromDecimal(total);
        p.CriadoEm = criadoEm;
        p.AgendadoParaEm = agendado;
        var minuto = 0;
        foreach (var (nome, quantidade) in itens ?? [])
            p.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = p.Id, Nome = nome, Quantidade = quantidade, PrecoUnitario = 1m, Subtotal = quantidade, CriadoEm = criadoEm.AddMinutes(minuto++) });
        if (pago > 0m)
            p.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = p.Id, Metodo = "pix", Valor = pago,
                Referencia = Guid.NewGuid().ToString("N")[..24], PagoEm = criadoEm });
        return p;
    }

    private static PedidoEvento Evento(Pedido p, string statusNovo, DateTime em) =>
        new() { Id = Guid.NewGuid(), PedidoId = p.Id, Tipo = "status_alterado", StatusNovo = statusNovo, OcorridoEm = em };
}
