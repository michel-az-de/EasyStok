using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Integration;
using EasyStock.Infra.Integrations.Marketplace.Ifood;
using EasyStock.Infra.Notifications.Hosting;
using EasyStock.Infra.Postgre.Concurrency;
using EasyStock.Infra.Postgre.IntegrationTests.Notifications;
using EasyStock.Worker.BackgroundServices;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Integration;

/// <summary>
/// F1.3 (#3859) em Postgres real, sob o papel de produção (<c>rls_test_client</c>): ordem buscar, gravar, ack, processar,
/// isolamento por empresa, evento com erro, lock entre réplicas e job desligado. O iFood é um substituto.
/// </summary>
public class IfoodEventosPollingIntegrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly DateTime Base = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private const string LojaA = "aaaaaaaa-0000-4000-8000-00000000000a";
    private const string LojaB = "bbbbbbbb-0000-4000-8000-00000000000b";

    private readonly MotorNotificacoesSuporte _s = new(fixture);
    private readonly IIfoodApi _api = Substitute.For<IIfoodApi>();
    private readonly ProcessadorFalso _processador = new();
    private readonly LogsCapturados _logs = new();

    private sealed class ProcessadorFalso : IProcessadorEventoIfood
    {
        public List<string> Ordem { get; } = [];
        public HashSet<string> Falham { get; } = [];

        public Task<SituacaoEventoIfood> ProcessarAsync(EventoIfood evento, CancellationToken ct)
        {
            lock (Ordem) Ordem.Add(evento.EventoId);
            if (Falham.Contains(evento.EventoId)) throw new InvalidOperationException("falha de teste");
            return Task.FromResult(SituacaoEventoIfood.Processado);
        }
    }

    private sealed class LogsCapturados : ILoggerProvider
    {
        public List<(LogLevel Nivel, string Texto)> Itens { get; } = [];
        public ILogger CreateLogger(string categoria) => new Registro(this);
        public void Dispose() { }

        private sealed class Registro(LogsCapturados dono) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (dono.Itens) dono.Itens.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private static IfoodEvento Evento(string id, string merchant, int minuto, string code = "PLC") =>
        new(id, code, null, $"pedido-{id}", merchant, Base.AddMinutes(minuto));

    private ServiceProvider Provider(bool ligado = true, bool habilitado = true, IDictionary<string, string?>? config = null)
    {
        _api.Habilitado.Returns(habilitado);
        var cfg = config ?? new Dictionary<string, string?>();
        if (ligado) cfg[IfoodEventosPollingService.ChaveLigado] = "true";
        return _s.ConstruirProviderDoWorker(papelRls: true, cfg, services =>
        {
            services.RemoveAll<IProcessadorEventoIfood>();
            services.AddSingleton<IProcessadorEventoIfood>(_processador);
            services.AddSingleton(_api);
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<LoopsDoWorker>();
            services.AddSingleton<IfoodEventosPoller>();
            services.AddSingleton<IfoodEventosPollingService>();
            services.AddLogging(b => b.AddProvider(_logs));
        });
    }

    private async Task<(Guid A, Guid B)> PrepararAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await fixture.ResetDatabaseAsync();
        var a = Empresa.Criar("Loja A", "11222333000181");
        var b = Empresa.Criar("Loja B", "22333444000172");
        await using var db = fixture.CreateDbContext();
        db.Empresas.AddRange(a, b);
        db.ConexoesIntegracao.AddRange(
            ConexaoIntegracao.Criar(a.Id, "ifood", LojaA, Base),
            ConexaoIntegracao.Criar(b.Id, "ifood", LojaB, Base));
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("UPDATE conexao_integracao SET saude = 1");
        return (a.Id, b.Id);
    }

    private void Entrega(params IfoodEvento[] eventos) =>
        _api.BuscarEventosAsync(default!, default).ReturnsForAnyArgs(Task.FromResult<IReadOnlyList<IfoodEvento>>(eventos));

    private Task CicloAsync(ServiceProvider sp) => sp.GetRequiredService<IfoodEventosPoller>().CicloAsync(CancellationToken.None);

    private async Task<List<EventoIfood>> GravadosAsync()
    {
        await using var db = fixture.CreateDbContext();
        return await db.EventosIfood.IgnoreQueryFilters().AsNoTracking().OrderBy(e => e.CriadoNoIfood).ToListAsync();
    }

    private IEnumerable<string> Confirmados() =>
        _api.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IIfoodApi.ConfirmarEventosAsync))
            .SelectMany(c => (IEnumerable<string>)c.GetArguments()[0]!);

    [SkippableFact]
    public async Task Evento_que_nao_grava_nao_trava_o_lote_e_recebe_ack_com_log()
    {
        await PrepararAsync();
        using var sp = Provider();
        // Codigo maior que varchar(16): o INSERT de e1 estoura no banco; e2 e bom.
        Entrega(Evento("e1", LojaA, 1, code: new string('X', 40)), Evento("e2", LojaA, 2));

        await CicloAsync(sp);

        (await GravadosAsync()).Select(e => e.EventoId).Should().Equal("e2");
        Confirmados().Should().BeEquivalentTo("e1", "e2"); // o iFood nao reentrega o que nunca vai gravar
        _logs.Itens.Should().Contain(l => l.Nivel == LogLevel.Error && l.Texto.Contains("e1") && l.Texto.Contains("XXXX") && l.Texto.Contains("pedido-e1"));
    }

    [SkippableFact]
    public async Task Evento_com_data_sem_fuso_grava_como_utc()
    {
        await PrepararAsync();
        using var sp = Provider();
        Entrega(Evento("e1", LojaA, 1) with { CreatedAt = DateTime.SpecifyKind(Base.AddMinutes(1), DateTimeKind.Unspecified) });

        await CicloAsync(sp);

        (await GravadosAsync()).Select(e => e.EventoId).Should().Equal("e1");
        Confirmados().Should().BeEquivalentTo("e1");
    }

    [SkippableFact]
    public async Task Falha_passageira_ao_gravar_nao_da_ack_e_o_evento_volta_no_ciclo_seguinte()
    {
        await PrepararAsync();
        using var sp = Provider();
        // 40001 (serializacao) imita falha passageira: nao e erro de dado, entao o lote nao pode receber ack.
        await using (var db = fixture.CreateDbContext())
            await db.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION falha_passageira() RETURNS trigger AS $$
                BEGIN RAISE EXCEPTION 'falha passageira' USING ERRCODE = '40001'; END $$ LANGUAGE plpgsql;
                DROP TRIGGER IF EXISTS falha_passageira ON ifood_eventos;
                CREATE TRIGGER falha_passageira BEFORE INSERT ON ifood_eventos
                FOR EACH ROW WHEN (NEW.evento_id = 'e1') EXECUTE FUNCTION falha_passageira();
                """);
        try
        {
            Entrega(Evento("e1", LojaA, 1), Evento("e2", LojaA, 2));

            await CicloAsync(sp);

            Confirmados().Should().BeEmpty();
            (await GravadosAsync()).Should().BeEmpty();
        }
        finally
        {
            // O banco da fixture é compartilhado: o gatilho não pode sobrar para os outros testes.
            await using var db = fixture.CreateDbContext();
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS falha_passageira ON ifood_eventos");
        }
        await CicloAsync(sp);

        (await GravadosAsync()).Select(e => e.EventoId).Should().Equal("e1", "e2");
        Confirmados().Should().BeEquivalentTo("e1", "e2");
    }

    private IfoodApiException Recusa(params string[] lojas) =>
        new(System.Net.HttpStatusCode.Forbidden, "GET events/v1.0/events:polling", "Forbidden", lojas);

    private List<string[]> ChamadasDePolling() =>
        _api.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IIfoodApi.BuscarEventosAsync))
            .Select(c => ((IEnumerable<string>)c.GetArguments()[0]!).ToArray()).ToList();

    [SkippableFact]
    public async Task Polling_403_com_loja_recusada_repete_uma_vez_sem_ela_e_loga_aviso()
    {
        await PrepararAsync();
        using var sp = Provider();
        _api.BuscarEventosAsync(default!, default).ReturnsForAnyArgs(ci =>
            ((IEnumerable<string>)ci.Args()[0]).Contains(LojaA)
                ? Task.FromException<IReadOnlyList<IfoodEvento>>(Recusa(LojaA.ToUpperInvariant()))
                : Task.FromResult<IReadOnlyList<IfoodEvento>>([Evento("e1", LojaB, 1)]));

        await CicloAsync(sp);

        var chamadas = ChamadasDePolling();
        chamadas.Should().HaveCount(2);
        chamadas[1].Should().Equal(LojaB);
        (await GravadosAsync()).Select(e => e.EventoId).Should().Equal("e1");
        Confirmados().Should().BeEquivalentTo("e1");
        _logs.Itens.Should().Contain(l => l.Nivel == LogLevel.Warning && l.Texto.Contains(LojaA, StringComparison.OrdinalIgnoreCase));
    }

    [SkippableFact]
    public async Task Polling_403_com_todas_as_lojas_recusadas_nao_chama_de_novo_nem_derruba_o_ciclo()
    {
        await PrepararAsync();
        using var sp = Provider();
        _api.BuscarEventosAsync(default!, default).ReturnsForAnyArgs(
            Task.FromException<IReadOnlyList<IfoodEvento>>(Recusa(LojaA, LojaB)));

        await CicloAsync(sp);

        ChamadasDePolling().Should().HaveCount(1);
        Confirmados().Should().BeEmpty();
        _logs.Itens.Should().Contain(l => l.Nivel == LogLevel.Warning && l.Texto.Contains(LojaA) && l.Texto.Contains(LojaB));
    }

    [SkippableFact]
    public async Task Polling_403_sem_lista_ou_segunda_falha_pula_o_lote_sem_repetir_em_loop()
    {
        await PrepararAsync();
        using var sp = Provider();
        _api.BuscarEventosAsync(default!, default).ReturnsForAnyArgs(
            Task.FromException<IReadOnlyList<IfoodEvento>>(Recusa()));

        await CicloAsync(sp);

        ChamadasDePolling().Should().HaveCount(1);

        _api.ClearReceivedCalls();
        _api.BuscarEventosAsync(default!, default).ReturnsForAnyArgs(ci =>
            Task.FromException<IReadOnlyList<IfoodEvento>>(Recusa(((IEnumerable<string>)ci.Args()[0]).First())));

        await CicloAsync(sp);

        ChamadasDePolling().Should().HaveCount(2, "a repetição é uma só, mesmo que o iFood recuse de novo");
        Confirmados().Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Ack_so_acontece_depois_de_gravar()
    {
        await PrepararAsync();
        using var sp = Provider();
        Entrega(Evento("e1", LojaA, 1));
        var gravadosNoAck = -1;
        _api.ConfirmarEventosAsync(default!, default).ReturnsForAnyArgs(async _ => gravadosNoAck = (await GravadosAsync()).Count);

        await CicloAsync(sp);

        gravadosNoAck.Should().Be(1);
    }

    [Fact]
    public void Api_do_ifood_nao_e_capturada_no_construtor_dos_singletons()
    {
        // IIfoodApi e typed HttpClient (transient): preso em singleton fica com o handler e o DNS velhos.
        foreach (var tipo in new[] { typeof(IfoodEventosPoller), typeof(IfoodEventosPollingService) })
            tipo.GetConstructors().Single().GetParameters().Select(p => p.ParameterType).Should().NotContain(typeof(IIfoodApi));
    }

    [SkippableFact]
    public async Task Evento_repetido_processa_uma_vez()
    {
        await PrepararAsync();
        using var sp = Provider();
        Entrega(Evento("e1", LojaA, 1));

        await CicloAsync(sp);
        await CicloAsync(sp);

        (await GravadosAsync()).Should().ContainSingle(e => e.EventoId == "e1" && e.Situacao == SituacaoEventoIfood.Processado);
        _processador.Ordem.Should().Equal("e1");
        Confirmados().Should().Equal("e1", "e1"); // o repetido tambem recebe ack
    }

    [SkippableFact]
    public async Task Evento_de_uma_loja_nao_grava_em_outra()
    {
        var (a, b) = await PrepararAsync();
        using var sp = Provider();
        Entrega(Evento("ea", LojaA, 1), Evento("eb", LojaB, 2));

        await CicloAsync(sp);

        var gravados = await GravadosAsync();
        gravados.Single(e => e.EventoId == "ea").EmpresaId.Should().Be(a);
        gravados.Single(e => e.EventoId == "eb").EmpresaId.Should().Be(b);

        // A policy esconde o evento da outra empresa.
        await using var db = fixture.CreateRlsClientDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {a.ToString()}, false)");
        (await db.EventosIfood.IgnoreQueryFilters().Select(e => e.EventoId).ToListAsync()).Should().Equal("ea");
    }

    [SkippableFact]
    public async Task Evento_fora_de_ordem_e_reordenado()
    {
        await PrepararAsync();
        using var sp = Provider();
        Entrega(Evento("e3", LojaA, 30), Evento("e1", LojaA, 10), Evento("e2", LojaA, 20));

        await CicloAsync(sp);

        _processador.Ordem.Should().Equal("e1", "e2", "e3");
    }

    [SkippableFact]
    public async Task Evento_com_erro_nao_trava_os_demais_e_fica_Falhou_no_limite()
    {
        await PrepararAsync();
        using var sp = Provider();
        _processador.Falham.Add("e1");
        Entrega(Evento("e1", LojaA, 1), Evento("e2", LojaA, 2));

        for (var i = 0; i < EventoIfood.LimiteDeTentativas; i++) await CicloAsync(sp);

        var g = await GravadosAsync();
        g.Single(e => e.EventoId == "e2").Situacao.Should().Be(SituacaoEventoIfood.Processado);
        var falhou = g.Single(e => e.EventoId == "e1");
        falhou.Situacao.Should().Be(SituacaoEventoIfood.Falhou);
        falhou.Tentativas.Should().Be(EventoIfood.LimiteDeTentativas);
        _logs.Itens.Should().Contain(l => l.Nivel == LogLevel.Error && l.Texto.Contains("e1") && l.Texto.Contains("Falhou"));
        _processador.Ordem.Count(x => x == "e1").Should().Be(EventoIfood.LimiteDeTentativas); // Falhou nao e tentado de novo
    }

    [SkippableFact]
    public async Task Merchant_sem_vinculo_vai_para_a_tabela_de_plataforma_com_alerta()
    {
        await PrepararAsync();
        using var sp = Provider();
        Entrega(Evento("x1", "cccccccc-0000-4000-8000-0000000000c0", 1));

        await CicloAsync(sp);

        (await GravadosAsync()).Should().BeEmpty();
        await using var db = fixture.CreateDbContext();
        (await db.EventosIfoodSemVinculo.AsNoTracking().Select(e => e.EventoId).ToListAsync()).Should().Equal("x1");
        Confirmados().Should().Equal("x1");
        _logs.Itens.Should().Contain(l => l.Nivel == LogLevel.Error && l.Texto.Contains("cccccccc-0000-4000-8000-0000000000c0"));
    }

    [SkippableFact]
    public async Task Job_desligado_ou_sem_credencial_nao_chama_a_API()
    {
        await PrepararAsync();
        foreach (var (ligado, habilitado) in new[] { (false, true), (true, false) })
        {
            using var sp = Provider(ligado, habilitado);
            var servico = sp.GetRequiredService<IfoodEventosPollingService>();

            await servico.StartAsync(CancellationToken.None);
            try { await servico.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10)); } // desligado: sai na hora
            finally { await servico.StopAsync(CancellationToken.None); }
        }

        _api.ReceivedCalls().Where(c => c.GetMethodInfo().Name != "get_Habilitado").Should().BeEmpty();
    }

    [Fact]
    public void Intervalo_nunca_fica_abaixo_de_30_segundos()
    {
        IfoodEventosPollingService.Intervalo(Config("1")).Should().Be(TimeSpan.FromSeconds(30));
        IfoodEventosPollingService.Intervalo(Config("0")).Should().Be(TimeSpan.FromSeconds(30));
        IfoodEventosPollingService.Intervalo(Config("90")).Should().Be(TimeSpan.FromSeconds(90));
        IfoodEventosPollingService.Ligado(new ConfigurationBuilder().Build()).Should().BeFalse();

        static IConfiguration Config(string s) => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [IfoodEventosPollingService.ChaveIntervalo] = s }).Build();
    }

    [SkippableFact]
    public async Task Segunda_instancia_nao_faz_polling_enquanto_o_lock_esta_detido()
    {
        await PrepararAsync();
        using var sp = Provider();
        Entrega(Evento("e1", LojaA, 1));
        var detido = new TaskCompletionSource();
        var solto = new TaskCompletionSource();

        using var escopo = sp.CreateScope();
        var primeira = escopo.ServiceProvider.GetRequiredService<PostgresAdvisoryLock>().TentarExecutarAsync(
            LockKeys.IfoodEventos, async _ => { detido.SetResult(); await solto.Task; }, CancellationToken.None);
        await detido.Task;

        var rodou = await sp.GetRequiredService<IfoodEventosPollingService>().RodarCicloAsync(CancellationToken.None);

        solto.SetResult();
        await primeira;
        rodou.Should().BeFalse();
        _api.ReceivedCalls().Where(c => c.GetMethodInfo().Name != "get_Habilitado").Should().BeEmpty();
        (await sp.GetRequiredService<IfoodEventosPollingService>().RodarCicloAsync(CancellationToken.None)).Should().BeTrue();
    }
}
