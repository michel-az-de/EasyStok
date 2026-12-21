using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Atendimento.Ocorrencias;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// #3862 (F1.6): o teto do estorno online é a mesma conta do manual, do cancelamento e da ficha: o que o iFood
/// recebeu não sai da loja, então o cupom não pode ser devolvido por cima do que a loja recebeu.
/// </summary>
public class EstornosOnlineComIfoodTests
{
    /// <summary>iFood 60 + Mercado Pago 40, e R$ 30 viraram cupom: o iFood devolve os 60 e a loja só tem R$ 10 a devolver.</summary>
    private static (EstornosOnlineService Servico, Func<decimal, SolicitarEstornoOnlineInput> Devolver, CobrancaPedidoFixture F, List<PedidoEstornoOnline> Estornos) Montar(decimal cupom = 30m)
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Cancelado);
        f.Pedido.Pagamentos.Clear();
        f.AdicionarPagamento("IFOOD-1", 60m, metodo: "ifood");
        f.AdicionarPagamento("MP-1", 40m, metodo: "pix");
        var mp = f.Pedido.Pagamentos.Single(p => p.Metodo == "pix");
        f.Creditos.TotaisDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns((cupom, 0m));
        f.PedidoRepo.ListarEstornosManuaisAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<PedidoEstornoManual>());
        f.Estornos.RecebimentosAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>())
            .Returns(new List<RecebimentoOnline> { new(mp.Id, Guid.NewGuid(), "MP-EXT-1", 40m, "pix", f.Relogio.Agora, null, false) });
        var estornos = new List<PedidoEstornoOnline>();
        f.Estornos.ListarAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(_ => estornos.ToList());
        f.Estornos.When(r => r.AdicionarAsync(Arg.Any<PedidoEstornoOnline>(), Arg.Any<CancellationToken>()))
            .Do(ci => estornos.Add(ci.Arg<PedidoEstornoOnline>()));
        f.Uow.SetupExecuteInTransactionSemRetry<PedidoEstornoOnline>();
        var servico = new EstornosOnlineService(f.PedidoRepo, f.Estornos, f.CobrancaRepo, f.MpClient, f.CaixaRepo, f.Uow,
            f.Tenant, f.Relogio, f.Saldos());
        SolicitarEstornoOnlineInput Devolver(decimal valor) => new(f.EmpresaId, f.Pedido.Id, Guid.NewGuid(), mp.Id, valor,
            "Desistência", Guid.NewGuid(), "Dona", NivelAcesso.Admin);
        return (servico, Devolver, f, estornos);
    }

    private static async Task<decimal> DisponivelAsync(EstornosOnlineService servico, CobrancaPedidoFixture f) =>
        (await servico.ConsultarAsync(f.EmpresaId, f.Pedido.Id)).Pagamentos.Single().Disponivel;

    [Fact]
    public async Task Com_ifood_e_cupom_a_loja_so_devolve_o_que_ainda_e_dela()
    {
        var (servico, Devolver, _, _) = Montar();

        (await FluentActions.Invoking(() => servico.ReservarAsync(Devolver(40m))).Should().ThrowAsync<CobrancaPedidoConflitoException>())
            .Which.Codigo.Should().Be("valor_ja_destinado");
        (await servico.ReservarAsync(Devolver(10m))).Valor.Should().Be(10m);
    }

    [Fact]
    public async Task O_disponivel_informado_e_aceito_e_um_centavo_acima_e_recusado()
    {
        // #3920: a consulta informava R$ 40 (o recebimento inteiro) e o pedido desse valor respondia 409.
        var (servico, devolver, f, _) = Montar();

        var disponivel = await DisponivelAsync(servico, f);

        disponivel.Should().Be(10m);
        (await FluentActions.Invoking(() => servico.ReservarAsync(devolver(disponivel + 0.01m))).Should().ThrowAsync<CobrancaPedidoConflitoException>())
            .Which.Codigo.Should().Be("valor_ja_destinado");
        (await servico.ReservarAsync(devolver(disponivel))).Valor.Should().Be(10m);
        (await DisponivelAsync(servico, f)).Should().Be(0m);
    }

    [Theory]
    [InlineData(PedidoEstornoOnline.Pendente)]
    [InlineData(PedidoEstornoOnline.Confirmado)]
    public async Task O_que_ja_foi_devolvido_ou_reservado_desconta_uma_vez_so_do_teto(string situacao)
    {
        var (servico, devolver, f, estornos) = Montar();
        (await servico.ReservarAsync(devolver(4m))).Situacao = situacao;

        estornos.Should().ContainSingle();
        (await DisponivelAsync(servico, f)).Should().Be(6m);
    }

    [Fact]
    public async Task Sem_cupom_o_disponivel_continua_o_recebimento_online_inteiro()
    {
        var (servico, _, f, _) = Montar(cupom: 0m);

        (await DisponivelAsync(servico, f)).Should().Be(40m);
    }

    [Fact]
    public async Task O_reembolso_da_ocorrencia_sem_valor_sugere_o_que_a_reserva_aceita()
    {
        var (servico, _, f, _) = Montar();
        var reembolsar = new ReembolsarPedidoUseCase(f.CobrancaRepo, servico, Substitute.For<IClienteCrmRepository>(), f.Notificador, f.ConversaRepo);

        (await reembolsar.ValorPagoOnlineAsync(f.EmpresaId, f.Pedido.Id, Guid.NewGuid())).Should().Be(10m);
    }
}
