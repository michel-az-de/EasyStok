using System.Text.Json;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento.Ferramentas;

public sealed class ConsultarPedidoFerramentaTests
{
    [Fact]
    public async Task IdVazioRetornaErroDaFerramentaSemConsultarPedido()
    {
        var empresa = Guid.NewGuid();
        var conversa = Conversa.Abrir(empresa, "5511999998888", DateTime.UtcNow, "Maria", Guid.NewGuid());
        var pedidos = Substitute.For<IPedidoRepository>();
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        var ferramenta = new ConsultarPedidoFerramenta(pedidos, new(pedidos), Substitute.For<IConfiguracaoAtendimentoRepository>(),
            new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), creditos), creditos);
        var contexto = new ContextoTurnoAgente(empresa, conversa, DateTime.UtcNow);

        var resultado = await ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new { pedido_id = Guid.Empty }));

        resultado.Should().Contain("pedido_nao_encontrado");
        contexto.Interrompido.Should().BeFalse();
        contexto.RespostaVerificada.Should().BeNull();
        pedidos.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PedidoHistoricoDoMesmoClienteNaoRecebeNumeroDaComandaAtual(bool informarId)
    {
        var empresa = Guid.NewGuid(); var cliente = Cliente.Criar(empresa, "Maria");
        var pedido = Pedido.Criar(empresa, cliente);
        var conversa = Conversa.Abrir(empresa, "5511999998888", DateTime.UtcNow, "Maria", cliente.Id);
        typeof(Conversa).GetProperty(nameof(Conversa.NumeroComanda))!.SetValue(conversa, 7L);
        if (informarId) conversa.DefinirPedidoEmAndamento(Guid.NewGuid());
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresa, pedido.Id).Returns(pedido);
        pedidos.ListByClienteAsync(empresa, cliente.Id, 1).Returns([pedido]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        var ferramenta = new ConsultarPedidoFerramenta(pedidos, new(pedidos), Substitute.For<IConfiguracaoAtendimentoRepository>(),
            new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), creditos), creditos);
        var contexto = new ContextoTurnoAgente(empresa, conversa, DateTime.UtcNow);
        await ferramenta.ExecutarAsync(contexto, informarId ? JsonSerializer.SerializeToElement(new { pedido_id = pedido.Id }) : JsonSerializer.SerializeToElement(new { }));
        contexto.RespostaVerificada.Should().StartWith("Seu pedido de ").And.NotContain("Comanda #7");
    }

    [Fact]
    public async Task CupomEmitidoNaoConfundeDinheiroRecebidoComCoberturaDoPedido()
    {
        var empresa = Guid.NewGuid();
        var cliente = Cliente.Criar(empresa, "Maria");
        var pedido = Pedido.Criar(empresa, cliente);
        pedido.Total = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(25m);
        pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = 25 });
        var conversa = Conversa.Abrir(empresa, "5511999998888", DateTime.UtcNow, "Maria", cliente.Id);
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresa, pedido.Id).Returns(pedido);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        creditos.TotaisDoPedidoAsync(empresa, pedido.Id, Arg.Any<CancellationToken>()).Returns((10m, 0m));
        var ferramenta = new ConsultarPedidoFerramenta(pedidos, new(pedidos), Substitute.For<IConfiguracaoAtendimentoRepository>(),
            new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), creditos), creditos);

        var contexto = new ContextoTurnoAgente(empresa, conversa, DateTime.UtcNow);
        using var json = JsonDocument.Parse(await ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new { })));
        json.RootElement.GetProperty("pago").GetString().Should().Be("R$ 15,00");
        json.RootElement.GetProperty("recebido").GetString().Should().Be("R$ 25,00");
        json.RootElement.GetProperty("faltaPagar").GetString().Should().Be("R$ 10,00");
        json.RootElement.GetProperty("financeiro").GetProperty("convertidoEmCupom").GetDecimal().Should().Be(10);
        contexto.RespostaVerificada.Should().StartWith("Seu pedido de ").And.Contain("Total R$ 25,00, pago R$ 15,00, falta R$ 10,00.")
            .And.Contain("Crédito em cupom: R$ 10,00")
            .And.NotContain("Dinheiro recebido").And.NotContain("Coberto").And.NotContain("Situação:").And.NotContain("Devoluções registradas")
            .And.NotContain("Reservado para devolução").And.NotContain("crédito na sua conta");

        var conversaAlheia = Conversa.Abrir(empresa, "5511988887777", DateTime.UtcNow, "Outro cliente", Guid.NewGuid());
        conversaAlheia.DefinirPedidoEmAndamento(pedido.Id);
        var outroCliente = new ContextoTurnoAgente(empresa, conversaAlheia, DateTime.UtcNow);
        (await ferramenta.ExecutarAsync(outroCliente, JsonSerializer.SerializeToElement(new { })))
            .Should().Contain("pedido_nao_encontrado");
        outroCliente.RespostaVerificada.Should().BeNull();
    }

    /// <summary>
    /// #2515, conversa 96ca9f9e: o cliente respondeu "2" à lista de janelas e o agente consultou o pedido sem id.
    /// Sem pedido em andamento, a ferramenta caiu no último pedido do cliente, cancelado havia 10 dias, e o texto
    /// verificado saiu literal: "Situação registrada: Cancelado... Falta pagar: R$ 19,00".
    /// </summary>
    [Fact]
    public async Task SemPedidoEmAndamento_UltimoPedidoCanceladoNaoViraRespostaVerificada()
    {
        var empresa = Guid.NewGuid();
        var cliente = Cliente.Criar(empresa, "Felipe");
        var pedido = Pedido.Criar(empresa, cliente);
        pedido.Total = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(19m);
        pedido.Cancelar();
        var conversa = Conversa.Abrir(empresa, "5511999998888", DateTime.UtcNow, "Felipe", cliente.Id);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresa, pedido.Id).Returns(pedido);
        pedidos.ListByClienteAsync(empresa, cliente.Id, 1).Returns([pedido]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        var ferramenta = new ConsultarPedidoFerramenta(pedidos, new(pedidos), Substitute.For<IConfiguracaoAtendimentoRepository>(),
            new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), creditos), creditos);
        var contexto = new ContextoTurnoAgente(empresa, conversa, DateTime.UtcNow);

        using var json = JsonDocument.Parse(await ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new { })));

        json.RootElement.GetProperty("erro").GetString().Should().Be("sem_pedido_em_andamento");
        json.RootElement.GetProperty("ultimoPedido").GetProperty("pedido_id").GetGuid().Should().Be(pedido.Id);
        contexto.RespostaVerificada.Should().BeNull();
    }

    [Fact]
    public async Task PedidoCanceladoInformadoNaoCobraFaltaPagarNemPrevisao()
    {
        var empresa = Guid.NewGuid();
        var cliente = Cliente.Criar(empresa, "Felipe");
        var pedido = Pedido.Criar(empresa, cliente);
        pedido.Total = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(19m);
        pedido.Cancelar();
        var conversa = Conversa.Abrir(empresa, "5511999998888", DateTime.UtcNow, "Felipe", cliente.Id);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresa, pedido.Id).Returns(pedido);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        var ferramenta = new ConsultarPedidoFerramenta(pedidos, new(pedidos), Substitute.For<IConfiguracaoAtendimentoRepository>(),
            new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), creditos), creditos);
        var contexto = new ContextoTurnoAgente(empresa, conversa, DateTime.UtcNow);

        using var json = JsonDocument.Parse(await ferramenta.ExecutarAsync(contexto,
            JsonSerializer.SerializeToElement(new { pedido_id = pedido.Id })));

        json.RootElement.GetProperty("faltaPagar").GetString().Should().Be("R$ 0,00");
        json.RootElement.GetProperty("situacao").GetString().Should().Be("Cancelado");
        json.RootElement.GetProperty("total").GetString().Should().Be("R$ 19,00");
        // F8 (#3662): fato estruturado para o modelo; nada de resumo interno pronto para repassar ao cliente.
        contexto.RespostaVerificada.Should().BeNull();
    }

    /// <summary>
    /// F8 (#3662): o vínculo da conversa ainda apontava para a Comanda #5 cancelada e "quero uma lasanha" recebeu o resumo
    /// interno dela. Pedido finalizado não é o pedido atual: sem pedido_id, cai em "sem_pedido_em_andamento".
    /// </summary>
    [Fact]
    public async Task ComandaCanceladaVinculadaNaoEPedidoAtualNemRespostaVerificada()
    {
        var empresa = Guid.NewGuid();
        var cliente = Cliente.Criar(empresa, "Felipe");
        var pedido = Pedido.Criar(empresa, cliente);
        pedido.Total = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(19m);
        pedido.Cancelar();
        var conversa = Conversa.Abrir(empresa, "5511999998888", DateTime.UtcNow, "Felipe", cliente.Id);
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdAsync(empresa, pedido.Id).Returns(pedido);
        pedidos.GetByIdWithDetailsAsync(empresa, pedido.Id).Returns(pedido);
        pedidos.ListByClienteAsync(empresa, cliente.Id, 1).Returns([pedido]);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        var ferramenta = new ConsultarPedidoFerramenta(pedidos, new(pedidos), Substitute.For<IConfiguracaoAtendimentoRepository>(),
            new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), creditos), creditos);
        var contexto = new ContextoTurnoAgente(empresa, conversa, DateTime.UtcNow);

        var resultado = await ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new { }));

        resultado.Should().Contain("sem_pedido_em_andamento").And.NotContain("Cobertura atual").And.NotContain("Falta pagar");
        contexto.RespostaVerificada.Should().BeNull();
    }

    /// <summary>Revisão da PR #3666: pedido Entregue também é finalizado; o texto verificado vai direto ao cliente.</summary>
    [Fact]
    public async Task PedidoEntregueInformadoVaiSoComoFatoEstruturado()
    {
        var empresa = Guid.NewGuid();
        var cliente = Cliente.Criar(empresa, "Felipe");
        var pedido = Pedido.Criar(empresa, cliente);
        pedido.Total = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(19m);
        pedido.MudarStatus(EasyStock.Domain.Sales.StatusPedido.Preparando);
        pedido.MudarStatus(EasyStock.Domain.Sales.StatusPedido.Pronto);
        pedido.MudarStatus(EasyStock.Domain.Sales.StatusPedido.Entregue);
        var conversa = Conversa.Abrir(empresa, "5511999998888", DateTime.UtcNow, "Felipe", cliente.Id);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresa, pedido.Id).Returns(pedido);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        var ferramenta = new ConsultarPedidoFerramenta(pedidos, new(pedidos), Substitute.For<IConfiguracaoAtendimentoRepository>(),
            new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), creditos), creditos);
        var contexto = new ContextoTurnoAgente(empresa, conversa, DateTime.UtcNow);

        using var json = JsonDocument.Parse(await ferramenta.ExecutarAsync(contexto,
            JsonSerializer.SerializeToElement(new { pedido_id = pedido.Id })));

        json.RootElement.GetProperty("situacao").GetString().Should().Be("Entregue");
        contexto.RespostaVerificada.Should().BeNull();
    }

    // ── #3651 parte 2: visitante do site em conferência, pedido sem cliente ──

    private static (ConsultarPedidoFerramenta Ferramenta, IPedidoRepository Pedidos, ICreditoClienteComandaRepository Creditos,
        Guid Empresa, Conversa Conversa, Pedido Pedido) CenarioConferencia()
    {
        var empresa = Guid.NewGuid();
        var pedido = Pedido.Criar(empresa, origem: "storefront");
        pedido.Total = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(25m);
        var conversa = Conversa.Abrir(empresa, "sessao-1", DateTime.UtcNow, "Visitante", canal: EasyStock.Domain.Enums.Atendimento.CanalConversa.ChatSite);
        conversa.ExigirConferenciaCliente();
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresa, pedido.Id).Returns(pedido);
        var creditos = Substitute.For<ICreditoClienteComandaRepository>();
        var ferramenta = new ConsultarPedidoFerramenta(pedidos, new(pedidos), Substitute.For<IConfiguracaoAtendimentoRepository>(),
            new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), creditos), creditos);
        return (ferramenta, pedidos, creditos, empresa, conversa, pedido);
    }

    [Fact]
    public async Task Conferencia_ConsultaOPedidoSemClienteEmAndamento()
    {
        var x = CenarioConferencia();
        var contexto = new ContextoTurnoAgente(x.Empresa, x.Conversa, DateTime.UtcNow);

        var resultado = await x.Ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new { }));

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("pedido_id").GetGuid().Should().Be(x.Pedido.Id);
        await x.Pedidos.DidNotReceiveWithAnyArgs().ListByClienteAsync(default, default, default);
        await x.Creditos.DidNotReceiveWithAnyArgs().ListarAsync(default, default, default);
    }

    [Fact]
    public async Task Conferencia_SemPedidoEmAndamento_NaoListaHistoricoNenhum()
    {
        var x = CenarioConferencia();
        x.Conversa.DefinirPedidoEmAndamento(null);
        var contexto = new ContextoTurnoAgente(x.Empresa, x.Conversa, DateTime.UtcNow);

        var resultado = await x.Ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new { }));

        resultado.Should().Contain("cliente_sem_pedidos");
        await x.Pedidos.DidNotReceiveWithAnyArgs().ListByClienteAsync(default, default, default);
    }

    [Fact]
    public async Task Conferencia_PedidoInformadoQueNaoEOEmAndamentoOuTemCliente_NaoEncontrado()
    {
        var x = CenarioConferencia();
        var outroSemCliente = Pedido.Criar(x.Empresa, origem: "storefront");
        var doCadastro = Pedido.Criar(x.Empresa, origem: "storefront");
        doCadastro.ClienteId = Guid.NewGuid();
        x.Pedidos.GetByIdWithDetailsAsync(x.Empresa, outroSemCliente.Id).Returns(outroSemCliente);
        x.Pedidos.GetByIdWithDetailsAsync(x.Empresa, doCadastro.Id).Returns(doCadastro);

        foreach (var id in new[] { outroSemCliente.Id, doCadastro.Id })
        {
            var contexto = new ContextoTurnoAgente(x.Empresa, x.Conversa, DateTime.UtcNow);
            (await x.Ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new { pedido_id = id })))
                .Should().Contain("pedido_nao_encontrado");
            contexto.RespostaVerificada.Should().BeNull();
        }
    }
}
