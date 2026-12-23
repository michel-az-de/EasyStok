using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Security;
using EasyStock.Domain.Integration;
using EasyStock.Infra.Integrations.Marketplace.Ifood;
using EasyStock.Infra.Postgre.Data;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Worker.BackgroundServices;

/// <summary>
/// Um ciclo do polling de eventos do iFood (F1.3, #3859). Ordem fixa: buscar, gravar (único por id do evento), ack,
/// processar. Só a leitura das conexões abre o bypass de RLS (cross-tenant por natureza: lista as lojas de todas as
/// empresas); gravar e processar rodam por empresa, com o tenant fixado, um evento por escopo. Sem lojas conectadas não há
/// chamada HTTP. Falha ao gravar um evento do lote derruba o lote antes do ack: o iFood reentrega e o índice único deduplica.
/// </summary>
public sealed class IfoodEventosPoller(
    IServiceScopeFactory scopes,
    IIfoodApi api,
    TimeProvider time,
    ILogger<IfoodEventosPoller> logger)
{
    public const string Provedor = EasyStock.Domain.Integration.ProvedoresIntegracao.Ifood;
    private const int LojasPorPolling = 100;
    private const int EventosPorEmpresaPorCiclo = 200;

    /// <summary>Cada chamada ao iFood cabe no ciclo de 30 s (o pipeline <c>ifood-eventos</c> corta em 15 s).</summary>
    public static readonly TimeSpan PrazoDaChamada = TimeSpan.FromSeconds(20);

    public async Task CicloAsync(CancellationToken ct)
    {
        var lojas = await LerLojasAsync(ct);
        if (lojas.Count == 0) return;

        foreach (var lote in lojas.Keys.Chunk(LojasPorPolling))
        {
            try { await BuscarGravarEConfirmarAsync(lote, lojas, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Sem ack: o iFood entrega de novo no próximo ciclo. Outro lote de lojas segue.
                logger.LogError(ex, "Polling do iFood: lote de {Lojas} loja(s) falhou antes do ack; tenta no próximo ciclo.", lote.Length);
            }
        }

        foreach (var empresaId in lojas.Values.Distinct())
        {
            try { await ProcessarEmpresaAsync(empresaId, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Processamento dos eventos do iFood da empresa {EmpresaId} falhou; segue com as outras.", empresaId);
            }
        }
    }

    /// <summary>Lojas que entram no polling (<see cref="ConexaoIntegracao.EntraNoPolling"/>), por merchant em minúsculas.</summary>
    private async Task<Dictionary<string, Guid>> LerLojasAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        // Lista as lojas de todas as empresas: bypass de RLS só aqui (ADR-0010).
        using var _ = scope.ServiceProvider.GetRequiredService<IRowLevelSecurityBypass>().Begin();

        var conexoes = await db.ConexoesIntegracao.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Provedor == Provedor && c.Modo != ModoConexaoIntegracao.Desconectado)
            .ToListAsync(ct);
        return conexoes.Where(c => c.EntraNoPolling)
            .GroupBy(c => c.IdentificadorExterno.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First().EmpresaId);
    }

    private async Task BuscarGravarEConfirmarAsync(string[] lote, Dictionary<string, Guid> lojas, CancellationToken ct)
    {
        IReadOnlyList<IfoodEvento> eventos;
        using (var prazo = CriarPrazo(ct))
            eventos = await api.BuscarEventosAsync(lote, prazo.Token);
        if (eventos.Count == 0) return;

        var agora = time.GetUtcNow().UtcDateTime;
        foreach (var e in eventos.OrderBy(e => e.CreatedAt))
            await GravarAsync(e, lojas, agora, ct);

        // Ack de todo evento que voltou com 200, inclusive repetido e de loja sem vínculo; só depois de gravar (doc do iFood).
        using var prazoAck = CriarPrazo(ct);
        await api.ConfirmarEventosAsync(eventos.Select(e => e.Id).Distinct().ToList(), prazoAck.Token);
    }

    private async Task GravarAsync(IfoodEvento e, Dictionary<string, Guid> lojas, DateTime agora, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        if (lojas.TryGetValue(e.MerchantId.ToLowerInvariant(), out var empresaId))
        {
            sp.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(empresaId);
            var db = sp.GetRequiredService<EasyStockDbContext>();
            // O índice único é o "uma vez": repetido não insere e mesmo assim recebe ack.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ifood_eventos (id, empresa_id, evento_id, merchant_id, codigo, order_id, criado_no_ifood, recebido_em, situacao, tentativas)
                VALUES ({Guid.NewGuid()}, {empresaId}, {e.Id}, {e.MerchantId}, {e.Code}, {e.OrderId}, {e.CreatedAt}, {agora}, 0, 0)
                ON CONFLICT (evento_id) DO NOTHING
                """, ct);
            return;
        }

        var plataforma = sp.GetRequiredService<EasyStockDbContext>();
        var novos = await plataforma.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ifood_eventos_sem_vinculo (id, evento_id, merchant_id, codigo, order_id, criado_no_ifood, recebido_em)
            VALUES ({Guid.NewGuid()}, {e.Id}, {e.MerchantId}, {e.Code}, {e.OrderId}, {e.CreatedAt}, {agora})
            ON CONFLICT (evento_id) DO NOTHING
            """, ct);
        if (novos > 0)
            logger.LogError("Evento do iFood de merchant sem vínculo: {MerchantId} evento {EventoId} ({Codigo}). Conferir a conexão da loja.",
                e.MerchantId, e.Id, e.Code);
    }

    private async Task ProcessarEmpresaAsync(Guid empresaId, CancellationToken ct)
    {
        List<Guid> ids;
        using (var scope = scopes.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(empresaId);
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            ids = await db.EventosIfood.AsNoTracking()
                .Where(e => e.EmpresaId == empresaId && e.Situacao == SituacaoEventoIfood.Pendente)
                .OrderBy(e => e.CriadoNoIfood).ThenBy(e => e.RecebidoEm)
                .Select(e => e.Id).Take(EventosPorEmpresaPorCiclo).ToListAsync(ct);
        }

        foreach (var id in ids)
            await ProcessarUmAsync(empresaId, id, ct);
    }

    private async Task ProcessarUmAsync(Guid empresaId, Guid id, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(empresaId);
        var db = sp.GetRequiredService<EasyStockDbContext>();
        var evento = await db.EventosIfood.FirstOrDefaultAsync(e => e.Id == id && e.EmpresaId == empresaId, ct);
        if (evento is null) return;

        try
        {
            var situacao = await sp.GetRequiredService<IProcessadorEventoIfood>().ProcessarAsync(evento, ct);
            evento.Concluir(situacao, time.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (evento.RegistrarFalha(ex.Message))
                logger.LogError(ex,
                    "Evento do iFood {EventoId} ({Codigo}, pedido {OrderId}) falhou {Tentativas} vezes e ficou como Falhou.",
                    evento.EventoId, evento.Codigo, evento.OrderId, evento.Tentativas);
            else
                logger.LogWarning(ex, "Evento do iFood {EventoId} falhou na tentativa {Tentativas}.", evento.EventoId, evento.Tentativas);
        }

        await db.SaveChangesAsync(ct);
    }

    private static CancellationTokenSource CriarPrazo(CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(PrazoDaChamada);
        return cts;
    }
}
