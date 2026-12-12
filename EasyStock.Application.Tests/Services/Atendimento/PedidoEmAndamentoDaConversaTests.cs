using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3744: o pedido em andamento da conversa é o vínculo dela ou o último pedido aberto do cliente feito pela equipe.</summary>
public class PedidoEmAndamentoDaConversaTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly DateTime Agora = new(2026, 12, 11, 23, 13, 0, DateTimeKind.Utc);

    private static Pedido Pedido(Guid clienteId, string origem) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = Empresa, ClienteId = clienteId, Origem = origem,
    };

    [Fact]
    public async Task VinculoAberto_DevolveOPedido()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var pedido = Pedido(clienteId, "mobile");
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdAsync(Empresa, pedido.Id).Returns(pedido);

        var resolvido = await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa);

        Assert.Same(pedido, resolvido);
    }

    [Fact]
    public async Task VinculoCancelado_NaoContaComoEmAndamento()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var pedido = Pedido(clienteId, "whatsapp");
        pedido.Cancelar();
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdAsync(Empresa, pedido.Id).Returns(pedido);
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido>());

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa));
    }

    [Fact]
    public async Task SemVinculo_UltimoPedidoDaEquipeAberto_DevolveOPedido()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var daEquipe = Pedido(clienteId, "mobile");
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido> { daEquipe });

        Assert.Same(daEquipe, await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa));
    }

    [Fact]
    public async Task SemVinculo_UltimoPedidoDoAgenteAberto_NaoContaComoEquipe()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId, CanalConversa.WhatsApp);
        var doAgente = Pedido(clienteId, "whatsapp");
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido> { doAgente });

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa));
    }
}
