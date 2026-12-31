using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Domain.Financeiro;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// F1.6 (#3862): o pagamento online do iFood vira PedidoPagamento com o método "ifood". Só o provedor o registra, com a
/// Referencia (o índice único só deduplica com ela). Digitado à mão, 400: não é forma de caixa.
/// </summary>
public class RegistrarPagamentoIfoodTests
{
    private readonly IPedidoRepository _repo = Substitute.For<IPedidoRepository>();
    private readonly FakeUnitOfWork _uow = new();

    private RegistrarPagamentoPedidoUseCase Caso() =>
        new(_repo, _uow, Substitute.For<ILogger<RegistrarPagamentoPedidoUseCase>>(),
            new CalculadoraInicioPrevistoPedido(Substitute.For<IPrazoPreparoPedidoQueries>()), QuitacaoPedidoTeste.Criar(_repo), SaldoComBaixaDaConta.SemEstorno(_repo), Substitute.For<ICaixaRepository>());

    private Pedido NovoPedido(Guid empresaId)
    {
        var pedido = Pedido.Criar(empresaId);
        pedido.Itens.Add(new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Item", Quantidade = 1, PrecoUnitario = 100m, Subtotal = 100m,
            CriadoEm = DateTime.UtcNow
        });
        pedido.RecalcularTotal();
        _repo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        _repo.When(r => r.AddPagamentoAsync(Arg.Is<PedidoPagamento>(p => p.PedidoId == pedido.Id))).Do(ci => pedido.Pagamentos.Add(ci.Arg<PedidoPagamento>()));
        return pedido;
    }

    [Fact]
    public async Task Provedor_registra_pagamento_ifood_com_referencia()
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);

        await Caso().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresa, pedido.Id, "ifood", 100m,
            Referencia: "ifood-pedido-1", ConfirmadoPeloProvedor: true));

        pedido.Pagamentos.Should().ContainSingle().Which.Should().Match<PedidoPagamento>(p =>
            p.Metodo == MetodosPagamentoCaixa.Ifood && p.Referencia == "ifood-pedido-1" && p.Valor == 100m);
        pedido.TotalPago.Should().Be(100m);
    }

    [Theory]
    [InlineData("iFood")]
    [InlineData(" IFOOD ")]
    public async Task Provedor_grava_o_metodo_normalizado_para_o_SQL_de_igualdade_simples(string metodo)
    {
        // C2-4: o SQL compara Metodo == "ifood" (sem funcao sobre a coluna); isso so e igual ao C# porque a gravacao normaliza.
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);

        await Caso().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresa, pedido.Id, metodo, 100m,
            Referencia: "ifood-pedido-1", ConfirmadoPeloProvedor: true));

        pedido.Pagamentos.Should().ContainSingle().Which.Metodo.Should().Be(MetodosPagamentoCaixa.Ifood);
    }

    [Fact]
    public async Task Pagamento_do_provedor_acima_do_pendente_e_gravado_sem_excedente_explicito()
    {
        // C2-2: o dinheiro ja foi pago no iFood; o pix lancado a mao antes nao pode derrubar o evento com 400.
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);
        pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = 20m });

        await Caso().ExecuteAsync(DoProvedor(empresa, pedido.Id, 100m, "ifood-pedido-1"));

        pedido.Pagamentos.Should().Contain(p => p.Metodo == MetodosPagamentoCaixa.Ifood && p.Valor == 100m);
    }

    private static RegistrarPagamentoPedidoCommand DoProvedor(Guid empresa, Guid pedido, decimal valor, string? referencia, string metodo = "ifood") =>
        new(empresa, pedido, metodo, valor, Referencia: referencia, ConfirmadoPeloProvedor: true);

    [Fact]
    public async Task Evento_repetido_do_provedor_devolve_o_pedido_sem_novo_pagamento_e_com_o_lock()
    {
        // #3920: o pendente já é zero quando o evento repete; a checagem de excedente respondia 400 antes do índice único.
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);
        await Caso().ExecuteAsync(DoProvedor(empresa, pedido.Id, 100m, "ifood-pedido-1"));
        _repo.ClearReceivedCalls();

        var repetido = await Caso().ExecuteAsync(DoProvedor(empresa, pedido.Id, 100m, "ifood-pedido-1"));

        repetido!.Id.Should().Be(pedido.Id);
        pedido.Pagamentos.Should().ContainSingle();
        await _repo.DidNotReceive().AddEventoAsync(Arg.Any<PedidoEvento>());
        Received.InOrder(() =>
        {
            _repo.TravarAsync(empresa, pedido.Id, Arg.Any<CancellationToken>());
            _repo.GetByIdWithDetailsAsync(empresa, pedido.Id);
        });
    }

    [Theory]
    [InlineData("ifood", "ref-1", "ref-2")]
    [InlineData("pix", "ref-1", "REF-1")]
    [InlineData("pix", "ref-1", null)]
    [InlineData("pix", null, null)]
    [InlineData("pix", "", "")]
    public async Task Pagamento_novo_de_mesmo_valor_com_outra_referencia_ou_sem_ela_e_registrado(string metodo, string? primeira, string? segunda)
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);

        await Caso().ExecuteAsync(DoProvedor(empresa, pedido.Id, 50m, primeira, metodo));
        await Caso().ExecuteAsync(DoProvedor(empresa, pedido.Id, 50m, segunda, metodo));

        pedido.Pagamentos.Should().HaveCount(2);
        pedido.TotalPago.Should().Be(100m);
    }

    [Fact]
    public async Task Mesma_referencia_em_outro_pedido_e_registrada_e_em_outra_empresa_nao_devolve_o_pedido()
    {
        var empresa = Guid.NewGuid();
        var primeiro = NovoPedido(empresa);
        var segundo = NovoPedido(empresa);
        await Caso().ExecuteAsync(DoProvedor(empresa, primeiro.Id, 100m, "ref-1"));

        await Caso().ExecuteAsync(DoProvedor(empresa, segundo.Id, 100m, "ref-1"));
        segundo.TotalPago.Should().Be(100m);

        var outraEmpresa = Guid.NewGuid();
        _repo.GetByIdWithDetailsAsync(outraEmpresa, primeiro.Id).Returns(primeiro);
        (await Caso().ExecuteAsync(DoProvedor(outraEmpresa, primeiro.Id, 100m, "ref-1"))).Should().BeNull();
    }

    [Fact]
    public async Task Referencia_repetida_digitada_a_mao_continua_recusada()
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);
        await Caso().ExecuteAsync(DoProvedor(empresa, pedido.Id, 100m, "ref-1", "pix"));

        var manual = () => Caso().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresa, pedido.Id, "pix", 100m, Referencia: "ref-1"));

        await manual.Should().ThrowAsync<UseCaseValidationException>();
        pedido.Pagamentos.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Pagamento_ifood_sem_referencia_responde_400(string? referencia)
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);

        var chamada = () => Caso().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresa, pedido.Id, "ifood", 100m,
            Referencia: referencia, ConfirmadoPeloProvedor: true));

        (await chamada.Should().ThrowAsync<UseCaseValidationException>()).Which.Message.Should().Contain("referência");
        pedido.Pagamentos.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ifood")]
    [InlineData("iFood")]
    public async Task Pagamento_ifood_digitado_a_mao_responde_400(string metodo)
    {
        var empresa = Guid.NewGuid();
        var pedido = NovoPedido(empresa);

        var chamada = () => Caso().ExecuteAsync(new RegistrarPagamentoPedidoCommand(empresa, pedido.Id, metodo, 100m,
            Referencia: "ifood-pedido-1"));

        await chamada.Should().ThrowAsync<UseCaseValidationException>();
        pedido.Pagamentos.Should().BeEmpty();
    }

    [Fact]
    public void Ifood_fica_fora_das_formas_de_caixa()
    {
        MetodosPagamentoCaixa.Todos.Should().NotContain(MetodosPagamentoCaixa.Ifood);
        MetodosPagamentoCaixa.Normalizar("ifood").Should().BeNull();
    }
}
