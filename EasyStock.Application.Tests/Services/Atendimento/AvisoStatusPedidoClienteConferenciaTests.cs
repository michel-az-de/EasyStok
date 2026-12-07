using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using PedidoEntity = EasyStock.Domain.Entities.Pedido;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3651: pedido sem cliente (conferência do site) avisa só pela conversa; o telefone digitado pode ser de outra pessoa.</summary>
public class AvisoStatusPedidoClienteConferenciaTests
{
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();
    private readonly IPedidoRepository _pedidos = Substitute.For<IPedidoRepository>();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();

    private async Task<bool> EnfileirarAsync(CanalConversa canal, bool emConferencia = true, string? telefoneDoPedido = "5511999990000")
    {
        var pedido = PedidoEntity.Criar(_empresaId, origem: "storefront");
        pedido.ClienteTelefone = telefoneDoPedido;
        var conversa = Conversa.Abrir(_empresaId, canal == CanalConversa.WhatsApp ? "5511999990000" : "sessao-1", DateTime.UtcNow, "Visitante", canal: canal);
        if (emConferencia) conversa.ExigirConferenciaCliente();
        conversa.DefinirPedidoEmAndamento(pedido.Id);
        _pedidos.GetByIdAsync(_empresaId, pedido.Id).Returns(pedido);
        _conversas.ObterIdPorPedidoAsync(_empresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns(conversa.Id);
        _conversas.ObterPorIdAsync(_empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var aviso = new AvisoStatusPedidoCliente(_pedidos, Substitute.For<IClienteRepository>(), Substitute.For<IVagaOcupadaRepository>(),
            Substitute.For<IStorefrontRepository>(), new PoliticaEnvioCliente(Substitute.For<IConsentimentoContatoRepository>()),
            _notificador, Substitute.For<ITenantContextAccessor>(), NullLogger<AvisoStatusPedidoCliente>.Instance, _conversas);

        return await aviso.EnfileirarAsync(TipoEventoNotificacao.PedidoSaiuParaEntrega, _empresaId, pedido.Id, "saiu", default);
    }

    [Fact]
    public async Task PedidoSemClienteEmConferenciaDoSite_NuncaVaiParaOWhatsAppDoTelefoneDigitado()
    {
        (await EnfileirarAsync(CanalConversa.ChatSite)).Should().BeFalse();

        await _notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default, default);
    }

    [Theory]
    [InlineData(CanalConversa.WhatsApp)]
    [InlineData(CanalConversa.ChatSite)]
    public async Task PedidoSemClienteForaDaConferencia_SegueIndoParaOWhatsApp(CanalConversa canal)
    {
        (await EnfileirarAsync(canal, emConferencia: false)).Should().BeTrue();

        await _notificador.ReceivedWithAnyArgs(1).EnfileirarEventoAsync(default, default, default!, default, default, default);
    }
}
