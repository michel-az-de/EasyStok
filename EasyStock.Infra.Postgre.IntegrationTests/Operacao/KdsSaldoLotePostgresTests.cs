using System.Data.Common;
using EasyStock.Api.Services.Impressao;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Operacao.Impressao;
using EasyStock.Application.UseCases.Operacao.Kds;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Notifications.Templating;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Operacao;

[Collection("PostgreSqlTestCollection")]
public sealed class KdsSaldoLotePostgresTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Uma_e_duzentas_comandas_usam_a_mesma_quantidade_de_consultas_e_preservam_filtro_de_linha()
    {
        Disponivel();
        var empresa = Guid.NewGuid();
        await using var seed = fixture.CreateDbContext();
        seed.SetMobileTenantContext(empresa);
        seed.Empresas.Add(NovaEmpresa(empresa));
        var primeiro = NovoPedido(empresa);
        seed.Pedidos.Add(primeiro);
        await seed.SaveChangesAsync();

        var contador = new ContadorConsultas();
        await using var leitura = Contexto(contador);
        leitura.SetMobileTenantContext(empresa);
        var queries = new KdsPedidoQueries(leitura);
        var hoje = HorarioBrasil.Hoje();
        (await queries.ListarAsync(empresa, [StatusPedidoMapper.Aguardando], hoje, hoje)).Should().ContainSingle();
        var uma = contador.Total;
        uma.Should().Be(11, "três leituras do agregado, uma de janelas, uma das comandas das conversas (#1883) e seis totais financeiros em lote (#3802: com o recebido pela conta do pedido)");

        for (var i = 1; i < 200; i++) seed.Pedidos.Add(NovoPedido(empresa, linha: "paraServir"));
        await seed.SaveChangesAsync();
        contador.Total = 0;
        var pagina = await queries.ListarAsync(empresa, [StatusPedidoMapper.Aguardando], hoje, hoje);
        pagina.Should().HaveCount(200);
        pagina.Should().OnlyContain(p => p.AReceber == 100m);
        contador.Total.Should().Be(uma);

        contador.Total = 0;
        var cards = await new ListarPedidosKdsUseCase(queries, TimeProvider.System)
            .ExecuteAsync(new(empresa, Linha: "preparar_em_casa", Data: hoje));
        cards.Should().ContainSingle().Which.Id.Should().Be(primeiro.Id);
        cards.Single().AReceber.Should().Be(100m);
        contador.Total.Should().Be(uma, "o mapeamento e o filtro de linha não fazem consultas por cartão");
    }

    [SkippableFact]
    public async Task Lote_equivale_ao_saldo_individual_com_legado_estornos_creditos_e_isolamento_explicito()
    {
        Disponivel();
        var empresa = Guid.NewGuid();
        var outra = Guid.NewGuid();
        // SuperAdmin ignora filtros globais: a prova depende dos WHERE EmpresaId da leitura.
        await using var db = Contexto(superAdmin: true);
        db.Empresas.AddRange(NovaEmpresa(empresa), NovaEmpresa(outra));
        var cliente = Cliente.Criar(empresa, "Cliente do saldo em lote");
        db.Clientes.Add(cliente);
        var pedido = NovoPedido(empresa);
        var origem = NovoPedido(empresa);
        origem.Status = StatusPedidoMapper.Cancelado;
        var estrangeiro = NovoPedido(outra);
        db.Pedidos.AddRange(pedido, origem, estrangeiro);
        var basePagamento = Pagar(pedido, 50m);
        var legado = Pagar(pedido, 10m);
        var confirmado = Pagar(pedido, 20m);
        var pendente = Pagar(pedido, 10m);
        var recusado = Pagar(pedido, 10m);
        foreach (var p in new[] { legado, confirmado, pendente, recusado }) CobrancaEstornada(db, empresa, pedido, p);
        Online(db, empresa, pedido, confirmado, 7m, PedidoEstornoOnline.Confirmado);
        Online(db, empresa, pedido, pendente, 5m, PedidoEstornoOnline.Pendente);
        Online(db, empresa, pedido, recusado, 2m, PedidoEstornoOnline.Recusado);
        Manual(db, empresa, pedido, basePagamento, 3m);
        db.Set<CreditoClienteComanda>().Add(CreditoClienteComanda.Criar(empresa, cliente.Id, pedido.Id, Guid.NewGuid(), 4m, DateTime.UtcNow));
        var usado = CreditoClienteComanda.Criar(empresa, cliente.Id, origem.Id, Guid.NewGuid(), 6m, DateTime.UtcNow);
        usado.Usar(pedido.Id, 6m, DateTime.UtcNow);
        db.Set<CreditoClienteComanda>().Add(usado);

        // Linhas estrangeiras referindo os mesmos IDs não podem alterar nenhuma parcela.
        Online(db, outra, pedido, confirmado, 40m, PedidoEstornoOnline.Confirmado);
        Online(db, outra, pedido, legado, 40m, PedidoEstornoOnline.Pendente);
        Manual(db, outra, pedido, basePagamento, 40m);
        CobrancaEstornada(db, outra, pedido, basePagamento);
        var creditoAlheio = CreditoClienteComanda.Criar(outra, cliente.Id, pedido.Id, Guid.NewGuid(), 40m, DateTime.UtcNow);
        creditoAlheio.Usar(pedido.Id, 20m, DateTime.UtcNow);
        db.Set<CreditoClienteComanda>().Add(creditoAlheio);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saldos = new SaldoFinanceiroPedido(new PedidoRepository(db), new EstornoOnlineRepository(db), new CreditoClienteComandaRepository(db), new ContaReceberRepository(db));
        var saldo = await saldos.ConsultarAsync(empresa, pedido.Id, 100m, CancellationToken.None);
        saldo.Should().Be(new SaldoFinanceiroComanda(100m, 20m, 4m, 6m, 5m));
        var hoje = HorarioBrasil.Hoje();
        var lote = await new KdsPedidoQueries(db).ListarAsync(empresa, [StatusPedidoMapper.Aguardando], hoje, hoje);
        var lido = lote.Should().ContainSingle().Which;
        lido.Id.Should().Be(pedido.Id);
        lido.AReceber.Should().Be(18m).And.Be(await saldos.AReceberAsync(empresa, pedido.Id, 100m, 100m, CancellationToken.None));
        var outroLote = await new KdsPedidoQueries(db).ListarAsync(outra, [StatusPedidoMapper.Aguardando], hoje, hoje);
        outroLote.Should().ContainSingle().Which.Id.Should().Be(estrangeiro.Id);
        outroLote.Single().AReceber.Should().Be(100m);
    }

    [SkippableFact]
    public async Task Saldo_zero_pagamento_excedente_e_credito_aplicado_conservam_equivalencia()
    {
        Disponivel();
        var empresa = Guid.NewGuid();
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.Empresas.Add(NovaEmpresa(empresa));
        var cliente = Cliente.Criar(empresa, "Cliente do cupom");
        db.Clientes.Add(cliente);
        var semTotal = NovoPedido(empresa, total: 0m);
        var excedente = NovoPedido(empresa);
        var cupom = NovoPedido(empresa);
        var origem = NovoPedido(empresa);
        origem.Status = StatusPedidoMapper.Cancelado;
        db.Pedidos.AddRange(semTotal, excedente, cupom, origem);
        Manual(db, empresa, semTotal, Pagar(semTotal, 1m), 2m);
        Pagar(excedente, 120m);
        Pagar(cupom, 25m);
        var credito = CreditoClienteComanda.Criar(empresa, cliente.Id, origem.Id, Guid.NewGuid(), 75m, DateTime.UtcNow);
        credito.Usar(cupom.Id, 75m, DateTime.UtcNow);
        db.Set<CreditoClienteComanda>().Add(credito);
        await db.SaveChangesAsync();
        var saldos = new SaldoFinanceiroPedido(new PedidoRepository(db), new EstornoOnlineRepository(db), new CreditoClienteComandaRepository(db), new ContaReceberRepository(db));
        var hoje = HorarioBrasil.Hoje();
        var lote = await new KdsPedidoQueries(db).ListarAsync(empresa, [StatusPedidoMapper.Aguardando], hoje, hoje);
        lote.Should().HaveCount(3);
        foreach (var pedido in new[] { semTotal, excedente, cupom })
            lote.Single(p => p.Id == pedido.Id).AReceber.Should().Be(0m)
                .And.Be(await saldos.AReceberAsync(pedido, CancellationToken.None));
    }

    // #3802: o lote desconta a baixa da conta a receber do pedido, igual à leitura individual, e só a da própria empresa.
    [SkippableFact]
    public async Task Lote_desconta_a_baixa_da_conta_do_pedido_igual_ao_individual_e_ignora_a_conta_de_outra_empresa()
    {
        Disponivel();
        var empresa = Guid.NewGuid();
        var outra = Guid.NewGuid();
        await using var db = Contexto(superAdmin: true);
        db.Empresas.AddRange(NovaEmpresa(empresa), NovaEmpresa(outra));
        var pedido = NovoPedido(empresa);
        db.Pedidos.Add(pedido);
        Pagar(pedido, 60m);
        ContaDoPedidoComBaixa.Semear(db, empresa, pedido.Id, 25m);
        ContaDoPedidoComBaixa.Semear(db, outra, pedido.Id, 30m); // mesmo OrigemRefId, outra empresa: não pode entrar na conta
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saldos = new SaldoFinanceiroPedido(new PedidoRepository(db), new EstornoOnlineRepository(db), new CreditoClienteComandaRepository(db), new ContaReceberRepository(db));
        var individual = await saldos.ConsultarAsync(empresa, pedido.Id, 60m, CancellationToken.None);
        individual.RecebidoPelaConta.Should().Be(25m);
        var hoje = HorarioBrasil.Hoje();
        var lote = await new KdsPedidoQueries(db).ListarAsync(empresa, [StatusPedidoMapper.Aguardando], hoje, hoje);
        lote.Should().ContainSingle().Which.AReceber.Should().Be(15m).And.Be(await saldos.AReceberAsync(empresa, pedido.Id, 100m, 60m, CancellationToken.None));
    }

    // #4202: o papel que vai com o entregador cobra o valor que o KDS mostra, lidos do mesmo pedido de R$ 100,00.
    [SkippableFact]
    public Task Papel_desconta_o_cupom_igual_ao_KDS() => PapelCobraAsync(0m, (db, empresa, pedido) => PagarComCupom(db, empresa, pedido));

    [SkippableFact]
    public Task Papel_desconta_a_baixa_parcial_da_conta_igual_ao_KDS() => PapelCobraAsync(75m, (db, empresa, pedido) =>
        ContaDoPedidoComBaixa.Semear(db, empresa, pedido.Id, 25m));

    [SkippableFact]
    public Task Papel_volta_a_cobrar_o_que_foi_devolvido_igual_ao_KDS() => PapelCobraAsync(50m, (db, empresa, pedido) =>
        Manual(db, empresa, pedido, Pagar(pedido, 100m), 50m));

    [SkippableFact]
    public Task Papel_e_KDS_nao_cobram_o_quitado_do_historico() => PapelCobraAsync(0m, (_, _, pedido) =>
    {
        pedido.Status = StatusPedidoMapper.Entregue;
        pedido.MarcarQuitadoHistorico(DateTime.UtcNow);
    });

    [SkippableFact]
    public Task Papel_e_KDS_nao_cobram_o_pedido_pago_por_inteiro() => PapelCobraAsync(0m, (_, _, pedido) => Pagar(pedido, 100m));

    // O cancelado não aparece no KDS: devolver o dinheiro dele não reabre a cobrança no papel.
    [SkippableFact]
    public Task Papel_do_cancelado_com_o_dinheiro_devolvido_nao_volta_a_cobrar() => PapelCobraAsync(0m, (db, empresa, pedido) =>
    {
        pedido.Status = StatusPedidoMapper.Cancelado;
        Manual(db, empresa, pedido, Pagar(pedido, 100m), 100m);
    }, apareceNoKds: false);

    // Cancelar põe o cupom usado de volta na carteira, com origem no próprio pedido (EfeitosCancelamentoPedido).
    [SkippableFact]
    public Task Papel_do_cancelado_com_o_cupom_de_volta_na_carteira_nao_volta_a_cobrar() => PapelCobraAsync(0m, (db, empresa, pedido) =>
    {
        pedido.Status = StatusPedidoMapper.Cancelado;
        db.Add(CreditoClienteComanda.Criar(empresa, PagarComCupom(db, empresa, pedido), pedido.Id, pedido.Id, 75m, DateTime.UtcNow));
    }, apareceNoKds: false);

    /// <summary>R$ 25,00 pagos e R$ 75,00 no cupom de outro pedido. Devolve o cliente, dono do cupom.</summary>
    private static Guid PagarComCupom(EasyStockDbContext db, Guid empresa, Pedido pedido)
    {
        var cliente = Cliente.Criar(empresa, "Cliente do cupom");
        var origem = NovoPedido(empresa);
        origem.Status = StatusPedidoMapper.Cancelado;
        Pagar(pedido, 25m);
        var credito = CreditoClienteComanda.Criar(empresa, cliente.Id, origem.Id, Guid.NewGuid(), 75m, DateTime.UtcNow);
        credito.Usar(pedido.Id, 75m, DateTime.UtcNow);
        db.AddRange(cliente, origem, credito);
        return cliente.Id;
    }

    private async Task PapelCobraAsync(decimal esperado, Action<EasyStockDbContext, Guid, Pedido> preparar, bool apareceNoKds = true)
    {
        Disponivel();
        var empresa = Guid.NewGuid();
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.Empresas.Add(NovaEmpresa(empresa));
        var pedido = NovoPedido(empresa);
        db.Pedidos.Add(pedido);
        preparar(db, empresa, pedido);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var papel = (await new MontarPedidoImpressoUseCase(new PedidoImpressoQueries(db), TimeProvider.System).ExecuteAsync(new(empresa, pedido.Id)))!;
        var html = new PedidoImpressoHtml(new ScribanRenderer(NullLogger<ScribanRenderer>.Instance));
        var viaDoEntregador = await html.RenderizarAsync(papel, PedidoImpressoHtml.Entrega, ImpressoHtml.A4, "https://api.test");
        var viaDaCliente = await html.RenderizarAsync(papel, PedidoImpressoHtml.Pedido, ImpressoHtml.A4, "https://api.test");

        using var _ = new AssertionScope();
        papel.Cobranca.Saldo.Should().Be(esperado);
        viaDoEntregador.Should().Contain(esperado == 0m ? "Nada. Já está pago." : $"RECEBER R$ {esperado},00");
        viaDaCliente.Should().Contain(esperado == 0m ? "Tudo pago" : $"Falta R$ {esperado},00, a acertar na entrega");
        if (!apareceNoKds) return;
        var hoje = HorarioBrasil.Hoje();
        (await new KdsPedidoQueries(db).ListarAsync(empresa, [pedido.Status], hoje, hoje))
            .Should().ContainSingle(p => p.Id == pedido.Id).Which.AReceber.Should().Be(esperado, "o papel e o KDS cobram o mesmo valor");
    }

    private void Disponivel() => Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");

    private EasyStockDbContext Contexto(ContadorConsultas? contador = null, bool superAdmin = false)
    {
        var options = new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString);
        if (contador is not null) options.AddInterceptors(contador);
        var user = Substitute.For<ICurrentUserAccessor>();
        user.IsAuthenticated.Returns(superAdmin);
        user.Nivel.Returns(superAdmin ? NivelAcesso.SuperAdmin : NivelAcesso.Operador);
        return new(options.Options, user);
    }

    private static Empresa NovaEmpresa(Guid id) => new()
    { Id = id, Nome = "Empresa do saldo KDS", Documento = id.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow };

    private static Pedido NovoPedido(Guid empresa, decimal total = 100m, string linha = "prepararEmCasa")
    {
        var pedido = Pedido.Criar(empresa);
        pedido.Status = StatusPedidoMapper.Aguardando;
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Lasanha", Quantidade = 1,
            PrecoUnitario = total, Subtotal = total, LinhaSnapshot = linha, CriadoEm = DateTime.UtcNow });
        pedido.RecalcularTotal();
        return pedido;
    }

    private static PedidoPagamento Pagar(Pedido pedido, decimal valor)
    {
        var p = new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Valor = valor, Metodo = "pix",
            Referencia = Guid.NewGuid().ToString("N")[..24], PagoEm = DateTime.UtcNow };
        pedido.Pagamentos.Add(p);
        return p;
    }

    private static void CobrancaEstornada(EasyStockDbContext db, Guid empresa, Pedido pedido, PedidoPagamento p)
    {
        var agora = DateTime.UtcNow;
        var c = CobrancaPedido.CriarOnline(empresa, pedido.Id, p.Valor, $"pref-{Guid.NewGuid():N}", "https://mp.test/nao-enviar",
            agora.AddHours(1), 1, agora);
        c.MarcarPaga(p.Referencia!, p.Valor, p.Metodo, agora);
        c.MarcarEstornada("Fixture local", agora);
        db.CobrancasPedido.Add(c);
    }

    private static void Online(EasyStockDbContext db, Guid empresa, Pedido pedido, PedidoPagamento p, decimal valor, string situacao)
    {
        var movimento = situacao == PedidoEstornoOnline.Confirmado ? MovimentoCaixa.Criar(empresa, "saida", valor) : null;
        if (movimento is not null) db.Set<MovimentoCaixa>().Add(movimento);
        db.Set<PedidoEstornoOnline>().Add(new() { Id = Guid.NewGuid(), EmpresaId = empresa, PedidoId = pedido.Id,
            PagamentoId = p.Id, PagamentoExternoId = p.Referencia!, Valor = valor, Motivo = "Fixture local", Situacao = situacao,
            CriadoEm = DateTime.UtcNow, ConfirmadoEm = movimento is null ? null : DateTime.UtcNow, MovimentoCaixaId = movimento?.Id });
    }

    private static void Manual(EasyStockDbContext db, Guid empresa, Pedido pedido, PedidoPagamento p, decimal valor)
    {
        var movimento = MovimentoCaixa.Criar(empresa, "saida", valor);
        db.Set<MovimentoCaixa>().Add(movimento);
        db.Set<PedidoEstornoManual>().Add(new() { Id = movimento.Id, EmpresaId = empresa, PedidoId = pedido.Id, PagamentoId = p.Id,
            Valor = valor, Metodo = "pix", Motivo = "Fixture local", Referencia = "teste", UsuarioId = Guid.NewGuid(), RegistradoEm = DateTime.UtcNow });
    }

    private sealed class ContadorConsultas : DbCommandInterceptor
    {
        public int Total { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Total++;
            return ValueTask.FromResult(result);
        }
    }
}
