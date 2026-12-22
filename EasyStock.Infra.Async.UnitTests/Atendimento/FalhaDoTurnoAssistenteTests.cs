using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Infra.Async.Atendimento;
using FluentAssertions;
using NSubstitute;

namespace EasyStock.Infra.Async.UnitTests.Atendimento;

/// <summary>#3900: adiar e escalar um turno que falhou. O turno em si é do use case, coberto nos testes da Application.</summary>
public class FalhaDoTurnoAssistenteTests
{
    private static readonly DateTime Agora = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    private sealed class RelogioFixo : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Agora, TimeSpan.Zero);
    }

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IEstadoAssistenteConversaRepository _estados = Substitute.For<IEstadoAssistenteConversaRepository>();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly IEscaladorConversa _escalador = Substitute.For<IEscaladorConversa>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly Conversa _conversa;
    private readonly EstadoAssistenteConversa _estado;
    private readonly IFalhaDoTurnoAssistente _execucao;

    public FalhaDoTurnoAssistenteTests()
    {
        _conversa = Conversa.Abrir(_empresaId, "5511999990000", Agora);
        _estado = EstadoAssistenteConversa.Criar(_empresaId, _conversa.Id, Agora);
        _estado.AgendarTurno(Agora, Agora);
        _estados.ObterAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_estado);
        _conversas.ObterPorIdAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_conversa);
        _execucao = new FalhaDoTurnoAssistente(_estados, _conversas, _escalador, _uow, new RelogioFixo());
    }

    [Fact]
    public async Task AdiarEmpurraOTurnoEGrava()
    {
        var depois = Agora.AddSeconds(60);

        await _execucao.AdiarAsync(_empresaId, _conversa.Id, depois, CancellationToken.None);

        _estado.TurnoDevidoEm.Should().Be(depois);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task EscalarChamaAEquipeEConcluiOTurno()
    {
        await _execucao.EscalarEConcluirAsync(_empresaId, _conversa.Id, CancellationToken.None);

        await _escalador.Received(1).EscalarAsync(_empresaId, _conversa, Arg.Any<string>(), Agora, Arg.Any<CancellationToken>());
        _estado.TurnoDevidoEm.Should().BeNull();
        _estado.HumanoChamadoEm.Should().Be(Agora);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task EmConversaAssumidaSoConcluiOTurno_SemEscalarNemTirarOResponsavel()
    {
        var pessoa = Guid.NewGuid();
        _conversa.Assumir(Agora, pessoa);

        await _execucao.EscalarEConcluirAsync(_empresaId, _conversa.Id, CancellationToken.None);

        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
        _conversa.AssumidaPorUsuarioId.Should().Be(pessoa);
        _estado.HumanoChamadoEm.Should().BeNull();
        _estado.TurnoDevidoEm.Should().BeNull();
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task SemTurnoDevidoNaoFazNada()
    {
        _estado.ConcluirTurno(Agora);

        await _execucao.EscalarEConcluirAsync(_empresaId, _conversa.Id, CancellationToken.None);
        await _execucao.AdiarAsync(_empresaId, _conversa.Id, Agora.AddMinutes(1), CancellationToken.None);

        await _escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
        await _uow.DidNotReceive().CommitAsync();
    }
}
