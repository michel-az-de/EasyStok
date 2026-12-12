using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.Atendimento.Lembretes;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Lembretes;

/// <summary>
/// #3739: o cliente sem resposta repete o aviso a cada 15 min aberto, até 3 avisos. O 3º vai também a quem
/// administra a empresa. A contagem sai do outbox (marcador <c>lembrete:{id}:{n}</c>), sem coluna nova.
/// </summary>
public class AvaliarLembretesRepeticaoTests
{
    // 2026-09-30 é quarta; 15:00 UTC são 12:00 em Brasília.
    private static readonly DateTime Agora = new(2026, 9, 30, 15, 0, 0, DateTimeKind.Utc);

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly LembreteRepositoryEmMemoria _repo = new();
    private readonly ICandidatosLembreteQuery _candidatos = Substitute.For<ICandidatosLembreteQuery>();
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();
    private readonly IOperacaoEventPublisher _publisher = Substitute.For<IOperacaoEventPublisher>();
    private readonly IEventoNotificacaoRepository _eventos = Substitute.For<IEventoNotificacaoRepository>();
    private readonly IAudienciaUsuarios _audiencia = Substitute.For<IAudienciaUsuarios>();
    private readonly EasyStock.Application.Ports.Output.Persistence.INotificacaoRepository _avisos =
        Substitute.For<EasyStock.Application.Ports.Output.Persistence.INotificacaoRepository>();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(Agora));

    public AvaliarLembretesRepeticaoTests()
    {
        _candidatos.ListarPedidosAgendadosAsync(Arg.Any<CancellationToken>()).Returns([]);
        _candidatos.ListarPedidosSemBaixaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([]);
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([]);
        _audiencia.ListarDaEmpresaAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<NivelAcesso>>(), Arg.Any<CancellationToken>())
            .Returns([]);
    }

    private AvaliarLembretesUseCase Avaliador() => new(_repo, _candidatos, _notificador, _publisher, _uow, _relogio,
        Options.Create(new PrazosOptions()), _avisos, _eventos, _audiencia);

    /// <summary>Cliente sem resposta já avisado no instante informado, com a conversa ainda sem resposta.</summary>
    private async Task<(Lembrete Lembrete, Guid ConversaId)> ClienteAvisadoEm(DateTime avisadoEm, ExpedienteLoja? expediente = null)
    {
        var conversaId = Guid.NewGuid();
        var entradaId = Guid.NewGuid();
        var lembrete = Lembrete.Automatico(_empresaId, TipoLembrete.ClienteSemResposta, entradaId.ToString(),
            "Fulana está há 10 min sem resposta.", avisadoEm, conversaId: conversaId);
        lembrete.MarcarAvisado(avisadoEm);
        await _repo.AddAsync(lembrete);
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(
            [new ConversaSemResposta(_empresaId, conversaId, entradaId, "Fulana", null, Agora.AddHours(-2), 10, expediente)]);
        return (lembrete, conversaId);
    }

    private static string Marcador(Guid lembreteId, int numero) => $"lembrete:{lembreteId:N}:{numero}";

    [Fact]
    public async Task SegundoAvisoQuinzeMinutosDepoisDoPrimeiro()
    {
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-15));

        await Avaliador().ExecuteAsync();

        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>(), Marcador(lembrete.Id, 2));
    }

    [Fact]
    public async Task NaoRepeteAntesDeQuinzeMinutos()
    {
        await ClienteAvisadoEm(Agora.AddMinutes(-10));

        await Avaliador().ExecuteAsync();

        _notificador.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task TerceiroAvisoTrintaMinutosDepoisVaiAEquipeEAoAdministrador()
    {
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-30));
        _eventos.ExisteCorrelacaoAsync(_empresaId, Marcador(lembrete.Id, 2), Arg.Any<CancellationToken>()).Returns(true);
        var admin = new UsuarioParaAudiencia(Guid.NewGuid(), "Dona", "dona@exemplo.com", true, true, null, null);
        _audiencia.ListarDaEmpresaAsync(_empresaId, Arg.Is<IReadOnlyCollection<NivelAcesso>>(n => n.Contains(NivelAcesso.Admin)),
            Arg.Any<CancellationToken>()).Returns([admin]);

        await Avaliador().ExecuteAsync();

        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>(), Marcador(lembrete.Id, 3));
        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Is<string>(p => p.Contains(admin.Id.ToString())), lembrete.Id, Arg.Any<CancellationToken>(), null);
    }

    [Fact]
    public async Task AposOTerceiroAvisoNaoRepeteMais()
    {
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-60));
        _eventos.ExisteCorrelacaoAsync(_empresaId, Marcador(lembrete.Id, 2), Arg.Any<CancellationToken>()).Returns(true);
        _eventos.ExisteCorrelacaoAsync(_empresaId, Marcador(lembrete.Id, 3), Arg.Any<CancellationToken>()).Returns(true);

        await Avaliador().ExecuteAsync();

        _notificador.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task ForaDoExpedienteCadastradoNaoRepete()
    {
        var expediente = ExpedienteLoja.CriarPadrao(_empresaId);
        expediente.DefinirHorarios([new HorarioFuncionamento((int)Agora.DayOfWeek, new TimeOnly(8, 0), new TimeOnly(9, 0))]);
        await ClienteAvisadoEm(Agora.AddHours(-2), expediente);

        await Avaliador().ExecuteAsync();

        _notificador.ReceivedCalls().Should().BeEmpty("entre 10h e 12h a loja está fechada: nenhum minuto aberto");
    }

    [Fact]
    public async Task ComExpedienteAbertoRepeteQuandoJuntarQuinzeMinutosAbertos()
    {
        var expediente = ExpedienteLoja.CriarPadrao(_empresaId);
        expediente.DefinirHorarios([new HorarioFuncionamento((int)Agora.DayOfWeek, new TimeOnly(8, 0), new TimeOnly(18, 0))]);
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-15), expediente);

        await Avaliador().ExecuteAsync();

        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>(), Marcador(lembrete.Id, 2));
    }

    [Fact]
    public async Task RespostaDaEquipeEncerraARepeticao()
    {
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-30));
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([]);

        await Avaliador().ExecuteAsync();

        lembrete.EstaAberto.Should().BeFalse();
        _notificador.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task ReentregaDaMesmaRodadaNaoDuplicaOAviso()
    {
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-15));
        await Avaliador().ExecuteAsync();
        _eventos.ExisteCorrelacaoAsync(_empresaId, Marcador(lembrete.Id, 2), Arg.Any<CancellationToken>()).Returns(true);

        await Avaliador().ExecuteAsync();

        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>(), Marcador(lembrete.Id, 2));
    }
}
