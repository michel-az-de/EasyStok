using EasyStock.Domain.Sales;
using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Security;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Api.Services.Operacao;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Security;
using Npgsql;

namespace EasyStock.Api.Mobile.Controllers;

/// <summary>Corpo de <c>POST api/mobile/sync/conferencia</c> (#3726); <c>InicioDaJanela</c> e o corte que o aparelho recebeu em <c>GET resumo</c> (texto ISO com <c>Z</c> ou offset).</summary>
public record ConferenciaRequest(List<ResumoDoTipo>? Tipos, string? InicioDaJanela = null);

/// <summary>
/// Endpoint unificado de sincronização do módulo Casa da Baba Mobile.
/// Recebe mutations do PWA e espelha no banco via last-write-wins com
/// <c>LastDeviceId</c> para auditoria.
///
/// Rotas:
/// <list type="bullet">
///   <item>POST /api/mobile/sync         — envia mutations pendentes</item>
///   <item>GET  /api/mobile/sync/pull    — busca mudanças feitas por outros devices</item>
///   <item>GET  /api/mobile/sync/resumo  — contagem e hash por tipo (#3726)</item>
///   <item>POST /api/mobile/sync/conferencia — compara o resumo do aparelho e grava o resultado (#3726)</item>
/// </list>
///
/// Proteção: <c>[MobileApiKey]</c> exige header <c>X-Mobile-Api-Key</c>
/// válido (configurado em <c>Mobile:ApiKey</c>).
/// </summary>
[ApiController]
[Route("api/mobile/sync")]
[MobileApiKey]
[AllowAnonymous]
public class SyncController(
    EasyStockDbContext db,
    SyncMutationDispatcher dispatcher,
    SyncAutoLinker autoLinker,
    SyncReversePullService reversePull,
    OperacaoEventBroker eventBroker,
    IProdutoRepository produtoRepo,
    IConfiguration appConfig,
    TimeProvider relogio,
    NumeroCurtoDosLotesMobile numerosCurtos,
    ILogger<SyncController> log,
    ICaixaRepository caixa,
    SaldoFinanceiroPedido? saldos = null,
    ExpiracaoPreferenciaMercadoPago? expiracao = null) : ControllerBase
{
    private readonly SaldoFinanceiroPedido? _saldos = saldos;
    private readonly NumeroCurtoDosLotesMobile _numerosCurtos = numerosCurtos;
    private readonly EasyStockDbContext _db = db;
    private readonly SyncMutationDispatcher _dispatcher = dispatcher;
    private readonly SyncAutoLinker _autoLinker = autoLinker;
    private readonly SyncReversePullService _reversePull = reversePull;
    private readonly OperacaoEventBroker _eventBroker = eventBroker;
    private readonly IProdutoRepository _produtoRepo = produtoRepo;
    private readonly IConfiguration _appConfig = appConfig;
    private readonly TimeProvider _relogio = relogio;
    private readonly ILogger<SyncController> _log = log;
    private readonly ICaixaRepository _caixa = caixa;

    // deviceId, type e id vêm do corpo do push: sem CR e LF não dá para forjar uma linha de log (CodeQL cs/log-forging).
    private static string SemQuebraDeLinha(string? valor) =>
        (valor ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);

    // #2317 (SYNC-9): erro transitório no push volta para a fila; não é rejeição permanente.
    // Classificação estreita: só falha de rede, timeout e SqlState transitório (40001, 40P01, 57P01...).
    // Erro permanente do banco (22P02, 23505, 23503...) segue como rejeição, senão o aparelho reenvia para sempre.
    public static bool EhErroTransitorio(Exception ex) => ex switch
    {
        DbUpdateConcurrencyException => true,
        NpgsqlException npgsql => npgsql.IsTransient,
        TimeoutException or IOException => true,
        DbUpdateException or InvalidOperationException => ex.InnerException is { } inner && EhErroTransitorio(inner),
        _ => false,
    };

    private sealed class LoteNaoGravadoException(ActionResult<SyncPushResponse> resposta) : Exception
    {
        public ActionResult<SyncPushResponse> Resposta { get; } = resposta;
    }

    private static string? ChaveDoCadastro(MutationDto mutation) =>
        mutation.Type is "product.upsert" or "client.upsert"
        && mutation.Payload.ValueKind == System.Text.Json.JsonValueKind.Object
        && mutation.Payload.TryGetProperty("id", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.String
            ? "mobile-cadastro:" + mutation.Type + ":" + id.GetString() : null;

    // Lançamento, e pedido entregue: a Venda dele nasce no envio e o fechamento a soma.
    private static bool MexeNoCaixa(MutationDto mutation) =>
        mutation.Type?.StartsWith("cashEntry.", StringComparison.Ordinal) == true
        || (mutation.Type == "order.upsert" && mutation.Payload.ValueKind == JsonValueKind.Object
            && mutation.Payload.EnumerateObject().Any(p => p.Name.Equals("status", StringComparison.OrdinalIgnoreCase)
                && p.Value.ValueKind == JsonValueKind.String && OrderLinker.EhEntregue(p.Value.GetString())));

    [HttpPost]
    public async Task<ActionResult<SyncPushResponse>> Push([FromBody] SyncPushRequest req)
    {
        if (req == null || req.Mutations == null) return BadRequest("Payload invalido.");
        if (req.Mutations.Any(m => m.Id?.StartsWith("legacy:", StringComparison.Ordinal) == true)) return BadRequest("Prefixo de id reservado a primeira migracao.");

        // #3762: sem aparelho não há empresa. Com RequireApiKey=false o filtro deixa passar; gravar assim criava
        // registros sem empresa e o guard de tenant (null == null) deixava qualquer anônimo reescrevê-los.
        var device = HttpContext.GetMobileDevice();
        if (device is null) return Unauthorized();
        var empresaId = (Guid?)device.EmpresaId;
        var lojaId = (Guid?)device.LojaId;

        var accepted = new List<string>();
        var rejected = new List<SyncConflict>();
        var autoLinkProductIds = new HashSet<string>(StringComparer.Ordinal);
        var autoLinkClientIds  = new HashSet<string>(StringComparer.Ordinal);
        // CLI-5 (#2321): CPF/CNPJ do client.upsert; mobile_clients nao tem coluna, o linker o leva ao ERP.
        var documentosDosClientes = new Dictionary<string, string>(StringComparer.Ordinal);
        var autoLinkOrderIds   = new HashSet<string>(StringComparer.Ordinal);
        var autoLinkBatchIds   = new HashSet<string>(StringComparer.Ordinal);
        var autoLinkCashIds    = new HashSet<string>(StringComparer.Ordinal);
        // #2209: lotes que recebem o número curto na resposta, inclusive o reenvio de quem perdeu a resposta anterior.
        var numeroBatchIds     = new HashSet<string>(StringComparer.Ordinal);
        // #3713: ids deste envio que o servidor ja tinha processado (reenvio); fora da medida de atraso.
        var reenviadasIds      = new HashSet<string>(StringComparer.Ordinal);

        async Task AplicarLoteAsync(CancellationToken ct)
        {
            // F10-C-3 — Idempotency: pre-check mutations já processadas.
            // Dedup por MutationId GLOBAL (não por device). Os ids são UUID v4
            // ('mut_' + crypto.randomUUID, ver pwa/sync.js) — globalmente únicos.
            // Antes a checagem exigia DeviceId == req.DeviceId; após re-pareamento
            // (novo deviceId, mesmos mutationIds) a dedup falhava e a mutation era
            // reaplicada → Venda + baixa de estoque DUPLICADAS. Como o id é único,
            // basta o MutationId; nunca descarta mutation legítima de outro device.
            var mutationIds = req.Mutations.Select(m => m.Id).Where(id => !string.IsNullOrEmpty(id)).ToList();
            var alreadyProcessed = new Dictionary<string, MobileProcessedMutation>(StringComparer.Ordinal);
            if (mutationIds.Count > 0)
            {
                // O id é global e o índice único também: sob a RLS (#2180) a leitura só veria a empresa
                // do aparelho, a mutation já gravada por outra empresa seria reaplicada e o lote bateria
                // no índice em toda nova tentativa. Bypass só nesta leitura.
                List<MobileProcessedMutation> existing;
                await using (await _db.UseRowLevelSecurityBypassAsync(ct))
                    existing = await _db.MobileProcessedMutations
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .Where(p => mutationIds.Contains(p.MutationId))
                        .ToListAsync(ct);
                foreach (var e in existing)
                    alreadyProcessed[e.MutationId] = e;
                reenviadasIds.UnionWith(alreadyProcessed.Keys);
            }

            try
            {
                foreach (var mutation in req.Mutations.Where(m => !alreadyProcessed.ContainsKey(m.Id)))
                    await _dispatcher.ValidateLegacyHistoryAsync(mutation, empresaId);
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("LEGACY_HISTORY_READ_ONLY:", StringComparison.Ordinal))
            {
                // Preserva ACKs antigos; nada novo deste envio foi aplicado, inclusive stock.delta.
                throw new LoteNaoGravadoException(Ok(new SyncPushResponse(
                    req.Mutations.Where(m => alreadyProcessed.TryGetValue(m.Id, out var p) && p.Outcome == "accepted").Select(m => m.Id).ToList(),
                    req.Mutations.Where(m => !alreadyProcessed.TryGetValue(m.Id, out var p) || p.Outcome != "accepted")
                        .Select(m => new SyncConflict(m.Id, ex.Message)).ToList())));
            }

            // #1520 (ADR-0060): movimento de estoque por ultimo no lote. A fila do aparelho reordena
            // o cadastro do produto (dedup por id), entao o "stock.delta" pode chegar antes do produto
            // que ele mexe. E, por ultimo, ele so e gravado no SaveChanges final, junto do registro do
            // MutationId: um commit no meio do lote (ha quem faca) nao o deixa sem dedup para o reenvio.
            foreach (var m in req.Mutations.OrderBy(m => m.Type?.StartsWith("stock.", StringComparison.Ordinal) == true ? 1 : 0))
            {
                if (!string.IsNullOrEmpty(m.Id) && alreadyProcessed.TryGetValue(m.Id, out var prev))
                {
                    if (prev.Outcome == "accepted")
                    {
                        accepted.Add(m.Id);
                        if (IdDoLote(m) is { } reenviado) numeroBatchIds.Add(reenviado);
                    }
                    else
                        // #3762: devolve o motivo gravado (com o prefixo "conflict:"), senão o aparelho trata o conflito
                        // como recusa comum e manda a alteração para a deadletter.
                        rejected.Add(new SyncConflict(m.Id, string.IsNullOrEmpty(prev.ResponseMeta) ? prev.Outcome : prev.ResponseMeta));
                    continue;
                }

                try
                {
                    await _dispatcher.ApplyMutationAsync(m, req.DeviceId, req.OperatorName, empresaId, lojaId);
                    accepted.Add(m.Id);
                    var typePrefix = m.Type?.Split('.')[0];
                    if (typePrefix == "product" || typePrefix == "client" || typePrefix == "order"
                        || typePrefix == "batch" || typePrefix == "cashEntry")
                    {
                        try
                        {
                            if (m.Payload.TryGetProperty("id", out var idEl) && idEl.ValueKind == System.Text.Json.JsonValueKind.String)
                            {
                                var payloadId = idEl.GetString();
                                if (!string.IsNullOrEmpty(payloadId))
                                {
                                    if (typePrefix == "product")        autoLinkProductIds.Add(payloadId);
                                    else if (typePrefix == "client")
                                    {
                                        autoLinkClientIds.Add(payloadId);
                                        if (m.Payload.TryGetProperty("document", out var docEl)
                                            && docEl.ValueKind == System.Text.Json.JsonValueKind.String
                                            && !string.IsNullOrWhiteSpace(docEl.GetString()))
                                            documentosDosClientes[payloadId] = docEl.GetString()!;
                                    }
                                    else if (typePrefix == "order")     autoLinkOrderIds.Add(payloadId);
                                    else if (typePrefix == "batch")     autoLinkBatchIds.Add(payloadId);
                                    else                                 autoLinkCashIds.Add(payloadId);
                                }
                            }
                        }
                        catch (Exception ex) { _log.LogWarning(ex, "Falha extraindo id de payload pra auto-link"); }
                    }
                }
                catch (CadastroDeOutraEmpresaException ex)
                {
                    // #2440: recusa so esta mutacao. O 400 desfazia o lote inteiro e o aparelho o reenviava
                    // para sempre; agora a recusa fica gravada e o aparelho a manda para a deadletter.
                    // O guard lanca antes de qualquer gravacao, entao nao sobra entidade rastreada.
                    rejected.Add(new SyncConflict(m.Id, ex.Message));
                    _log.LogWarning(
                        "SyncMutation REJECTED tenant deviceId={DeviceId} empresaId={EmpresaId} type={Type} mutationId={MutationId}",
                        SemQuebraDeLinha(req.DeviceId), empresaId, SemQuebraDeLinha(m.Type), SemQuebraDeLinha(m.Id));
                }
                catch (ConflictException cex)
                {
                    rejected.Add(new SyncConflict(m.Id, "conflict: " + cex.Message, cex.WinningPayload));
                    _log.LogInformation(
                        "SyncMutation REJECTED conflict deviceId={DeviceId} empresaId={EmpresaId} type={Type} mutationId={MutationId}: {Mensagem}",
                        req.DeviceId, empresaId, m.Type, m.Id, cex.Message);
                }
                // #2317 (SYNC-9): falha transitória (banco, timeout, rede) não é rejeição permanente.
                catch (Exception ex) when (EhErroTransitorio(ex))
                {
                    // A mutação que falhou pode ter deixado entidades rastreadas no DbContext. Gravá-las sem o
                    // MutationId reaplicaria o efeito no reenvio (ex.: baixa de estoque em dobro). Por isso o lote
                    // inteiro é abandonado sem SaveChanges; o aparelho trata 5xx como 'retry' e reenvia a fila toda.
                    _log.LogWarning(ex,
                        "SyncMutation erro transitorio deviceId={DeviceId} empresaId={EmpresaId} type={Type} mutationId={MutationId}: lote abandonado, sera reenviado",
                        SemQuebraDeLinha(req.DeviceId), empresaId, SemQuebraDeLinha(m.Type), SemQuebraDeLinha(m.Id));
                    _db.ChangeTracker.Clear();
                    throw new LoteNaoGravadoException(StatusCode(StatusCodes.Status503ServiceUnavailable, "Falha transitória ao sincronizar; reenvie."));
                }
                catch (Exception ex)
                {
                    rejected.Add(new SyncConflict(m.Id, ex.Message));
                    // Antes: silencioso (so adicionava em rejected). Agora: log explicito
                    // pra diagnose. Exception aqui = mutation invalida (tenant guard,
                    // validacao de payload, FK quebrada). PWA mostra como rejected mas
                    // sem este log o operador/admin nao tem como descobrir o motivo.
                    _log.LogError(ex,
                        "SyncMutation REJECTED error deviceId={DeviceId} empresaId={EmpresaId} type={Type} mutationId={MutationId} exType={ExType}: {Mensagem}",
                        req.DeviceId, empresaId, m.Type, m.Id, ex.GetType().Name, ex.Message);
                }
            }

            // F10-C-3 — Registra mutations processadas (antes do SaveChanges pra mesma tx).
            if (!string.IsNullOrEmpty(req.DeviceId))
            {
                var now = _relogio.GetUtcNow().UtcDateTime;
                foreach (var aId in accepted)
                {
                    if (string.IsNullOrEmpty(aId) || alreadyProcessed.ContainsKey(aId)) continue;
                    _db.MobileProcessedMutations.Add(new MobileProcessedMutation
                    {
                        MutationId = aId,
                        DeviceId = req.DeviceId,
                        EmpresaId = empresaId ?? Guid.Empty,
                        Outcome = "accepted",
                        CriadoEm = now,
                    });
                }
                foreach (var r in rejected)
                {
                    if (string.IsNullOrEmpty(r.MutationId) || alreadyProcessed.ContainsKey(r.MutationId)) continue;
                    _db.MobileProcessedMutations.Add(new MobileProcessedMutation
                    {
                        MutationId = r.MutationId,
                        DeviceId = req.DeviceId,
                        EmpresaId = empresaId ?? Guid.Empty,
                        Outcome = (r.Reason?.StartsWith("conflict:") == true ? "rejected:conflict" : "rejected:validation"),
                        ResponseMeta = r.Reason,
                        CriadoEm = now,
                    });
                }
            }

            await _db.SaveChangesAsync(ct);
        }

        // #2343: Id é global. Aguarda o mesmo tipo/id antes do apply e da deduplicação;
        // o cadastro e as deltas dependentes são aplicados juntos, sem pular mutações.
        // Ordem fixa evita deadlock; SemRetry não reaplica o lote. Auto-link fica fora.
        // #4149: o lote que mexe no Caixa espera o fechamento. A trava do dia vem depois das de cadastro e antes da
        // primeira gravação de pedido e estoque (#4032).
        var chaves = req.Mutations.Select(ChaveDoCadastro).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToArray();
        var empresaDoCaixa = req.Mutations.Any(MexeNoCaixa) ? empresaId : null;
        try
        {
            if (_db.Database.IsNpgsql() && (chaves.Length > 0 || empresaDoCaixa is not null))
                await _db.ExecuteInTransactionSemRetryAsync(async ct =>
                {
                    foreach (var chave in chaves)
                        await _db.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT pg_advisory_xact_lock(hashtextextended({chave}, 0))", ct);
                    if (empresaDoCaixa is { } comCaixa) await _caixa.TravarSaidasAsync(comCaixa, null, ct);
                    await AplicarLoteAsync(ct);
                    // A Venda do lote já sai ligada ao pedido: o fechamento que está na fila passa na frente do vínculo e
                    // somaria a Venda e os recebimentos do mesmo pedido.
                    foreach (var entregue in _db.Set<Order>().Local.Where(o => OrderLinker.EhEntregue(o.Status)).ToList())
                        await OrderLinker.LigarPedidoDoErpAVendaAsync(_db, entregue, ct);
                    return true;
                }, HttpContext.RequestAborted);
            else
                await AplicarLoteAsync(HttpContext.RequestAborted);
        }
        catch (LoteNaoGravadoException ex)
        {
            return ex.Resposta;
        }
        catch (Exception ex) when (EhErroTransitorio(ex))
        {
            _db.ChangeTracker.Clear();
            _log.LogWarning(ex, "Falha transitoria ao persistir lote mobile; transacao revertida");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Falha transitória ao sincronizar; reenvie.");
        }

        // #3713: telemetria do push, fora da transacao do lote e sem nunca derrubar a resposta.
        await GravarTelemetriaDoPushAsync(device, req, accepted, reenviadasIds);

        // F0/F1/F2/F3 — auto-link Product/Client/Order/Batch/CashEntry ↔ ERP.
        if (autoLinkProductIds.Count > 0 || autoLinkClientIds.Count > 0
            || autoLinkOrderIds.Count > 0 || autoLinkBatchIds.Count > 0
            || autoLinkCashIds.Count  > 0)
        {
            try
            {
                await _autoLinker.RunAsync(
                    autoLinkProductIds, autoLinkClientIds,
                    autoLinkOrderIds, autoLinkBatchIds, autoLinkCashIds,
                    empresaId, documentosDosClientes, req.DeviceId);
            }
            catch (Exception ex)
            {
                // Outer catch: alguma exception ESCAPOU dos try/catch internos do SyncAutoLinker
                // (cada TryAutoLink* tem catch por entity). Indica falha catastrofica
                // como SaveChangesAsync abortando a transacao toda. LogError com
                // contadores pra diagnose: ver quantos ficaram orfaos por tipo.
                _log.LogError(ex,
                    "AutoLink batch FALHOU empresaId={EmpresaId} deviceId={DeviceId} prods={P} clients={C} orders={O} batches={B} cash={CE} exType={ExType}: {Mensagem}",
                    empresaId, req.DeviceId,
                    autoLinkProductIds.Count, autoLinkClientIds.Count,
                    autoLinkOrderIds.Count, autoLinkBatchIds.Count, autoLinkCashIds.Count,
                    ex.GetType().Name, ex.Message);
            }
        }

        // Onda 5: notifica outros devices da mesma loja em realtime.
        if (accepted.Count > 0)
        {
            await _eventBroker.NotifyMutationsAppliedAsync(empresaId, lojaId, req.DeviceId, accepted.Count);
        }

        // #3935: com o lote gravado, o link que o ajuste cancelou para de aceitar pagamento. Falha do provedor só loga; o
        // aparelho que desligou no meio não desfaz o commit, então não interrompe a expiração.
        if (expiracao is not null) await expiracao.ExpirarAsync(_dispatcher.PreferenciasCanceladas, CancellationToken.None);

        // #2209: o pull não devolve ao aparelho o lote que ele mesmo enviou, então o número do Lote do ERP, dado na
        // promoção acima, volta aqui.
        numeroBatchIds.UnionWith(autoLinkBatchIds);
        var numeros = empresaId is { } empresaDoAparelho && lojaId is { } lojaDoAparelho && numeroBatchIds.Count > 0
            ? await _numerosCurtos.DosLotesDoAparelhoAsync(empresaDoAparelho, lojaDoAparelho, numeroBatchIds, CancellationToken.None)
            : null;

        return Ok(new SyncPushResponse(accepted, rejected.Count > 0 ? rejected : null,
            numeros is { Count: > 0 } ? numeros : null));
    }

    /// <summary>
    /// #3713 (ADR-0073, fase 1): guarda por aparelho o tamanho do lote, o maior atraso (agora - Ts) das mutations
    /// ACEITAS neste envio (as reenviadas ficam fora) e quantas eram reenvio. So colunas novas, por ExecuteUpdate:
    /// anexar o device (vem AsNoTracking) sobrescreveria last_seen_*. Falha so e logada.
    /// </summary>
    private async Task GravarTelemetriaDoPushAsync(
        MobileDevice? device, SyncPushRequest req, List<string> accepted, HashSet<string> reenviadasIds)
    {
        if (device is null) return;
        try
        {
            var agora = _relogio.GetUtcNow();
            var aceitas = accepted.ToHashSet(StringComparer.Ordinal);
            var agoraMs = agora.ToUnixTimeMilliseconds();
            // Ts zero ou mais de 5 minutos no futuro e relogio do aparelho quebrado: fora do minimo e do maximo.
            var atrasos = req.Mutations
                .Where(m => !string.IsNullOrEmpty(m.Id) && aceitas.Contains(m.Id) && !reenviadasIds.Contains(m.Id)
                    && m.Ts > 0 && m.Ts <= agoraMs + 300_000)
                .Select(m => Math.Max(0L, agoraMs - m.Ts))
                .ToList();
            var reenviadas = req.Mutations.Where(m => !string.IsNullOrEmpty(m.Id)).Select(m => m.Id).Distinct().Count(reenviadasIds.Contains);
            long? maior = atrasos.Count > 0 ? atrasos.Max() : null;
            var tamanho = req.Mutations.Count;
            var quando = agora.UtcDateTime;
            var id = device.Id;

            await _db.Set<MobileDevice>().Where(d => d.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(d => d.LastPushAt, quando)
                .SetProperty(d => d.LastPushTamanho, tamanho)
                .SetProperty(d => d.LastPushAtrasoMs, maior)
                .SetProperty(d => d.LastPushReenviadas, reenviadas), HttpContext.RequestAborted);

            _log.LogInformation(
                "[mobile-push] device={DeviceId} tamanho={Tamanho} aceitas={Aceitas} reenviadas={Reenviadas} atrasoMinMs={AtrasoMin} atrasoMaxMs={AtrasoMax}",
                id, tamanho, atrasos.Count, reenviadas, atrasos.Count > 0 ? atrasos.Min() : null, maior);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Falha ao gravar a telemetria do push do device {DeviceId}", device.Id);
        }
    }

    private static string? IdDoLote(MutationDto m) =>
        m.Type?.StartsWith("batch.", StringComparison.Ordinal) == true
        && m.Payload.ValueKind == JsonValueKind.Object
        && m.Payload.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;

    /// <summary>
    /// #3726 (ADR-0073, fase 1): contagem e resumo (hash do conjunto de ids) por tipo dos registros que este aparelho
    /// ve, mais o <c>inicioDaJanela</c> (UTC) usado nos pedidos. So leitura.
    /// </summary>
    [HttpGet("resumo")]
    public async Task<IActionResult> Resumo([FromServices] ResumoDoSincronismo resumo, CancellationToken ct)
    {
        var device = HttpContext.GetMobileDevice();
        if (device is null) return Unauthorized(new { error = "device não pareado" });
        var inicio = resumo.InicioPadraoDaJanela();
        return Ok(new
        {
            inicioDaJanela = DateTime.SpecifyKind(inicio, DateTimeKind.Utc),
            tipos = await resumo.CalcularAsync(device.EmpresaId, device.LojaId, inicio, ct),
        });
    }

    /// <summary>
    /// #3726: o aparelho envia o resumo dele (e, opcionalmente, o <c>inicioDaJanela</c> que usou); o servidor compara
    /// sobre o mesmo corte, grava o resultado na linha do aparelho (<c>conferencia</c> e <c>conferencia_em</c>) e
    /// responde por tipo. Corpo invalido = 400 e nada gravado.
    /// </summary>
    [HttpPost("conferencia")]
    [RequestSizeLimit(8 * 1024)]
    public async Task<IActionResult> Conferencia(
        [FromBody] ConferenciaRequest? req,
        [FromServices] ConferenciaDoAparelho conferencia,
        [FromServices] ResumoDoSincronismo resumo,
        CancellationToken ct)
    {
        const int maxTipos = 16, maxResumo = 64;
        if (req?.Tipos is not { Count: > 0 and <= maxTipos } tipos
            || tipos.Any(t => t is null || string.IsNullOrWhiteSpace(t.Tipo) || t.Contagem < 0 || (t.Resumo?.Length ?? 0) > maxResumo)
            || tipos.Select(t => t.Tipo).Distinct(StringComparer.Ordinal).Count() != tipos.Count
            || !tipos.Any(t => ResumoDoSincronismo.Tipos.Contains(t.Tipo)))
            return BadRequest(new { error = "tipos inválidos" });
        DateTime? inicio = null;
        if (req.InicioDaJanela is not null)
        {
            if (!resumo.TentarLerInicio(req.InicioDaJanela, out var lido))
                return BadRequest(new { error = "inicioDaJanela inválido" });
            inicio = lido;
        }
        var device = HttpContext.GetMobileDevice();
        if (device is null) return Unauthorized(new { error = "device não pareado" });
        return Ok(await conferencia.ConferirAsync(device, tipos, inicio, ct));
    }

    /// <summary>
    /// F5 — Backfill auto-link mobile→ERP de entidades pre-existentes. Idempotente.
    /// </summary>
    [HttpPost("backfill-erp-link")]
    [MobileApiKey]
    public async Task<IActionResult> BackfillErpLink(CancellationToken ct)
    {
        var device = HttpContext.GetMobileDevice();
        if (device is null) return Unauthorized(new { error = "device não pareado" });

        var counts = await _autoLinker.BackfillAsync(device.EmpresaId, ct);
        return Ok(new
        {
            empresaId = device.EmpresaId,
            processed = new
            {
                products = counts.Products,
                clients = counts.Clients,
                orders = counts.Orders,
                batches = counts.Batches,
                cashEntries = counts.CashEntries
            }
        });
    }

    private async Task<HashSet<Guid>> PedidosPreOperacionaisAsync(Guid? empresaId, List<Guid> pedidoIds)
    {
        if (pedidoIds.Count == 0) return [];
        var statusPreOperacional = new[] { StatusPedidoMapper.Rascunho, StatusPedidoMapper.AguardandoAprovacaoBaba, StatusPedidoMapper.AguardandoAceiteCanal };
        return (await _db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.EmpresaId == empresaId && pedidoIds.Contains(p.Id) && statusPreOperacional.Contains(p.Status))
            .Select(p => p.Id).ToListAsync()).ToHashSet();
    }

    private async Task<Dictionary<Guid, decimal>> AReceberDosPedidosAsync(List<Guid> pedidoIds)
    {
        if (pedidoIds.Count == 0) return [];
        var pedidos = await _db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Include(p => p.Pagamentos)
            .Where(p => pedidoIds.Contains(p.Id))
            .ToListAsync();
        return await AReceberDoPedidoMobile.CalcularEmLoteAsync(pedidos, _saldos, CancellationToken.None);
    }

    /// <summary>
    /// #2431: pedido do app pago no console ou no Mercado Pago. O pagamento muda o Pedido do ERP, nunca o
    /// mobile_orders, entao nenhum aparelho (nem o que criou) recebia o aReceber. Vai so o campo, numa
    /// operacao que o app aplica sem trocar o pedido; APK antigo ignora a operacao desconhecida.
    /// </summary>
    private async Task AdicionarAReceberDosPedidosPagosNoErpAsync(List<MutationDto> mutations, List<Order> jaEnviados,
        DateTime sinceDate, Guid? empresaId, Guid? lojaId, long serverTime)
    {
        if (empresaId is null) return;
        var idsJaEnviados = jaEnviados.Select(o => o.Id).ToHashSet();
        var ordersQ = _db.Set<Order>().AsNoTracking()
            .Where(o => o.EmpresaId == empresaId && o.ErpPedidoId != null);
        if (lojaId.HasValue)
            ordersQ = ordersQ.Where(o => o.LojaId == lojaId || o.LojaId == null);
        var orders = (await ordersQ.Select(o => new { o.Id, ErpPedidoId = o.ErpPedidoId!.Value }).ToListAsync())
            .Where(o => !idsJaEnviados.Contains(o.Id)).ToList();
        if (orders.Count == 0) return;
        // Parte dos pedidos do app, pela chave: pedido da web e do PDV fica fora da conta de cada pull.
        var pedidoIds = orders.Select(o => o.ErpPedidoId).Distinct().ToList();
        var alterados = await _db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.EmpresaId == empresaId && pedidoIds.Contains(p.Id) && (p.AlteradoEm > sinceDate
                || p.Eventos.Any(e => e.OcorridoEm > sinceDate)
                || p.Pagamentos.Any(g => g.PagoEm > sinceDate)))
            .Select(p => p.Id).ToListAsync();
        if (alterados.Count == 0) return;
        var aReceberPorPedido = await AReceberDosPedidosAsync(alterados);
        foreach (var o in orders)
            if (aReceberPorPedido.TryGetValue(o.ErpPedidoId, out var aReceber))
                mutations.Add(new MutationDto(Guid.NewGuid().ToString(), "server", "order.aReceber",
                    SyncDtoConverters.Serialize(new { id = o.Id, aReceber }), serverTime));
    }

    /// <summary>Folga do cursor do pull: cobre o intervalo entre o carimbo e o commit de uma gravacao concorrente.</summary>
    public static readonly TimeSpan SobreposicaoDoCursor = TimeSpan.FromSeconds(30);

    [HttpGet("pull")]
    public async Task<ActionResult<SyncPullResponse>> Pull([FromQuery] long since, [FromQuery] string deviceId)
    {
        // #2477: ServerUpdatedAt e carimbado no SavingChanges, antes do commit do lote do push. Um pull que roda
        // entre o carimbo e o commit nao ve a linha e devolve cursor maior que o carimbo dela; sem sobreposicao a
        // mutacao nunca mais chegava aos outros aparelhos. O upsert do PWA e idempotente (#1474).
        var sinceDate = since > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(since).UtcDateTime - SobreposicaoDoCursor
            : DateTime.UnixEpoch;
        // #1474: o cursor devolvido ao aparelho e o instante ANTES das consultas. Lido depois, uma
        // linha gravada durante a consulta (carimbo menor que esse instante) ficava atras do
        // cursor e nunca mais vinha. O upsert do PWA e idempotente; repetir alguns registros nao faz mal.
        // #1520 (ADR-0060): o filtro e o ts de cada mutation sao o carimbo do SERVIDOR
        // (ServerUpdatedAt), o mesmo relogio do cursor. Antes eram UpdatedAt/CreatedAt, que no
        // pedido, no lote e no lancamento trazem a hora do aparelho: edicao feita offline com hora
        // antiga ficava atras do cursor dos outros aparelhos e nunca chegava.
        var serverTime = _relogio.GetUtcNow().ToUnixTimeMilliseconds();

        var device = HttpContext.GetMobileDevice();
        // #1509: sem device nao ha empresa para filtrar; as tabelas mobile_* ficam fora do filtro
        // global de tenant e o pull devolvia dados de todas as empresas.
        if (device is null) return Unauthorized(new { error = "device não pareado" });
        Guid? lojaId = device.LojaId;
        Guid? empresaId = device.EmpresaId;

        // #3375: o pedido que ficou sem vínculo no ERP não espera um envio novo do aparelho. Falha aqui não derruba a leitura.
        try
        {
            await _autoLinker.RepescarPedidosOrfaosNaLeituraAsync(device.EmpresaId, deviceId);
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _log.LogError(ex, "AutoLink: repescagem de órfãos na leitura FALHOU empresaId={EmpresaId} exType={ExType}: {Mensagem}",
                device.EmpresaId, ex.GetType().Name, ex.Message);
        }

        var mutations = new List<MutationDto>();

        var productsQ = _db.Set<Product>().Where(p => p.EmpresaId == empresaId && p.ServerUpdatedAt > sinceDate && p.LastDeviceId != deviceId);
        if (lojaId.HasValue)
            productsQ = productsQ.Where(p => p.LojaId == lojaId || p.LojaId == null);
        var products = await productsQ.ToListAsync();
        // SYNC-3 (#2316): espelho de Produto inativado no ERP nunca sai como upsert, mesmo que um
        // aparelho tenha mexido nele (venda, ajuste) depois da inativacao. O product.delete sai do
        // pull reverso; aqui o espelho so e omitido, senao o produto ressuscitaria no outro aparelho.
        var erpIdsDosEspelhos = products.Where(p => p.ErpProductId.HasValue)
            .Select(p => p.ErpProductId!.Value).Distinct().ToList();
        if (erpIdsDosEspelhos.Count > 0)
        {
            var inativosErp = (await _db.Set<Produto>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.EmpresaId == empresaId && erpIdsDosEspelhos.Contains(p.Id)
                    && p.Status != StatusProduto.Ativo)
                .Select(p => p.Id).ToListAsync()).ToHashSet();
            if (inativosErp.Count > 0)
                products = products.Where(p => !p.ErpProductId.HasValue || !inativosErp.Contains(p.ErpProductId.Value)).ToList();
        }
        // C2 (RDC 727): batch lookup TipoEmbalagem dos Produtos ERP linkados.
        var erpProductIds = products.Where(p => p.ErpProductId.HasValue)
            .Select(p => p.ErpProductId!.Value).Distinct().ToList();
        var tipoEmbMap = (empresaId.HasValue && erpProductIds.Count > 0)
            ? await _produtoRepo.GetTipoEmbalagemMapAsync(empresaId.Value, erpProductIds)
            : new Dictionary<Guid, TipoEmbalagem>();
        foreach (var p in products)
            mutations.Add(new MutationDto(Guid.NewGuid().ToString(), p.LastDeviceId ?? "server",
                "product.upsert", SyncDtoConverters.Serialize(SyncDtoConverters.ToDto(p, tipoEmbMap)),
                new DateTimeOffset(p.ServerUpdatedAt).ToUnixTimeMilliseconds()));

        var clientsQ = _db.Set<Client>().Where(c => c.EmpresaId == empresaId && c.ServerUpdatedAt > sinceDate && c.LastDeviceId != deviceId);
        if (lojaId.HasValue)
            clientsQ = clientsQ.Where(c => c.LojaId == lojaId || c.LojaId == null);
        var clients = await clientsQ.ToListAsync();
        foreach (var c in clients)
            mutations.Add(new MutationDto(Guid.NewGuid().ToString(), c.LastDeviceId ?? "server",
                "client.upsert", SyncDtoConverters.Serialize(SyncDtoConverters.ToDto(c)),
                new DateTimeOffset(c.ServerUpdatedAt).ToUnixTimeMilliseconds()));

        var ordersQ = _db.Set<Order>().Include(o => o.Items)
            .Where(o => o.EmpresaId == empresaId && o.ServerUpdatedAt > sinceDate && o.LastDeviceId != deviceId);
        if (lojaId.HasValue)
            ordersQ = ordersQ.Where(o => o.LojaId == lojaId || o.LojaId == null);
        var orders = await ordersQ.ToListAsync();
        // #2307: pedido pago no console ou no Mercado Pago chega ao app com o saldo a receber, para o
        // card nao oferecer cobranca de novo.
        var aReceberPorPedido = await AReceberDosPedidosAsync(
            orders.Where(o => o.ErpPedidoId.HasValue).Select(o => o.ErpPedidoId!.Value).Distinct().ToList());
        // #3835: espelho de pedido cujo ERP ainda e pre-operacional (rascunho, aguardando a Baba) sai do aparelho
        // por "order.delete", nunca como upsert com o status do espelho (o eco "cancelado" voltaria ao ERP).
        var preOperacionais = await PedidosPreOperacionaisAsync(empresaId,
            orders.Where(o => o.ErpPedidoId.HasValue).Select(o => o.ErpPedidoId!.Value).Distinct().ToList());
        foreach (var o in orders)
        {
            if (o.ErpPedidoId is { } preOp && preOperacionais.Contains(preOp))
            {
                mutations.Add(new MutationDto(Guid.NewGuid().ToString(), o.LastDeviceId ?? "server",
                    "order.delete", SyncDtoConverters.Serialize(new { id = o.Id }),
                    new DateTimeOffset(o.ServerUpdatedAt).ToUnixTimeMilliseconds()));
                continue;
            }
            var dto = SyncDtoConverters.ToDto(o);
            if (o.ErpPedidoId is { } pedidoId && aReceberPorPedido.TryGetValue(pedidoId, out var aReceber))
                dto = dto with { AReceber = aReceber };
            mutations.Add(new MutationDto(Guid.NewGuid().ToString(), o.LastDeviceId ?? "server",
                "order.upsert", SyncDtoConverters.Serialize(dto),
                new DateTimeOffset(o.ServerUpdatedAt).ToUnixTimeMilliseconds()));
        }
        await AdicionarAReceberDosPedidosPagosNoErpAsync(mutations, orders, sinceDate, empresaId, lojaId, serverTime);

        var batchesQ = _db.Set<Batch>().Include(b => b.Items)
            .Where(b => b.EmpresaId == empresaId && b.ServerUpdatedAt > sinceDate && b.LastDeviceId != deviceId);
        if (lojaId.HasValue)
            batchesQ = batchesQ.Where(b => b.LojaId == lojaId || b.LojaId == null);
        var batches = await batchesQ.ToListAsync();
        // #2209: o número curto do Lote do ERP ligado; o lote antigo, sem número, ganha um aqui.
        var numerosDosLotes = empresaId is { } empresaDoPull
            ? await _numerosCurtos.DosLotesAsync(empresaDoPull,
                batches.Where(b => b.ErpLoteId.HasValue).Select(b => b.ErpLoteId!.Value).ToList(), CancellationToken.None)
            : new Dictionary<Guid, string>();
        foreach (var b in batches)
        {
            var dto = SyncDtoConverters.ToDto(b);
            if (b.ErpLoteId is { } loteId && numerosDosLotes.TryGetValue(loteId, out var numero))
                dto = dto with { NumeroCurto = numero };
            mutations.Add(new MutationDto(Guid.NewGuid().ToString(), b.LastDeviceId ?? "server",
                "batch.upsert", SyncDtoConverters.Serialize(dto),
                new DateTimeOffset(b.ServerUpdatedAt).ToUnixTimeMilliseconds()));
        }

        var cashQ = _db.Set<CashEntry>().Where(c => c.EmpresaId == empresaId && c.ServerUpdatedAt > sinceDate && c.LastDeviceId != deviceId);
        if (lojaId.HasValue)
            cashQ = cashQ.Where(c => c.LojaId == lojaId || c.LojaId == null);
        var cash = await cashQ.ToListAsync();
        foreach (var c in cash)
            mutations.Add(new MutationDto(Guid.NewGuid().ToString(), c.LastDeviceId ?? "server",
                "cashEntry.upsert", SyncDtoConverters.Serialize(SyncDtoConverters.ToDto(c)),
                new DateTimeOffset(c.ServerUpdatedAt).ToUnixTimeMilliseconds()));

        // F6 — sync reverso web→mobile.
        if (empresaId.HasValue && _appConfig.GetValue<bool>("MobileSync:PullReverse:Enabled", true))
        {
            try
            {
                await _reversePull.AppendAsync(mutations, sinceDate, empresaId.Value, lojaId);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Falha pull reverso web→mobile");
            }
        }

        // A protecao acompanha o historico tambem em reinstalacao/outro aparelho, apos o pull reverso.
        if (mutations.Any(m => m.Type == "order.upsert"))
        {
            var history = await _db.Set<Order>().Where(o => o.EmpresaId == empresaId && (o.LojaId == lojaId || o.LojaId == null))
                .Join(_db.Set<Pedido>().Where(p => p.EmpresaId == empresaId && p.Origem == LegacySnapshotImportService.HistoryOrigin),
                    o => o.ErpPedidoId, p => (Guid?)p.Id, (o, p) => new { o.Id, ErpId = p.Id, o.Status }).ToListAsync();
            var tags = new Dictionary<string, string>();
            foreach (var row in history) { tags[row.Id] = row.Status; tags[row.ErpId.ToString()] = row.Status; }
            mutations = mutations.Select(m => m.Type == "order.upsert" && m.Payload.TryGetProperty("id", out var id) && tags.TryGetValue(id.GetString()!, out var status)
                ? m with { Payload = SyncDtoConverters.Serialize(m.Payload.Deserialize<OrderDto>(SyncDtoConverters.JsonOpts)! with { LegacyHistoryStatus = status }) } : m).ToList();
        }
        if (mutations.Any(m => m.Type == "batch.upsert"))
        {
            var history = await _db.Set<Batch>().Where(b => b.EmpresaId == empresaId && (b.LojaId == lojaId || b.LojaId == null))
                .Join(_db.Set<Lote>().Where(l => l.EmpresaId == empresaId && l.Origem == LegacySnapshotImportService.HistoryOrigin),
                    b => b.ErpLoteId, l => (Guid?)l.Id, (b, l) => new { b.Id, ErpId = l.Id }).ToListAsync();
            var tags = history.SelectMany(x => new[] { x.Id, x.ErpId.ToString() }).ToHashSet();
            mutations = mutations.Select(m => m.Type == "batch.upsert" && m.Payload.TryGetProperty("id", out var id) && tags.Contains(id.GetString()!)
                ? m with { Payload = SyncDtoConverters.Serialize(m.Payload.Deserialize<BatchDto>(SyncDtoConverters.JsonOpts)! with { LegacyImported = true }) } : m).ToList();
        }
        return Ok(new SyncPullResponse(serverTime, mutations));
    }
}

