using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Financeiro;

/// <summary>#3783: a conta do pedido com baixa própria cobra o que o pedido deve menos o que ela já recebeu.</summary>
public class ContaReceberDoPedidoComBaixaTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid Usuario = Guid.NewGuid();

    private sealed class Cenario
    {
        public required Pedido Pedido { get; init; }
        public required ContaReceber Conta { get; init; }
        public required IContaReceberRepository Contas { get; init; }
        public List<ContaFinanceiraEvento> Eventos { get; } = [];
        public List<CobrancaPixObsoleta> PixARemover { get; } = [];

        public Task AjustarAsync() =>
            ContaReceberDoPedido.AjustarAoSaldoAsync(Contas, SaldoComBaixaDaConta.SemEstorno(), Pedido, Usuario, PixARemover, CancellationToken.None);

        /// <summary>O saldo de verdade (#3802): a conta cobra o do pedido sem a própria baixa, que o domínio já desconta por TotalRecebido.</summary>
        public Task AjustarComSaldoRealAsync()
        {
            var pedidos = Substitute.For<IPedidoRepository>();
            pedidos.ListarEstornosManuaisAsync(default, default, default).ReturnsForAnyArgs([]);
            var online = Substitute.For<IEstornoOnlineRepository>();
            online.ListarAsync(default, default, default).ReturnsForAnyArgs([]);
            online.RecebimentosAsync(default, default, default).ReturnsForAnyArgs([]);
            var creditos = Substitute.For<ICreditoClienteComandaRepository>();
            creditos.TotaisDoPedidoAsync(default, default, default).ReturnsForAnyArgs((0m, 0m));
            Contas.RecebidoDaContaDoPedidoAsync(Empresa, Pedido.Id, Arg.Any<CancellationToken>()).Returns(Conta.TotalRecebido);
            return ContaReceberDoPedido.AjustarAoSaldoAsync(Contas, new SaldoFinanceiroPedido(pedidos, online, creditos, Contas), Pedido,
                Usuario, PixARemover, CancellationToken.None);
        }

        public void PagarPeloPedido(decimal valor) => Pedido.Pagamentos.Add(new PedidoPagamento
        {
            Id = Guid.NewGuid(), PedidoId = Pedido.Id, Metodo = "dinheiro", Valor = valor, PagoEm = DateTime.UtcNow
        });

        /// <summary>Estorna a última baixa; as anteriores seguem valendo. A parcela estornada é lida com os pagamentos dela.</summary>
        public async Task EstornarBaixaAsync(IEfiPixService? efi = null, params decimal[] baixas)
        {
            var parcela = Conta.Parcelas.Single(p => p.ValorPago > 0m);
            parcela.ContaReceber = Conta;
            foreach (var valor in baixas.DefaultIfEmpty(parcela.ValorPago))
                parcela.Pagamentos.Add(PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, valor, "pix", DateTime.UtcNow));
            Contas.GetParcelaWithContaAsync(Empresa, parcela.Id, Arg.Any<CancellationToken>()).Returns(parcela);
            var pedidos = Substitute.For<IPedidoRepository>();
            pedidos.GetByIdWithDetailsAsync(Empresa, Pedido.Id).Returns(Pedido);
            var caixa = Substitute.For<ICaixaRepository>();
            var uow = Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<bool>();

            (await new EstornarPagamentoParcelaReceberUseCase(Contas, caixa, uow,
                    NullLogger<EstornarPagamentoParcelaReceberUseCase>.Instance, SaldoComBaixaDaConta.SemEstorno(pedidos, contas: Contas), pedidos,
                    efi is null ? null : RemocaoCobrancaPixTeste.Criar(efi))
                .ExecuteAsync(new EstornarPagamentoParcelaReceberCommand(Empresa, parcela.Id, parcela.Pagamentos.Last().Id, "Baixa em dobro", Usuario)))
                .Should().BeTrue();
            Received.InOrder(() =>
            {
                caixa.TravarSaidasAsync(Empresa, Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
                pedidos.TravarAsync(Empresa, Pedido.Id, Arg.Any<CancellationToken>());
                pedidos.GetByIdWithDetailsAsync(Empresa, Pedido.Id);
                uow.CommitAsync();
            });
        }
    }

    private static IEfiPixService EfiComCobrancaAtiva(string txid)
    {
        var efi = Substitute.For<IEfiPixService>();
        efi.ConsultarCobrancaAsync(txid, Arg.Any<CancellationToken>()).Returns(new EfiCobrancaStatusResult(txid, EfiCobrancaStatus.Ativa));
        return efi;
    }

    private static Cenario Montar(decimal baixa, bool vencida = false, string? txid = null)
    {
        var pedido = Pedido.Criar(Empresa, lojaId: Guid.NewGuid());
        pedido.Total = Dinheiro.FromDecimal(100m);
        var conta = ContaReceber.Criar(Empresa, clienteId: null, Guid.NewGuid(), "Cliente", DateTime.UtcNow,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedido.Id);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(vencida ? -2 : 7));
        conta.Emitir();
        parcela.EfiTxid = txid;
        if (baixa > 0m)
        {
            parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(Empresa, TipoLadoFinanceiro.Receber, baixa, "pix", DateTime.UtcNow), DateTime.UtcNow);
            conta.AtualizarStatusPorParcelas();
        }
        parcela.MarcarVencidaSeAplicavel(DateTime.UtcNow);
        conta.MarcarVencidaSeAplicavel(DateTime.UtcNow);
        parcela.Pagamentos.Clear(); // a conta lida pela origem vem sem os pagamentos das parcelas

        var contas = Substitute.For<IContaReceberRepository>();
        contas.GetByOrigemAsync(Empresa, OrigemContaFinanceira.Pedido, pedido.Id, Arg.Any<CancellationToken>()).Returns(conta);
        var cenario = new Cenario { Pedido = pedido, Conta = conta, Contas = contas };
        contas.When(r => r.AddEventoAsync(Arg.Any<ContaFinanceiraEvento>(), Arg.Any<CancellationToken>()))
            .Do(ci => cenario.Eventos.Add(ci.Arg<ContaFinanceiraEvento>()));
        contas.ExisteEventoAposMarcoAsync(Empresa, conta.Id, Arg.Any<TipoEventoContaFinanceira>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var tipo = ci.ArgAt<TipoEventoContaFinanceira>(2);
                var depoisDoMarco = cenario.Eventos.Skip(cenario.Eventos.FindLastIndex(e => e.TipoEvento == tipo && e.Descricao == ci.ArgAt<string>(4)) + 1);
                return depoisDoMarco.Any(e => e.TipoEvento == tipo && e.Descricao!.Contains(ci.ArgAt<string>(3)));
            });
        return cenario;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // vencida: o cancelamento lançava no meio do pagamento do pedido
    public async Task Pedido_pago_inteiro_fecha_a_conta_no_que_ela_ja_recebeu(bool vencida)
    {
        var c = Montar(baixa: 40m, vencida);
        c.PagarPeloPedido(100m);

        await c.AjustarAsync();

        c.Conta.Status.Should().Be(StatusContaFinanceira.Paga);
        (c.Conta.Pendente, c.Conta.TotalRecebido, c.Conta.ValorTotal).Should().Be((0m, 40m, 40m));
        c.Conta.Parcelas.Should().ContainSingle().Which.Status.Should().Be(StatusParcela.Paga);
        var evento = c.Eventos.Should().ContainSingle().Subject;
        (evento.TipoEvento, evento.UsuarioId, evento.ValorAntes, evento.ValorDepois)
            .Should().Be((TipoEventoContaFinanceira.ParcelaAjustada, (Guid?)Usuario, "100.00", "40.00"));
        evento.Descricao.Should().Contain("não deve mais").And.Contain("40,00 a mais");
    }

    /// <summary>#3834: conta ja paga com valor a mais; cada operacao do pedido relia o aviso e o gravava de novo.</summary>
    [Fact]
    public async Task Conta_ja_paga_com_valor_a_mais_grava_o_aviso_uma_vez_so_mesmo_com_chamadas_repetidas()
    {
        var c = Montar(baixa: 100m);
        c.PagarPeloPedido(100m);

        var mudou = new[] { await Chamar(c), await Chamar(c), await Chamar(c) };

        c.Eventos.Should().ContainSingle().Which.Descricao.Should().Contain("100,00 a mais");
        mudou.Should().Equal(true, false, false); // so a primeira pede commit
    }

    /// <summary>#3834: a conta fecha pelo pedido (aviso combinado ao encerramento); as chamadas seguintes nao repetem o aviso.</summary>
    [Fact]
    public async Task Conta_fechada_pelo_pedido_com_valor_a_mais_nao_repete_o_aviso_nas_chamadas_seguintes()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(100m);

        var mudou = new[] { await Chamar(c), await Chamar(c), await Chamar(c) };

        c.Eventos.Should().ContainSingle().Which.Descricao.Should().Contain("não deve mais").And.Contain("40,00 a mais");
        mudou.Should().Equal(true, false, false);
    }

    [Fact]
    public async Task Valor_a_mais_diferente_na_conta_ja_paga_grava_outro_aviso()
    {
        var c = Montar(baixa: 100m);
        c.PagarPeloPedido(100m);
        await Chamar(c);

        c.Pedido.Pagamentos.Clear();
        c.PagarPeloPedido(70m);
        await Chamar(c);

        c.Eventos.Should().HaveCount(2);
        c.Eventos.Select(e => e.Descricao).Should().Contain(d => d!.Contains("100,00 a mais")).And.Contain(d => d!.Contains("70,00 a mais"));
    }

    /// <summary>#3802: o pedido paga 30 e a conta já recebeu 40: o pedido ainda deve 30, e a conta segue cobrando os 30, sem fechar.</summary>
    [Fact]
    public async Task Pedido_que_paga_30_com_baixa_de_40_na_conta_segue_cobrando_30()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(30m);

        await c.AjustarComSaldoRealAsync();

        c.Conta.Status.Should().NotBe(StatusContaFinanceira.Paga);
        (c.Conta.Pendente, c.Conta.TotalRecebido).Should().Be((30m, 40m));
    }

    /// <summary>#3802: baixa de 40 + pedido de 60 = quitado; a conta fecha em 40 sem o aviso de dinheiro a mais.</summary>
    [Fact]
    public async Task Baixa_de_40_mais_60_no_pedido_fecha_a_conta_em_40_sem_aviso_falso()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(60m);

        await c.AjustarComSaldoRealAsync();

        c.Conta.Status.Should().Be(StatusContaFinanceira.Paga);
        (c.Conta.Pendente, c.Conta.TotalRecebido, c.Conta.ValorTotal).Should().Be((0m, 40m, 40m));
        c.Eventos.Should().ContainSingle().Which.Descricao.Should().NotContain("a mais");
    }

    private static Task<bool> Chamar(Cenario c) =>
        ContaReceberDoPedido.AjustarAoSaldoAsync(c.Contas, SaldoComBaixaDaConta.SemEstorno(), c.Pedido, Usuario, c.PixARemover, CancellationToken.None);

    /// <summary>#3881: a devolucao zera o excedente; o excedente novo de mesmo valor tem de avisar de novo.</summary>
    [Fact]
    public async Task Excedente_novo_de_mesmo_valor_depois_da_devolucao_avisa_de_novo()
    {
        var c = Montar(baixa: 100m);
        c.PagarPeloPedido(100m);
        await Chamar(c); // aviso do excedente de R$ 100

        c.Pedido.Pagamentos.Clear(); // devolucao: o pedido volta a dever 100, o excedente zera
        (await Chamar(c)).Should().BeTrue("a devolucao grava o marco");
        c.Eventos.Last().Descricao.Should().Be(ContaReceberDoPedido.ExcedenteDevolvido);

        c.PagarPeloPedido(100m); // excedente novo, mesmo valor
        (await Chamar(c)).Should().BeTrue();
        c.Eventos.Select(e => e.Descricao).Should().HaveCount(3);
        c.Eventos.Last().Descricao.Should().Contain("100,00 a mais");
        (await Chamar(c)).Should().BeFalse(); // o mesmo excedente segue sem repetir
        c.Eventos.Should().HaveCount(3);
    }

    /// <summary>#3881: o marco so vem de dinheiro devolvido; sem aviso vigente, ou repetindo a chamada, nada se grava.</summary>
    [Fact]
    public async Task Sem_excedente_vigente_ou_com_marco_ja_gravado_nao_grava_marco()
    {
        var c = Montar(baixa: 100m);
        (await Chamar(c)).Should().BeFalse(); // sem aviso nenhum
        c.PagarPeloPedido(100m);
        await Chamar(c);
        c.Pedido.Pagamentos.Clear();
        await Chamar(c);

        (await Chamar(c)).Should().BeFalse(); // marco ja e o ultimo evento
        c.Eventos.Should().HaveCount(2);
    }

    /// <summary>#3881: o mesmo vale quando o aviso saiu combinado ao encerramento da conta.</summary>
    [Fact]
    public async Task Excedente_novo_depois_da_devolucao_avisa_de_novo_tambem_no_texto_combinado()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(100m);
        await Chamar(c); // fecha a conta em 40 com aviso combinado
        (await Chamar(c)).Should().BeFalse();

        c.Pedido.Pagamentos.Clear();
        c.PagarPeloPedido(60m); // devolucao parcial: o pedido volta a dever 40, igual ao que a conta recebeu
        (await Chamar(c)).Should().BeTrue();
        c.Eventos.Last().Descricao.Should().Be(ContaReceberDoPedido.ExcedenteDevolvido);

        c.Pedido.Pagamentos.Clear();
        c.PagarPeloPedido(100m); // excedente novo de R$ 40
        (await Chamar(c)).Should().BeTrue();
        c.Eventos.Last().Descricao.Should().Contain("40,00 a mais");
        (await Chamar(c)).Should().BeFalse();
        c.Eventos.Should().HaveCount(3);
    }

    [Fact]
    public async Task Resto_pago_no_pedido_fecha_a_conta_sem_falar_em_recebimento_a_mais()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(60m);

        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.Pendente).Should().Be((StatusContaFinanceira.Paga, 0m));
        c.Eventos.Should().ContainSingle().Which.Descricao.Should().NotContain("a mais");
    }

    [Fact]
    public async Task Pedido_ainda_com_saldo_deixa_a_conta_cobrando_so_a_diferenca()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(30m);

        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.ParcialmentePaga, 40m, 30m));
        c.Conta.Parcelas.Should().ContainSingle().Which.Valor.Should().Be(70m);
    }

    [Fact]
    public async Task Pix_do_resto_sai_quando_a_conta_fecha()
    {
        var c = Montar(baixa: 40m, txid: "cr-resto-60");
        c.PagarPeloPedido(100m);

        await c.AjustarAsync();

        c.PixARemover.Select(p => p.Txid).Should().Equal("cr-resto-60");
        c.Conta.Parcelas.Single().EfiTxid.Should().BeNull();
    }

    [Fact]
    public async Task Saldo_que_volta_reabre_a_conta_fechada_com_o_que_falta()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(100m);
        await c.AjustarAsync();
        c.Eventos.Clear();

        c.Pedido.Pagamentos.Clear(); // estorno do pagamento do pedido
        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.ParcialmentePaga, 40m, 60m));
        var parcela = c.Conta.Parcelas.Should().ContainSingle("a mesma parcela volta a cobrar").Subject;
        (parcela.Status, parcela.Valor, parcela.DataPagamentoTotal).Should().Be((StatusParcela.ParcialmentePaga, 100m, (DateTime?)null));
        c.Eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Reaberta && e.UsuarioId == Usuario);
    }

    [Theory]
    [InlineData(40, 60, 40)]  // a conta fechou no recebido e o pedido recebeu de novo o que ela já tinha recebido
    [InlineData(100, 0, 100)] // a conta recebeu tudo e o pedido foi pago inteiro
    public async Task Pedido_pago_com_a_conta_ja_paga_avisa_o_que_entrou_a_mais(decimal baixa, decimal antes, decimal aMais)
    {
        var c = Montar(baixa);
        if (antes > 0m) c.PagarPeloPedido(antes);
        await c.AjustarAsync();
        c.Eventos.Clear();

        c.PagarPeloPedido(aMais);
        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.Paga, baixa, 0m));
        var evento = c.Eventos.Should().ContainSingle().Subject;
        evento.UsuarioId.Should().Be(Usuario);
        evento.Descricao.Should().Contain($"{aMais:0},00 a mais");
    }

    [Fact]
    public async Task Total_que_sobe_depois_do_fechamento_volta_a_ser_cobrado_na_entrega()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(60m);
        await c.AjustarAsync();
        c.Pedido.Total = Dinheiro.FromDecimal(130m);

        var gerar = new GerarContaReceberDePedidoUseCase(c.Contas, null!, null!, null!,
            NullLogger<GerarContaReceberDePedidoUseCase>.Instance, SaldoComBaixaDaConta.SemEstorno(), uow: Substitute.For<IUnitOfWork>());
        c.Eventos.Clear();
        await gerar.ExecuteAsync(new GerarContaReceberDePedidoCommand(Empresa, c.Pedido, Usuario));

        c.Conta.Pendente.Should().Be(30m);
        c.Eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Reaberta && e.UsuarioId == Usuario);
    }

    // A baixa manual não mexe no Pix: o QR de 100 seguia pagável na Efí depois que a parcela voltava a cobrar só 30.
    [Fact]
    public async Task Entrega_que_reabre_a_conta_tira_na_Efi_o_pix_antigo_depois_do_commit()
    {
        var c = Montar(baixa: 100m, txid: "cr-qr-100");
        c.Pedido.Total = Dinheiro.FromDecimal(130m);
        var (efi, uow) = (EfiComCobrancaAtiva("cr-qr-100"), Substitute.For<IUnitOfWork>());

        await new GerarContaReceberDePedidoUseCase(c.Contas, null!, null!, null!, NullLogger<GerarContaReceberDePedidoUseCase>.Instance,
                SaldoComBaixaDaConta.SemEstorno(), uow: uow, remocaoPix: new(() => RemocaoCobrancaPixTeste.Criar(efi)))
            .ExecuteAsync(new GerarContaReceberDePedidoCommand(Empresa, c.Pedido, Usuario));

        c.Conta.Pendente.Should().Be(30m);
        c.Conta.Parcelas.Single().EfiTxid.Should().BeNull();
        c.Eventos.Should().Contain(e => e.TipoEvento == TipoEventoContaFinanceira.PixLimpado && e.Descricao!.Contains("cr-qr-100"));
        Received.InOrder(() =>
        {
            uow.CommitAsync();
            efi.CancelarCobrancaAsync("cr-qr-100", Arg.Any<CancellationToken>());
        });
    }

    [Theory]
    [InlineData(true, true)]   // venceu há 2 dias: ganha 7 dias e o histórico guarda o prazo antigo
    [InlineData(false, false)] // vence em 30 dias: o prazo não muda
    public async Task Historico_guarda_o_vencimento_que_a_reabertura_trocou(bool vencida, bool trocou)
    {
        var c = Montar(baixa: 100m, vencida);
        var antes = c.Conta.Parcelas.Single().DataVencimento = vencida ? DateTime.UtcNow.Date.AddDays(-2) : DateTime.UtcNow.Date.AddDays(30);
        c.Pedido.Total = Dinheiro.FromDecimal(130m);

        await c.AjustarAsync();

        var parcela = c.Conta.Parcelas.Single();
        (parcela.DataVencimento != antes).Should().Be(trocou);
        var reaberta = c.Eventos.Should().ContainSingle(e => e.TipoEvento == TipoEventoContaFinanceira.Reaberta).Subject.Descricao;
        if (trocou) reaberta.Should().Contain($"de {antes:dd/MM/yyyy} para {parcela.DataVencimento:dd/MM/yyyy}");
        else reaberta.Should().NotContain("encimento");
    }

    [Fact]
    public async Task Conta_recebida_inteira_por_ela_mesma_nao_reabre()
    {
        var c = Montar(baixa: 100m);

        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.Parcelas.Count).Should().Be((StatusContaFinanceira.Paga, 1));
        c.Eventos.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public async Task Devolucao_em_pedido_cancelado_nao_volta_a_cobrar(decimal baixa)
    {
        var c = Montar(baixa);
        c.PagarPeloPedido(100m);
        await c.AjustarAsync();
        c.Eventos.Clear();
        c.Pedido.Status = "cancelado";
        c.Pedido.Pagamentos.Clear(); // a devolução ao cliente

        await c.AjustarAsync();

        c.Conta.Pendente.Should().Be(0m);
        c.Eventos.Should().BeEmpty();
    }

    [Fact]
    public async Task Estorno_da_baixa_da_conta_de_pedido_pago_nao_volta_a_cobrar()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(100m);
        await c.AjustarAsync();

        await c.EstornarBaixaAsync();

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.Cancelada, 0m, 0m));
        c.Conta.MotivoCancelamento.Should().Be(GerarContaReceberDePedidoUseCase.MotivoQuitadoPeloPedido);
    }

    [Fact]
    public async Task Estorno_da_baixa_total_cobra_so_o_que_o_pedido_ainda_deve()
    {
        var c = Montar(baixa: 100m);
        c.PagarPeloPedido(30m);
        await c.AjustarAsync();

        await c.EstornarBaixaAsync();

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.Aberta, 0m, 70m));
    }

    [Fact]
    public async Task Estorno_da_baixa_de_pedido_cancelado_encerra_a_conta_com_o_motivo_do_cancelamento()
    {
        var c = Montar(baixa: 40m);
        c.Pedido.Status = "cancelado";

        await c.EstornarBaixaAsync();

        (c.Conta.Status, c.Conta.Pendente, c.Conta.MotivoCancelamento).Should().Be((StatusContaFinanceira.Cancelada, 0m, ContaReceberDoPedido.MotivoPedidoCancelado));
    }

    /// <summary>#4031: sem motivo do operador o evento nao repete "Pedido cancelado"; e o texto do cancelado diz o que houve, sem "a mais".</summary>
    [Fact]
    public async Task Pedido_cancelado_sem_motivo_do_operador_nao_anexa_motivo_e_nao_fala_em_a_mais()
    {
        var c = Montar(baixa: 40m);
        c.Pedido.Status = "cancelado";

        await ContaReceberDoPedido.AjustarAoSaldoAsync(c.Contas, SaldoComBaixaDaConta.SemEstorno(), c.Pedido, Usuario, c.PixARemover, CancellationToken.None);

        var descricao = c.Eventos.Should().ContainSingle().Subject.Descricao!;
        descricao.Should().NotContain("Motivo do cancelamento").And.NotContain("a mais").And.NotContain("Pedido cancelado");
        descricao.Should().Contain("antes do cancelamento").And.Contain("40,00").And.Contain("Estorne a baixa");
    }

    [Fact]
    public async Task Pedido_cancelado_com_motivo_enorme_grava_a_descricao_dentro_do_limite_do_banco()
    {
        var c = Montar(baixa: 40m);
        c.Pedido.Status = "cancelado";

        await ContaReceberDoPedido.AjustarAoSaldoAsync(c.Contas, SaldoComBaixaDaConta.SemEstorno(), c.Pedido, Usuario, c.PixARemover, CancellationToken.None, new string('m', 500));

        c.Eventos.Should().ContainSingle().Which.Descricao!.Length.Should().BeLessThanOrEqualTo(ContaFinanceiraEvento.DescricaoMaxLength);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Descricao_longa_com_emoji_e_cortada_sem_partir_o_emoji(int deslocamento)
    {
        var descricao = new string('m', deslocamento) + string.Concat(Enumerable.Repeat("😀", 300));

        var evento = ContaFinanceiraEvento.ParaContaReceber(Guid.NewGuid(), Guid.NewGuid(), TipoEventoContaFinanceira.Cancelada, descricao);

        evento.Descricao!.Length.Should().BeLessThanOrEqualTo(ContaFinanceiraEvento.DescricaoMaxLength);
        evento.Descricao.Should().EndWith("…");
        char.IsHighSurrogate(evento.Descricao[^2]).Should().BeFalse("o corte não pode deixar metade de um emoji");
    }

    [Fact]
    public async Task Estorno_de_uma_das_baixas_tira_na_Efi_o_pix_que_deixou_de_valer()
    {
        var c = Montar(baixa: 100m, txid: "cr-qr-60");
        c.PagarPeloPedido(100m);
        await c.AjustarAsync();
        var efi = EfiComCobrancaAtiva("cr-qr-60");

        await c.EstornarBaixaAsync(efi, 40m, 60m);

        (c.Conta.Status, c.Conta.TotalRecebido, c.Conta.Pendente).Should().Be((StatusContaFinanceira.Paga, 40m, 0m));
        c.Conta.Parcelas.Single().EfiTxid.Should().BeNull();
        await efi.Received(1).CancelarCobrancaAsync("cr-qr-60", Arg.Any<CancellationToken>());
    }

    // A conta nunca fica com duas parcelas abertas: com duas, o ajuste parcial parava e ela cobrava 100 de quem devia 50.
    [Fact]
    public async Task Baixa_estornada_depois_da_reabertura_segue_cobrando_so_o_saldo_do_pedido()
    {
        var c = Montar(baixa: 40m);
        c.PagarPeloPedido(100m);
        await c.AjustarAsync();
        c.Pedido.Pagamentos.Clear();
        await c.AjustarAsync();
        await c.EstornarBaixaAsync();
        c.Conta.Pendente.Should().Be(100m);

        c.PagarPeloPedido(50m);
        await c.AjustarAsync();

        (c.Conta.Status, c.Conta.Pendente, c.Conta.Parcelas.Count).Should().Be((StatusContaFinanceira.Aberta, 50m, 1));
    }
}
