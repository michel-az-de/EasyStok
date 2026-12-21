using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Infra.Async.Atendimento;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Async.UnitTests.Atendimento;

/// <summary>#3900: a rodada do Worker. Escopo novo por conversa, tenant antes do turno, trava, falha isolada e prazo.</summary>
public class RodadaDeTurnosAssistenteTests
{
    private static readonly DateTime Agora = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    private sealed class RelogioFixo : TimeProvider
    {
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
            if (roteiro.Travar.Contains(conversaId)) await Task.Delay(Timeout.Infinite, ct);
        }

        public Task AdiarAsync(Guid empresaId, Guid conversaId, DateTime devidoEm, CancellationToken ct)
        {
            roteiro.Adiados.Add((conversaId, devidoEm, tenant.Atual));
            return Task.CompletedTask;
        }

        public Task EscalarEConcluirAsync(Guid empresaId, Guid conversaId, CancellationToken ct)
        {
            roteiro.Escalados.Add((conversaId, tenant.Atual));
            return Task.CompletedTask;
        }
    }

    private sealed class Roteiro
    {
        public HashSet<Guid> Falhar { get; } = [];
        public HashSet<Guid> Travar { get; } = [];
        public List<(Guid Empresa, Guid Conversa, Guid? TenantNaChamada, TenantGravador Escopo)> Execucoes { get; } = [];
        public List<(Guid Conversa, DateTime DevidoEm, Guid? Tenant)> Adiados { get; } = [];
        public List<(Guid Conversa, Guid? Tenant)> Escalados { get; } = [];
    }

    private readonly Roteiro _roteiro = new();
    private readonly IEstadoAssistenteConversaRepository _estados = Substitute.For<IEstadoAssistenteConversaRepository>();

    private RodadaDeTurnosAssistente Montar(ITravaPorConversa? trava = null, TimeSpan? prazo = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_estados);
        services.AddSingleton(_roteiro);
        services.AddScoped<TenantGravador>();
        services.AddScoped<ITenantContextAccessor>(sp => sp.GetRequiredService<TenantGravador>());
        services.AddScoped<IExecucaoDoTurnoAssistente, ExecucaoFake>();
        var provider = services.BuildServiceProvider();
        return new RodadaDeTurnosAssistente(provider.GetRequiredService<IServiceScopeFactory>(), trava ?? new TravaFake(),
            new RelogioFixo(), NullLogger<RodadaDeTurnosAssistente>.Instance, prazo);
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
            && x.DevidoEm == Agora + RodadaDeTurnosAssistente.RecuoBase);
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
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Escalados.Should().BeEmpty();
        await rodada.ExecutarAsync(CancellationToken.None);

        _roteiro.Adiados.Select(x => x.DevidoEm).Should().Equal(
            Agora + RodadaDeTurnosAssistente.RecuoBase, Agora + RodadaDeTurnosAssistente.RecuoBase * 2);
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
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Falhar.Clear();
        await rodada.ExecutarAsync(CancellationToken.None);
        _roteiro.Falhar.Add(turno.ConversaId);
        await rodada.ExecutarAsync(CancellationToken.None);

        _roteiro.Escalados.Should().BeEmpty();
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
