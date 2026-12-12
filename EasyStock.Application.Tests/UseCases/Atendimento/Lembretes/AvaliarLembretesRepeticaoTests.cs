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
/// #3739: o cliente sem resposta repete o aviso a cada 15 min de loja aberta, contados do aviso anterior, até 3 avisos.
/// O 3º vai também a quem administra a empresa. A contagem sai do outbox (marcador <c>lembrete:{id}:{n}</c>), sem coluna nova.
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
    private readonly List<CorrelacaoOcorrida> _outbox = [];

    public AvaliarLembretesRepeticaoTests()
    {
        _candidatos.ListarPedidosAgendadosAsync(Arg.Any<CancellationToken>()).Returns([]);
        _candidatos.ListarPedidosSemBaixaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([]);
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([]);
        _audiencia.ListarDaEmpresaAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<NivelAcesso>>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // O outbox em memória: cada marcador enfileirado entra nele no instante do relógio, como o INSERT faria.
        _notificador.EnfileirarEventoAsync(Arg.Any<TipoEventoNotificacao>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>(), Arg.Any<string?>())
            .Returns(ci =>
            {
                if (ci.ArgAt<string?>(5) is { } marcador)
                    _outbox.Add(new CorrelacaoOcorrida(ci.ArgAt<Guid>(1), marcador, _relogio.GetUtcNow().UtcDateTime));
                return Task.FromResult(Guid.NewGuid());
            });
        _eventos.ListarOcorridosPorCorrelacaoAsync(Arg.Any<IReadOnlyCollection<(Guid EmpresaId, string CorrelationId)>>(),
                Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var pedidas = ci.Arg<IReadOnlyCollection<(Guid EmpresaId, string CorrelationId)>>();
                return Task.FromResult<IReadOnlyList<CorrelacaoOcorrida>>(
                    _outbox.Where(o => pedidas.Contains((o.EmpresaId, o.CorrelationId))).ToList());
            });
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

    /// <summary>Vários clientes sem resposta avisados no mesmo instante, todos com a conversa ainda sem resposta.</summary>
    private async Task AvisarVariosClientes(int quantidade, DateTime avisadoEm)
    {
        var conversas = new List<ConversaSemResposta>();
        for (var i = 0; i < quantidade; i++)
        {
            var conversaId = Guid.NewGuid();
            var entradaId = Guid.NewGuid();
            var lembrete = Lembrete.Automatico(_empresaId, TipoLembrete.ClienteSemResposta, entradaId.ToString(),
                "Um cliente está há 10 min sem resposta.", avisadoEm, conversaId: conversaId);
            lembrete.MarcarAvisado(avisadoEm);
            await _repo.AddAsync(lembrete);
            conversas.Add(new ConversaSemResposta(_empresaId, conversaId, entradaId, "Um cliente", null, Agora.AddHours(-2), 10, null));
        }
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(conversas);
    }

    private void RegistrarMarcador(Guid lembreteId, int numero, DateTime ocorridoEm) =>
        _outbox.Add(new CorrelacaoOcorrida(_empresaId, Marcador(lembreteId, numero), ocorridoEm));

    /// <summary>Expediente de todos os dias, 08h às 18h (Brasília).</summary>
    private ExpedienteLoja ExpedienteComercial()
    {
        var expediente = ExpedienteLoja.CriarPadrao(_empresaId);
        expediente.DefinirHorarios(Enumerable.Range(0, 7).Select(d => new HorarioFuncionamento(d, new TimeOnly(8, 0), new TimeOnly(18, 0))));
        return expediente;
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
    public async Task AvisadoHaSessentaMinSemRepeticaoFeitaManda_SoOSegundo()
    {
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-60));

        await Avaliador().ExecuteAsync();

        _notificador.ReceivedCalls().Should().HaveCount(1, "uma repetição por rodada, mesmo com o aviso antigo");
        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>(), Marcador(lembrete.Id, 2));
    }

    [Fact]
    public async Task SegundoAvisoHaUmMinutoNaoDaOTerceiro()
    {
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-60));
        RegistrarMarcador(lembrete.Id, 2, Agora.AddMinutes(-1));

        await Avaliador().ExecuteAsync();

        _notificador.ReceivedCalls().Should().BeEmpty("o prazo do 3º conta desde o 2º, que saiu há 1 min");
    }

    [Fact]
    public async Task TerceiroAvisoQuinzeMinutosDepoisDoSegundoVaiAEquipeEAoAdministrador()
    {
        var (lembrete, _) = await ClienteAvisadoEm(Agora.AddMinutes(-30));
        RegistrarMarcador(lembrete.Id, 2, Agora.AddMinutes(-15));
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
        RegistrarMarcador(lembrete.Id, 2, Agora.AddMinutes(-45));
        RegistrarMarcador(lembrete.Id, 3, Agora.AddMinutes(-30));

        await Avaliador().ExecuteAsync();

        _notificador.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task ViradaDeNoiteSoContaQuinzeMinutosDeLojaAberta()
    {
        // 1º aviso às 17:55 de Brasília (20:55 UTC); a loja fecha às 18:00 e abre às 08:00 do dia seguinte.
        var (lembrete, _) = await ClienteAvisadoEm(new DateTime(2026, 9, 30, 20, 55, 0, DateTimeKind.Utc), ExpedienteComercial());

        _relogio.SetUtcNow(new DateTimeOffset(2026, 9, 30, 21, 0, 0, TimeSpan.Zero)); // 18:00, fechada
        await Avaliador().ExecuteAsync();
        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 1, 11, 5, 0, TimeSpan.Zero)); // 08:05 do dia seguinte
        await Avaliador().ExecuteAsync();
        _notificador.ReceivedCalls().Should().BeEmpty("5 min antes do fechamento mais 5 min depois da abertura não somam 15");

        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 1, 11, 10, 0, TimeSpan.Zero)); // 08:10
        await Avaliador().ExecuteAsync();
        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>(), Marcador(lembrete.Id, 2));
    }

    [Fact]
    public async Task SemExpedienteCadastradoUsaOPadraoDaLojaNaMadrugada()
    {
        // Sem cadastro, conta o expediente padrão do 1º aviso (08h às 22h): 23:55 a 00:10 não é aberto.
        var (lembrete, _) = await ClienteAvisadoEm(new DateTime(2026, 10, 1, 2, 55, 0, DateTimeKind.Utc));

        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 1, 3, 10, 0, TimeSpan.Zero)); // 00:10 de quinta
        await Avaliador().ExecuteAsync();
        _notificador.ReceivedCalls().Should().BeEmpty("de madrugada o padrão da loja está fechado");

        _relogio.SetUtcNow(new DateTimeOffset(2026, 10, 1, 11, 15, 0, TimeSpan.Zero)); // 08:15
        await Avaliador().ExecuteAsync();
        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>(), Marcador(lembrete.Id, 2));
    }

    [Fact]
    public async Task UmaConsultaDeMarcadoresPorRodadaParaTodosOsCandidatos()
    {
        await AvisarVariosClientes(3, Agora.AddMinutes(-60));

        await Avaliador().ExecuteAsync();

        await _eventos.Received(1).ListarOcorridosPorCorrelacaoAsync(
            Arg.Is<IReadOnlyCollection<(Guid EmpresaId, string CorrelationId)>>(c => c.Count == 6), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RepeticoesRespeitamAvisosPorRodada()
    {
        await AvisarVariosClientes(AvaliarLembretesUseCase.AvisosPorRodada + 1, Agora.AddMinutes(-60));

        await Avaliador().ExecuteAsync();

        _outbox.Should().HaveCount(AvaliarLembretesUseCase.AvisosPorRodada, "o excedente espera a próxima rodada");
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

        await Avaliador().ExecuteAsync();

        await _notificador.Received(1).EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, _empresaId,
            Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>(), Marcador(lembrete.Id, 2));
    }
}
