using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Api.BackgroundServices;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Infra.Postgre.Notifications.Agendamento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Notifications;

/// <summary>
/// N1, os produtores de evento sob o papel de produção (<c>rls_test_client</c>, NOBYPASSRLS): publicam no escopo do
/// tenant, enxergam o catálogo global e só carimbam o dedup depois de o evento ter sido gravado.
/// </summary>
public class ProdutoresNotificacaoRlsTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private readonly MotorNotificacoesSuporte _s = new(fixture);

    [SkippableFact]
    public async Task Lembrete_de_pedido_agendado_grava_o_evento_sob_RLS_sem_42501()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        // #3885: 12h de Brasília; com DateTime.UtcNow a entrega de +30 min caía no dia seguinte entre 23h30 e 0h.
        var relogio = new RelogioManual(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));
        var pedido = await SemearPedidoAgendadoAsync(empresa, relogio.GetUtcNow().UtcDateTime.AddMinutes(30));
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true);
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance, relogio);

        await tick.ExecutarAsync(CancellationToken.None);

        // A 30 min da entrega venceram o lembrete "no dia" e o de "1 hora"; o de 10 min ainda não. Só o mais próximo
        // da entrega sai (#1507); o "no dia" é carimbado sem disparar.
        var eventos = await _s.LerEventosDaEmpresaAsync(empresa);
        eventos.Select(e => e.Tipo).Should().BeEquivalentTo(
            [TipoEventoNotificacao.PedidoAgendadoEm1Hora],
            "o evento é gravado no escopo do tenant do pedido, sem 42501");
        var gravado = await LerPedidoAsync(pedido);
        gravado.AgendamentoNotificadoDiaEm.Should().NotBeNull("o lembrete que ficou para trás é carimbado sem disparar");
        gravado.AgendamentoNotificado1hEm.Should().NotBeNull("o carimbo vem depois do commit do evento");
        gravado.AgendamentoNotificado10minEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Lembrete_de_entrega_ja_passada_so_carimba_sem_disparar()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var pedido = await SemearPedidoAgendadoAsync(empresa, DateTime.UtcNow.AddHours(-2));
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true);
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance, TimeProvider.System);

        await tick.ExecutarAsync(CancellationToken.None);

        (await _s.LerEventosDaEmpresaAsync(empresa)).Should().BeEmpty("#1507: entrega passada não recebe lembrete");
        var gravado = await LerPedidoAsync(pedido);
        gravado.AgendamentoNotificadoDiaEm.Should().NotBeNull();
        gravado.AgendamentoNotificado1hEm.Should().NotBeNull();
        gravado.AgendamentoNotificado10minEm.Should().NotBeNull("carimbado para sair da varredura");
    }

    [SkippableFact]
    public async Task Lembrete_no_dia_nao_sai_depois_do_de_1_hora_na_entrega_logo_apos_a_meia_noite()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        // #3885: entrega às 0h30 de Brasília (03h30 UTC). O tick das 23h45 manda o de 1 hora antes da virada do dia;
        // o da meia-noite não pode mandar o "no dia" depois dele.
        var empresa = await _s.SemearEmpresaAsync();
        var relogio = new RelogioManual(new DateTimeOffset(2026, 3, 11, 2, 45, 0, TimeSpan.Zero));
        var pedido = await SemearPedidoAgendadoAsync(empresa, new DateTime(2026, 3, 11, 3, 30, 0, DateTimeKind.Utc));
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true);
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance, relogio);

        await tick.ExecutarAsync(CancellationToken.None);

        (await _s.LerEventosDaEmpresaAsync(empresa)).Select(e => e.Tipo).Should().BeEquivalentTo(
            [TipoEventoNotificacao.PedidoAgendadoEm1Hora], "às 23h45 só o de 1 hora venceu");
        var depoisDas2345 = await LerPedidoAsync(pedido);
        depoisDas2345.AgendamentoNotificado1hEm.Should().Be(new DateTime(2026, 3, 11, 2, 45, 0, DateTimeKind.Utc));
        depoisDas2345.AgendamentoNotificadoDiaEm.Should().BeNull("o dia da entrega ainda não chegou");

        relogio.Advance(new TimeSpan(0, 15, 30)); // 0h00m30 de Brasília: chegou o dia da entrega
        await tick.ExecutarAsync(CancellationToken.None);

        (await _s.LerEventosDaEmpresaAsync(empresa)).Select(e => e.Tipo).Should().BeEquivalentTo(
            [TipoEventoNotificacao.PedidoAgendadoEm1Hora], "o lembrete do dia depois do de 1 hora ficou para trás e só é carimbado");
        var depoisDaMeiaNoite = await LerPedidoAsync(pedido);
        depoisDaMeiaNoite.AgendamentoNotificadoDiaEm.Should().Be(new DateTime(2026, 3, 11, 3, 0, 30, DateTimeKind.Utc));
        depoisDaMeiaNoite.AgendamentoNotificado10minEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Lembrete_no_dia_sai_na_madrugada_quando_nenhum_outro_foi_enviado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        // #3885: entrega às 9h de Brasília (12h UTC), tick às 0h10 (03h10 UTC), carimbos nulos: o "no dia" continua saindo.
        var empresa = await _s.SemearEmpresaAsync();
        var relogio = new RelogioManual(new DateTimeOffset(2026, 3, 11, 3, 10, 0, TimeSpan.Zero));
        var pedido = await SemearPedidoAgendadoAsync(empresa, new DateTime(2026, 3, 11, 12, 0, 0, DateTimeKind.Utc));
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true);
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance, relogio);

        await tick.ExecutarAsync(CancellationToken.None);

        (await _s.LerEventosDaEmpresaAsync(empresa)).Select(e => e.Tipo).Should().BeEquivalentTo(
            [TipoEventoNotificacao.PedidoAgendadoHoje], "nenhum lembrete mais próximo da entrega saiu");
        var gravado = await LerPedidoAsync(pedido);
        gravado.AgendamentoNotificadoDiaEm.Should().Be(new DateTime(2026, 3, 11, 3, 10, 0, DateTimeKind.Utc));
        gravado.AgendamentoNotificado1hEm.Should().BeNull();
        gravado.AgendamentoNotificado10minEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Pedido_reagendado_recebe_o_lembrete_da_nova_data()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        // #3886: pedido com os 3 avisos da data antiga que muda de data no sync; a data nova volta a receber os avisos.
        var empresa = await _s.SemearEmpresaAsync();
        var carimbo = new DateTime(2026, 3, 9, 15, 0, 0, DateTimeKind.Utc);
        var pedido = await SemearPedidoAgendadoAsync(empresa, carimbo);
        await CarimbarTudoAsync(pedido, carimbo);
        var nova = new DateTime(2026, 3, 10, 15, 30, 0, DateTimeKind.Utc);
        await ReagendarAsync(pedido, nova);
        var relogio = new RelogioManual(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true);
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance, relogio);

        await tick.ExecutarAsync(CancellationToken.None);

        var eventos = await _s.LerEventosDaEmpresaAsync(empresa);
        eventos.Select(e => e.Tipo).Should().BeEquivalentTo([TipoEventoNotificacao.PedidoAgendadoEm1Hora]);
        eventos.Single().PayloadJson.Should().Contain("2026-03-10T15:30:00", "o aviso é da data nova");
        var gravado = await LerPedidoAsync(pedido);
        var tickEm = new DateTime(2026, 3, 10, 15, 0, 0, DateTimeKind.Utc);
        gravado.AgendamentoNotificadoDiaEm.Should().Be(tickEm);
        gravado.AgendamentoNotificado1hEm.Should().Be(tickEm);
        gravado.AgendamentoNotificado10minEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Eco_da_mesma_data_lida_do_banco_mantem_os_carimbos()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        // #3886: a data do sync vem de FromUnixTimeMilliseconds; relida do banco e reenviada, não conta como mudança.
        var empresa = await _s.SemearEmpresaAsync();
        var entrega = DateTimeOffset.FromUnixTimeMilliseconds(1_773_154_800_123).UtcDateTime;
        var pedido = await SemearPedidoAgendadoAsync(empresa, entrega);
        var carimbo = new DateTime(2026, 3, 9, 15, 0, 0, DateTimeKind.Utc);
        await CarimbarTudoAsync(pedido, carimbo);

        await ReagendarAsync(pedido, DateTimeOffset.FromUnixTimeMilliseconds(1_773_154_800_123).UtcDateTime);

        var gravado = await LerPedidoAsync(pedido);
        gravado.ScheduledDeliveryAt.Should().Be(entrega);
        gravado.AgendamentoNotificadoDiaEm.Should().Be(carimbo);
        gravado.AgendamentoNotificado1hEm.Should().Be(carimbo);
        gravado.AgendamentoNotificado10minEm.Should().Be(carimbo);
    }

    [SkippableFact]
    public async Task Pedido_reagendado_durante_o_tick_nao_recebe_o_carimbo_da_data_velha()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        // #3886: o celular reagenda o pedido entre a leitura dos candidatos e o carimbo; o carimbo da data velha não vale para a nova.
        var empresa = await _s.SemearEmpresaAsync();
        var pedido = await SemearPedidoAgendadoAsync(empresa, new DateTime(2026, 3, 10, 15, 30, 0, DateTimeKind.Utc));
        var notificador = Substitute.For<INotificadorService>();
        notificador.PublicarEventoAsync(
                Arg.Any<TipoEventoNotificacao>(), Arg.Is<Guid>(empresa), Arg.Any<Guid?>(), Arg.Any<string>(),
                Arg.Any<IDictionary<string, object?>?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>())
            .Returns(_ => ReagendarAsync(pedido, new DateTime(2026, 3, 12, 15, 30, 0, DateTimeKind.Utc)));
        var relogio = new RelogioManual(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true, ajustar: services =>
        {
            services.RemoveAll<INotificadorService>();
            services.AddSingleton(notificador);
        });
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance, relogio);

        await tick.ExecutarAsync(CancellationToken.None);

        // Só as publicações da própria empresa: outras empresas do banco compartilhado não entram na conta.
        await notificador.Received(1).PublicarEventoAsync(
            Arg.Any<TipoEventoNotificacao>(), Arg.Is<Guid>(empresa), Arg.Any<Guid?>(), Arg.Any<string>(),
            Arg.Any<IDictionary<string, object?>?>(), Arg.Any<CancellationToken>(), Arg.Any<Guid?>());
        var gravado = await LerPedidoAsync(pedido);
        gravado.ScheduledDeliveryAt.Should().Be(new DateTime(2026, 3, 12, 15, 30, 0, DateTimeKind.Utc));
        gravado.AgendamentoNotificadoDiaEm.Should().BeNull();
        gravado.AgendamentoNotificado1hEm.Should().BeNull();
        gravado.AgendamentoNotificado10minEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Reagendar_com_carimbo_gravado_pelo_tick_depois_da_leitura_zera_o_carimbo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        // #3894: quem reagenda leu o pedido sem carimbo; o tick grava o carimbo antes do salvamento. O Reagendar põe null onde
        // já estava null e o EF não escreveria a coluna: o carimbo da data velha sobreviveria à data nova.
        var empresa = await _s.SemearEmpresaAsync();
        var pedido = await SemearPedidoAgendadoAsync(empresa, new DateTime(2026, 3, 10, 15, 30, 0, DateTimeKind.Utc));
        await using (var lido = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>()
                   .UseNpgsql(fixture.ConnectionString).AddInterceptors(new AuditTimestampsInterceptor()).Options))
        {
            var order = await lido.Set<Order>().IgnoreQueryFilters().SingleAsync(o => o.Id == pedido);
            await CarimbarTudoAsync(pedido, new DateTime(2026, 3, 10, 15, 0, 0, DateTimeKind.Utc));

            order.Reagendar(new DateTime(2026, 3, 12, 15, 30, 0, DateTimeKind.Utc));
            await lido.SaveChangesAsync();
        }

        var gravado = await LerPedidoAsync(pedido);
        gravado.AgendamentoNotificadoDiaEm.Should().BeNull();
        gravado.AgendamentoNotificado1hEm.Should().BeNull();
        gravado.AgendamentoNotificado10minEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Reagendar_no_mesmo_dia_manda_o_e_hoje_de_novo_com_a_hora_nova()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        // #3894: o dia da entrega não muda, só a hora; os carimbos zerados fazem o "é hoje" sair outra vez.
        var empresa = await _s.SemearEmpresaAsync();
        var carimbo = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);
        var pedido = await SemearPedidoAgendadoAsync(empresa, new DateTime(2026, 3, 10, 20, 0, 0, DateTimeKind.Utc));
        await CarimbarTudoAsync(pedido, carimbo);
        await ReagendarAsync(pedido, new DateTime(2026, 3, 10, 22, 0, 0, DateTimeKind.Utc));

        await TickEmAsync(new DateTimeOffset(2026, 3, 10, 12, 30, 0, TimeSpan.Zero));

        var eventos = await _s.LerEventosDaEmpresaAsync(empresa);
        eventos.Select(e => e.Tipo).Should().BeEquivalentTo([TipoEventoNotificacao.PedidoAgendadoHoje]);
        eventos.Single().PayloadJson.Should().Contain("2026-03-10T22:00:00", "o aviso leva a hora nova");
    }

    [SkippableFact]
    public async Task Reagendar_para_a_data_de_hoje_manda_o_aviso_do_dia_da_nova_data()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        // #3894: o pedido era de outro dia, com os avisos já carimbados; passa para hoje e o aviso do dia sai.
        var empresa = await _s.SemearEmpresaAsync();
        var pedido = await SemearPedidoAgendadoAsync(empresa, new DateTime(2026, 3, 12, 20, 0, 0, DateTimeKind.Utc));
        await CarimbarTudoAsync(pedido, new DateTime(2026, 3, 9, 12, 0, 0, DateTimeKind.Utc));
        await ReagendarAsync(pedido, new DateTime(2026, 3, 11, 20, 0, 0, DateTimeKind.Utc));

        await TickEmAsync(new DateTimeOffset(2026, 3, 11, 12, 0, 0, TimeSpan.Zero));

        var eventos = await _s.LerEventosDaEmpresaAsync(empresa);
        eventos.Select(e => e.Tipo).Should().BeEquivalentTo([TipoEventoNotificacao.PedidoAgendadoHoje]);
        eventos.Single().PayloadJson.Should().Contain("2026-03-11T20:00:00");
    }

    private async Task TickEmAsync(DateTimeOffset agora)
    {
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true);
        var tick = new LembretesPedidoAgendadoTick(provider, NullLogger<LembretesPedidoAgendadoTick>.Instance, new RelogioManual(agora));
        await tick.ExecutarAsync(CancellationToken.None);
    }

    private async Task CarimbarTudoAsync(string id, DateTime quando)
    {
        await using var db = fixture.CreateDbContext();
        var pedido = await db.Set<Order>().IgnoreQueryFilters().SingleAsync(o => o.Id == id);
        pedido.AgendamentoNotificadoDiaEm = quando;
        pedido.AgendamentoNotificado1hEm = quando;
        pedido.AgendamentoNotificado10minEm = quando;
        await db.SaveChangesAsync();
    }

    private async Task ReagendarAsync(string id, DateTime entrega)
    {
        await using var db = fixture.CreateDbContext();
        var pedido = await db.Set<Order>().IgnoreQueryFilters().SingleAsync(o => o.Id == id);
        pedido.Reagendar(entrega);
        await db.SaveChangesAsync();
    }

    private async Task<Order> LerPedidoAsync(string id)
    {
        await using var db = fixture.CreateDbContext();
        return await db.Set<Order>().AsNoTracking().IgnoreQueryFilters().SingleAsync(o => o.Id == id);
    }

    private async Task<string> SemearPedidoAgendadoAsync(Guid empresaId, DateTime entregaEm)
    {
        var pedido = new Order
        {
            Id = $"ord-{Guid.NewGuid():N}", ClientSnapshotName = "Maria", Status = "aguardando",
            EmpresaId = empresaId, ScheduledDeliveryAt = entregaEm
        };
        await using var db = fixture.CreateDbContext();
        db.Set<Order>().Add(pedido);
        await db.SaveChangesAsync();
        return pedido.Id;
    }

    [SkippableFact]
    public async Task Caixa_esquecido_enfileira_antes_de_carimbar_o_dedup()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var usuario = await _s.SemearUsuarioAsync(empresa);
        await _s.SemearCatalogoGlobalAsync(TipoEventoNotificacao.CaixaAbertoEsquecido, CanalNotificacao.InApp);
        var abertura = MovimentoCaixa.Criar(empresa, "abertura", 100m, DateTime.UtcNow.AddDays(-2));
        abertura.RegistradoPorUserId = usuario;
        await using (var seed = fixture.CreateDbContext())
        {
            seed.MovimentosCaixa.Add(abertura);
            await seed.SaveChangesAsync();
        }
        await using var provider = _s.ConstruirProviderDeJobDaApi(papelRls: true);
        var job = new CaixaEsquecidoJob(provider, NullLogger<CaixaEsquecidoJob>.Instance);

        await job.ProcessarComLockAsync(CancellationToken.None);

        var mensagens = await _s.LerMensagensDaEmpresaAsync(empresa);
        mensagens.Should().ContainSingle(m => m.UsuarioDestinoId == usuario,
            "a rotina global é visível ao publicar: sem ela o evento fecha Processado sem outbox");
        await using var db = fixture.CreateDbContext();
        (await db.MovimentosCaixa.AsNoTracking().IgnoreQueryFilters().SingleAsync(m => m.Id == abertura.Id)).NotificadoEsquecidoEm
            .Should().NotBeNull("o dedup é carimbado depois de o aviso ter entrado no outbox");
    }

    [SkippableFact]
    public async Task Contas_vencendo_nao_carimba_o_dedup_quando_a_publicacao_falha()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var parcela = await SemearParcelaPagarVencendoAmanhaAsync(empresa);
        var notificador = Substitute.For<INotificadorService>();
        notificador.EnfileirarEventoAsync(default, default, default!, default, default, default)
            .ThrowsForAnyArgs(new InvalidOperationException("falha simulada na publicação"));
        await using var provider = _s.ConstruirProviderDeJobDaApi(papelRls: true,
            ajustar: services => services.AddScoped(_ => notificador));
        // N12: o aviso de contas vem desligado; este teste prova o carimbo com ele ligado.
        var opcoes = Options.Create(new EasyStock.Api.Configuration.BackgroundJobOptions { EnableContaFinanceiraNotificacoes = true });
        var job = new ContaFinanceiraVencimentoJob(provider, NullLogger<ContaFinanceiraVencimentoJob>.Instance, opcoes);

        await job.ProcessarAsync(CancellationToken.None);

        await notificador.ReceivedWithAnyArgs(1).EnfileirarEventoAsync(default, default, default!, default, default, default);
        await using var db = fixture.CreateDbContext();
        var gravada = await db.ParcelasPagar.AsNoTracking().IgnoreQueryFilters().SingleAsync(p => p.Id == parcela);
        gravada.NotificadaD1Em.Should().BeNull("a publicação falhou: o carimbo diria que o aviso saiu");
    }

    private async Task<Guid> SemearParcelaPagarVencendoAmanhaAsync(Guid empresaId)
    {
        var amanha = DateTime.UtcNow.Date.AddDays(1);
        await using var db = fixture.CreateDbContext();
        using var _ = db.UseRowLevelSecurityBypass();
        var categoria = CategoriaFinanceira.Criar(empresaId, "Despesa de teste", TipoCategoriaFinanceira.Despesa);
        db.CategoriasFinanceiras.Add(categoria);
        var conta = ContaPagar.Criar(empresaId, null, categoria.Id, "Conta que vence amanhã", amanha);
        conta.AdicionarParcela(1, 100m, amanha.AddHours(10));
        conta.Emitir();
        db.ContasPagar.Add(conta);
        await db.SaveChangesAsync();
        return conta.Parcelas.Single().Id;
    }
}
