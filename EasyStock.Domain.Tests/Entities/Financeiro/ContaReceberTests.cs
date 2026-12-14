using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Exceptions;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Financeiro;

public class ContaReceberTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid Categoria = Guid.NewGuid();

    private static ContaReceber NovaRascunho() =>
        ContaReceber.Criar(Empresa, clienteId: null, Categoria, "Cliente Y", DateTime.UtcNow);

    [Fact]
    public void Criar_inicia_em_rascunho_com_zero()
    {
        var c = NovaRascunho();
        c.Status.Should().Be(StatusContaFinanceira.Rascunho);
        c.ValorTotal.Should().Be(0m);
        c.FaturaId.Should().BeNull();
    }

    [Fact]
    public void AdicionarParcela_recalcula_valor()
    {
        var c = NovaRascunho();
        c.AdicionarParcela(1, 200m, DateTime.UtcNow.AddDays(15));
        c.AdicionarParcela(2, 200m, DateTime.UtcNow.AddDays(45));
        c.ValorTotal.Should().Be(400m);
    }

    [Fact]
    public void Emitir_para_aberta()
    {
        var c = NovaRascunho();
        c.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
        c.Emitir();
        c.Status.Should().Be(StatusContaFinanceira.Aberta);
    }

    [Fact]
    public void RegistrarPagamento_marca_paga_quando_total_atingido()
    {
        var c = NovaRascunho();
        c.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
        c.Emitir();

        var pag = PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 100m, "pix", DateTime.UtcNow);
        c.Parcelas.First().RegistrarPagamento(pag, DateTime.UtcNow);
        c.AtualizarStatusPorParcelas();

        c.Status.Should().Be(StatusContaFinanceira.Paga);
        c.TotalRecebido.Should().Be(100m);
    }

    [Fact]
    public void RegistrarPagamento_lado_pagar_em_parcela_receber_falha()
    {
        var c = NovaRascunho();
        c.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
        c.Emitir();

        var pagPagar = PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Pagar, 100m, "pix", DateTime.UtcNow);
        var act = () => c.Parcelas.First().RegistrarPagamento(pagPagar, DateTime.UtcNow);
        act.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*Receber*");
    }

    [Fact]
    public void Pendente_calcula_corretamente()
    {
        var c = NovaRascunho();
        c.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
        c.AdicionarParcela(2, 50m, DateTime.UtcNow.AddDays(60));
        c.Emitir();

        var pag = PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 30m, "pix", DateTime.UtcNow);
        c.Parcelas.First().RegistrarPagamento(pag, DateTime.UtcNow);

        c.Pendente.Should().Be(120m); // 150 - 30
    }

    [Fact]
    public void Cancelar_zera_valorTotal_e_pendente()
    {
        // #687/BUG-009: conta cancelada NAO pode exibir Pendente. Antes, Cancelar() nao
        // recalculava ValorTotal e a conta cancelada seguia mostrando "Pendente R$ 555".
        var c = NovaRascunho();
        c.AdicionarParcela(1, 555m, DateTime.UtcNow.AddDays(30));
        c.Emitir();
        c.Pendente.Should().Be(555m);

        c.Cancelar("erro de lancamento", userId: null);

        c.Status.Should().Be(StatusContaFinanceira.Cancelada);
        c.ValorTotal.Should().Be(0m);
        c.Pendente.Should().Be(0m);
    }

    [Fact]
    public void Pendente_zero_quando_cancelada_mesmo_com_valorTotal_legado()
    {
        // Defesa-em-profundidade (#687): registro legado cancelado cujo ValorTotal foi
        // persistido antes do fix do Cancelar(). O getter defensivo zera o Pendente.
        var c = NovaRascunho();
        c.AdicionarParcela(1, 555m, DateTime.UtcNow.AddDays(30));
        c.Emitir();
        c.Status = StatusContaFinanceira.Cancelada; // simula legado: status sem recalcular

        c.ValorTotal.Should().Be(555m);  // ValorTotal "sujo" preservado
        c.Pendente.Should().Be(0m);      // getter respeita o status Cancelada
    }

    // #3783: 30 recebidos na primeira parcela, 10 dos 30 da segunda e nada dos 40 da terceira.
    private static ContaReceber ComTresParcelas()
    {
        var c = NovaRascunho();
        decimal[] valores = [30m, 30m, 40m], recebidos = [30m, 10m, 0m];
        for (var i = 0; i < valores.Length; i++)
        {
            var parcela = c.AdicionarParcela(i + 1, valores[i], DateTime.UtcNow.AddDays(30));
            if (recebidos[i] > 0m)
                parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, recebidos[i], "pix", DateTime.UtcNow), DateTime.UtcNow);
        }
        c.Emitir();
        c.AtualizarStatusPorParcelas();
        return c;
    }

    [Fact]
    public void Pedido_quitado_fecha_a_conta_de_varias_parcelas_no_que_ela_recebeu()
    {
        var c = ComTresParcelas();

        c.AjustarAoSaldoDoPedido(0m, "quitado", userId: null, DateTime.UtcNow).Should().BeTrue();

        (c.Status, c.ValorTotal, c.TotalRecebido, c.Pendente).Should().Be((StatusContaFinanceira.Paga, 40m, 40m, 0m));
        c.Parcelas.OrderBy(p => p.Numero).Select(p => (p.Status, p.Valor)).Should().Equal(
            (StatusParcela.Paga, 30m), (StatusParcela.Paga, 10m), (StatusParcela.Cancelada, 40m));
    }

    [Theory]
    [InlineData(-3, 7, true)]  // já venceu: ganha o prazo novo e volta a ser lembrada
    [InlineData(3, 7, true)]   // vence em menos de 7 dias: ganha o prazo novo
    [InlineData(30, 30, false)] // ainda vai vencer: o prazo combinado não encurta
    public void Conta_paga_reaberta_cobra_na_mesma_parcela_sem_encurtar_o_prazo(int venceEm, int esperado, bool lembraDeNovo)
    {
        var hoje = DateTime.UtcNow.Date;
        var c = NovaRascunho();
        var parcela = c.AdicionarParcela(1, 40m, hoje.AddDays(venceEm));
        parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, 40m, "pix", hoje), hoje);
        (parcela.EfiTxid, parcela.NotificadaVencidaEm) = ("cr-pago", hoje);
        c.Emitir();
        c.AtualizarStatusPorParcelas();

        c.AjustarAoSaldoDoPedido(100m, "quitado", userId: null, hoje.AddDays(7)).Should().BeTrue();

        (c.Status, c.ValorTotal, c.Pendente).Should().Be((StatusContaFinanceira.ParcialmentePaga, 100m, 60m));
        c.Parcelas.Should().ContainSingle().Which.Should().BeSameAs(parcela);
        (parcela.Status, parcela.DataVencimento, parcela.DataPagamentoTotal).Should().Be((StatusParcela.ParcialmentePaga, hoje.AddDays(esperado), (DateTime?)null));
        (parcela.NotificadaVencidaEm is null).Should().Be(lembraDeNovo);
        parcela.EfiTxid.Should().Be("cr-pago", "quem ajusta a conta precisa do txid para tirar o QR antigo na Efí");
    }

    [Fact]
    public void Conta_de_varias_parcelas_reabre_cobrando_so_na_ultima_paga()
    {
        var c = ComTresParcelas();
        c.AjustarAoSaldoDoPedido(0m, "quitado", userId: null, DateTime.UtcNow);

        c.AjustarAoSaldoDoPedido(100m, "quitado", userId: null, DateTime.UtcNow).Should().BeTrue();

        (c.Status, c.TotalRecebido, c.Pendente).Should().Be((StatusContaFinanceira.ParcialmentePaga, 40m, 60m));
        c.Parcelas.OrderBy(p => p.Numero).Select(p => (p.Status, p.Valor)).Should().Equal(
            (StatusParcela.Paga, 30m), (StatusParcela.ParcialmentePaga, 70m), (StatusParcela.Cancelada, 40m));
    }

    [Fact]
    public void Saldo_com_mais_de_uma_parcela_aberta_nao_escolhe_qual_ajustar()
    {
        var c = ComTresParcelas();

        c.AjustarAoSaldoDoPedido(70m, "quitado", userId: null, DateTime.UtcNow).Should().BeFalse();

        (c.Status, c.ValorTotal, c.Pendente).Should().Be((StatusContaFinanceira.ParcialmentePaga, 100m, 60m));
    }
}
