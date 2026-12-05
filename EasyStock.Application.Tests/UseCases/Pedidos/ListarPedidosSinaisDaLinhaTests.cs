using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.ValueObjects;
using EasyStock.Application.UseCases.ListarPedidosCliente;
using Microsoft.Extensions.Time.Testing;

namespace EasyStock.Application.Tests.UseCases.Pedidos;

/// <summary>
/// #3294: a linha da lista de Pedidos leva os 3 primeiros itens na ordem em que entraram, a ordem da compra do
/// cliente e desde quando está na situação. Os sinais vêm numa leitura só para a página inteira.
/// </summary>
public class ListarPedidosSinaisDaLinhaTests
{
    private static readonly DateTime Agora = new(2026, 11, 24, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task LinhaLevaItensNaOrdemCompraDoClienteESituacao()
    {
        var empresaId = Guid.NewGuid();
        var inicio = new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);
        var comItens = Pedido.Criar(empresaId);
        foreach (var (nome, minuto) in new[] { ("Torta", 3), ("Bolo", 1), ("Quiche", 2), ("Pão de mel", 4) })
            comItens.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = comItens.Id, Nome = nome, Quantidade = 2m, Unidade = "un", CriadoEm = inicio.AddMinutes(minuto) });
        // O frete entra primeiro e não é item pedido (#2018): fica fora do resumo e da conta.
        comItens.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = comItens.Id, Nome = PedidoItem.PrefixoDoFrete + "Centro", Quantidade = 1m, CriadoEm = inicio });
        comItens.AgendadoParaEm = Agora.AddMinutes(-40);
        var semSinal = Pedido.Criar(empresaId);
        semSinal.AgendadoParaEm = Agora.AddMinutes(40);
        var repo = Substitute.For<IPedidoRepository>();
        repo.GetByEmpresaAsync(empresaId, 1, 20, Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<DateTime?>(), Arg.Any<DateTime?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns((new[] { comItens, semSinal }.AsEnumerable(), 2));
        var resumo = Substitute.For<IPedidosResumoQuery>();
        var naSituacao = inicio.AddMinutes(30);
        resumo.SinaisAsync(empresaId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, SinaisDoPedido> { [comItens.Id] = new(5, naSituacao) });

        var lista = await new ListarPedidosUseCase(repo, resumo, new FakeTimeProvider(new DateTimeOffset(Agora))).ExecuteAsync(new ListarPedidosQuery(empresaId, ComSinais: true));

        lista.Items[0].ItensResumo!.Select(i => i.Nome).Should().Equal("Bolo", "Quiche", "Torta");
        lista.Items[0].ItensSemFrete.Should().Be(4, "a tela mostra +1 pelos itens sem o frete");
        lista.Items[0].ItensCount.Should().Be(5, "o contador de sempre não muda");
        lista.Items[0].CompraDoCliente.Should().Be(5);
        lista.Items[0].SituacaoDesde.Should().Be(naSituacao);
        lista.Items[0].Atrasado.Should().BeTrue("a hora marcada passou há 40 minutos");
        lista.Items[1].Atrasado.Should().BeFalse();
        lista.Items[1].CompraDoCliente.Should().BeNull();
        lista.Items[1].SituacaoDesde.Should().Be(semSinal.CriadoEm, "sem evento vale a criação");
        await resumo.Received(1).SinaisAsync(empresaId,
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(new[] { comItens.Id, semSinal.Id })), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PaginaVaziaNaoPedeSinais()
    {
        var empresaId = Guid.NewGuid();
        var repo = Substitute.For<IPedidoRepository>();
        repo.GetByEmpresaAsync(empresaId, 1, 20, Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<DateTime?>(), Arg.Any<DateTime?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns((Enumerable.Empty<Pedido>(), 0));
        var resumo = Substitute.For<IPedidosResumoQuery>();

        (await new ListarPedidosUseCase(repo, resumo, new FakeTimeProvider(new DateTimeOffset(Agora))).ExecuteAsync(new ListarPedidosQuery(empresaId, ComSinais: true))).Items.Should().BeEmpty();
        await resumo.DidNotReceiveWithAnyArgs().SinaisAsync(default, default!, default);
    }

    [Fact]
    public async Task SemPedirSinaisALinhaFicaComoAntes()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.AgendadoParaEm = Agora.AddHours(-1);
        var repo = Substitute.For<IPedidoRepository>();
        repo.GetByEmpresaAsync(empresaId, 1, 20, Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<DateTime?>(), Arg.Any<DateTime?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns((new[] { pedido }.AsEnumerable(), 1));
        var resumo = Substitute.For<IPedidosResumoQuery>();

        var linha = (await new ListarPedidosUseCase(repo, resumo, new FakeTimeProvider(new DateTimeOffset(Agora))).ExecuteAsync(new ListarPedidosQuery(empresaId))).Items.Single();

        linha.ItensResumo.Should().BeNull("Web e Cozinha não pagam a leitura dos sinais");
        linha.Atrasado.Should().BeNull();
        linha.SituacaoDesde.Should().BeNull();
        await resumo.DidNotReceiveWithAnyArgs().SinaisAsync(default, default!, default);
    }

    [Fact]
    public async Task LinhaDizSeCancelarExigeGerencia_PelaRegraDoCancelamento()
    {
        // #3611: a lista olhava só o total pago; o pedido pago só com cupom mostrava "Cancelar" e o servidor recusava.
        var empresaId = Guid.NewGuid();
        var soCupom = Pedido.Criar(empresaId);
        var cobrancaPaga = Pedido.Criar(empresaId);
        var cupomDevolvido = Pedido.Criar(empresaId);
        var semNada = Pedido.Criar(empresaId);
        var semSinal = Pedido.Criar(empresaId);
        var repo = Substitute.For<IPedidoRepository>();
        repo.GetByEmpresaAsync(empresaId, 1, 20, Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<DateTime?>(), Arg.Any<DateTime?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns((new[] { soCupom, cobrancaPaga, cupomDevolvido, semNada, semSinal }.AsEnumerable(), 5));
        var resumo = Substitute.For<IPedidosResumoQuery>();
        resumo.SinaisAsync(empresaId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, SinaisDoPedido>
            {
                [soCupom.Id] = new(null, null, Saldo: Saldo(cupom: 13m)),
                [cobrancaPaga.Id] = new(null, null, CobrancaPaga: true),
                [cupomDevolvido.Id] = new(null, null, Saldo: Saldo(cupom: 13m, convertido: 13m)),
                [semNada.Id] = new(null, null),
            });

        var lista = await new ListarPedidosUseCase(repo, resumo, new FakeTimeProvider(new DateTimeOffset(Agora))).ExecuteAsync(new ListarPedidosQuery(empresaId, ComSinais: true));

        lista.Items.Select(i => i.ExigeGerenciaParaCancelar).Should().Equal(true, true, false, false, null);
    }
    private static SaldoFinanceiroComanda Saldo(decimal recebido = 0m, decimal devolvido = 0m, decimal convertido = 0m, decimal cupom = 0m) =>
        new(recebido, devolvido, convertido, cupom, 0m);

    [Fact]
    public async Task LinhaDizQuantoFaltaReceber_PelaContaDoSaldo()
    {
        // #3615: a linha fazia total menos pago; o pedido de 33 com cupom de 13 mostrava "Falta 33" e a Ficha "Falta 20".
        var empresaId = Guid.NewGuid();
        Pedido ComTotal(decimal total) { var p = Pedido.Criar(empresaId); p.Total = Dinheiro.FromDecimal(total); return p; }
        var soCupom = ComTotal(33m);
        var devolvido = ComTotal(33m);
        devolvido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = devolvido.Id, Metodo = "pix", Valor = 33m, PagoEm = Agora });
        var semSinal = ComTotal(33m);
        var repo = Substitute.For<IPedidoRepository>();
        repo.GetByEmpresaAsync(empresaId, 1, 20, Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<DateTime?>(), Arg.Any<DateTime?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns((new[] { soCupom, devolvido, semSinal }.AsEnumerable(), 3));
        var resumo = Substitute.For<IPedidosResumoQuery>();
        resumo.SinaisAsync(empresaId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, SinaisDoPedido>
            {
                [soCupom.Id] = new(null, null, Saldo: Saldo(cupom: 13m)),
                // Recebeu 33 e devolveu 33: falta tudo de novo; o pagamento segue na lista, então cancelar pede a gerência.
                [devolvido.Id] = new(null, null, Saldo: Saldo(recebido: 33m, devolvido: 33m)),
            });

        var lista = await new ListarPedidosUseCase(repo, resumo, new FakeTimeProvider(new DateTimeOffset(Agora))).ExecuteAsync(new ListarPedidosQuery(empresaId, ComSinais: true));

        lista.Items.Select(i => i.AReceber).Should().Equal(20m, 33m, null);
        lista.Items[1].ExigeGerenciaParaCancelar.Should().BeTrue("houve pagamento: a mesma regra do cancelamento");
    }
}
