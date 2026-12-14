using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.TestHelpers;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Inbox;

public class EncerrarConversasVencidasUseCaseTests
{
    private static readonly DateTimeOffset Agora = new(2026, 12, 2, 7, 0, 0, TimeSpan.Zero);
    private readonly Guid _empresa = Guid.NewGuid();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly IPublicadorEventoIntegracao _publicador = Substitute.For<IPublicadorEventoIntegracao>();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeTimeProvider _relogio = new(Agora);
    private EncerrarConversasVencidasUseCase UseCase => new(_conversas, _uow, _relogio, _publicador);

    private Conversa Aberta(CanalConversa canal, TimeSpan entradaHa, TimeSpan? saidaHa = null)
    {
        var agora = Agora.UtcDateTime;
        var conversa = Conversa.Abrir(_empresa, canal == CanalConversa.Email ? "cliente@exemplo.com" : "5511999990001", agora - entradaHa, canal: canal);
        conversa.RegistrarEntrada(agora - entradaHa);
        if (saidaHa is { } s) conversa.RegistrarSaida(agora - s);
        _conversas.ObterPorIdComLockAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        return conversa;
    }

    private Task<bool> Encerrar(Conversa c) => UseCase.EncerrarAsync(new ConversaVencida(_empresa, c.Id), CancellationToken.None);

    [Fact]
    public async Task EncerraSilenciosaForaDaJanela_PedeParaNaoDespedirEDeixaNota()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(30));

        var encerrou = await Encerrar(conversa);

        encerrou.Should().BeTrue();
        conversa.EstaAberta.Should().BeFalse();
        await _publicador.Received(1).PublicarAsync<ConversaEncerradaEvent>(_empresa, ConversaEncerradaEvent.TipoEvento, "Conversa", conversa.Id,
            Arg.Is<ConversaEncerradaEvent>(e => e.DespedidaNoConsole), ct: Arg.Any<CancellationToken>());
        await _conversas.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.Texto!.Contains("24 h")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MantemQuandoALojaRespondeuHaPouco_MesmoComJanelaVencida()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(30), saidaHa: TimeSpan.FromHours(2));

        var encerrou = await Encerrar(conversa);

        encerrou.Should().BeFalse();
        conversa.EstaAberta.Should().BeTrue();
        await _publicador.DidNotReceiveWithAnyArgs().PublicarAsync<ConversaEncerradaEvent>(default, default!, default!, default, default!, ct: default);
    }

    [Fact]
    public async Task MantemQuandoUmPedidoEmAndamentoFoiVinculadoDepoisDaListagem()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(30));
        _conversas.TemPedidoEmAndamentoAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(true);

        (await Encerrar(conversa)).Should().BeFalse();

        conversa.EstaAberta.Should().BeTrue();
    }

    [Fact]
    public async Task MantemDentroDaJanela_ReavaliadaSobTrava()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(3)); // a lista estava velha: o cliente escreveu depois

        var encerrou = await Encerrar(conversa);

        encerrou.Should().BeFalse();
        conversa.EstaAberta.Should().BeTrue();
    }

    [Fact]
    public async Task CanalSemJanelaEncerraPorVinteEQuatroHorasSemMensagem()
    {
        var parada = Aberta(CanalConversa.Email, TimeSpan.FromHours(26));
        (await Encerrar(parada)).Should().BeTrue();
        parada.EstaAberta.Should().BeFalse();
    }

    [Fact]
    public async Task ConversaJaEncerradaNaoPublicaDeNovo()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(30));
        conversa.Encerrar(Agora.UtcDateTime);

        (await Encerrar(conversa)).Should().BeFalse();
        await _publicador.DidNotReceiveWithAnyArgs().PublicarAsync<ConversaEncerradaEvent>(default, default!, default!, default, default!, ct: default);
    }

    [Fact]
    public async Task PedeAoRepositorioSoOQueSemAtividadeHaMaisDeVinteEQuatroHoras()
    {
        await UseCase.ListarAsync();

        await _conversas.Received(1).ListarVencidasParaEncerrarAsync(
            Agora.UtcDateTime.AddHours(-24), EncerrarConversasVencidasUseCase.LotePadrao, Arg.Any<CancellationToken>());
    }
}
