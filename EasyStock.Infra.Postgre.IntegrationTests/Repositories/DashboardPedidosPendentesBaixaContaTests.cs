using EasyStock.Application.UseCases.Caixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3802: a lista de pendentes do dashboard desconta a baixa da conta a receber do pedido (mesma regra do saldo do pedido):
/// pedido de 100 com 40 baixados na conta e 60 no pedido não deve nada. Tudo lido de volta do banco.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class DashboardPedidosPendentesBaixaContaTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task Pedido_com_40_na_conta_e_60_no_pedido_sai_da_lista_de_pendentes()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var pedido = await SemearAsync(empresa, valorNoPedido: 60m, baixaNaConta: 40m);

        (await LerPendentesAsync(empresa)).Should().NotContain(p => p.Id == pedido.Id);
    }

    [SkippableFact]
    public async Task Pedido_com_40_na_conta_sem_pagamento_no_pedido_segue_pendente_com_60_em_aberto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var pedido = await SemearAsync(empresa, valorNoPedido: 0m, baixaNaConta: 40m);

        var item = (await LerPendentesAsync(empresa)).Should().ContainSingle(p => p.Id == pedido.Id).Subject;
        item.EmAberto.Should().Be(60m);
        item.TotalPago.Should().Be(40m);
    }

    [SkippableFact]
    public async Task Pedido_com_30_no_pedido_e_40_na_conta_segue_pendente_com_30_em_aberto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var pedido = await SemearAsync(empresa, valorNoPedido: 30m, baixaNaConta: 40m);

        var item = (await LerPendentesAsync(empresa)).Should().ContainSingle(p => p.Id == pedido.Id).Subject;
        item.EmAberto.Should().Be(30m);
        item.TotalPago.Should().Be(70m);
    }

    [SkippableFact]
    public async Task Baixa_da_conta_de_outra_empresa_nao_abate_o_pedido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var pedido = await SemearAsync(empresa, valorNoPedido: 0m, baixaNaConta: 0m);
        var outra = Guid.NewGuid();
        await SemearContaAsync(outra, pedido.Id, 40m);

        (await LerPendentesAsync(empresa)).Should().ContainSingle(p => p.Id == pedido.Id).Which.EmAberto.Should().Be(100m);
    }

    private async Task<IReadOnlyList<EasyStock.Application.Ports.Output.Persistence.PedidoPendenteResumo>> LerPendentesAsync(Guid empresa)
    {
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa);
        var repo = new AnalyticsRepository(leitura, new CaixaSaldoCalculator(new CaixaRepository(leitura)));
        return await repo.GetPedidosPendentesAsync(empresa, 30);
    }

    private async Task<Pedido> SemearAsync(Guid empresa, decimal valorNoPedido, decimal baixaNaConta)
    {
        var pedido = Pedido.Criar(empresa);
        pedido.Status = "aguardando";
        pedido.Total = Dinheiro.FromDecimal(100m);
        if (valorNoPedido > 0m)
            pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = valorNoPedido, PagoEm = DateTime.UtcNow });
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresa);
            db.Empresas.Add(new Empresa { Id = empresa, Nome = "Empresa Dash", Documento = empresa.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
            db.Pedidos.Add(pedido);
            await db.SaveChangesAsync();
        }
        if (baixaNaConta > 0m) await SemearContaAsync(empresa, pedido.Id, baixaNaConta, criarEmpresa: false);
        return pedido;
    }

    private async Task SemearContaAsync(Guid empresa, Guid pedidoId, decimal baixa, bool criarEmpresa = true)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        if (criarEmpresa)
            db.Empresas.Add(new Empresa { Id = empresa, Nome = "Outra Dash", Documento = empresa.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        var categoria = CategoriaFinanceira.Criar(empresa, "Rec", TipoCategoriaFinanceira.Receita);
        db.CategoriasFinanceiras.Add(categoria);
        var conta = ContaReceber.Criar(empresa, null, categoria.Id, "Pedido", DateTime.UtcNow.Date,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedidoId);
        conta.AdicionarParcela(1, 100m, DateTime.UtcNow.Date.AddDays(7));
        conta.Emitir();
        var pagamento = PagamentoParcela.CriarConfirmado(empresa, TipoLadoFinanceiro.Receber, baixa, "pix", DateTime.UtcNow);
        conta.Parcelas.Single().RegistrarPagamento(pagamento, DateTime.UtcNow);
        conta.AtualizarStatusPorParcelas();
        db.ContasReceber.Add(conta);
        db.Add(pagamento);
        await db.SaveChangesAsync();
    }
}
