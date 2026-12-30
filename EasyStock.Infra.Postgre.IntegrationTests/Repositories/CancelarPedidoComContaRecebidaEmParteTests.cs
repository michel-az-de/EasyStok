using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #4031: pedido cancelado com a conta a receber recebida em parte fecha a conta no recebido, sem nada a cobrar e sem
/// movimento de caixa novo; o estorno da baixa depois nao reabre a cobranca. Tudo lido de volta do banco com contexto novo.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class CancelarPedidoComContaRecebidaEmParteTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly Guid Usuario = Guid.NewGuid();

    private sealed record Semente(Guid EmpresaId, Guid PedidoId, Guid ContaId, Guid[] ParcelaIds, Guid PagamentoId);

    // Pedido de 100 sem pagamento proprio; conta com as parcelas dadas e a baixa de cada uma (0 = sem baixa).
    private async Task<Semente> SemearAsync(params (decimal Valor, decimal Baixa, string? Txid)[] parcelas)
    {
        await using var db = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Emp", Documento = empresaId.ToString("N")[..14],
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
        });
        var categoria = CategoriaFinanceira.Criar(empresaId, "Rec", TipoCategoriaFinanceira.Receita);
        db.CategoriasFinanceiras.Add(categoria);
        var pedido = Pedido.Criar(empresaId);
        pedido.Itens.Add(new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Item", Quantidade = 1,
            PrecoUnitario = 100m, Subtotal = 100m, CriadoEm = DateTime.UtcNow
        });
        pedido.RecalcularTotal();
        db.Pedidos.Add(pedido);
        var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Pedido", DateTime.UtcNow.Date,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        var criadas = parcelas.Select((p, i) => conta.AdicionarParcela(i + 1, p.Valor, DateTime.UtcNow.Date.AddDays(7 + i))).ToArray();
        conta.Emitir();
        PagamentoParcela? primeiro = null;
        for (var i = 0; i < parcelas.Length; i++)
        {
            if (parcelas[i].Baixa > 0m)
            {
                var pag = PagamentoParcela.CriarConfirmado(empresaId, TipoLadoFinanceiro.Receber, parcelas[i].Baixa, "dinheiro", DateTime.UtcNow);
                criadas[i].RegistrarPagamento(pag, DateTime.UtcNow);
                primeiro ??= pag;
            }
            if (parcelas[i].Txid is { } txid) criadas[i].AssociarPix(txid, "copia", "qr", DateTime.UtcNow.AddHours(1));
        }
        db.ContasReceber.Add(conta);
        await db.SaveChangesAsync();
        return new Semente(empresaId, pedido.Id, conta.Id, criadas.Select(p => p.Id).ToArray(), primeiro?.Id ?? Guid.Empty);
    }

    private async Task<EfeitosCancelamentoPedido.Resultado> CancelarAsync(Semente s, string motivo = "cliente desistiu")
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var pedido = await db.Pedidos.SingleAsync(p => p.Id == s.PedidoId);
        pedido.Cancelar();
        var efeitos = new EfeitosCancelamentoPedido(new ContaReceberRepository(db), new VagaOcupadaRepository(db),
            NullLogger<EfeitosCancelamentoPedido>.Instance, SaldoDeTeste.Real(db));
        var resultado = await efeitos.AplicarAsync(pedido, motivo, Usuario);
        await db.SaveChangesAsync();
        return resultado;
    }

    private async Task<ContaReceber> LerAsync(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.ContasReceber.AsNoTracking().Include(c => c.Parcelas).SingleAsync(c => c.Id == s.ContaId);
    }

    [SkippableFact]
    public async Task Cancelar_com_baixa_de_40_fecha_a_conta_em_40_sem_caixa_novo_e_limpa_o_pix_do_resto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync((100m, 40m, "txid-resto"));
        var outra = await SemearAsync((100m, 40m, "txid-outra"));

        var r = await CancelarAsync(s);

        var conta = await LerAsync(s);
        conta.Status.Should().Be(StatusContaFinanceira.Paga);
        conta.ValorTotal.Should().Be(40m);
        conta.TotalRecebido.Should().Be(40m);
        conta.Pendente.Should().Be(0m);
        var parcela = conta.Parcelas.Single();
        parcela.Status.Should().Be(StatusParcela.Paga);
        parcela.Valor.Should().Be(40m);
        parcela.EfiTxid.Should().BeNull();
        r.CobrancasPixARemover.Should().ContainSingle().Which.Should().Be(new CobrancaPixObsoleta(s.EmpresaId, s.ParcelaIds[0], "txid-resto"));
        r.Aviso.Should().Contain(40m.ToString("C", Cultura.PtBr));

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var eventos = await db.ContasFinanceirasEventos.AsNoTracking().Where(e => e.ContaReceberId == s.ContaId).ToListAsync();
        eventos.Should().Contain(e => e.TipoEvento == TipoEventoContaFinanceira.ParcelaAjustada && e.UsuarioId == Usuario);
        eventos.Should().Contain(e => e.TipoEvento == TipoEventoContaFinanceira.PixLimpado);
        (await db.MovimentosCaixa.AsNoTracking().CountAsync(m => m.EmpresaId == s.EmpresaId)).Should().Be(0);

        var intocada = await LerAsync(outra);
        intocada.Status.Should().NotBe(StatusContaFinanceira.Paga);
        intocada.Parcelas.Single().EfiTxid.Should().Be("txid-outra");
        intocada.Parcelas.Single().Valor.Should().Be(100m);
    }

    /// <summary>Motivo no limite do CancelarPedidoCommand (500) nao pode estourar o varchar(500) da descricao do evento da conta.</summary>
    [SkippableTheory]
    [InlineData(40)]
    [InlineData(0)]
    public async Task Cancelar_com_motivo_de_500_caracteres_conclui_e_grava_a_descricao_do_evento_dentro_do_limite(int baixa)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync((100m, baixa, null));

        await CancelarAsync(s, new string('m', 500));

        var conta = await LerAsync(s);
        conta.Status.Should().Be(baixa > 0 ? StatusContaFinanceira.Paga : StatusContaFinanceira.Cancelada);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var eventos = await db.ContasFinanceirasEventos.AsNoTracking().Where(e => e.ContaReceberId == s.ContaId).ToListAsync();
        eventos.Should().NotBeEmpty().And.OnlyContain(e => e.Descricao!.Length <= 500);
    }

    [SkippableFact]
    public async Task Duas_parcelas_uma_paga_e_outra_aberta_fecham_no_pago_e_cancelam_a_aberta()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync((50m, 50m, null), (50m, 0m, "txid-segunda"));

        var r = await CancelarAsync(s);

        var conta = await LerAsync(s);
        conta.Status.Should().Be(StatusContaFinanceira.Paga);
        conta.ValorTotal.Should().Be(50m);
        conta.Parcelas.Single(p => p.Numero == 1).Status.Should().Be(StatusParcela.Paga);
        var segunda = conta.Parcelas.Single(p => p.Numero == 2);
        segunda.Status.Should().Be(StatusParcela.Cancelada);
        segunda.EfiTxid.Should().BeNull();
        r.CobrancasPixARemover.Should().ContainSingle(p => p.Txid == "txid-segunda" && p.EmpresaId == s.EmpresaId);
    }

    [SkippableFact]
    public async Task Estorno_da_baixa_depois_do_cancelamento_nao_reabre_a_cobranca()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var s = await SemearAsync((100m, 40m, null));
        await CancelarAsync(s);

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var saldos = new SaldoFinanceiroPedido(new PedidoRepository(db), new EstornoOnlineRepository(db),
                new CreditoClienteComandaRepository(db), new ContaReceberRepository(db));
            var uc = new EstornarPagamentoParcelaReceberUseCase(new ContaReceberRepository(db), new CaixaRepository(db), db,
                NullLogger<EstornarPagamentoParcelaReceberUseCase>.Instance, saldos, new PedidoRepository(db));
            (await uc.ExecuteAsync(new EstornarPagamentoParcelaReceberCommand(s.EmpresaId, s.ParcelaIds[0], s.PagamentoId,
                "Devolvi ao cliente", Usuario))).Should().BeTrue();
        }

        var conta = await LerAsync(s);
        conta.Status.Should().Be(StatusContaFinanceira.Cancelada);
        conta.Parcelas.Where(p => p.Status is StatusParcela.Pendente or StatusParcela.Vencida or StatusParcela.ParcialmentePaga).Should().BeEmpty();
        conta.Pendente.Should().Be(0m);
    }
}
