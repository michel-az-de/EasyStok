using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.Atendimento.Lembretes;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Lembretes;

/// <summary>N11: o cliente sem resposta vencido também enfileira o <c>PrazoEstourado</c> (e-mail e WhatsApp).</summary>
public class AvaliarLembretesPrazoEstouradoTests
{
    private static readonly DateTime Agora = new(2026, 10, 2, 15, 0, 0, DateTimeKind.Utc);

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly ILembreteRepository _repo = Substitute.For<ILembreteRepository>();
    private readonly ICandidatosLembreteQuery _candidatos = Substitute.For<ICandidatosLembreteQuery>();
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();
    private readonly IOperacaoEventPublisher _publisher = Substitute.For<IOperacaoEventPublisher>();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(Agora));
    private readonly PrazosOptions _opcoes = new();
    private readonly List<Lembrete> _vencidos = [];

    public AvaliarLembretesPrazoEstouradoTests()
    {
        _candidatos.ListarPedidosAgendadosAsync(Arg.Any<CancellationToken>()).Returns([]);
        _candidatos.ListarPedidosSemBaixaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([]);
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([]);
        _repo.ListarAutomaticosAbertosAsync(Arg.Any<CancellationToken>()).Returns(_ => []);
        _repo.ListarVencidosSemAvisoAsync(Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => _vencidos.Where(l => l.DeveAvisar(Agora)).ToList());
    }

    private AvaliarLembretesUseCase Avaliador() =>
        new(_repo, _candidatos, _notificador, _publisher, _uow, _relogio, Options.Create(_opcoes),
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.INotificacaoRepository>(),
            Substitute.For<IEventoNotificacaoRepository>(), Substitute.For<IAudienciaUsuarios>());

    private Lembrete Vencido(TipoLembrete tipo, Guid? atendente = null)
    {
        var lembrete = Lembrete.Automatico(_empresaId, tipo, Guid.NewGuid().ToString(), "Fulana está sem resposta.", Agora,
            paraUsuarioId: atendente, conversaId: Guid.NewGuid());
        _vencidos.Add(lembrete);
        return lembrete;
    }

    private static JsonElement Payload(NSubstitute.Core.ICall chamada) =>
        JsonDocument.Parse((string)chamada.GetArguments()[2]!).RootElement;

    private List<NSubstitute.Core.ICall> Prazos() => _notificador.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(INotificadorService.EnfileirarEventoAsync)
                    && (TipoEventoNotificacao)c.GetArguments()[0]! == TipoEventoNotificacao.PrazoEstourado)
        .ToList();

    [Fact]
    public async Task ClienteSemRespostaVencidoEnfileiraPrazoEstourado()
    {
        var lembrete = Vencido(TipoLembrete.ClienteSemResposta);

        for (var rodada = 0; rodada < 3; rodada++) await Avaliador().ExecuteAsync();

        var chamada = Prazos().Should().ContainSingle("rodar três vezes não gera o segundo").Subject;
        var payload = Payload(chamada);
        payload.GetProperty("tipo_legivel").GetString().Should().Be("Cliente sem resposta");
        // #1765-8: a chave é a conversa (um e-mail por conversa); o CorrelationId segue o lembrete, único por empresa.
        payload.GetProperty("chaveIdempotencia").GetString().Should().Be($"prazo:cliente_sem_resposta:{lembrete.ConversaId}");
        payload.TryGetProperty("usuarioId", out _).Should().BeFalse("sem atendente, a audiência gestores decide");
        chamada.GetArguments()[5].Should().Be($"prazo:cliente_sem_resposta:{lembrete.Id:N}");
        await _notificador.Received(1).EnfileirarEventoAsync(
            TipoEventoNotificacao.LembreteVencido, _empresaId, Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PagamentoSemBaixaNaoEnfileiraPrazoEstourado()
    {
        Vencido(TipoLembrete.PagamentoSemBaixa);

        await Avaliador().ExecuteAsync();

        Prazos().Should().BeEmpty("pagamento sem baixa fica só no Web Push (fora de Q2)");
    }

    private void EsperandoDesde(int minutosAtras, int? slaDaLoja = null) =>
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns([new ConversaSemResposta(_empresaId, Guid.NewGuid(), Guid.NewGuid(), "Fulana", null,
                Agora.AddMinutes(-minutosAtras), slaDaLoja)]);

    private int CriadosSemResposta() => _repo.ReceivedCalls()
        .Count(c => c.GetMethodInfo().Name == nameof(ILembreteRepository.AddAsync)
                    && ((Lembrete)c.GetArguments()[0]!).Tipo == TipoLembrete.ClienteSemResposta);

    [Fact]
    public async Task ConsultaTrazDesdeOMenorSlaPossivel()
    {
        await Avaliador().ExecuteAsync();

        await _candidatos.Received(1).ListarConversasSemRespostaAsync(Agora - TimeSpan.FromMinutes(1), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(6, 1)]
    public async Task SemConfiguracaoDaLojaOLimiteVemDasOpcoes(int minutosAtras, int criados)
    {
        _opcoes.ClienteSemRespostaMin = 5;
        EsperandoDesde(minutosAtras);

        await Avaliador().ExecuteAsync();

        CriadosSemResposta().Should().Be(criados);
    }

    [Theory]
    [InlineData(9, 0)]
    [InlineData(11, 1)]
    public async Task SemConfiguracaoNenhumaOLimiteEDezMinutos(int minutosAtras, int criados)
    {
        EsperandoDesde(minutosAtras);

        await Avaliador().ExecuteAsync();

        CriadosSemResposta().Should().Be(criados);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(4, 1)]
    public async Task SlaDaLojaVenceAsOpcoes(int minutosAtras, int criados)
    {
        EsperandoDesde(minutosAtras, slaDaLoja: 3);

        await Avaliador().ExecuteAsync();

        CriadosSemResposta().Should().Be(criados);
    }

    [Fact]
    public async Task LembreteEPrazoEstouradoDizemOSlaDaLoja()
    {
        EsperandoDesde(20, slaDaLoja: 15);
        _repo.When(r => r.AddAsync(Arg.Any<Lembrete>(), Arg.Any<CancellationToken>()))
            .Do(c => _vencidos.Add(c.Arg<Lembrete>()));

        await Avaliador().ExecuteAsync();

        _vencidos.Should().ContainSingle().Which.Texto.Should().Be("Fulana está há 15 min sem resposta.");
        Payload(Prazos().Single()).GetProperty("prazo_texto").GetString().Should().Be("15 minutos");
    }

    // #2302: o atraso é a espera medida no disparo, não o SLA repetido.
    [Fact]
    public async Task AtrasoDoPrazoEstouradoEAEsperaRealDoCliente()
    {
        EsperandoDesde(47, slaDaLoja: 15);
        _repo.When(r => r.AddAsync(Arg.Any<Lembrete>(), Arg.Any<CancellationToken>()))
            .Do(c => _vencidos.Add(c.Arg<Lembrete>()));

        await Avaliador().ExecuteAsync();

        var payload = Payload(Prazos().Single());
        payload.GetProperty("prazo_texto").GetString().Should().Be("15 minutos");
        payload.GetProperty("atraso_texto").GetString().Should().Be("47 minutos");
    }

    [Fact]
    public async Task AtendenteAssumidoViraODestinatarioDoAviso()
    {
        var atendente = Guid.NewGuid();
        Vencido(TipoLembrete.ClienteSemResposta, atendente);

        await Avaliador().ExecuteAsync();

        Payload(Prazos().Single()).GetProperty("usuarioId").GetGuid().Should().Be(atendente);
    }

    [Fact]
    public async Task InterruptorDesligadoNaoEnfileiraPrazoMasSegueNoPush()
    {
        _opcoes.Habilitado = false;
        var lembrete = Vencido(TipoLembrete.ClienteSemResposta);

        await Avaliador().ExecuteAsync();

        Prazos().Should().BeEmpty();
        await _notificador.Received(1).EnfileirarEventoAsync(
            TipoEventoNotificacao.LembreteVencido, _empresaId, Arg.Any<string>(), lembrete.Id, Arg.Any<CancellationToken>());
    }

    // #1765-8: a equipe precisa saber de quem é e onde resolver. O nome vai; telefone e texto do cliente, não.
    [Fact]
    public async Task PayloadLevaONomeEOLinkDoBalcaoSemContatoDoCliente()
    {
        var conversaId = Guid.NewGuid();
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns([new ConversaSemResposta(_empresaId, conversaId, Guid.NewGuid(), "Mariana Souza", null, Agora.AddMinutes(-20))]);
        _repo.When(r => r.AddAsync(Arg.Any<Lembrete>(), Arg.Any<CancellationToken>())).Do(c => _vencidos.Add(c.Arg<Lembrete>()));

        await Avaliador().ExecuteAsync();

        var payload = Payload(Prazos().Single());
        payload.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "aviso", "tipo_legivel", "referencia", "prazo_texto", "atraso_texto", "cliente", "link", "chaveIdempotencia");
        payload.GetProperty("cliente").GetString().Should().Be("Mariana Souza");
        payload.GetProperty("link").GetString().Should().Be("https://app.easystok.online/#/m/atendimento/balcao");
        payload.GetProperty("chaveIdempotencia").GetString().Should().Be($"prazo:cliente_sem_resposta:{conversaId}");
    }

    [Fact]
    public async Task NomeDePerfilQueETelefoneNaoVaiNoAviso()
    {
        _candidatos.ListarConversasSemRespostaAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns([new ConversaSemResposta(_empresaId, Guid.NewGuid(), Guid.NewGuid(), "+55 11 98888-7777", null, Agora.AddMinutes(-20))]);
        _repo.When(r => r.AddAsync(Arg.Any<Lembrete>(), Arg.Any<CancellationToken>())).Do(c => _vencidos.Add(c.Arg<Lembrete>()));

        await Avaliador().ExecuteAsync();

        Payload(Prazos().Single()).TryGetProperty("cliente", out _).Should().BeFalse("o e-mail leva o nome, nunca o telefone");
    }

    [Fact]
    public async Task DuasEsperasNaMesmaConversaDividemAChaveDoAviso()
    {
        var conversaId = Guid.NewGuid();
        foreach (var _ in new[] { 1, 2 })
            _vencidos.Add(Lembrete.Automatico(_empresaId, TipoLembrete.ClienteSemResposta, Guid.NewGuid().ToString(),
                "Fulana está sem resposta.", Agora, conversaId: conversaId));

        await Avaliador().ExecuteAsync();

        var chamadas = Prazos();
        chamadas.Should().HaveCount(2);
        chamadas.Select(c => Payload(c).GetProperty("chaveIdempotencia").GetString()).Distinct().Should().ContainSingle();
        chamadas.Select(c => c.GetArguments()[5]).Distinct().Should().HaveCount(2, "o CorrelationId é único por empresa");
    }
}
