using EasyStock.Api.BackgroundServices;
using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Application.Services.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Logging;

namespace EasyStock.Api.UnitTests.BackgroundServices;

/// <summary>
/// #3631: o canhoto parado gravava um Warning a cada 2 min (348 num dia). Agora o Warning sai uma vez por canhoto,
/// quando o aviso externo é enfileirado; o repetido vai para Debug.
/// </summary>
public class RodadaImpressaoAtrasadaTests
{
    private static ImpressaoAtrasada Canhoto() =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow.AddMinutes(-10));

    private static Task Rodar(IReadOnlyList<ImpressaoAtrasada> lista, bool prazos, Func<ImpressaoAtrasada, CancellationToken, Task<bool>> notificar,
        HashSet<Guid> jaLogadas, Coletor log) =>
        RodadaImpressaoAtrasada.AvisarAsync(lista, new PrazosOptions { Habilitado = prazos }, notificar, jaLogadas, log, CancellationToken.None);

    [Fact]
    public async Task Enfileirou_agora_grava_um_Warning_por_canhoto_com_o_id()
    {
        var a = Canhoto(); var b = Canhoto(); var log = new Coletor();

        await Rodar([a, b], true, (_, _) => Task.FromResult(true), [], log);

        log.Contagem(LogLevel.Warning).Should().Be(2);
        log.Linhas(LogLevel.Warning).Should().Contain(l => l.Contains(a.ImpressaoId.ToString()))
            .And.Contain(l => l.Contains(b.ImpressaoId.ToString()));
    }

    [Fact]
    public async Task Ja_avisado_nao_grava_Warning()
    {
        var c = Canhoto(); var log = new Coletor();

        await Rodar([c], true, (_, _) => Task.FromResult(false), [], log);

        log.Contagem(LogLevel.Warning).Should().Be(0);
        log.Linhas(LogLevel.Debug).Should().Contain(l => l.Contains("já avisado") && l.Contains(c.ImpressaoId.ToString()));
    }

    [Fact]
    public async Task Duas_rodadas_com_o_mesmo_canhoto_dao_um_Warning_no_total()
    {
        var c = Canhoto(); var log = new Coletor(); var enfileirados = new HashSet<Guid>();
        Task<bool> Notificar(ImpressaoAtrasada i, CancellationToken _) => Task.FromResult(enfileirados.Add(i.ImpressaoId));

        await Rodar([c], true, Notificar, [], log);
        await Rodar([c], true, Notificar, [], log);

        log.Contagem(LogLevel.Warning).Should().Be(1);
    }

    [Fact]
    public async Task Prazos_desligado_avisa_uma_vez_por_canhoto_enquanto_ele_continua_parado()
    {
        var c = Canhoto(); var log = new Coletor(); var jaLogadas = new HashSet<Guid>();

        await Rodar([c], false, (_, _) => Task.FromResult(false), jaLogadas, log);
        await Rodar([c], false, (_, _) => Task.FromResult(false), jaLogadas, log);

        log.Contagem(LogLevel.Warning).Should().Be(1);
    }

    [Fact]
    public async Task Prazos_desligado_esquece_o_canhoto_que_saiu_da_fila()
    {
        var c = Canhoto(); var log = new Coletor(); var jaLogadas = new HashSet<Guid>();

        await Rodar([c], false, (_, _) => Task.FromResult(false), jaLogadas, log);
        await Rodar([], false, (_, _) => Task.FromResult(false), jaLogadas, log);

        jaLogadas.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lista_vazia_limpa_o_conjunto_e_nao_notifica(bool prazos)
    {
        var jaLogadas = new HashSet<Guid> { Guid.NewGuid() }; var chamou = false;

        await Rodar([], prazos, (_, _) => { chamou = true; return Task.FromResult(true); }, jaLogadas, new Coletor());

        jaLogadas.Should().BeEmpty();
        chamou.Should().BeFalse();
    }

    [Fact]
    public async Task Prazos_ligado_usa_o_bool_do_notificador_e_nao_o_conjunto_em_memoria()
    {
        var c = Canhoto(); var log = new Coletor(); var jaLogadas = new HashSet<Guid>();

        await Rodar([c], true, (_, _) => Task.FromResult(false), jaLogadas, log);

        log.Contagem(LogLevel.Warning).Should().Be(0);
        jaLogadas.Should().BeEmpty();
    }

    private sealed class Coletor : ILogger
    {
        private readonly List<(LogLevel Nivel, string Texto)> _itens = [];
        public int Contagem(LogLevel n) => _itens.Count(i => i.Nivel == n);
        public IEnumerable<string> Linhas(LogLevel n) => _itens.Where(i => i.Nivel == n).Select(i => i.Texto);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => _itens.Add((logLevel, formatter(state, exception)));
    }
}
