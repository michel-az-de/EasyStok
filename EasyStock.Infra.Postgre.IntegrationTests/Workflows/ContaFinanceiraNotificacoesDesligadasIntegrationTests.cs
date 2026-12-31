using System.Text.Json;
using EasyStock.Api.BackgroundServices;
using EasyStock.Api.Configuration;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.IntegrationTests.Notifications;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// N12: o job de vencimento de contas só avisa quando <c>BackgroundJobs:EnableContaFinanceiraNotificacoes</c> está ligado
/// (padrão desligado, decisão do Felipe, Q3). Desligado, ele continua marcando a parcela vencida (regra de negócio) mas
/// não publica evento nem carimba o dedup, para o aviso não se perder quando alguém ligar.
/// #4146: ligado, o evento e o carimbo entram na mesma gravação, e o conflito de versão refaz a rodada.
/// </summary>
public class ContaFinanceiraNotificacoesDesligadasIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private readonly MotorNotificacoesSuporte _s = new(fixture);

    private async Task<List<Guid>> SemearAsync(Guid empresaId, params int[] diasAteVencer)
    {
        var hoje = DateTime.UtcNow.Date;
        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        var categoria = CategoriaFinanceira.Criar(empresaId, "Despesa de teste", TipoCategoriaFinanceira.Despesa);
        db.CategoriasFinanceiras.Add(categoria);
        var conta = ContaPagar.Criar(empresaId, null, categoria.Id, "Conta de teste", hoje.AddDays(-5));
        for (var i = 0; i < diasAteVencer.Length; i++)
            conta.AdicionarParcela(i + 1, 100m, hoje.AddDays(diasAteVencer[i]).AddHours(10));
        conta.Emitir();
        db.ContasPagar.Add(conta);
        await db.SaveChangesAsync();
        return conta.Parcelas.OrderBy(p => p.Numero).Select(p => p.Id).ToList();
    }

    private async Task<List<Guid>> SemearAReceberAsync(Guid empresaId, params int[] diasAteVencer)
    {
        var hoje = DateTime.UtcNow.Date;
        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        var categoria = CategoriaFinanceira.Criar(empresaId, "Receita de teste", TipoCategoriaFinanceira.Receita);
        db.CategoriasFinanceiras.Add(categoria);
        var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Conta de teste", hoje.AddDays(-5));
        for (var i = 0; i < diasAteVencer.Length; i++)
            conta.AdicionarParcela(i + 1, 100m, hoje.AddDays(diasAteVencer[i]).AddHours(10));
        conta.Emitir();
        db.ContasReceber.Add(conta);
        await db.SaveChangesAsync();
        return conta.Parcelas.OrderBy(p => p.Numero).Select(p => p.Id).ToList();
    }

    private async Task<ParcelaPagar> LerParcelaAsync(Guid id)
    {
        await using var db = fixture.CreateDbContext();
        return await db.ParcelasPagar.AsNoTracking().IgnoreQueryFilters().SingleAsync(p => p.Id == id);
    }

    /// <summary>Roda a ação uma vez, na primeira gravação que muda o campo da parcela.</summary>
    private sealed class NaPrimeiraGravacao(string campo, Func<Task> acao) : SaveChangesInterceptor
    {
        private int _gravacoes;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<ParcelaPagar>().Any(e => e.Property(campo).IsModified)
                && Interlocked.Increment(ref _gravacoes) == 1)
                await acao();
            return result;
        }
    }

    /// <summary>Roda o job com o notificador de verdade e a ação na gravação do carimbo (ou do status, sem avisos).</summary>
    private async Task RodarAsync(bool avisos, Func<Task> naGravacao)
    {
        var interceptor = new NaPrimeiraGravacao(avisos ? nameof(ParcelaPagar.NotificadaVencidaEm) : nameof(ParcelaPagar.Status), naGravacao);
        await using var provider = _s.ConstruirProviderDeJobDaApi(papelRls: true, ajustar: services =>
            services.ConfigureDbContext<EasyStockDbContext>(o => o.AddInterceptors(interceptor)));
        await new ContaFinanceiraVencimentoJob(provider, NullLogger<ContaFinanceiraVencimentoJob>.Instance,
            Options.Create(new BackgroundJobOptions { EnableContaFinanceiraNotificacoes = avisos })).ProcessarAsync(CancellationToken.None);
    }

    [SkippableFact]
    public async Task PadraoMarcaParcelaVencidaENaoPublicaNemCarimba()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var parcelas = await SemearAsync(empresa, -2, 1);
        var notificador = Substitute.For<INotificadorService>();
        await using var provider = _s.ConstruirProviderDeJobDaApi(papelRls: true,
            ajustar: services => services.AddScoped(_ => notificador));
        var job = new ContaFinanceiraVencimentoJob(provider, NullLogger<ContaFinanceiraVencimentoJob>.Instance);

        await job.ProcessarAsync(CancellationToken.None);

        var parcelaVencida = await LerParcelaAsync(parcelas[0]);
        parcelaVencida.Status.Should().Be(StatusParcela.Vencida, "marcar a parcela vencida é regra de negócio, não aviso");
        parcelaVencida.NotificadaVencidaEm.Should().BeNull("sem aviso, o carimbo não é gasto");
        (await LerParcelaAsync(parcelas[1])).NotificadaD1Em.Should().BeNull("as coortes D-3 e D-1 nem rodam");
        notificador.ReceivedCalls().Should().BeEmpty();
        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().BeEmpty("nenhum evento sai");
    }

    [SkippableFact]
    public async Task LigadoPublicaECarimba()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var parcelas = await SemearAsync(empresa, -2, 1);
        var notificador = Substitute.For<INotificadorService>();
        await using var provider = _s.ConstruirProviderDeJobDaApi(papelRls: true,
            ajustar: services => services.AddScoped(_ => notificador));
        var opcoes = Options.Create(new BackgroundJobOptions { EnableContaFinanceiraNotificacoes = true });
        var job = new ContaFinanceiraVencimentoJob(provider, NullLogger<ContaFinanceiraVencimentoJob>.Instance, opcoes);

        await job.ProcessarAsync(CancellationToken.None);

        (await LerParcelaAsync(parcelas[0])).NotificadaVencidaEm.Should().NotBeNull();
        (await LerParcelaAsync(parcelas[1])).NotificadaD1Em.Should().NotBeNull();
        await notificador.Received(2).EnfileirarEventoAsync(Arg.Any<TipoEventoNotificacao>(), empresa, Arg.Any<string>(),
            Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }

    [SkippableFact]
    public async Task AvisaTresDiasEUmDiaAntesDoVencimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var pagar = await SemearAsync(empresa, 0, 1, 2, 3, 4);
        var receber = await SemearAReceberAsync(empresa, 0, 1, 2, 3, 4);

        await RodarAsync(avisos: true, () => Task.CompletedTask);

        var lidas = await Task.WhenAll(pagar.Select(LerParcelaAsync));
        lidas.Select(p => p.NotificadaD1Em is not null).Should().Equal(false, true, false, false, false);
        lidas.Select(p => p.NotificadaD3Em is not null).Should().Equal(false, false, false, true, false);
        var avisos = (await _s.LerEventosDaEmpresaAsync(empresa)).Select(e => JsonDocument.Parse(e.PayloadJson).RootElement);
        avisos.ToDictionary(a => a.GetProperty("parcelaId").GetGuid(), a => a.GetProperty("situacao_texto").GetString())
            .Should().BeEquivalentTo(new Dictionary<Guid, string?>
            {
                [pagar[1]] = "vence amanhã",
                [pagar[3]] = "vence em 3 dias",
                [receber[1]] = "vence amanhã",
                [receber[3]] = "vence em 3 dias"
            });
    }

    [SkippableFact]
    public async Task GravacaoQueFalhaNaoDeixaAvisoSemCarimbo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var vencida = (await SemearAsync(empresa, -2)).Single();

        await Record.ExceptionAsync(() => RodarAsync(avisos: true, () => throw new TimeoutException("Banco fora do ar.")));

        (await LerParcelaAsync(vencida)).NotificadaVencidaEm.Should().BeNull();
        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().BeEmpty("evento sem carimbo se repete em outra rodada do mesmo dia");

        await RodarAsync(avisos: true, () => Task.CompletedTask);

        (await LerParcelaAsync(vencida)).NotificadaVencidaEm.Should().NotBeNull();
        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().ContainSingle();
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParcelaPagaNoMeioDaRodadaNaoImpedeMarcarAsOutras(bool avisos)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresa, outraEmpresa) = (await _s.SemearEmpresaAsync(), await _s.SemearEmpresaAsync());
        var vencida = (await SemearAsync(empresa, -2)).Single();
        var paga = (await SemearAsync(outraEmpresa, -2)).Single();

        await RodarAsync(avisos, async () =>
        {
            await using var db = fixture.CreateDbContext();
            var parcela = await db.ParcelasPagar.IgnoreQueryFilters().SingleAsync(p => p.Id == paga);
            db.Entry(parcela).Property(p => p.Status).CurrentValue = StatusParcela.Paga;
            await db.SaveChangesAsync();
        });

        (await LerParcelaAsync(vencida)).Status.Should().Be(StatusParcela.Vencida);
        (await LerParcelaAsync(paga)).Status.Should().Be(StatusParcela.Paga);
        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().HaveCount(avisos ? 1 : 0, "a tentativa desfeita não deixa aviso");
        (await _s.LerEventosDaEmpresaAsync(outraEmpresa)).Should().BeEmpty();
    }
}
