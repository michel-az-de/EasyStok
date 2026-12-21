using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Infra.Async.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Async.UnitTests.Atendimento;

/// <summary>#3900: a rodada do Worker. Escopo novo por conversa, tenant antes do turno, trava, falha isolada e prazo.</summary>
public class RodadaDeTurnosAssistenteTests
{
    private static readonly DateTime Inicio = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    private sealed class RelogioAjustavel : TimeProvider
    {
        public DateTime Agora { get; private set; } = Inicio;
        public void Avancar(TimeSpan tempo) => Agora += tempo;
        public override DateTimeOffset GetUtcNow() => new(Agora, TimeSpan.Zero);
    }

    private sealed class TenantGravador : ITenantContextAccessor
    {
        public Guid? Atual { get; private set; }
        public void SetCurrentTenant(Guid empresaId) => Atual = empresaId;
    }

    private sealed class TravaFake(bool ocupada = false) : ITravaPorConversa
    {
        public List<Guid> Pedidas { get; } = [];

        public async Task<bool> TentarAsync(Guid conversaId, Func<CancellationToken, Task> acao, CancellationToken ct)
        {
            Pedidas.Add(conversaId);
            if (ocupada) return false;
            await acao(ct);
            return true;
        }
    }

    private sealed class ExecucaoFake(TenantGravador tenant, Roteiro roteiro) : IExecucaoDoTurnoAssistente
    {
        public async Task ExecutarAsync(Guid empresaId, Guid conversaId, CancellationToken ct)
        {
            roteiro.Execucoes.Add((empresaId, conversaId, tenant.Atual, tenant));
            if (roteiro.Falhar.Contains(conversaId)) throw new InvalidOperationException("texto do cliente que não pode ir ao log");
            if (roteiro.Concorrencia.Contains(conversaId)) throw new DbUpdateConcurrencyException("chegou mensagem nova");
            if (roteiro.Travar.Contains(conversaId)) await Task.Delay(Timeout.Infinite, ct);
        }
    }

    private sealed class FalhaFake(TenantGravador tenant, Roteiro roteiro) : IFalhaDoTurnoAssistente
    {
        public Task AdiarAsync(Guid empresaId, Guid conversaId, DateTime devidoEm, CancellationToken ct)
        {
            if (roteiro.FalharTratamento) throw new InvalidOperationException("banco fora");
            roteiro.Adiados.Add((conversaId, devidoEm, tenant.Atual));
            return Task.CompletedTask;
        }

        public Task EscalarEConcluirAsync(Guid empresaId, Guid conversaId, CancellationToken ct)
        {
            if (roteiro.FalharTratamento) throw new InvalidOperationException("banco fora");
            roteiro.Escalados.Add((conversaId, tenant.Atual));
            return Task.CompletedTask;
        }
    }

    private sealed class Roteiro
    {
        public HashSet<Guid> Falhar { get; } = [];
        public HashSet<Guid> Travar { get; } = [];
        public HashSet<Guid> Concorrencia { get; } = [];
        public bool FalharTratamento { get; set; }
        public List<(Guid Empresa, Guid Conversa, Guid? TenantNaChamada, TenantGravador Escopo)> Execucoes { get; } = [];
        public List<(Guid Conversa, DateTime DevidoEm, Guid? Tenant)> Adiados { get; } = [];
        public List<(Guid Conversa, Guid? Tenant)> Escalados { get; } = [];
    }

    private readonly Roteiro _roteiro = new();
    private readonly RelogioAjustavel _relogio = new();
    private readonly IEstadoAssistenteConversaRepository _estados = Substitute.For<IEstadoAssistenteConversaRepository>();

    private RodadaDeTurnosAssistente Montar(ITravaPorConversa? trava = null, TimeSpan? prazo = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_estados);
        services.AddSingleton(_roteiro);
        services.AddScoped<TenantGravador>();
        services.AddScoped<ITenantContextAccessor>(sp => sp.GetRequiredService<TenantGravador>());
        services.AddScoped<IExecucaoDoTurnoAssistente, ExecucaoFake>();
        services.AddScoped<IFalhaDoTurnoAssistente, FalhaFake>();
        var provider = services.BuildServiceProvider();
        return new RodadaDeTurnosAssistente(provider.GetRequiredService<IServiceScopeFactory>(), trava ?? new TravaFake(),
            _relogio, NullLogger<RodadaDeTurnosAssistente>.Instance, prazo);
    }

    private void Devidos(params TurnoDevido[] devidos) =>
        _estados.ListarTurnosDevidosAsync(Arg.Any<DateTime>(), RodadaDeTurnosAssistente.LotePorRodada, Arg.Any<CancellationToken>())
            .Returns(devidos);

    [Fact]
    public async Task FixaOTenantDeCadaEmpresaAntesDoTurnoEUsaEscopoNovoPorConversa()
    {
        var a = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        var b = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        Devidos(a, b);

        await Montar().ExecutarAsync(CancellationToken.None);

        _roteiro.Execucoes.Should().HaveCount(2);
        _roteiro.Execucoes[0].TenantNaChamada.Should().Be(a.EmpresaId);
        _roteiro.Execucoes[1].TenantNaChamada.Should().Be(b.EmpresaId);
        _roteiro.Execucoes[0].Escopo.Should().NotBeSameAs(_roteiro.Execucoes[1].Escopo);
    }

    [Fact]
    public async Task TravaOcupadaPulaOTurno()
    {
        Devidos(new TurnoDevido(Guid.NewGuid(), Guid.NewGuid()));

        await Montar(new TravaFake(ocupada: true)).ExecutarAsync(CancellationToken.None);

        _roteiro.Execucoes.Should().BeEmpty();
        _roteiro.Adiados.Should().BeEmpty();
    }

    [Fact]
    public async Task PedeATravaDaConversaCerta()
    {
        var turno = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        Devidos(turno);
        var trava = new TravaFake();

        await Montar(trava).ExecutarAsync(CancellationToken.None);

        trava.Pedidas.Should().Equal(turno.ConversaId);
    }

    [Fact]
    public async Task ExcecaoDeUmTurnoNaoParaOsOutrosEAdiaOQueFalhou()
    {
        var ruim = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        var bom = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        _roteiro.Falhar.Add(ruim.ConversaId);
        Devidos(ruim, bom);

        await Montar().ExecutarAsync(CancellationToken.None);

        _roteiro.Execucoes.Select(e => e.Conversa).Should().Equal(ruim.ConversaId, bom.ConversaId);
        _roteiro.Adiados.Should().ContainSingle(x => x.Conversa == ruim.ConversaId && x.Tenant == ruim.EmpresaId
            && x.DevidoEm == Inicio + RodadaDeTurnosAssistente.RecuoBase);
    }

    [Fact]
    public async Task PrazoEstouradoContaComoFalhaEAdiaOTurno()
    {
        var lento = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        _roteiro.Travar.Add(lento.ConversaId);
        Devidos(lento);

        await Montar(prazo: TimeSpan.FromMilliseconds(50)).ExecutarAsync(CancellationToken.None);

        _roteiro.Adiados.Should().ContainSingle(x => x.Conversa == lento.ConversaId);
    }

    [Fact]
    public async Task TerceiraFalhaSeguidaEscalaEConcluiSemGirarParaSempre()
    {
        var ruim = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        _roteiro.Falhar.Add(ruim.ConversaId);
        Devidos(ruim);
        var rodada = Montar();

        await rodada.ExecutarAsync(CancellationToken.None);
        _relogio.Avancar(TimeSpan.FromMinutes(1));
        var segunda = _relogio.Agora;
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Escalados.Should().BeEmpty();
        _relogio.Avancar(TimeSpan.FromMinutes(1));
        await rodada.ExecutarAsync(CancellationToken.None);

        _roteiro.Adiados.Select(x => x.DevidoEm).Should().Equal(
            Inicio + RodadaDeTurnosAssistente.RecuoBase, segunda + RodadaDeTurnosAssistente.RecuoBase * 2);
        _roteiro.Escalados.Should().ContainSingle(x => x.Conversa == ruim.ConversaId && x.Tenant == ruim.EmpresaId);
    }

    [Fact]
    public async Task SucessoZeraAContagemDeFalhas()
    {
        var turno = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        Devidos(turno);
        var rodada = Montar();

        _roteiro.Falhar.Add(turno.ConversaId);
        await rodada.ExecutarAsync(CancellationToken.None);
        _relogio.Avancar(TimeSpan.FromMinutes(1));
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Falhar.Clear();
        _relogio.Avancar(TimeSpan.FromMinutes(5));
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Falhar.Add(turno.ConversaId);
        _relogio.Avancar(TimeSpan.FromMinutes(5));
        await rodada.ExecutarAsync(CancellationToken.None);

        _roteiro.Escalados.Should().BeEmpty();
    }

    [Fact]
    public async Task FalhaNoTurnoENoTratamentoNaoTentaDeNovoDentroDoRecuoEmMemoria()
    {
        var ruim = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        _roteiro.Falhar.Add(ruim.ConversaId);
        _roteiro.FalharTratamento = true;
        Devidos(ruim);
        var rodada = Montar();

        await rodada.ExecutarAsync(CancellationToken.None);
        _relogio.Avancar(TimeSpan.FromSeconds(29));
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Execucoes.Should().HaveCount(1);

        _relogio.Avancar(TimeSpan.FromSeconds(2));
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Execucoes.Should().HaveCount(2);
    }

    [Fact]
    public async Task RecuoEmMemoriaCresceComAsFalhasEParaEmDezMinutos()
    {
        var ruim = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        _roteiro.Falhar.Add(ruim.ConversaId);
        _roteiro.FalharTratamento = true;
        Devidos(ruim);
        var rodada = Montar();

        await rodada.ExecutarAsync(CancellationToken.None);
        _relogio.Avancar(TimeSpan.FromSeconds(30));
        await rodada.ExecutarAsync(CancellationToken.None);
        _relogio.Avancar(TimeSpan.FromSeconds(59));
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Execucoes.Should().HaveCount(2);
        _relogio.Avancar(TimeSpan.FromSeconds(1));
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Execucoes.Should().HaveCount(3);
    }

    [Fact]
    public async Task ConflitoDeConcorrenciaNaoEFalhaNemAdiaNemRecua()
    {
        var turno = new TurnoDevido(Guid.NewGuid(), Guid.NewGuid());
        _roteiro.Concorrencia.Add(turno.ConversaId);
        Devidos(turno);
        var rodada = Montar();

        await rodada.ExecutarAsync(CancellationToken.None);
        await rodada.ExecutarAsync(CancellationToken.None);
        await rodada.ExecutarAsync(CancellationToken.None);

        _roteiro.Execucoes.Should().HaveCount(3);
        _roteiro.Adiados.Should().BeEmpty();
        _roteiro.Escalados.Should().BeEmpty();
    }

    [Fact]
    public async Task BateOBatimentoDepoisDeCadaTurno()
    {
        Devidos(new TurnoDevido(Guid.NewGuid(), Guid.NewGuid()), new TurnoDevido(Guid.NewGuid(), Guid.NewGuid()),
            new TurnoDevido(Guid.NewGuid(), Guid.NewGuid()));
        var batimentos = 0;

        await Montar().ExecutarAsync(CancellationToken.None, () => batimentos++);

        batimentos.Should().Be(3);
    }

    [Fact]
    public void GrafoQueResolveNaoDevolveErro()
    {
        Montar().VerificarGrafo().Should().BeNull();
    }

    [Fact]
    public void GrafoQueNaoResolveDevolveOErro()
    {
        var rodada = new RodadaDeTurnosAssistente(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new TravaFake(), _relogio, NullLogger<RodadaDeTurnosAssistente>.Instance);

        rodada.VerificarGrafo().Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task DesligamentoDoHostPropagaECancelaARodada()
    {
        Devidos(new TurnoDevido(Guid.NewGuid(), Guid.NewGuid()));
        using var host = new CancellationTokenSource();
        await host.CancelAsync();

        var acao = () => Montar().ExecutarAsync(host.Token);

        await acao.Should().ThrowAsync<OperationCanceledException>();
    }
}
