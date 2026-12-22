using System.Collections.Concurrent;
using System.Text.Json;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Reporting;
using EasyStock.Application.Services.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Application.UseCases.Storefront.Menu;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Infra.Async.Atendimento;
using EasyStock.Infra.Async.Reporting;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Atendimento;

/// <summary>
/// #3900, aceite "2 empresas provam o isolamento por tenant no turno": a assistente roda como no Worker (identidade
/// SuperAdmin, filtro global desligado, tenant fixado por <see cref="RodadaDeTurnosAssistente"/>) sobre um login do banco
/// sem BYPASSRLS, com duas empresas que têm o MESMO telefone de cliente e o mesmo prato com preços diferentes. O modelo é
/// roteirizado; o cardápio vem de um substituto por empresa (vitrine real é de outra área) que registra cada empresa recebida.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class TurnoAssistenteDuasEmpresasRlsTests(PostgreSqlDatabaseFixture fixture)
{
    private const string Telefone = "5511999990042";
    private const string Prato = "Pizza da Casa";
    private static readonly DateTime Agora = DateTime.UtcNow;

    private sealed record Loja(Guid Empresa, Guid Conversa, long PrecoCentavos, string Nome);

    [SkippableFact]
    public async Task Turno_da_empresa_A_le_e_grava_so_dados_da_A_e_o_da_B_espelha()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (a, b) = await SemearAsync();
        var modelo = new ModeloRoteirizado();
        var cardapios = new CardapioPorEmpresa(a, b);
        using var sp = Construir(modelo, cardapios);
        await ProvarRlsDeVerdadeAsync(sp, a, b);
        var trava = new TravaSeletiva(sp.GetRequiredService<IServiceScopeFactory>(), [b.Conversa]);
        var log = new LogColetado();
        var rodada = new RodadaDeTurnosAssistente(sp.GetRequiredService<IServiceScopeFactory>(), trava, TimeProvider.System, log);

        // Turno da A (a B está ocupada e fica de fora desta rodada).
        modelo.Roteiro(TextoComPreco(a.PrecoCentavos));
        (await rodada.ExecutarAsync(default)).Should().Be(2, "as duas conversas estão devidas e a rodada lista as duas");

        var estadoA = await EstadoAsync(a);
        log.Linhas.Should().ContainSingle("só o desfecho do turno da A: nenhum turno falhou nem foi reagendado")
            .Which.Should().StartWith("Turno da assistente concluído").And.Contain($"empresa={a.Empresa}").And.Contain($"conversa={a.Conversa}");
        estadoA.EmpresaId.Should().Be(a.Empresa);
        estadoA.RascunhoTexto.Should().Contain(Preco(a.PrecoCentavos)).And.NotContain(Preco(b.PrecoCentavos));
        estadoA.HumanoChamadoEm.Should().NotBeNull("chamar_humano da A marca o estado da A");
        estadoA.TurnoDevidoEm.Should().BeNull();
        (await ConversaAsync(a)).MotivoEscalada.Should().NotBeNull("a escalada marcou a conversa da A");

        var estadoB = await EstadoAsync(b);
        estadoB.RascunhoTexto.Should().BeNull("a conversa da B não rodou");
        estadoB.HumanoChamadoEm.Should().BeNull();
        estadoB.TurnoDevidoEm.Should().NotBeNull("o turno da B segue devido");
        (await ConversaAsync(b)).MotivoEscalada.Should().BeNull("a escalada da A não alcança a conversa da B");
        (await MensagensAsync(b)).Should().Be(1, "a B só tem a mensagem do cliente: sem nota de escalada");
        (await MensagensAsync(a)).Should().Be(2, "a A ganhou a nota interna da escalada");

        modelo.Requisicoes.Should().HaveCount(2).And.OnlyContain(r => r.EmpresaId == a.Empresa);
        modelo.Requisicoes.Should().OnlyContain(r => r.System.Contains(Preco(a.PrecoCentavos)) && !r.System.Contains(Preco(b.PrecoCentavos)),
            "o cardápio do prompt é o da A, nunca o da B");
        cardapios.Recebidos.Should().NotBeEmpty().And.OnlyContain(e => e == a.Empresa);
        cardapios.ConversasConsultadas.Should().NotBeEmpty().And.OnlyContain(c => c == a.Conversa);

        // Turno da B: o espelho. A fica como estava.
        var rascunhoA = estadoA.RascunhoTexto;
        trava.Liberar();
        modelo.Limpar();
        cardapios.Limpar();
        modelo.Roteiro(TextoComPreco(b.PrecoCentavos));
        await rodada.ExecutarAsync(default);

        var estadoB2 = await EstadoAsync(b);
        estadoB2.EmpresaId.Should().Be(b.Empresa);
        estadoB2.RascunhoTexto.Should().Contain(Preco(b.PrecoCentavos)).And.NotContain(Preco(a.PrecoCentavos));
        estadoB2.HumanoChamadoEm.Should().NotBeNull();
        (await ConversaAsync(b)).MotivoEscalada.Should().NotBeNull();
        (await EstadoAsync(a)).RascunhoTexto.Should().Be(rascunhoA, "o turno da B não mexe no rascunho da A");
        modelo.Requisicoes.Should().OnlyContain(r => r.EmpresaId == b.Empresa && r.System.Contains(Preco(b.PrecoCentavos)) && !r.System.Contains(Preco(a.PrecoCentavos)));
        cardapios.Recebidos.Should().NotBeEmpty().And.OnlyContain(e => e == b.Empresa);
        cardapios.ConversasConsultadas.Should().NotBeEmpty().And.OnlyContain(c => c == b.Conversa);
    }

    [SkippableFact]
    public async Task Pedir_o_turno_da_conversa_da_B_com_o_empresaId_da_A_nao_le_nem_grava_nada_da_B()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (a, b) = await SemearAsync();
        var modelo = new ModeloRoteirizado();
        var cardapios = new CardapioPorEmpresa(a, b);
        using var sp = Construir(modelo, cardapios);
        await ProvarRlsDeVerdadeAsync(sp, a, b);

        ResultadoTurnoDaConversa resultado;
        using (var escopo = sp.CreateScope())
        {
            escopo.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(a.Empresa);
            resultado = await escopo.ServiceProvider.GetRequiredService<ExecutarTurnoAssistenteUseCase>().ExecuteAsync(a.Empresa, b.Conversa, default);
        }

        resultado.Desfecho.Should().Be(DesfechoTurno.Ignorado);
        var estadoB = await EstadoAsync(b);
        estadoB.RascunhoTexto.Should().BeNull();
        estadoB.HumanoChamadoEm.Should().BeNull();
        estadoB.TurnoDevidoEm.Should().NotBeNull("o turno da B nem foi tocado");
        (await ConversaAsync(b)).MotivoEscalada.Should().BeNull();
        (await MensagensAsync(b)).Should().Be(1);
        modelo.Requisicoes.Should().BeEmpty();
        cardapios.Recebidos.Should().BeEmpty("nenhuma consulta de dado saiu antes de achar o estado");
    }

    private static string Preco(long centavos) => $"R$ {centavos / 100},{centavos % 100:00}";

    private static string TextoComPreco(long centavos) => $"A {Prato} custa {Preco(centavos)}. Chamei a dona para confirmar o resto.";

    private async Task<(Loja A, Loja B)> SemearAsync()
    {
        await fixture.ResetDatabaseAsync();
        var empresaA = Empresa.Criar("Loja Alfa RLS", null);
        var empresaB = Empresa.Criar("Loja Beta RLS", null);
        var a = new Loja(empresaA.Id, Guid.Empty, 4100, "Cliente Alfa");
        var b = new Loja(empresaB.Id, Guid.Empty, 5200, "Cliente Beta");
        await using var db = fixture.CreateDbContext();
        db.AddRange(empresaA, empresaB);
        await db.SaveChangesAsync();
        var lojas = new List<Loja>();
        foreach (var l in new[] { a, b })
        {
            var conversa = Conversa.Abrir(l.Empresa, Telefone, Agora.AddMinutes(-5), l.Nome);
            var entrada = Mensagem.Entrada(l.Empresa, conversa.Id, Agora.AddMinutes(-4), TipoConteudoMensagem.Texto, "Quanto custa a pizza?");
            conversa.RegistrarEntrada(Agora.AddMinutes(-4));
            var estado = EstadoAssistenteConversa.Criar(l.Empresa, conversa.Id, Agora.AddMinutes(-4));
            estado.AgendarTurno(Agora.AddMinutes(-1), Agora.AddMinutes(-4));
            db.SetMobileTenantContext(l.Empresa);
            db.AddRange(conversa, entrada, estado, TenantFeatureFlag.Criar(l.Empresa, EasyStock.Application.UseCases.FeatureFlags.FeatureCatalogo.AssistenteSombra, true, "teste@rls.test"));
            lojas.Add(l with { Conversa = conversa.Id });
        }

        await db.SaveChangesAsync();
        return (lojas[0], lojas[1]);
    }

    /// <summary>DI de produção do Worker: Application + Infra.Postgre com login SEM BYPASSRLS, identidade SuperAdmin do Worker.</summary>
    private ServiceProvider Construir(ModeloRoteirizado modelo, CardapioPorEmpresa cardapios)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection([]).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddEasyStockPostgreInfrastructure(fixture.RlsClientConnectionString, config);
        services.AddEasyStockApplication();
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.ICepLookupClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.IGeocodingClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.IRotaClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Notifications.IRendererTemplate>());

        // Identidade do Worker (ReportingWorkerExtensions): SuperAdmin, filtro global do EF desligado.
        services.Replace(ServiceDescriptor.Scoped<ICurrentUserAccessor, WorkerCurrentUserAccessor>());
        services.AddScoped<IReportExecutionScope, ReportExecutionContext>();
        services.AddScoped<IExecucaoDoTurnoAssistente, ExecucaoDoTurnoAssistente>();

        // Só o que é externo muda: o modelo e o cardápio por empresa (o resto de ConsultasAssistente é o real).
        services.Replace(ServiceDescriptor.Singleton<IAgenteLlmClient>(modelo));
        services.Replace(ServiceDescriptor.Scoped<IConsultasAssistente>(s =>
            new ConsultasRegistradas(ActivatorUtilities.CreateInstance<ConsultasAssistente>(s), cardapios)));
        return services.BuildServiceProvider();
    }

    private async Task ProvarRlsDeVerdadeAsync(ServiceProvider sp, Loja a, Loja b)
    {
        using var semTenant = sp.CreateScope();
        semTenant.ServiceProvider.GetRequiredService<ICurrentUserAccessor>().Nivel.Should().Be(NivelAcesso.SuperAdmin);
        var db = semTenant.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        var privilegiado = await db.Database.SqlQueryRaw<bool>(
            "SELECT (r.rolsuper OR r.rolbypassrls OR c.relowner = r.oid) AS \"Value\" FROM pg_roles r CROSS JOIN pg_class c WHERE r.rolname = current_user AND c.relname = 'atendimento_conversas'")
            .SingleAsync();
        privilegiado.Should().BeFalse("o login do teste não pode ser dono nem ter BYPASSRLS");
        (await db.AtendimentoConversas.IgnoreQueryFilters().CountAsync()).Should().Be(0, "sem tenant a conexão não enxerga linha alguma");

        using var daA = sp.CreateScope();
        daA.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(a.Empresa);
        var vistas = await daA.ServiceProvider.GetRequiredService<EasyStockDbContext>().AtendimentoConversas.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        vistas.Should().ContainSingle().Which.Id.Should().Be(a.Conversa, "com o tenant da A, o interceptor mostra só a conversa da A");
        vistas.Should().NotContain(c => c.Id == b.Conversa);
    }

    private async Task<EstadoAssistenteConversa> EstadoAsync(Loja l)
    {
        await using var db = fixture.CreateDbContext();
        return await db.EstadosAssistenteConversa.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.ConversaId == l.Conversa);
    }

    private async Task<Conversa> ConversaAsync(Loja l)
    {
        await using var db = fixture.CreateDbContext();
        return await db.AtendimentoConversas.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == l.Conversa);
    }

    private async Task<int> MensagensAsync(Loja l)
    {
        await using var db = fixture.CreateDbContext();
        return await db.AtendimentoMensagens.IgnoreQueryFilters().CountAsync(m => m.ConversaId == l.Conversa);
    }

    private sealed class LogColetado : ILogger<RodadaDeTurnosAssistente>
    {
        public ConcurrentQueue<string> Linhas { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Linhas.Enqueue(formatter(state, exception));
    }

    /// <summary>Modelo roteirizado: 1ª volta chama consultar_pedido e chamar_humano; 2ª responde com o texto do roteiro.</summary>
    private sealed class ModeloRoteirizado : IAgenteLlmClient
    {
        private readonly ConcurrentQueue<RespostaLlm> _fila = new();
        public ConcurrentQueue<RequisicaoLlm> Requisicoes { get; private set; } = new();
        public bool Disponivel => true;

        public void Limpar() => Requisicoes = new();

        public void Roteiro(string textoFinal)
        {
            var vazio = JsonDocument.Parse("{}").RootElement.Clone();
            var humano = JsonDocument.Parse("""{"motivo":"cliente quer confirmar com a dona"}""").RootElement.Clone();
            _fila.Enqueue(new RespostaLlm(RespostaLlm.StopToolUse,
                [new BlocoUsoFerramentaLlm("t1", FerramentasAssistente.ConsultarPedido, vazio), new BlocoUsoFerramentaLlm("t2", FerramentasAssistente.ChamarHumano, humano)], 1, 1));
            _fila.Enqueue(new RespostaLlm("end_turn", [new BlocoTextoLlm(textoFinal)], 1, 1));
        }

        public Task<RespostaLlm> EnviarAsync(RequisicaoLlm requisicao, CancellationToken ct = default)
        {
            Requisicoes.Enqueue(requisicao);
            return Task.FromResult(_fila.TryDequeue(out var r) ? r : throw new InvalidOperationException("roteiro esgotado"));
        }
    }

    /// <summary>Cardápio por empresa (mesmo prato, preços diferentes) que registra cada empresa e conversa consultadas.</summary>
    private sealed class CardapioPorEmpresa(Loja a, Loja b)
    {
        public ConcurrentQueue<Guid> Recebidos { get; private set; } = new();
        public ConcurrentQueue<Guid> ConversasConsultadas { get; private set; } = new();

        public void Limpar() { Recebidos = new(); ConversasConsultadas = new(); }

        public CardapioDaComandaResult Cardapio(Guid empresaId)
        {
            Recebidos.Enqueue(empresaId);
            var loja = empresaId == a.Empresa ? a : empresaId == b.Empresa ? b : throw new StorefrontNaoEncontradoException();
            var item = new CardapioItemPublicoDto(Guid.NewGuid(), Prato, null, loja.PrecoCentavos, null, null, "Pizzas", 1, true, null, null, "paraServir", null);
            return new CardapioDaComandaResult([item], "Loja " + loja.Nome, "loja-" + loja.Nome.ToLowerInvariant().Replace(' ', '-'),
                new Dictionary<Guid, IReadOnlyList<PorcaoDaComanda>>());
        }
    }

    private sealed class ConsultasRegistradas(ConsultasAssistente real, CardapioPorEmpresa cardapios) : IConsultasAssistente
    {
        public Task<CardapioDaComandaResult> CardapioAsync(Guid empresaId, CancellationToken ct) => Task.FromResult(cardapios.Cardapio(empresaId));

        public Task<PedidoDaConversaAssistente?> PedidoDaConversaAsync(Guid empresaId, Guid conversaId, CancellationToken ct)
        {
            cardapios.Recebidos.Enqueue(empresaId);
            cardapios.ConversasConsultadas.Enqueue(conversaId);
            return real.PedidoDaConversaAsync(empresaId, conversaId, ct);
        }

        public Task<IReadOnlyList<PedidoRecenteAssistente>> UltimosPedidosAsync(Guid empresaId, Guid clienteId, CancellationToken ct)
        {
            cardapios.Recebidos.Enqueue(empresaId);
            return real.UltimosPedidosAsync(empresaId, clienteId, ct);
        }

        public Task<ValidarEnderecoResult> ValidarEnderecoAsync(ValidarEnderecoInput input, CancellationToken ct)
        {
            cardapios.Recebidos.Enqueue(input.EmpresaId);
            return real.ValidarEnderecoAsync(input, ct);
        }
    }

    /// <summary>Trava real do Worker (advisory lock do Postgres); as conversas "ocupadas" ficam de fora da rodada até <see cref="Liberar"/>.</summary>
    private sealed class TravaSeletiva(IServiceScopeFactory escopos, IReadOnlyCollection<Guid> ocupadas) : ITravaPorConversa
    {
        private readonly TravaPorConversaPostgres _real = new(escopos);
        private volatile bool _liberada;

        public void Liberar() => _liberada = true;

        public Task<bool> TentarAsync(Guid conversaId, Func<CancellationToken, Task> acao, CancellationToken ct) =>
            !_liberada && ocupadas.Contains(conversaId) ? Task.FromResult(false) : _real.TentarAsync(conversaId, acao, ct);
    }
}
