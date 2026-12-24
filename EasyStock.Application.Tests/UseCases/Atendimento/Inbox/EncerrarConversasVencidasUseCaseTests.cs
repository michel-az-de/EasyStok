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
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeTimeProvider _relogio = new(Agora);
    private EncerrarConversasVencidasUseCase UseCase => new(_conversas, _uow, _relogio);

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
        await _conversas.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Autor == AutorMensagem.Sistema && m.Texto!.Contains("24 h")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MantemQuandoALojaRespondeuHaPouco_MesmoComJanelaVencida()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(30), saidaHa: TimeSpan.FromHours(2));

        _conversas.ObterUltimaPalavraEmAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(Agora.UtcDateTime.AddHours(-2));

        var encerrou = await Encerrar(conversa);

        encerrou.Should().BeFalse();
        conversa.EstaAberta.Should().BeTrue();
    }

    [Fact]
    public async Task AvisoAutomaticoPosteriorNaoSeguraAConversa()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(30), saidaHa: TimeSpan.FromHours(2)); // o aviso
        _conversas.ObterUltimaPalavraEmAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(Agora.UtcDateTime.AddHours(-30));

        (await Encerrar(conversa)).Should().BeTrue();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task PedidoCancelado_SoEncerraSemOutroPedidoEmAndamento(bool outroPedido, bool encerra)
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(1));
        _conversas.TemPedidoEmAndamentoAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(outroPedido);

        var encerrou = await UseCase.EncerrarPorPedidoCanceladoAsync(_empresa, conversa.Id, Agora.UtcDateTime.AddHours(-1), CancellationToken.None);

        encerrou.Should().Be(encerra);
        conversa.EstaAberta.Should().Be(!encerra);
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
    }

    [Fact]
    public async Task PedeAoRepositorioSoOQueSemAtividadeHaMaisDeVinteEQuatroHoras()
    {
        await UseCase.ListarAsync();

        await _conversas.Received(1).ListarVencidasParaEncerrarAsync(
            Agora.UtcDateTime.AddHours(-24), Agora.UtcDateTime.AddDays(-7), EncerrarConversasVencidasUseCase.LotePadrao, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ClientePorUltimoHaTresDias_FicaAberta()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromDays(3));
        _conversas.ClienteFalouPorUltimoAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(true);

        (await Encerrar(conversa)).Should().BeFalse();

        conversa.EstaAberta.Should().BeTrue();
        await _conversas.DidNotReceive().AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>());
        _uow.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task ClientePorUltimoHaOitoDias_EncerraComANotaDosSeteDias()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromDays(8));
        _conversas.ClienteFalouPorUltimoAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(true);

        (await Encerrar(conversa)).Should().BeTrue();

        conversa.EstaAberta.Should().BeFalse();
        await _conversas.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Texto == EncerrarConversasVencidasUseCase.TextoNotaClienteSemResposta), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LojaPorUltimoHaVinteECincoHoras_EncerraComANotaDasVinteEQuatroHoras()
    {
        var conversa = Aberta(CanalConversa.WhatsApp, TimeSpan.FromHours(26), saidaHa: TimeSpan.FromHours(25));
        _conversas.ClienteFalouPorUltimoAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(false);

        (await Encerrar(conversa)).Should().BeTrue();

        await _conversas.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Texto == EncerrarConversasVencidasUseCase.TextoNota), Arg.Any<CancellationToken>());
    }
}
