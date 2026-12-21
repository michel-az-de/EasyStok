using System.Globalization;
using System.Text.Json;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Security;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Postgre.Notifications.Agendamento;

/// <summary>
/// Um tick dos lembretes de pedidos agendados (<c>mobile_orders.scheduled_delivery_at</c>): varre pedidos
/// <c>aguardando</c> ou <c>preparando</c> com entrega agendada e dispara até 3 eventos por pedido (no dia, 1 hora antes,
/// 10 minutos antes), no máximo um por tick: o mais próximo da entrega; os anteriores vencidos e os de entrega passada
/// só são carimbados. Idempotência pelas colunas <c>agendamento_notificado_*_em</c>.
/// <para>
/// N1: cada pedido roda num escopo de DI próprio, com o tenant do pedido fixado antes da primeira conexão. Antes o tick
/// publicava dentro do advisory lock, numa conexão sem tenant: o INSERT em <c>notif_eventos</c> violava o WITH CHECK
/// da RLS (42501) no commit, a exceção abortava o laço de candidatos e se repetia a cada tick. A falha de um pedido
/// não para os outros, e o carimbo de dedup só vem depois de o evento ter sido gravado.
/// </para>
/// <para>
/// O advisory lock (exclusão entre réplicas do Worker) fica no <c>BackgroundService</c> que chama o tick.
/// </para>
/// </summary>
public sealed class LembretesPedidoAgendadoTick(
    IServiceProvider serviceProvider,
    ILogger<LembretesPedidoAgendadoTick> logger,
    TimeProvider relogio)
{
    private static readonly string[] StatusAtivos = ["aguardando", "preparando"];

    /// <summary>
    /// #3918: o console grava o status só no Pedido; o Order ligado continua ativo. O pedido encerrado sai da varredura sem
    /// carimbo: se for reativado, volta a ser lembrado.
    /// </summary>
    private static readonly string[] StatusDoPedidoSemLembrete =
        [StatusPedidoMapper.Pronto, StatusPedidoMapper.SaiuParaEntrega, StatusPedidoMapper.Entregue, StatusPedidoMapper.Cancelado];

    public async Task ExecutarAsync(CancellationToken ct)
    {
        // #3885: relógio da DI; o teste fixa a hora e não depende da meia-noite.
        var agora = relogio.GetUtcNow().UtcDateTime;
        var candidatos = await ListarCandidatosAsync(ct);

        foreach (var snap in candidatos)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await ProcessarAgendamentoAsync(snap, agora, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Sem carimbo: o lembrete tenta de novo no próximo tick e os outros pedidos seguem.
                logger.LogError(ex, "Lembrete de pedido agendado {OrderId} falhou — tenta no próximo tick.", snap.OrderId);
            }
        }
    }

    private async Task<IReadOnlyList<AgendamentoSnapshot>> ListarCandidatosAsync(CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        // Lista de todas as empresas: bypass de RLS (#2180) só aqui; o update roda por tenant.
        using var _ = scope.ServiceProvider.GetRequiredService<IRowLevelSecurityBypass>().Begin();

        return await Candidatos(db).ToListAsync(ct);
    }

    /// <summary>
    /// Pedidos com agendamento, status ativo e ao menos uma das 3 notificações pendente. EmpresaId não pode ser null
    /// (PublicarEventoAsync exige). A mesma regra vale na lista e na releitura de antes do disparo.
    /// </summary>
    private static IQueryable<AgendamentoSnapshot> Candidatos(EasyStockDbContext db, string? orderId = null) =>
        db.Set<Order>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(o => (orderId == null || o.Id == orderId)
                     && o.ScheduledDeliveryAt != null
                     && o.EmpresaId != null
                     && StatusAtivos.Contains(o.Status)
                     && (o.AgendamentoNotificadoDiaEm == null
                         || o.AgendamentoNotificado1hEm == null
                         || o.AgendamentoNotificado10minEm == null)
                     && !db.Set<Pedido>().Any(p => p.Id == o.ErpPedidoId && p.EmpresaId == o.EmpresaId
                         && StatusDoPedidoSemLembrete.Contains(p.Status))
                     // Order ainda sem vínculo: a mesma regra de IPedidoRepository.GetOrdersDoCelularAsync (#3895).
                     && !(o.ErpPedidoId == null && db.Set<Pedido>().Any(p => p.EmpresaId == o.EmpresaId
                         && (p.MobileOrderId == o.Id || p.Id.ToString() == o.Id)
                         && StatusDoPedidoSemLembrete.Contains(p.Status))))
            .Select(o => new AgendamentoSnapshot(
                o.Id, o.EmpresaId!.Value, o.ClientSnapshotName,
                o.ScheduledDeliveryAt!.Value,
                o.AgendamentoNotificadoDiaEm,
                o.AgendamentoNotificado1hEm,
                o.AgendamentoNotificado10minEm));

    /// <summary>O dia local (Brasilia) de <paramref name="agoraUtc"/> já é o da entrega.</summary>
    public static bool ChegouODiaDaEntrega(DateTime agoraUtc, DateTime entregaUtc) =>
        HorarioBrasil.ConverterParaBrasilia(agoraUtc).Date >= HorarioBrasil.ConverterParaBrasilia(entregaUtc).Date;

    private static (bool Dia, bool UmaHora, bool DezMinutos) Vencidos(AgendamentoSnapshot snap, DateTime agora) => (
        // Lembrete "no dia" (#3765): só a partir da meia-noite de Brasilia do dia da entrega.
        snap.NotificadoDiaEm is null && ChegouODiaDaEntrega(agora, snap.ScheduledDeliveryAt),
        snap.Notificado1hEm is null && agora >= snap.ScheduledDeliveryAt.AddHours(-1),
        snap.Notificado10minEm is null && agora >= snap.ScheduledDeliveryAt.AddMinutes(-10));

    private async Task ProcessarAgendamentoAsync(AgendamentoSnapshot lido, DateTime agora, CancellationToken ct)
    {
        if (Vencidos(lido, agora) is (false, false, false)) return;

        using var scope = serviceProvider.CreateScope();
        var sp = scope.ServiceProvider;
        // Antes da primeira conexão: o interceptor emite SET app.empresa_id na abertura.
        sp.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(lido.EmpresaId);
        var db = sp.GetRequiredService<EasyStockDbContext>();
        var notificador = sp.GetRequiredService<INotificadorService>();

        // #3918: a lista foi lida uma vez, antes dos avisos dos outros pedidos. Relê data, status e carimbos agora.
        var snap = await Candidatos(db, lido.OrderId).FirstOrDefaultAsync(ct);
        if (snap is null) return;
        var (diaVencido, umaHoraVencido, dezMinutosVencido) = Vencidos(snap, agora);
        if (!diaVencido && !umaHoraVencido && !dezMinutosVencido) return;

        // #1507: sem limite superior, um pedido criado perto da entrega (ou o tick voltando de uma indisponibilidade)
        // disparava os 3 lembretes de uma vez, até para entrega já passada. Agora só o lembrete mais próximo da entrega
        // sai; os anteriores são carimbados sem disparar. Entrega passada: só carimba.
        // #3885: entrega logo depois da meia-noite: o "no dia" que vence depois de o de 1 hora ou o de 10 min já ter saído só é carimbado.
        if (agora < snap.ScheduledDeliveryAt)
        {
            if (dezMinutosVencido)
                await DispararAsync(snap, TipoEventoNotificacao.PedidoAgendadoEm10Minutos, "10min", notificador, ct);
            else if (umaHoraVencido)
                await DispararAsync(snap, TipoEventoNotificacao.PedidoAgendadoEm1Hora, "1h", notificador, ct);
            else if (diaVencido && snap.Notificado1hEm is null && snap.Notificado10minEm is null)
                await DispararAsync(snap, TipoEventoNotificacao.PedidoAgendadoHoje, "Dia", notificador, ct);
        }

        // Carimbo depois de o evento ter sido gravado (N1), num UPDATE só para todos os vencidos.
        // O filtro pela data lida é a guarda do reagendamento: se o pedido mudou de data desde a leitura, nenhuma linha casa
        // e o carimbo da data velha não vale para a nova (#3886). O reagendamento que perde a corrida por milissegundos
        // zera os carimbos no SaveChanges (AuditTimestampsInterceptor, #3894).
        await db.Set<Order>()
            .Where(o => o.Id == snap.OrderId && o.ScheduledDeliveryAt == snap.ScheduledDeliveryAt)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.AgendamentoNotificadoDiaEm,
                    o => diaVencido ? (DateTime?)agora : o.AgendamentoNotificadoDiaEm)
                .SetProperty(o => o.AgendamentoNotificado1hEm,
                    o => umaHoraVencido ? (DateTime?)agora : o.AgendamentoNotificado1hEm)
                .SetProperty(o => o.AgendamentoNotificado10minEm,
                    o => dezMinutosVencido ? (DateTime?)agora : o.AgendamentoNotificado10minEm), ct);
    }

    private static Task DispararAsync(
        AgendamentoSnapshot snap,
        TipoEventoNotificacao tipo,
        string kind,
        INotificadorService notificador,
        CancellationToken ct) =>
        notificador.PublicarEventoAsync(
            tipo,
            snap.EmpresaId,
            usuarioDestinoId: null, // empresa toda — sem dono dedicado no pedido mobile
            payloadJson: JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["orderId"] = snap.OrderId,
                ["clienteNome"] = snap.ClienteNome,
                ["scheduledFor"] = snap.ScheduledDeliveryAt,
                // #3918: a hora que o template mostra; o scheduledFor é o instante UTC.
                ["horaEntrega"] = HorarioBrasil.ConverterParaBrasilia(snap.ScheduledDeliveryAt).ToString("HH:mm", CultureInfo.InvariantCulture),
                ["kind"] = kind,
                // #3918: se o carimbo falhar, o próximo tick repete o evento e o outbox reconhece o mesmo aviso. A data entra na chave.
                [NotificadorService.ChaveIdempotenciaPayload] = $"pedido-agendado|{snap.OrderId}|{kind}|{snap.ScheduledDeliveryAt:O}"
            }),
            ct: ct);

    private sealed record AgendamentoSnapshot(
        string OrderId,
        Guid EmpresaId,
        string ClienteNome,
        DateTime ScheduledDeliveryAt,
        DateTime? NotificadoDiaEm,
        DateTime? Notificado1hEm,
        DateTime? Notificado10minEm);
}
