using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// #3744: o pedido em andamento da conversa é o vínculo dela ou, sem vínculo, o último pedido do cliente lançado pela equipe.
/// Vale só em cotação (até a produção) e até 48 h depois de criado.
/// </summary>
public class PedidoEmAndamentoDaConversaTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly DateTime Agora = new(2026, 12, 11, 23, 13, 0, DateTimeKind.Utc);

    private static Pedido NovoPedido(Guid? clienteId, string origem, StatusPedido status = StatusPedido.Aguardando, DateTime? criadoEm = null)
    {
        var pedido = new Pedido { Id = Guid.NewGuid(), EmpresaId = Empresa, ClienteId = clienteId, Origem = origem, CriadoEm = criadoEm ?? Agora.AddMinutes(-30) };
        if (status != StatusPedido.Aguardando) pedido.MudarStatus(status);
        return pedido;
    }

    private static IPedidoRepository Repositorio() => Substitute.For<IPedidoRepository>();

    [Fact]
    public async Task VinculoAberto_DevolveOPedido()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var pedido = NovoPedido(clienteId, OrigemPedido.WhatsApp);
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Repositorio();
        pedidos.GetByIdWithDetailsAsync(Empresa, pedido.Id).Returns(pedido);

        var resolvido = await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default);

        Assert.Same(pedido, resolvido);
    }

    [Fact]
    public async Task VinculoCancelado_NaoContaComoEmAndamento()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var pedido = NovoPedido(clienteId, OrigemPedido.WhatsApp);
        pedido.Cancelar();
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Repositorio();
        pedidos.GetByIdWithDetailsAsync(Empresa, pedido.Id).Returns(pedido);
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido>());

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task VinculoDeOutroCliente_NaoConta()
    {
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", Guid.NewGuid());
        var pedido = NovoPedido(Guid.NewGuid(), OrigemPedido.WhatsApp);
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Repositorio();
        pedidos.GetByIdWithDetailsAsync(Empresa, pedido.Id).Returns(pedido);

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task VinculoDeOutraEmpresa_NaoConta()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var pedido = NovoPedido(clienteId, OrigemPedido.WhatsApp);
        pedido.EmpresaId = Guid.NewGuid();
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Repositorio();
        pedidos.GetByIdWithDetailsAsync(Empresa, pedido.Id).Returns(pedido);

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task VinculoDeMaisDe48Horas_NaoConta()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var pedido = NovoPedido(clienteId, OrigemPedido.WhatsApp, criadoEm: Agora.AddDays(-3));
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Repositorio();
        pedidos.GetByIdWithDetailsAsync(Empresa, pedido.Id).Returns(pedido);

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task ConferenciaDoSite_VinculoSemCliente_DevolveOPedido()
    {
        var conversa = Conversa.Abrir(Empresa, "chatsite:abc", Agora, "Visitante", canal: CanalConversa.ChatSite);
        conversa.ExigirConferenciaCliente();
        var pedido = NovoPedido(null, OrigemPedido.Storefront);
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Repositorio();
        pedidos.GetByIdWithDetailsAsync(Empresa, pedido.Id).Returns(pedido);

        Assert.Same(pedido, await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task ConferenciaDoSite_VinculoDeClienteCadastrado_NaoConta()
    {
        var conversa = Conversa.Abrir(Empresa, "chatsite:abc", Agora, "Visitante", canal: CanalConversa.ChatSite);
        conversa.ExigirConferenciaCliente();
        var pedido = NovoPedido(Guid.NewGuid(), OrigemPedido.Storefront);
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        var pedidos = Repositorio();
        pedidos.GetByIdWithDetailsAsync(Empresa, pedido.Id).Returns(pedido);

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task SemVinculo_UltimoPedidoDaEquipeAberto_DevolveOPedidoCarregadoComItens()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var daEquipe = NovoPedido(clienteId, "mobile");
        var pedidos = Repositorio();
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido> { daEquipe });
        pedidos.GetByIdWithDetailsAsync(Empresa, daEquipe.Id).Returns(daEquipe);

        Assert.Same(daEquipe, await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task SemVinculo_PedidoDaEquipeEmPreparando_NaoBloqueia()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var preparando = NovoPedido(clienteId, "mobile", StatusPedido.Preparando);
        var pedidos = Repositorio();
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido> { preparando });

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task SemVinculo_PedidoDaEquipeDeTresDias_NaoBloqueia()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var antigo = NovoPedido(clienteId, "mobile", criadoEm: Agora.AddDays(-3));
        var pedidos = Repositorio();
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido> { antigo });

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Fact]
    public async Task SemVinculo_PedidoDaEquipeComExatas48Horas_Bloqueia()
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId);
        var limite = NovoPedido(clienteId, "mobile", criadoEm: Agora.AddHours(-48));
        var pedidos = Repositorio();
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido> { limite });
        pedidos.GetByIdWithDetailsAsync(Empresa, limite.Id).Returns(limite);

        Assert.Same(limite, await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }

    [Theory]
    [InlineData(OrigemPedido.Storefront)]
    [InlineData(OrigemPedido.StorefrontGuest)]
    [InlineData(OrigemPedido.WhatsApp)]
    public async Task SemVinculo_PedidoDoSiteOuDoAgente_NaoContaComoEquipe(string origem)
    {
        var clienteId = Guid.NewGuid();
        var conversa = Conversa.Abrir(Empresa, "5511999998888", Agora, "Laira", clienteId, CanalConversa.WhatsApp);
        var doSite = NovoPedido(clienteId, origem);
        var pedidos = Repositorio();
        pedidos.ListByClienteAsync(Empresa, clienteId, 1).Returns(new List<Pedido> { doSite });

        Assert.Null(await PedidoEmAndamentoDaConversa.ResolverAsync(pedidos, Empresa, conversa, Agora, default));
    }
}
