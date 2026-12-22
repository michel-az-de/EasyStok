using System.Text.Json;
using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Integration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace EasyStock.Application.Tests.Events.Atendimento;

/// <summary>#3900: o gatilho só agenda. Nada de turno, de modelo nem de espera dentro do despacho do outbox.</summary>
public class AgendarTurnoAssistenteHandlerTests
{
    private static readonly DateTimeOffset Inicio = new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly Guid _conversaId = Guid.NewGuid();
    private readonly IEstadoAssistenteConversaRepository _estados = Substitute.For<IEstadoAssistenteConversaRepository>();
    private readonly ITenantFeatureFlagRepository _flags = Substitute.For<ITenantFeatureFlagRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _relogio = new(Inicio);
    private readonly LogCapturado _log = new();
    private readonly AgendarTurnoAssistenteHandler _handler;

    private sealed class LogCapturado : ILogger<AgendarTurnoAssistenteHandler>
    {
        public List<string> Linhas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Linhas.Add(formatter(state, exception));
    }

    public AgendarTurnoAssistenteHandlerTests()
    {
        _handler = new AgendarTurnoAssistenteHandler(_estados, _flags, _uow, _relogio, _log);
    }

    private void FlagLigada(bool ligada) =>
        _flags.ListarAtivasAsync(_empresaId, Arg.Any<CancellationToken>())
            .Returns(ligada ? new[] { FeatureCatalogo.AssistenteSombra } : Array.Empty<string>());

    private OutboxEventoIntegracao Evento() => OutboxEventoIntegracao.Criar(
        _empresaId, MensagemRecebidaAssistenteEvent.TipoEvento, "Conversa", _conversaId,
        JsonSerializer.Serialize(new MensagemRecebidaAssistenteEvent(_empresaId, _conversaId, Guid.NewGuid()),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));

    [Fact]
    public void TipoDoEventoEOCombinado() =>
        _handler.TipoEvento.Should().Be("atendimento.assistente.mensagem_recebida");

    [Fact]
    public async Task FlagDesligadaNaoGravaNada()
    {
        FlagLigada(false);

        await _handler.HandleAsync(Evento(), CancellationToken.None);

        await _estados.DidNotReceiveWithAnyArgs().AdicionarAsync(default!, default);
        await _estados.DidNotReceiveWithAnyArgs().ObterAsync(default, default, default);
        await _uow.DidNotReceive().CommitAsync();
        _log.Linhas.Should().ContainSingle().Which.Should().Be(
            $"Assistente em sombra desligada para a loja: turno não agendado. empresa={_empresaId} conversa={_conversaId}.");
    }

    [Fact]
    public async Task FlagLigadaLogaOAgendamentoENaoALinhaDeDesligada()
    {
        FlagLigada(true);

        await _handler.HandleAsync(Evento(), CancellationToken.None);

        var devidoEm = (Inicio.UtcDateTime + AgendarTurnoAssistenteHandler.JanelaDeRajada);
        _log.Linhas.Should().ContainSingle().Which.Should().Be(
            $"Turno da assistente agendado: empresa={_empresaId} conversa={_conversaId} devidoEm={devidoEm.ToString(System.Globalization.CultureInfo.InvariantCulture)}.");
    }

    [Fact]
    public async Task FlagLigadaCriaOEstadoEAgendaAposAJanelaDeRajada()
    {
        FlagLigada(true);
        EstadoAssistenteConversa? criado = null;
        await _estados.AdicionarAsync(Arg.Do<EstadoAssistenteConversa>(e => criado = e), Arg.Any<CancellationToken>());

        await _handler.HandleAsync(Evento(), CancellationToken.None);

        criado.Should().NotBeNull();
        criado!.EmpresaId.Should().Be(_empresaId);
        criado.ConversaId.Should().Be(_conversaId);
        criado.TurnoDevidoEm.Should().Be(Inicio.UtcDateTime + TimeSpan.FromSeconds(8));
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task SegundaMensagemEmpurraADataDoTurno()
    {
        FlagLigada(true);
        var estado = EstadoAssistenteConversa.Criar(_empresaId, _conversaId, Inicio.UtcDateTime);
        estado.AgendarTurno(Inicio.UtcDateTime + AgendarTurnoAssistenteHandler.JanelaDeRajada, Inicio.UtcDateTime);
        _estados.ObterAsync(_empresaId, _conversaId, Arg.Any<CancellationToken>()).Returns(estado);
        _relogio.Advance(TimeSpan.FromSeconds(5));

        await _handler.HandleAsync(Evento(), CancellationToken.None);

        estado.TurnoDevidoEm.Should().Be(Inicio.UtcDateTime + TimeSpan.FromSeconds(13));
        await _estados.DidNotReceiveWithAnyArgs().AdicionarAsync(default!, default);
    }

    [Fact]
    public void OHandlerNaoDependeDoTurnoNemDoModelo()
    {
        var dependencias = typeof(AgendarTurnoAssistenteHandler).GetConstructors().Single()
            .GetParameters().Select(p => p.ParameterType.Name);

        dependencias.Should().NotContain(["ExecutarTurnoAssistenteUseCase", "IAgenteLlmClient", "IEscaladorConversa"]);
    }
}
