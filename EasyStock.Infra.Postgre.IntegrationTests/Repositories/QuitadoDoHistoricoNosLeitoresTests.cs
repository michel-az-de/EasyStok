using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.Operacao.Impressao;
using EasyStock.Domain.Entities;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #2813: o entregue importado do histórico entra com a marca de quitado, sem pagamento, caixa nem conta a receber.
/// Os leitores que tiram "pendente" de total menos pago não podem tratá-lo como devedor: o dashboard (consulta traduzida
/// para SQL) e o impresso. O pedido entregue sem a marca e sem pagamento segue pendente nos dois.
/// O contador "entregue sem venda" do dashboard também o ignora: o importado nunca tem venda, por desenho.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class QuitadoDoHistoricoNosLeitoresTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Dashboard_nao_lista_como_pendente_o_entregue_quitado_no_historico()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresa, quitado, semMarca) = await GravarParDeEntreguesAsync();

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));
        var pendentes = await repo.GetPedidosPendentesAsync(empresa, 30);

        pendentes.Select(p => p.Id).Should().NotContain(quitado, "o histórico já foi pago na origem: não há saldo em aberto")
            .And.Contain(semMarca, "sem a marca o entregue sem pagamento segue pendente");
        pendentes.Single(p => p.Id == semMarca).EmAberto.Should().Be(45m);
    }

    [SkippableFact]
    public async Task Impresso_sai_como_pago_para_o_entregue_quitado_no_historico_e_nao_pago_para_o_sem_marca()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresa, quitado, semMarca) = await GravarParDeEntreguesAsync();

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var montar = new MontarPedidoImpressoUseCase(new PedidoImpressoQueries(leitura), TimeProvider.System);

        var doHistorico = await montar.ExecuteAsync(new MontarPedidoImpressoInput(empresa, quitado));
        var comum = await montar.ExecuteAsync(new MontarPedidoImpressoInput(empresa, semMarca));

        doHistorico!.Cobranca.Pago.Should().BeTrue("a reimpressão do histórico não pode sair cobrando de novo");
        doHistorico.Cobranca.Recebido.Should().Be(0m, "a marca quita o pedido, mas não inventa pagamento");
        comum!.Cobranca.Pago.Should().BeFalse("sem a marca o entregue sem pagamento segue a receber");
    }

    [SkippableFact]
    public async Task Dashboard_nao_conta_como_entregue_sem_venda_o_entregue_quitado_no_historico()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var doHistorico = await GravarEmpresaComUmEntregueAsync(quitadoNoHistorico: true);
        var comum = await GravarEmpresaComUmEntregueAsync(quitadoNoHistorico: false);

        (await ContarEntreguesSemVendaAsync(doHistorico)).Should().Be(0,
            "o entregue do histórico nunca tem venda, por desenho: não é um entregue sem venda");
        (await ContarEntreguesSemVendaAsync(comum)).Should().Be(1, "sem a marca o entregue sem venda segue contado");
    }

    private async Task<int> ContarEntreguesSemVendaAsync(Guid empresa)
    {
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));
        return await repo.GetEntreguesSemVendaCountAsync(empresa, 30);
    }

    private async Task<Guid> GravarEmpresaComUmEntregueAsync(bool quitadoNoHistorico)
    {
        var empresa = Guid.NewGuid();
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.Empresas.Add(NovaEmpresa(empresa));
        var entregue = Entregue(empresa, 80m);
        if (quitadoNoHistorico) entregue.MarcarQuitadoHistorico(DateTime.UtcNow);
        db.Pedidos.Add(entregue);
        await db.SaveChangesAsync();
        return empresa;
    }

    // #3802: o impresso do entregador desconta o que entrou pela baixa da conta a receber do pedido.
    [SkippableFact]
    public async Task Impresso_desconta_a_baixa_da_conta_do_pedido_e_ignora_a_de_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var outra = Guid.NewGuid();
        Guid quitadoPelaConta, devendo;
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresa);
            db.Empresas.AddRange(NovaEmpresa(empresa), NovaEmpresa(outra));
            var a = Entregue(empresa, 100m);
            a.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = a.Id, Metodo = "dinheiro", Valor = 60m, PagoEm = DateTime.UtcNow });
            var b = Entregue(empresa, 100m);
            db.Pedidos.AddRange(a, b);
            ContaDoPedidoComBaixa.Semear(db, empresa, a.Id, 40m);
            ContaDoPedidoComBaixa.Semear(db, empresa, b.Id, 25m);
            ContaDoPedidoComBaixa.Semear(db, outra, b.Id, 30m); // mesmo OrigemRefId, outra empresa
            await db.SaveChangesAsync();
            (quitadoPelaConta, devendo) = (a.Id, b.Id);
        }

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var montar = new MontarPedidoImpressoUseCase(new PedidoImpressoQueries(leitura), TimeProvider.System);

        var pago = await montar.ExecuteAsync(new MontarPedidoImpressoInput(empresa, quitadoPelaConta));
        var aberto = await montar.ExecuteAsync(new MontarPedidoImpressoInput(empresa, devendo));

        pago!.Cobranca.Pago.Should().BeTrue("60 do pedido e 40 da baixa da conta quitam os 100");
        pago.Cobranca.Recebido.Should().Be(60m, "o recebido do pedido segue só com os pagamentos dele");
        aberto!.Cobranca.Pago.Should().BeFalse("só os 25 da conta do próprio pedido contam; os 30 da conta alheia não");
    }

    private static Empresa NovaEmpresa(Guid id) => new()
    {
        Id = id,
        Nome = "Empresa Historico",
        Documento = id.ToString("N")[..14],
        CriadoEm = DateTime.UtcNow,
        AlteradoEm = DateTime.UtcNow,
    };

    private async Task<(Guid Empresa, Guid Quitado, Guid SemMarca)> GravarParDeEntreguesAsync()
    {
        var empresa = Guid.NewGuid();
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.Empresas.Add(NovaEmpresa(empresa));
        var quitado = Entregue(empresa, 80m);
        quitado.MarcarQuitadoHistorico(DateTime.UtcNow);
        var semMarca = Entregue(empresa, 45m);
        db.Pedidos.AddRange(quitado, semMarca);
        await db.SaveChangesAsync();
        return (empresa, quitado.Id, semMarca.Id);
    }

    private static Pedido Entregue(Guid empresaId, decimal total)
    {
        var pedido = Pedido.Criar(empresaId);
        pedido.Status = "entregue";
        pedido.Total = Dinheiro.FromDecimal(total);
        return pedido;
    }
}
