// Casa da Baba - Sync Layer
// Espelha o estado local pro backend via REST. Tolera offline.
//
// Configuração:
//  - API_BASE_URL: base da API. Padrão: mesmo host que serve o PWA.
//    Para rodar num APK empacotado apontando pra backend remoto,
//    setar window.CDB_CONFIG = { apiBaseUrl: 'https://easystock.exemplo.com' }
//    ANTES de carregar este script (via config.js ou capacitor.config).
//
// Offline-first: toda mutação vai pra uma fila persistente (IndexedDB primário,
// localStorage fallback). Fila é drenada quando a rede volta ou a cada 30s.
// O app funciona 100% sem rede — sync é oportunístico, nunca bloqueante.
// F10-C-2: queue-store.js provê IDB wrapper com migração dual-read.

(function () {
  'use strict';

  const CFG = (window.CDB_CONFIG || {});
  const API_BASE_URL = CFG.apiBaseUrl ?? '';  // vazio = mesmo host
  const API_PREFIX = '/api/mobile';
  const DEVICE_ID_KEY = 'cdb-device-id';
  const QUEUE_KEY = 'cdb-sync-queue';
  const MAX_LOTE_FLUSH = 100;
  const LAST_FULL_SYNC_KEY = 'cdb-last-sync';
  // #1474: cursor do pull separado do carimbo do flush. Antes o pull usava
  // cdb-last-sync (Date.now() do aparelho no fim de cada flush) como `since`:
  // aparelho recem-pareado fazia flush e o primeiro pull saia com since=agora,
  // entao o catalogo que ja existia no ERP nunca chegava (produto duplicado ao
  // produzir pelo catalogo local). Agora o cursor so avanca com o serverTime da
  // resposta do proprio pull. Pareamento e troca de loja gravam '0' (pull
  // completo: o catalogo do ERP precisa chegar inteiro).
  const PULL_CURSOR_KEY = 'cdb-pull-cursor';
  // W1: cursor AUSENTE = aparelho que ja estava pareado antes desta versao.
  // since=0 ali traria o historico inteiro (batches com BatchPhoto em data
  // URL, cashEntries, fechamentos), ressuscitaria pedidos purgados
  // (purgeOldData, >30 dias) e podia estourar a cota do localStorage. O
  // cursor nasce de cdb-last-sync (relogio do aparelho) menos uma margem que
  // cobre a diferenca de relogio; sem cdb-last-sync = sem historico = since=0.
  const PULL_SEED_MARGIN_MS = 10 * 60 * 1000;
  // Pull completo demora mais que o incremental; com o abort de 15 s ele
  // nunca terminava. O prazo maior não autoriza pular dados que não chegaram.
  const PULL_TIMEOUT_MS = 15000;
  const FULL_PULL_TIMEOUT_MS = 90000;
  const FULL_PULL_TIMEOUTS_KEY = 'cdb-pull-full-fails';
  function resetPullCursor() {
    try {
      localStorage.setItem(PULL_CURSOR_KEY, '0');
      localStorage.removeItem(FULL_PULL_TIMEOUTS_KEY);
    } catch (_) {}
  }
  function readPullCursor() {
    let cursor = null;
    try { cursor = localStorage.getItem(PULL_CURSOR_KEY); } catch (_) {}
    if (cursor) return cursor;
    let lastSync = 0;
    try { lastSync = parseInt(localStorage.getItem(LAST_FULL_SYNC_KEY) || '0', 10) || 0; } catch (_) {}
    const seed = lastSync > 0 ? String(Math.max(0, lastSync - PULL_SEED_MARGIN_MS)) : '0';
    try { localStorage.setItem(PULL_CURSOR_KEY, seed); } catch (_) {}
    return seed;
  }
  // B4: versao do formato de mutations enfileiradas. Independente de
  // PWA_REQUIRED_API_VERSION (que aponta pro schema do server). Quando este
  // valor bumpar, mutations enfileiradas em formato anterior devem passar
  // por mutationMigrators antes de retentativa. Server sinaliza necessidade
  // via rejected.reason = 'migrate:N' (N = versao alvo).
  const PWA_MUTATION_SCHEMA_VERSION = 1;

  // ───────────────────────────────────────────────────────────────────────
  // CONTINGÊNCIA — Trace estruturado + auto-diagnóstico
  // ───────────────────────────────────────────────────────────────────────
  // Cada momento crítico (boot, auto-pair, pull, flush, ticket-auto) registra
  // em `cdb-sync-trace` (round-buffer 200 eventos). Operador exporta via
  // Diagnóstico → "Copiar trace" e cola direto em chat/ticket. Evita ficar
  // dependendo de `fly logs` ou Render dashboard pra diagnosticar problema
  // de instalação. Cada entry: { t (ms), cat, msg, data?, ok?: bool }.
  const TRACE_KEY = 'cdb-sync-trace';
  const TRACE_MAX = 200;
  function _trace(cat, msg, data) {
    try {
      const entry = { t: Date.now(), cat: String(cat || '').slice(0, 40),
                      msg: String(msg || '').slice(0, 240) };
      if (data !== undefined && data !== null) {
        try { entry.data = JSON.parse(JSON.stringify(data)); }
        catch (_) { entry.data = String(data).slice(0, 400); }
      }
      const arr = JSON.parse(localStorage.getItem(TRACE_KEY) || '[]');
      arr.push(entry);
      if (arr.length > TRACE_MAX) arr.splice(0, arr.length - TRACE_MAX);
      localStorage.setItem(TRACE_KEY, JSON.stringify(arr));
    } catch (_) { /* localStorage cheio ou bug: ignora — trace é best-effort */ }
    try { console.log('[cdb-trace]', cat, msg, data || ''); } catch (_) {}
  }
  function getTrace() {
    try { return JSON.parse(localStorage.getItem(TRACE_KEY) || '[]'); }
    catch (_) { return []; }
  }
  function clearTrace() {
    try { localStorage.removeItem(TRACE_KEY); } catch (_) {}
  }
  function exportTraceText() {
    const arr = getTrace();
    const cfg = window.CDB_CONFIG || {};
    const pair = (function () {
      try { return JSON.parse(localStorage.getItem('cdb-pairing') || 'null'); }
      catch (_) { return null; }
    })();
    const header = [
      '=== CDB SYNC TRACE ===',
      'exportado: ' + new Date().toISOString(),
      'deviceId: ' + (localStorage.getItem(DEVICE_ID_KEY) || '(none)'),
      'apiBaseUrl: ' + (cfg.apiBaseUrl || '(mesmo host)'),
      'configLoaded: ' + (typeof window.CDB_CONFIG !== 'undefined'),
      'hasProvisioning: ' + (!!cfg.forcedProvisioningSecret),
      'hasPairingCode: ' + (!!cfg.forcedPairingCode),
      'paired: ' + (!!pair),
      'lastSync: ' + (localStorage.getItem(LAST_FULL_SYNC_KEY) || '(none)'),
      'pullCursor: ' + (localStorage.getItem(PULL_CURSOR_KEY) || '(none)'),
      'queueLen: ' + (function () { try { return JSON.parse(localStorage.getItem(QUEUE_KEY) || '[]').length; } catch (_) { return -1; } })(),
      'userAgent: ' + (navigator.userAgent || '').slice(0, 200),
      ''
    ].join('\n');
    const lines = arr.map(e => {
      const ts = new Date(e.t).toISOString();
      const dataStr = e.data ? ' ' + JSON.stringify(e.data) : '';
      return '[' + ts + '] [' + e.cat + '] ' + e.msg + dataStr;
    }).join('\n');
    return header + (lines || '(trace vazio)');
  }

  // Pré-check no boot: detecta falhas catastróficas do empacotamento
  // (config.js não carregou, secret ausente em APK que deveria ter etc) e
  // registra com sinal explícito antes de qualquer tentativa de pareamento.
  (function _preCheck() {
    _trace('boot', 'sync.js iniciando', {
      hasConfig: typeof window.CDB_CONFIG !== 'undefined',
      apiBaseUrl: CFG.apiBaseUrl || '(mesmo host)',
      hasProvisioning: !!CFG.forcedProvisioningSecret,
      hasPairingCode: !!CFG.forcedPairingCode
    });
    if (typeof window.CDB_CONFIG === 'undefined') {
      _trace('boot', 'CRITICO: window.CDB_CONFIG undefined — config.js nao carregou. APK pode estar corrompido ou index.html sem <script src="config.js">.', null);
    } else if (!CFG.apiBaseUrl) {
      _trace('boot', 'AVISO: apiBaseUrl vazio — sync vai usar mesmo host. Em APK isto significa http://localhost (nao tem backend).', null);
    }
  })();

  // D2: detecta WebView sem Service Worker. Acontece em Android WebView
  // antigo, em modo privacy/incognito de alguns browsers, ou em ambientes
  // de teste (Node VM). Modo degradado: cache offline via SW ausente, mas
  // o sync.js continua funcional (fila persiste em localStorage/IDB).
  // Heartbeat reporta degraded=true pra Diagnostico alertar operador a
  // recarregar via HTTPS / atualizar WebView.
  const _swSupported = (function () {
    try {
      return typeof navigator !== 'undefined'
        && typeof navigator.serviceWorker !== 'undefined'
        && typeof navigator.serviceWorker.getRegistration === 'function';
    } catch (_) { return false; }
  })();
  if (!_swSupported) {
    try { console.warn('[degraded] Service Worker indisponivel — cache offline ausente, sync funciona normalmente'); } catch (_) {}
  }
  // Onda 1 — pareamento de devices.
  // Apos pareamento, server retorna { apiKey, empresaId, lojaId, ... }.
  // Persistimos tudo em cdb-pairing pra usar em todo request subsequente.
  const PAIRING_KEY = 'cdb-pairing';
  const PILOT_CONTEXT_KEY = 'cdb-pilot-data-context';
  const IMPORT_REVIEW_KEY = 'cdb-import-review';
  let _importPaused = false;
  function importReview() {
    try { const raw = localStorage.getItem(IMPORT_REVIEW_KEY); if (!raw) return null; const review = JSON.parse(raw); return review && typeof review === 'object' && !Array.isArray(review) ? review : { invalid: true }; }
    catch (_) { return { invalid: true }; }
  }
  function syncHeldForImport() { return _importPaused || !!importReview(); }
  function emitSyncStateChange() {
    try { window.dispatchEvent(new CustomEvent('cdb-sync-state-change')); } catch (_) {}
  }
  async function beginBackupImport() {
    if (_importPaused) throw new Error('Outra importação está em andamento.');
    _importPaused = true;
    stopRealtime();
    try {
      if (flushPromise) await flushPromise;
      if (pullPromise) await pullPromise;
      if (!_queueStoreReady) await window.cdbSync.localReady;
      if (!_queueStoreReady) throw new Error('A fila local ainda não está disponível.');
    } catch (error) { _importPaused = false; throw error; }
  }
  function snapshotForSync(state) {
    return JSON.parse(JSON.stringify({ products: state.products.map(({count, photo, ...r}) => r), clients: state.clients,
      orders: state.orders, cashEntries: state.cashEntries, batches: state.batches.map(stripBatchPhotoBytes) }));
  }
  function finishBackupImport(queue, state) {
    // O snapshot já foi persistido: importar não é uma nova venda ou movimento de estoque.
    _queueCache = JSON.parse(JSON.stringify(queue));
    lastSnapshot = snapshotForSync(state);
    if (window.cdbQueueStore && window.cdbQueueStore.ready && !window.cdbQueueStore.degraded)
      window.cdbQueueStore.saveAll(_queueCache).catch(e => console.warn('[import] fila preservada no localStorage:', e && e.message));
    updatePendingCount();
  }
  function endBackupImport() { _importPaused = false; emitSyncStateChange(); if (!importReview()) startRealtime(); }
  async function confirmImportedDataContext() {
    const review = importReview(), pairing = loadPairing();
    if (!review) return;
    if (review.invalid || !pairing || !pairing.apiKey || !pairing.empresaId || !pairing.lojaId || _pairingInvalid)
      throw new Error('Conecte este aparelho à empresa e loja corretas antes de confirmar a importação.');
    if (review.sourceContext && (String(review.sourceContext.empresaId) !== String(pairing.empresaId) || String(review.sourceContext.lojaId) !== String(pairing.lojaId)))
      throw new Error('O backup pertence a outra empresa ou loja. Os dados continuam preservados e sem envio.');
    if (review.requiresReconciliation) throw new Error('Este backup não comprova a fila completa. A equipe precisa conferir os dados do Android de origem e concluir a migração inicial para o EasyStok. Reexportar o arquivo não confirma que o histórico chegou ao servidor. Os registros continuam preservados offline.');
    localStorage.removeItem(IMPORT_REVIEW_KEY);
    emitSyncStateChange();
    await flush();
    await pull();
    startRealtime();
  }

  const IMPORT_SOURCE_KEY = 'cdb-import-source';
  const IMPORT_RECEIPT_KEY = 'cdb-last-legacy-import';
  const IMPORT_TIMEOUT_MS = 300000; // #2813: 5 min. O servidor leva ~4 s com a máquina quieta e passou de 60 s sob carga pesada; abortar antes desfaz a transação no servidor
  function importedLegacySource() {
    try { const raw = localStorage.getItem(IMPORT_SOURCE_KEY); return raw ? JSON.parse(raw) : null; }
    catch (_) { return null; }
  }
  function getLastLegacyMigration() {
    try { return JSON.parse(localStorage.getItem(IMPORT_RECEIPT_KEY) || 'null'); } catch (_) { return null; }
  }
  function getLegacyHistoryRules() {
    const result = { batchIds: [], orderStates: Object.create(null) }, batches = new Set();
    const merge = rules => {
      if (!rules || !Array.isArray(rules.batchIds) || !rules.orderStates || typeof rules.orderStates !== 'object') return;
      rules.batchIds.forEach(id => { if (typeof id === 'string') batches.add(id); });
      Object.entries(rules.orderStates).forEach(([id, status]) => {
        if (['pronto', 'entregue', 'cancelado'].includes(status) && !['entregue', 'cancelado'].includes(result.orderStates[id])) result.orderStates[id] = status;
      });
    };
    const receipt = getLastLegacyMigration(), source = importedLegacySource(), review = importReview();
    merge(receipt && receipt.historyRules); merge(source && source.historyRules);
    if (review && review.requiresReconciliation && source) {
      try {
        const state = JSON.parse(source.snapshotJson);
        merge({ batchIds: (state.batches || []).map(row => row.id), orderStates: Object.fromEntries((state.orders || []).map(row => [row.id, row.status])) });
      } catch (_) {}
    }
    result.batchIds = Array.from(batches);
    return result;
  }
  // #2813: o aviso depende de QUAIS anexos o backup guardou. 'cdb-sync-*' são as recusadas e os conflitos do envio antigo; as demais chaves são compras e auditoria.
  function legacyArchiveWarning(source) {
    const keys = source && Array.isArray(source.archivedStorageKeys) ? source.archivedStorageKeys : [];
    const isSyncKey = key => /^cdb-sync-/.test(String(key));
    const sentences = [];
    if (keys.some(key => !isSyncKey(key))) sentences.push('Compras e auditoria antigas preservadas como anexos no backup; não alteram as listas atuais do app nem do EasyStok.');
    if (keys.some(isSyncKey)) sentences.push('As alterações recusadas e os conflitos do envio antigo ficam guardados como anexo no arquivo do backup; não entram no EasyStok.');
    return sentences.length ? [sentences.join(' ')] : [];
  }
  function getImportedMigrationState() {
    const review = importReview(), source = importedLegacySource(), pairing = loadPairing();
    const state = { available: false, reason: '', counts: source && source.counts || {}, prepared: !!(source && source.preparedRequest),
      importId: source && source.importId || null, sourceNeverSyncedConfirmationRequired: true, archiveOnlyCollections: [], warnings: [] };
    if (state.counts.cashClosings > 0) {
      state.archiveOnlyCollections = ['cashClosings'];
      state.warnings = ['Fechamentos antigos serão preservados no backup; não reabrem nem recalculam caixa do EasyStok.'];
    }
    state.warnings.push(...legacyArchiveWarning(source));
    if (!review || !review.requiresReconciliation || review.invalid) state.reason = 'Não há histórico local aguardando primeira migração.';
    else if (!source || !source.importId || typeof source.snapshotJson !== 'string' || !Array.isArray(source.originMutationIds)) state.reason = 'Importe novamente o arquivo original para capturar o histórico antes de migrar.';
    else if (!pairing || !pairing.apiKey || !pairing.empresaId || !pairing.lojaId || _pairingInvalid) state.reason = 'Conecte este aparelho à empresa e loja corretas antes de migrar.';
    else if (review.sourceContext && (String(review.sourceContext.empresaId) !== String(pairing.empresaId) || String(review.sourceContext.lojaId) !== String(pairing.lojaId))) state.reason = 'O arquivo e a conexão pertencem a empresas ou lojas diferentes.';
    else if (source.preparedRequest && (String(source.preparedRequest.expectedEmpresaId) !== String(pairing.empresaId) || String(source.preparedRequest.expectedLojaId) !== String(pairing.lojaId))) state.reason = 'Retome a migração na mesma empresa e loja em que ela foi preparada.';
    else if (!navigator.onLine) state.reason = 'Conecte à internet para enviar e conferir a primeira migração.';
    else if (_importPaused) state.reason = 'Aguarde a operação de importação em andamento.';
    else state.available = true;
    return state;
  }
  async function migrateImportedLegacyData(options) {
    if (!options || options.sourceNeverSynced !== true) throw new Error('Confirme que este histórico do Android nunca foi enviado ao EasyStok.');
    const initial = getImportedMigrationState();
    if (!initial.available) throw new Error(initial.reason);
    const pairing = loadPairing();
    if (String(options.expectedEmpresaId) !== String(pairing.empresaId) || String(options.expectedLojaId) !== String(pairing.lojaId)) throw new Error('A empresa ou loja mudou. Confira novamente o destino da migração.');
    await beginBackupImport();
    let receipt;
    try {
      const source = importedLegacySource();
      const digest = async text => Array.from(new Uint8Array(await window.crypto.subtle.digest('SHA-256', new TextEncoder().encode(text))), byte => byte.toString(16).padStart(2, '0')).join('');
      if (!source || await digest(source.snapshotJson) !== source.snapshotSha256) throw new Error('A captura do histórico foi alterada. Preserve o arquivo e peça revisão à equipe.');
      const request = source.preparedRequest || { importId: source.importId, snapshotJson: source.snapshotJson, snapshotSha256: source.snapshotSha256,
        originMutationIds: source.originMutationIds, sourceNeverSynced: true, expectedEmpresaId: pairing.empresaId, expectedLojaId: pairing.lojaId,
        operatorName: window.cdbApp && window.cdbApp.getOperator ? window.cdbApp.getOperator() : localStorage.getItem('cdb-operator-name') || null };
      const sameId = (a, b) => typeof a === 'string' && typeof b === 'string' && a.toLowerCase() === b.toLowerCase();
      if (!sameId(request.importId, source.importId) || request.snapshotJson !== source.snapshotJson || request.snapshotSha256 !== source.snapshotSha256
        || request.sourceNeverSynced !== true || JSON.stringify(request.originMutationIds) !== JSON.stringify(source.originMutationIds)
        || !sameId(String(request.expectedEmpresaId), String(pairing.empresaId)) || !sameId(String(request.expectedLojaId), String(pairing.lojaId))) throw new Error('A solicitação preparada não corresponde mais à captura ou ao destino. Nada novo foi enviado.');
      source.preparedRequest = request;
      const review = importReview();
      review.undoBlocked = true; review.migrationStartedAt = review.migrationStartedAt || Date.now();
      // Persistir antes da rede permite repetir exatamente a solicitação após timeout/reabertura.
      window.writeBackupImportEntries([[IMPORT_SOURCE_KEY, JSON.stringify(source)], [IMPORT_REVIEW_KEY, JSON.stringify(review)]]);
      emitSyncStateChange();
      const stillSameDestination = () => { const current = loadPairing(); return current && sameId(String(current.empresaId), String(request.expectedEmpresaId)) && sameId(String(current.lojaId), String(request.expectedLojaId)); };
      if (!stillSameDestination()) throw new Error('A conexão mudou durante a preparação. Retome na mesma empresa e loja.');
      const send = async (url, init) => {
        const ctrl = new AbortController(), timer = setTimeout(() => ctrl.abort(), IMPORT_TIMEOUT_MS);
        try {
          const response = await fetch(url, Object.assign({}, init, { signal: ctrl.signal }));
          let data = null; try { data = await response.json(); } catch (_) {}
          return { response, data };
        } catch (_) { throw new Error('Não foi possível confirmar a comunicação com o EasyStok. Retome a mesma migração; os dados locais continuam preservados.'); }
        finally { clearTimeout(timer); }
      };
      const { response, data } = await send(API_BASE_URL + API_PREFIX + '/legacy-import', { method: 'POST', headers: baseHeaders({ 'Content-Type': 'application/json' }), body: JSON.stringify(request) });
      if (!response.ok) {
        if (response.status === 401 || response.status === 403) _pairingInvalid = true;
        const error = new Error(data && (data.message || data.detail || data.title || data.error) || 'O EasyStok não confirmou a migração (HTTP ' + response.status + '). O histórico continua preservado.');
        if (data && data.code) error.code = data.code;
        throw error;
      }
      const requested = new Set(request.originMutationIds);
      const covered = data && Array.isArray(data.coveredMutationIds) && data.coveredMutationIds.every(id => typeof id === 'string') ? new Set(data.coveredMutationIds) : null;
      if (!data || !sameId(data.importId, request.importId) || !sameId(data.snapshotSha256, request.snapshotSha256)
        || !sameId(String(data.empresaId), String(request.expectedEmpresaId)) || !sameId(String(data.lojaId), String(request.expectedLojaId))
        || !covered || covered.size !== requested.size || Array.from(covered).some(id => !requested.has(id))) throw new Error('O recibo da migração não corresponde ao envio. O histórico continua em revisão; retome a mesma migração com a equipe.');
      const { response: readbackResponse, data: readback } = await send(API_BASE_URL + API_PREFIX + '/legacy-import/' + encodeURIComponent(request.importId) + '/snapshot', { headers: baseHeaders() });
      if (!readbackResponse.ok || !readback || !sameId(readback.importId, request.importId) || !sameId(readback.snapshotSha256, request.snapshotSha256) || readback.snapshotJson !== request.snapshotJson) throw new Error('O EasyStok recebeu o envio, mas a cópia do histórico ainda não pôde ser conferida. Retome esta mesma migração; os dados locais continuam preservados.');
      if (!stillSameDestination()) throw new Error('O envio foi conferido, mas a conexão mudou. Retome a mesma empresa e loja antes de liberar a fila.');
      // Recarregar a fila conserva operações criadas no APK durante a chamada.
      const remaining = loadQueue().filter(m => !covered.has(m.id));
      receipt = { importId: data.importId, snapshotSha256: data.snapshotSha256, empresaId: data.empresaId, lojaId: data.lojaId,
        counts: data.counts, coveredMutationIds: data.coveredMutationIds, replayed: !!data.replayed,
        archiveOnlyCollections: data.archiveOnlyCollections || [], warnings: (data.warnings || []).concat(legacyArchiveWarning(source)), archivedStorageKeys: source.archivedStorageKeys || [], historyRules: getLegacyHistoryRules(), acknowledgedAt: Date.now() };
      window.writeBackupImportEntries([[QUEUE_KEY, JSON.stringify(remaining)], [IMPORT_RECEIPT_KEY, JSON.stringify(receipt)], [IMPORT_REVIEW_KEY, null], [IMPORT_SOURCE_KEY, null]]);
      finishBackupImport(remaining, window.cdbApp.getState());
    } finally { endBackupImport(); }
    await flush(); await pull(); startRealtime();
    return receipt;
  }

  function pilotDataContext() {
    if (!window.CDB_CONFIG?.isPilot) return null;
    const pairing = loadPairing();
    if (pairing?.empresaId && pairing?.lojaId) return pairing;
    try {
      const stored = localStorage.getItem(PILOT_CONTEXT_KEY);
      if (stored !== null) {
        const context = JSON.parse(stored);
        return context?.empresaId && context?.lojaId ? context : { invalid: true };
      }
      return localStorage.getItem(PAIRING_KEY) === null ? null : { invalid: true };
    } catch (_) { return { invalid: true }; }
  }

  function guardPilotContextChange() {
    if (!pilotDataContext()) return;
    const hasData = loadQueue().length > 0 || ['cdb-products', 'cdb-clients', 'cdb-orders', 'cdb-batches', 'cdb-cash', 'cdb-cash-closings', 'cdb-shopping', 'cdb-audit-log']
      .some(key => {
        try { const data = JSON.parse(localStorage.getItem(key) || '[]'); return !Array.isArray(data) || data.length > 0; }
        catch (_) { return true; }
      });
    if (hasData) throw new Error('Este aparelho já tem dados vinculados. A equipe precisa revisar a conexão antes de parear novamente ou trocar de loja. Seus dados foram mantidos; não desinstale o app.');
  }

  // A autenticação não autoriza escolher outra origem para uma fila já existente.
  // Na retomada da mesma origem só a credencial muda, nunca os dados ou os IDs.
  function applySessionPairing(data, options) {
    const reject = (code, message) => { throw Object.assign(new Error(message), { code }); };
    const sameContextId = (first, second) => String(first).toLowerCase() === String(second).toLowerCase();
    if (!data || typeof data.apiKey !== 'string' || !data.apiKey || typeof data.empresaId !== 'string' || !data.empresaId
      || typeof data.lojaId !== 'string' || !data.lojaId || data.deviceId !== deviceId)
      reject('SESSION_PAIRING_INVALID', 'A conexão da conta não corresponde a este aparelho. Seus dados foram mantidos.');
    const origin = pilotDataContext();
    if (origin && (origin.invalid || !sameContextId(origin.empresaId, data.empresaId) || !sameContextId(origin.lojaId, data.lojaId)))
      reject('LOCAL_CONTEXT_MISMATCH', 'Os dados deste aparelho pertencem a outra empresa ou loja. Nenhum dado foi enviado.');
    const hasData = loadQueue().length > 0 || ['cdb-products', 'cdb-clients', 'cdb-orders', 'cdb-batches', 'cdb-cash', 'cdb-cash-closings', 'cdb-shopping', 'cdb-audit-log']
      .some(key => { try { const rows = JSON.parse(localStorage.getItem(key) || '[]'); return !Array.isArray(rows) || rows.length > 0; } catch (_) { return true; } });
    if (!origin && hasData && options?.confirmLocalContext !== true)
      reject('LOCAL_CONTEXT_REQUIRED', 'Confira a empresa e a loja dos dados já existentes antes de sincronizar.');
    savePairing({ apiKey: data.apiKey, empresaId: data.empresaId, lojaId: data.lojaId, deviceId,
      label: data.label || null, defaultOperatorName: data.defaultOperatorName || null, pairedAt: data.pairedAt || null,
      empresaNome: data.empresaNome || null, lojaNome: data.lojaNome || null });
    if (!origin) resetPullCursor();
    applyEmpresaNomeDoPareamento(data.empresaNome);
    _pairingInvalid = false;
    emitSyncStateChange();
    return { paired: true };
  }

  // ---- Device ID (primeiro boot gera um UUID, persiste) ----
  function getDeviceId() {
    let id = localStorage.getItem(DEVICE_ID_KEY);
    if (!id) {
      id = 'dev-' + Math.random().toString(36).substr(2, 9) + '-' + Date.now().toString(36);
      localStorage.setItem(DEVICE_ID_KEY, id);
    }
    return id;
  }
  const deviceId = getDeviceId();

  // Helpers de pareamento
  function loadPairing() {
    try { return JSON.parse(localStorage.getItem(PAIRING_KEY) || 'null'); } catch (e) { return null; }
  }
  function savePairing(p) {
    const review = importReview();
    if (review && (review.invalid || (review.sourceContext && (String(review.sourceContext.empresaId) !== String(p.empresaId) || String(review.sourceContext.lojaId) !== String(p.lojaId)))))
      throw new Error('O pareamento não corresponde à empresa e loja do backup. Nenhum dado foi enviado.');
    if (window.CDB_CONFIG?.isPilot) {
      try {
        if (p?.empresaId && p?.lojaId) {
          localStorage.setItem(PILOT_CONTEXT_KEY, JSON.stringify({ empresaId: p.empresaId, lojaId: p.lojaId }));
        }
        localStorage.setItem(PAIRING_KEY, JSON.stringify(p));
        emitSyncStateChange();
      } catch (_) {
        _pairingInvalid = true;
        throw new Error('A conexão não pôde ser salva no aparelho. Seus dados foram mantidos. Procure a equipe para recuperar o vínculo; não desinstale o app.');
      }
      return;
    }
    try { localStorage.setItem(PAIRING_KEY, JSON.stringify(p)); } catch (e) {}
  }
  function clearPairing() {
    // O piloto conserva o contexto mesmo após desconectar, sem apagar dados ou fila.
    const context = pilotDataContext();
    if (context) localStorage.setItem(PILOT_CONTEXT_KEY, JSON.stringify({ empresaId: context.empresaId, lojaId: context.lojaId }));
    // INVARIANTE: clearPairing remove APENAS PAIRING_KEY (cdb-pairing).
    // NAO toca em cdb-sync-queue (fila offline), cdb-device-id (identidade
    // do device), cdb-products / cdb-orders / cdb-batches / cdb-cash etc
    // (dados de negocio), cdb-last-* (timestamps), cdb-pwa-installed-version
    // (versao OTA), nem qualquer outra chave cdb-*.
    //
    // Re-pareamento mantem fila intacta: mutations enfileiradas durante o
    // periodo offline sobem assim que pairWithCode salvar nova apiKey e
    // disparar flush automatico. Apagar a fila aqui = perder vendas.
    // Mudancas neste invariante DEVEM atualizar tests/pairing.test.js
    // ("clearPairing preserva fila").
    try { localStorage.removeItem(PAIRING_KEY); } catch (e) {}
    // Reseta flag de invalido — sem pairing, comportamento volta ao
    // legado (request anonimo). App segue offline-first.
    _pairingInvalid = false;
    emitSyncStateChange();
  }
  // #1474: troca o "Minha empresa" do topo pelo nome que o pareamento devolveu.
  // Nao sobrescreve nome que o operador ja personalizou em Ajustes.
  const DEFAULT_EMPRESA_NAME = 'Minha empresa';
  function applyEmpresaNomeDoPareamento(nome) {
    const n = String(nome || '').trim();
    if (!n) return false;
    try {
      const atual = (localStorage.getItem('cdb-empresa-name') || '').trim();
      if (atual && atual !== DEFAULT_EMPRESA_NAME) return false;
      localStorage.setItem('cdb-empresa-name', n);
    } catch (_) { return false; }
    try { if (typeof window.renderBrandName === 'function') window.renderBrandName(); } catch (_) {}
    return true;
  }
  function getApiKey() {
    if (window.CDB_CONFIG?.requiresGoogleSession && window.cdbAuth?.canSync?.() !== true) return null;
    const p = loadPairing();
    return (p && p.apiKey) || null;
  }

  function baseHeaders(extra) {
    const h = Object.assign({ 'X-Device-Id': deviceId }, extra || {});
    const apiKey = getApiKey();
    if (apiKey) h['X-Mobile-Api-Key'] = apiKey;
    return h;
  }

  // ---- B3: ServerTimeOffset + monotonic ts ----
  // PROBLEMA: enqueue carimba mutations com Date.now() local. Se o operador
  // adulterar o relogio do device (ou bateria descarrega e o RTC reseta),
  // mutations carimbadas pra TRAS podem perder em conflict-resolution
  // last-write-wins. Drama silencioso: edicao recente foi "reescrita" por
  // mutation com ts no passado.
  //
  // MITIGACAO: a cada response 2xx do servidor, capturamos o header Date e
  // calculamos offset (serverTs - localTs). Usamos esse offset em todas as
  // futuras chamadas a nowSafe(). Adicionalmente, garantimos monotonia:
  // nowSafe() nunca retorna valor < _lastSeenServerTs + 1, mesmo se o relogio
  // voltou. Isto blinda contra adulteracao e clock drift.
  //
  // Persistencia: offset e last-seen-server-ts ficam em localStorage pra
  // sobreviver reload (sem isso, primeira mutation pos-boot seria carimbada
  // com Date.now() puro ate o primeiro fetch responder).
  const SERVER_OFFSET_KEY = 'cdb-server-time-offset-ms';
  const LAST_SEEN_SERVER_TS_KEY = 'cdb-last-seen-server-ts';
  let _serverTimeOffsetMs = (function () {
    try { return parseInt(localStorage.getItem(SERVER_OFFSET_KEY) || '0', 10) || 0; } catch (_) { return 0; }
  })();
  let _lastSeenServerTs = (function () {
    try { return parseInt(localStorage.getItem(LAST_SEEN_SERVER_TS_KEY) || '0', 10) || 0; } catch (_) { return 0; }
  })();

  function updateServerTimeFromResponse(resp) {
    try {
      if (!resp || !resp.headers || typeof resp.headers.get !== 'function') return;
      const dateHeader = resp.headers.get('Date');
      if (!dateHeader) return;
      const serverTs = Date.parse(dateHeader);
      if (!isFinite(serverTs)) return;
      _serverTimeOffsetMs = serverTs - Date.now();
      if (serverTs > _lastSeenServerTs) _lastSeenServerTs = serverTs;
      try {
        localStorage.setItem(SERVER_OFFSET_KEY, String(_serverTimeOffsetMs));
        localStorage.setItem(LAST_SEEN_SERVER_TS_KEY, String(_lastSeenServerTs));
      } catch (_) {}
    } catch (_) {}
  }

  function nowSafe() {
    const candidate = Date.now() + _serverTimeOffsetMs;
    // Monotonia: relogio voltou ou nao temos ack do server ainda? Garante
    // que ts cresce sempre. +1 evita empate exato com ultima leitura.
    if (candidate <= _lastSeenServerTs) {
      _lastSeenServerTs = _lastSeenServerTs + 1;
      return _lastSeenServerTs;
    }
    _lastSeenServerTs = candidate;
    return candidate;
  }

  // ---- Fila persistente ----
  // F10-C-2: bridge sincrona pra cdbQueueStore (IDB async).
  // _queueCache mantém cópia em memória pra chamadas sync (loadQueue/saveQueue)
  // — IDB é atualizado em background. Boot chama _initQueueStore() pra
  // popular o cache. Fallback: localStorage direto se IDB indisponível.
  let _queueCache = null; // null = não inicializado; [] = vazio
  let _queueStoreReady = false;

  async function _initQueueStore() {
    // #1509: le a copia sincrona ANTES do init (que apaga o localStorage 7 dias apos a migracao).
    const filaLS = _loadQueueLS();
    try {
      if (typeof window.cdbQueueStore !== 'undefined') {
        const result = await window.cdbQueueStore.init();
        _queueStoreReady = true;
        _queueCache = await window.cdbQueueStore.loadAll();
        _unirFilaDoLocalStorage(filaLS);
        _trace('boot', 'queue-store inicializado', { storage: result.storage, items: _queueCache.length, degraded: result.degraded });
        return result;
      }
    } catch (e) {
      _trace('boot', 'queue-store init falhou, usando localStorage', { error: e && e.message });
    }
    // Fallback: carregar de localStorage
    _queueCache = _loadQueueLS();
    _unirFilaDoLocalStorage(filaLS);
    _queueStoreReady = true;
    return { storage: 'localStorage', degraded: true };
  }

  // #1509: o IDB e gravado em segundo plano e o localStorage na hora. Venda feita logo antes
  // de o app fechar podia estar so no localStorage, e o primeiro save depois do boot o
  // sobrescrevia com a fila do IDB. Une as duas por id (reenvio de aceita e inofensivo: o
  // servidor deduplica por MutationId) e ordena por ts, ja que o IDB devolve por id.
  function _unirFilaDoLocalStorage(filaLS) {
    const fila = Array.isArray(_queueCache) ? _queueCache : [];
    const ids = new Set(fila.map(m => m && m.id));
    const faltando = (Array.isArray(filaLS) ? filaLS : []).filter(m => m && m.id && !ids.has(m.id));
    const unida = fila.concat(faltando).sort((a, b) => ((a && a.ts) || 0) - ((b && b.ts) || 0));
    if (faltando.length > 0) {
      _trace('boot', 'fila: recuperadas do localStorage', { items: faltando.length });
      saveQueue(unida);
    } else {
      _queueCache = unida;
    }
  }

  function _loadQueueLS() {
    try { return JSON.parse(localStorage.getItem(QUEUE_KEY) || '[]'); } catch (e) { return []; }
  }

  function loadQueue() {
    if (_queueCache !== null) return _queueCache;
    return _loadQueueLS();
  }

  function saveQueue(q) {
    _queueCache = q;
    // Persist to IDB (async, fire-and-forget) + localStorage (sync fallback)
    try {
      localStorage.setItem(QUEUE_KEY, JSON.stringify(q));
    } catch (e) {
      if (e && (e.name === 'QuotaExceededError' || e.code === 22)) {
        console.error('[sync] localStorage quota excedido — fila nao salva, conecte e sincronize!');
        try {
          if (window.cdbApp && typeof window.cdbApp.showToast === 'function') {
            window.cdbApp.showToast('Memória local cheia. Conecte à internet para sincronizar.', 'error');
          }
          if (navigator.onLine) setTimeout(flush, 500);
        } catch (_) {}
      }
    }
    // Async persist to IDB
    if (_queueStoreReady && typeof window.cdbQueueStore !== 'undefined' && !window.cdbQueueStore.degraded) {
      window.cdbQueueStore.saveAll(q).catch(function (e) {
        console.warn('[sync] IDB saveAll falhou:', e && e.message);
      });
    }
  }

  // Snapshot do estado anterior pra calcular delta
  let lastSnapshot = null;
  // #1520 (ADR-0060): saldo dos produtos gravado quando o sync.js carrega. E a base do
  // primeiro "stock.delta" enquanto o lastSnapshot ainda nao existe (primeiros 500 ms).
  let _produtosNoBoot = [];
  try { _produtosNoBoot = JSON.parse(localStorage.getItem('cdb-products') || '[]') || []; } catch (_) { _produtosNoBoot = []; }

  // ---- A6: strip de bytes pesados antes de enqueue ----
  // Batches carregam fotos do lote (batchPhoto) e fotos por item (items[].photo).
  // Quando o operador tira foto pela camera do device, o data-URL base64 fica
  // de 1MB a 5MB por foto. Uma producao com 8 fotos = 30MB facil, e a fila
  // cdb-sync-queue mora em localStorage (cap 5MB total). Resultado: quota
  // estoura, saveQueue cai no catch, mutations perdidas em silencio.
  //
  // Estrategia: strip os bytes ANTES de enfileirar, mantendo apenas um hash
  // (FNV-1a + tamanho) como referencia. O estado local (cdb-batches) preserva
  // as fotos completas — operador segue vendo as imagens no app. So a copia
  // que vai pra fila e' enxuta. Quando o photo-store IDB (A7) + endpoint
  // POST /batches/{id}/photos (A8) entrarem, o upload separado usa o hash
  // pra endereçar a foto no IDB local e mandar binario.
  //
  // TODO A7+A8: implementar photo-store.js IDB + endpoint upload. Enquanto
  // isso, fotos NAO sincronizam entre devices — apenas no device que tirou.
  // Aceitavel temporariamente: melhor que perder a fila inteira por quota.
  function simpleHash(s) {
    // FNV-1a 32-bit. Barato e suficiente pra identificar a foto.
    // Nao e cripto, e nao precisa ser.
    let h = 0x811c9dc5;
    for (let i = 0; i < s.length; i++) {
      h ^= s.charCodeAt(i);
      h = (h * 0x01000193) >>> 0;
    }
    return 'fnv1a:' + h.toString(16) + ':' + s.length;
  }

  function isHeavyDataUrl(v) {
    // Trata como pesado qualquer data-URL acima de 4KB (cobre fotos reais
    // e ignora pequenos icones SVG / placeholders inline).
    return typeof v === 'string' && v.length > 4096 && v.indexOf('data:') === 0;
  }

  function stripBatchPhotoBytes(batch) {
    if (!batch || typeof batch !== 'object') return batch;
    // Deep clone pra nao mutar o estado local — operador segue vendo as fotos.
    const clone = JSON.parse(JSON.stringify(batch));
    if (isHeavyDataUrl(clone.batchPhoto)) {
      const hash = simpleHash(clone.batchPhoto);
      clone.batchPhotoHash = hash;
      // F10-C-7: persiste foto no photo-store IDB antes de descartar bytes.
      _persistPhotoAsync(hash, clone.batchPhoto, batch.id || '', 'batchPhoto');
      delete clone.batchPhoto;
    }
    if (Array.isArray(clone.items)) {
      clone.items = clone.items.map((item, idx) => {
        if (item && isHeavyDataUrl(item.photo)) {
          const out = Object.assign({}, item);
          const hash = simpleHash(item.photo);
          out.photoHash = hash;
          // F10-C-7: persiste foto do item no photo-store IDB.
          _persistPhotoAsync(hash, item.photo, batch.id || '', 'item:' + idx);
          delete out.photo;
          return out;
        }
        return item;
      });
    }
    return clone;
  }

  // F10-C-7: fire-and-forget persist de foto no IDB photo-store.
  // Falha silenciosa — se IDB indisponivel, foto se perde (mesmo
  // comportamento de antes do F10-C-7, mas agora com tentativa de salvar).
  function _persistPhotoAsync(hash, dataUrl, batchId, field) {
    try {
      if (window.cdbPhotoStore && window.cdbPhotoStore.ready) {
        window.cdbPhotoStore.save(hash, dataUrl, batchId, field).catch(function (e) {
          console.warn('[sync] photo-store save failed:', hash, e && e.message);
        });
      }
    } catch (e) {}
  }

  // ---- Calcula diff entre estados e gera mutations ----
  function computeMutations(prev, curr) {
    const muts = [];

    function diffCollection(coll, prevColl, typeName, getUpdatedAt) {
      const prevById = new Map((prevColl || []).map(x => [x.id, x]));
      coll.forEach(item => {
        const p = prevById.get(item.id);
        if (!p) {
          muts.push({ type: typeName + '.upsert', payload: item });
        } else if (getUpdatedAt) {
          const a = getUpdatedAt(p);
          const b = getUpdatedAt(item);
          if (a !== b || JSON.stringify(p) !== JSON.stringify(item)) {
            muts.push({ type: typeName + '.upsert', payload: item });
          }
        } else if (JSON.stringify(p) !== JSON.stringify(item)) {
          muts.push({ type: typeName + '.upsert', payload: item });
        }
      });
    }

    const produtos = curr.products.map(({count, photo, ...r}) => r);
    diffCollection(produtos, prev && prev.products, 'product');
    // #1520 (ADR-0060): o saldo do cadastro vai so de informacao (stockByDelta). Quem conta
    // no servidor e o movimento abaixo, uma vez por MutationId e em qualquer ordem.
    muts.forEach(m => { m.payload = Object.assign({}, m.payload, { stockByDelta: true }); });
    const saldoAntes = new Map(((prev && prev.products) || _produtosNoBoot).map(x => [x.id, Number(x.stock) || 0]));
    produtos.forEach(p => {
      const qty = (Number(p.stock) || 0) - (saldoAntes.get(p.id) || 0);
      // id proprio: a fila deduplica por (type, payload.id) e nao pode fundir dois movimentos.
      if (qty !== 0) muts.push({ type: 'stock.delta', payload: { id: 'sd_' + generateMutationUuid(), productId: p.id, qty } });
    });
    diffCollection(curr.clients, prev && prev.clients, 'client', c => c.lastOrder);
    diffCollection(curr.orders, prev && prev.orders, 'order', o => o.updatedAt);
    diffCollection(curr.cashEntries, prev && prev.cashEntries, 'cashEntry');
    // A6: batches stripadas de bytes pesados (fotos base64) antes do diff.
    // O prev snapshot ja foi guardado stripado em cdbOnPersist, entao a
    // comparacao bate. Diff sem strip causava enfileiramento de payloads
    // multi-MB que estouravam localStorage.
    diffCollection(curr.batches.map(stripBatchPhotoBytes), prev && prev.batches, 'batch');

    return muts;
  }

  // ---- F10-C-1: gerador de UUID v4 estavel pra mutation IDs ----
  // crypto.randomUUID e' garantido em Chrome 92+/Safari 15.4+/Firefox 95+.
  // Capacitor 6 minimum Chrome 100. Fallback formata bytes de
  // crypto.getRandomValues pra v4 — mesma fonte de entropia,
  // criptograficamente seguro, zero colisao em volumes realistas
  // (122 bits aleatorios).
  function generateMutationUuid() {
    try {
      if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
        return crypto.randomUUID();
      }
    } catch (_) {}
    // Fallback v4: 16 bytes random, set version 4 + variant 10xx
    try {
      const buf = new Uint8Array(16);
      crypto.getRandomValues(buf);
      buf[6] = (buf[6] & 0x0f) | 0x40; // version 4
      buf[8] = (buf[8] & 0x3f) | 0x80; // variant 10
      const hex = Array.from(buf, b => b.toString(16).padStart(2, '0')).join('');
      return hex.substring(0,8) + '-' + hex.substring(8,12) + '-' +
             hex.substring(12,16) + '-' + hex.substring(16,20) + '-' +
             hex.substring(20);
    } catch (_) {
      // Ultimo fallback (caso crypto.getRandomValues nao exista): timestamp
      // + Math.random. Inferior, mas operacao continua funcionando.
      return 'fb-' + Date.now() + '-' +
             Math.random().toString(36).substr(2, 8) +
             Math.random().toString(36).substr(2, 8);
    }
  }

  // ---- Enfileira mutations ----
  function enqueue(mutations) {
    if (!mutations.length) return;
    // F10-C-5: bloqueia enqueues nao-criticas durante OTA.
    if (_mutationsBlocked) {
      // #1520: o cadastro que acompanha um movimento de estoque passa junto; sem ele o
      // movimento de produto que o servidor ainda nao conhece seria recusado.
      const comMovimento = new Set(mutations.filter(function (m) { return m.type === 'stock.delta'; })
        .map(function (m) { return m.payload.productId; }));
      mutations = mutations.filter(function (m) {
        return CRITICAL_MUTATION_TYPES[m.type] === true
          || (m.type === 'product.upsert' && comMovimento.has(m.payload.id));
      });
      if (!mutations.length) return;
    }
    let queue = loadQueue();
    mutations.forEach(m => {
      // Dedup local: se ja tem mutation pendente pro mesmo (type, payload.id),
      // descarta as antigas — servidor faz upsert idempotente last-write-wins
      // entao mandar 5 versoes seguidas do mesmo pedido (aguardando -> preparando
      // -> pronto) gasta payload/bateria sem ganho. Mutations sem payload.id
      // (caso degenerado) passam direto, mantendo comportamento anterior.
      if (m.payload && m.payload.id) {
        // #1520: cadastro que vai por movimento (stockByDelta) nao tira da fila o saldo
        // absoluto pendente ("Sincronizar tudo" ou versao antiga): ele ainda define o saldo.
        const guardaAbsoluto = m.type === 'product.upsert' && m.payload.stockByDelta === true;
        queue = queue.filter(q =>
          !(q.type === m.type && q.payload && q.payload.id === m.payload.id
            && !(guardaAbsoluto && q.payload.stockByDelta !== true)));
      }
      queue.push({
        // F10-C-1: UUID v4 via crypto.randomUUID (Chrome 92+, garantido no
        // Capacitor 6 com Chrome 100+). Fallback usa crypto.getRandomValues
        // formatado pra v4 — mesma fonte de entropia, sem Math.random fraco.
        // Prefixo 'mut_' facilita filtro em logs e diferencia de UUIDs do server.
        id: 'mut_' + generateMutationUuid(),
        deviceId,
        type: m.type,
        payload: m.payload,
        // B3: nowSafe() = Date.now() + serverTimeOffset, com garantia
        // monotonica vs _lastSeenServerTs. Protege contra adulteracao de
        // relogio do device — last-write-wins fica honesto.
        ts: nowSafe(),
        // B4: schemaVersion em cada item permite que o servidor sinalize
        // "migra pra vN antes de aplicar" via rejected:migrate:N. Sem isto,
        // bump do MobileSchemaVersion no server tornava mutations enfileiradas
        // em formato antigo lixo silencioso (server rejeita com generic 4xx).
        schemaVersion: PWA_MUTATION_SCHEMA_VERSION
      });
    });
    saveQueue(queue);
    updatePendingCount();
  }

  function updatePendingCount() {
    const q = loadQueue();
    if (window.cdbApp) window.cdbApp.setPendingSync(q.length);
    emitSyncStateChange();
  }

  // ---- #1520 (ADR-0060): exclusao de lancamento de caixa ----
  // E mutation explicita ("cashEntry.delete"), nascida da acao do operador. Nunca por
  // ausencia: purgeOldData e clearTestData tiram lancamentos do aparelho e isso nao pode
  // virar exclusao no servidor. A pendencia fica gravada enquanto o "Desfazer" esta na tela;
  // se o app fechar nesse intervalo, o boot confirma (o "Desfazer" ja nao existe).
  const CASH_EXCLUSOES_KEY = 'cdb-cash-exclusoes-pendentes';
  function _exclusoesPendentes() {
    try { return JSON.parse(localStorage.getItem(CASH_EXCLUSOES_KEY) || '{}') || {}; } catch (_) { return {}; }
  }
  function _salvarExclusoesPendentes(p) {
    try { localStorage.setItem(CASH_EXCLUSOES_KEY, JSON.stringify(p)); } catch (_) {}
  }
  function agendarExclusaoLancamento(entry) {
    if (!entry || !entry.id) return;
    const p = _exclusoesPendentes();
    p[entry.id] = entry;
    _salvarExclusoesPendentes(p);
  }
  function cancelarExclusaoLancamento(id) {
    const p = _exclusoesPendentes();
    if (!(id in p)) return;
    delete p[id];
    _salvarExclusoesPendentes(p);
  }
  function confirmarExclusaoLancamento(id) {
    const p = _exclusoesPendentes();
    if (!p[id]) return;
    // Vai o lancamento inteiro: um servidor antigo trata como upsert e nao quebra o lote.
    enqueue([{ type: 'cashEntry.delete', payload: p[id] }]);
    delete p[id];
    _salvarExclusoesPendentes(p);
    flush();
  }
  function confirmarExclusoesPendentes() {
    Object.keys(_exclusoesPendentes()).forEach(confirmarExclusaoLancamento);
  }

  // ---- B4: schema migration de mutations ----
  // Registry de transformers: { targetVersion: (mutation) => migratedMutation }.
  // Inicialmente vazio porque PWA_MUTATION_SCHEMA_VERSION=1 e' o primeiro.
  // Quando bumpar pra 2 (ex: renomeacao de campo em order.upsert), registre
  // mutationMigrators[2] = m => { ...m, payload: rename(m.payload), schemaVersion: 2 };
  //
  // Migrators sao deterministicos e idempotentes — chamar duas vezes da o mesmo
  // resultado. Server sinaliza versao alvo via rejected.reason='migrate:N'.
  const mutationMigrators = {};

  function applyMutationMigrationsAndRequeue(rejectedItems) {
    const queue = loadQueue();
    const byId = new Map(queue.map(m => [m.id, m]));
    let migratedCount = 0, droppedCount = 0;
    const toDrop = new Set();
    const toMigrate = [];

    for (const r of rejectedItems) {
      const orig = byId.get(r.mutationId);
      if (!orig) { droppedCount++; continue; } // ja saiu da fila
      const target = parseInt(String(r.reason).split(':')[1] || '0', 10);
      const migrator = mutationMigrators[target];
      if (!migrator) {
        try { console.warn('[migrate] sem migrator pra v' + target + ' — descartando mutation', r.mutationId); } catch (_) {}
        toDrop.add(r.mutationId);
        droppedCount++;
        continue;
      }
      try {
        const migrated = migrator(orig);
        if (migrated && migrated.id && migrated.type) {
          toDrop.add(r.mutationId);   // remove versao antiga
          toMigrate.push(migrated);   // re-enfileira versao nova
          migratedCount++;
        } else {
          toDrop.add(r.mutationId);
          droppedCount++;
        }
      } catch (e) {
        try { console.warn('[migrate] migrator v' + target + ' falhou:', e && e.message); } catch (_) {}
        toDrop.add(r.mutationId);
        droppedCount++;
      }
    }

    if (toDrop.size > 0 || toMigrate.length > 0) {
      const remaining = queue.filter(m => !toDrop.has(m.id)).concat(toMigrate);
      saveQueue(remaining);
      try { console.log('[migrate] migrated=' + migratedCount + ' dropped=' + droppedCount); } catch (_) {}
    }
  }

  // ---- Flush: tenta enviar tudo ao backend ----
  // OFFLINE-FIRST: se servidor indisponivel, fila persiste no localStorage
  // e proximo flush (30s ou quando rede voltar) tenta de novo. App continua
  // funcional sem rede em qualquer cenario.
  // F10-C-1: promise-based mutex substitui o `flushing` boolean.
  // Race condition antiga: Android suspende WebView entre `flushing = true`
  // e o POST; outro tick (visibilitychange/setInterval) entra, le `flushing`
  // ja como false porque `finally` rodou apos resume — 2 POSTs simultaneos
  // com a mesma fila. Resultado: server processa 2x (idempotente por upsert
  // mas gasta CPU+log, e em conflict-flow podia rejeitar a 2a wave inteira).
  //
  // Promise-based: chamadas concorrentes recebem a MESMA promise pendente.
  // Re-entry vira merge automatico; ninguem perde resultado. Callers que
  // ignoram retorno (fire-and-forget) seguem funcionando — promise so e'
  // referenciada se quiserem await.
  let flushPromise = null;
  // Marcador soft de pairing invalidado (revogado/expirado no server).
  // Não deletamos o pairing local — Felipe pode re-parear sem perder fila.
  // Quando true: stop tentando flush ate operador re-parear OU clearPairing.
  let _pairingInvalid = false;
  // Backoff exponencial em erro transitorio (network/5xx/timeout). Reseta em
  // flush bem sucedido OU quando rede volta (handleOnline). Sem backoff, um
  // server caido por 1h causaria ~120 reqs/h por device — com backoff cai
  // pra ~6 reqs/h apos 5 falhas consecutivas.
  let _consecutiveFlushFailures = 0;
  const PERIODIC_PULL_MIN_INTERVAL_MS = 60000; // #2347: mínimo entre pulls do laço (não dobra com o SSE)
  const FLUSH_DELAY_NORMAL_MS = 30000;   // 30s — delay padrao
  const FLUSH_DELAY_CAP_MS = 600000;     // 10min — cap maximo do backoff
  // #2184: backup 'pre-sync' antes de enviar a fila (ver _flushInner).
  let _chaveBackupPreSync = null;
  let _ultimoAvisoBackupFalhou = 0;
  let _ultimoRelatoBackupFalhou = 0;
  function _temCanalDeBackupNativo() {
    return !!(_getPublicBackupPlugin() || _getFilesystemPlugin());
  }
  function _avisarBackupFalhou() {
    // O flush de 30s repete a falha: avisa no maximo a cada 5 min.
    const agora = Date.now();
    if (agora - _ultimoAvisoBackupFalhou < 300000) return;
    _ultimoAvisoBackupFalhou = agora;
    try {
      if (window.cdbApp && window.cdbApp.showToast) {
        window.cdbApp.showToast('Não foi possível salvar o backup deste aparelho. Nada foi enviado; as alterações continuam na fila.');
      }
    } catch (_) {}
  }

  // #2877: sem relato o servidor nao via por que a fila parou, nem que o
  // backup ficou so na memoria interna (some se o app for desinstalado).
  // Best effort, janela de 5 min, sem nome do operador (endpoint anonimo).
  function _relatarBackup(situacao, backup, excecao, tamanhoFila) {
    const agora = Date.now();
    if (agora - _ultimoRelatoBackupFalhou < 300000) return;
    _ultimoRelatoBackupFalhou = agora;
    try {
      const partes = [situacao, 'fila=' + tamanhoFila];
      if (backup && backup.reason) partes.push(backup.reason);
      const falhas = (backup && (backup.falhas || backup.avisos)) || [];
      if (falhas.length) partes.push(falhas.join(' | '));
      if (excecao) partes.push('excecao: ' + _mensagemDeErro(excecao));
      fetch(API_BASE_URL + API_PREFIX + '/diagnostics/errors', {
        method: 'POST',
        headers: baseHeaders({ 'Content-Type': 'application/json' }),
        body: JSON.stringify({
          deviceId: deviceId,
          bundleVersion: (window.__BUNDLE_INFO__ && window.__BUNDLE_INFO__.version) || null,
          errors: [{ timestamp: agora, context: 'backup-pre-sync', message: partes.join('; ').slice(0, 500), screen: null }]
        })
      }).catch(() => {});
    } catch (_) {}
  }

  async function flush() {
    // F10-C-1: re-entry retorna a MESMA promise pendente. Sem race.
    if (flushPromise) return flushPromise;
    flushPromise = _flushEmLotes().finally(() => { flushPromise = null; });
    return flushPromise;
  }

  // #3757 mobile-sync-9: o POST leva no maximo MAX_LOTE_FLUSH mutations. Fila grande num so POST
  // estoura os 15 s, o servidor cancela o lote inteiro e a fila nunca esvazia. Repete enquanto
  // o lote anterior foi aceito e a fila diminuiu (sem progresso, para: o proximo ciclo tenta).
  // #3757 revisao: o backup pre-sync roda so no primeiro lote do ciclo; lote que falha depois de
  // algum aceito e progresso (nao conta falha consecutiva) e o resto da fila fica para o proximo ciclo.
  async function _flushEmLotes() {
    let antes = loadQueue().length;
    let resultado = await _flushInner(true);
    let houveProgresso = false;
    while (resultado === 'ok') {
      const depois = loadQueue().length;
      if (depois < antes) houveProgresso = true; // so a fila que diminui de fato e progresso
      if (depois === 0) break;
      antes = depois;
      resultado = await _flushInner(false);
      if (loadQueue().length >= antes) break;
    }
    if (houveProgresso && resultado === 'retry') _consecutiveFlushFailures = 0;
    return resultado;
  }

  async function _flushInner(fazerBackup = true) {
    if (syncHeldForImport()) return 'review';
    if (window.CDB_CONFIG?.isPilot && !getApiKey()) return 'auth';
    if (_pairingInvalid) return 'auth'; // backoff até re-parear
    const queue = loadQueue();
    if (queue.length === 0) {
      if (window.cdbApp) window.cdbApp.markAllSynced();
      return 'empty';
    }
    if (!navigator.onLine) return 'offline';

    // #2184: backup local antes de qualquer envio. Sem canal nativo (navegador)
    // nao ha onde gravar, entao segue como antes. A mesma fila ja coberta pelo
    // ultimo backup pre-sync (ex: retry) nao grava de novo.
    if (fazerBackup && _temCanalDeBackupNativo()) {
      const chaveFila = queue.map((m) => m.id).join('|');
      if (chaveFila !== _chaveBackupPreSync) {
        let backup = null;
        let excecao = null;
        try { backup = await localBackupToFile('pre-sync'); } catch (e) { backup = null; excecao = e; }
        if (!backup || !backup.ok) {
          _avisarBackupFalhou();
          _relatarBackup('falhou', backup, excecao, queue.length);
          return 'backup-failed';
        }
        if (backup.details && backup.details.internalUri) _relatarBackup('so-interno', backup, null, queue.length);
        _chaveBackupPreSync = chaveFila;
      }
    }

    try {
      const url = API_BASE_URL + API_PREFIX + '/sync';
      // Operador lido dinamicamente a cada sync — se o usuário trocar o nome
      // no header, as próximas sincronizações já carregam o nome atualizado.
      const operatorName = (window.cdbApp && window.cdbApp.getOperator)
        ? window.cdbApp.getOperator()
        : (localStorage.getItem('cdb-operator-name') || null);
      // AbortController com timeout 15s — server pendurado nao trava o app.
      const ctrl = new AbortController();
      const timeoutId = setTimeout(() => ctrl.abort(), 15000);
      let resp;
      try {
        resp = await fetch(url, {
          method: 'POST',
          headers: baseHeaders({ 'Content-Type': 'application/json' }),
          body: JSON.stringify({ deviceId, operatorName, mutations: queue.slice(0, MAX_LOTE_FLUSH) }),
          signal: ctrl.signal
        });
      } finally {
        clearTimeout(timeoutId);
      }

      // B3: captura header Date pra calibrar serverTimeOffset (todas as
      // respostas, mesmo erros — server seguramente carimba Date).
      updateServerTimeFromResponse(resp);

      if (resp.status === 401) {
        // Pairing revogado/expirado. Marca em memoria, para de tentar.
        // Operador vai precisar re-parear pelo Diagnostico.
        _pairingInvalid = true;
        console.warn('Sync rejeitou auth — pairing invalido, re-parear pelo Diagnostico');
        if (window.cdbApp && window.cdbApp.onPairingInvalid) {
          try { window.cdbApp.onPairingInvalid(); } catch (e) {}
        }
        return 'auth';
      }
      if (!resp.ok) {
        console.warn('Sync falhou, status', resp.status);
        _consecutiveFlushFailures = Math.min(_consecutiveFlushFailures + 1, 5);
        if (_consecutiveFlushFailures >= 5) {
          openTicketAuto(
            'Sincronização falhando consecutivamente',
            'Device ' + deviceId + ' acumulou 5+ falhas de flush. Ultimo HTTP status: ' + resp.status,
            'Incidente', 'flush-fail'
          );
        }
        return 'retry';
      }

      let result;
      try {
        result = await resp.json();
      } catch (e) {
        _trace('flush', 'JSON parse fail — resp: ' + resp.status, false);
        result = {};
      }
      let acceptedCount = 0;
      if (result.acceptedIds && Array.isArray(result.acceptedIds)) {
        const accepted = new Set(result.acceptedIds);
        acceptedCount = accepted.size;
        // Recarrega a fila do localStorage em vez de usar o snapshot inicial:
        // mutações enfileiradas DURANTE a fetch não são perdidas.
        const currentQueue = loadQueue();
        const remaining = currentQueue.filter(m => !accepted.has(m.id));
        saveQueue(remaining);
        // #3757 revisao-3: o upsert aceito substitui o registro no servidor; o retido guarda a versao antiga dele.
        _descartarRetidos(currentQueue.filter(m => accepted.has(m.id)));
      }
      // Se acceptedIds ausente, mantém a fila intacta (melhor reenviar do que perder).
      // #2209: o pull nunca devolve a este aparelho o lote que ele lançou; o número vem aqui.
      if (result.numerosCurtos && typeof result.numerosCurtos === 'object') {
        try { _gravarNumerosCurtos(result.numerosCurtos); } catch (e) { console.warn('[sync] número do lote:', e && e.message); }
      }
      // F4 — feedback visual: avisa o app pra mostrar toast com qtd sincronizada.
      if (acceptedCount > 0) {
        try {
          window.dispatchEvent(new CustomEvent('cdb-sync-success', { detail: { count: acceptedCount } }));
        } catch (_) {}
      }

      // Onda 5: trata conflicts. Server retorna rejected[] com reason
      // começando com "conflict:" quando outro device sincronizou primeiro.
      // PWA mostra toast + força pull pra refletir versão mais nova.
      if (result.rejected && Array.isArray(result.rejected) && result.rejected.length > 0) {
        const conflicts = result.rejected.filter(r => r.reason && r.reason.startsWith('conflict:'));
        if (conflicts.length > 0) {
          // Remove os conflitados da fila (não vão ser aceitos mesmo).
          // Server retorna { mutationId, reason } — usar mutationId, não id.
          const conflictIds = new Set(conflicts.map(c => c.mutationId));
          // #1509: guarda copia na fila de conflitos antes de tirar da fila (sumia sem rastro).
          await _guardarConflitos(loadQueue().filter(m => conflictIds.has(m.id)), conflicts);
          const remaining = loadQueue().filter(m => !conflictIds.has(m.id));
          saveQueue(remaining);
          // C3: server pode incluir winningPayload com a versao server vencedora;
          // app usa pra mostrar diff visual (versao local vs server) ao operador.
          if (window.cdbApp && typeof window.cdbApp.onSyncConflict === 'function') {
            try { window.cdbApp.onSyncConflict(conflicts); } catch (e) {}
          }
          // Force pull pra alinhar com servidor
          setTimeout(pull, 200);
        }

        // B4: server pode rejeitar mutations em schema antigo com reason='migrate:N'.
        // Tentamos transformar via mutationMigrators[N] e re-enfileirar pra proxima
        // tentativa. Se nao houver migrator registrado, descarta com warn pra log
        // (alternativa seria deixar na fila pra acumular eternamente — pior).
        const toMigrate = result.rejected.filter(r => r.reason && r.reason.startsWith('migrate:'));
        if (toMigrate.length > 0) {
          applyMutationMigrationsAndRequeue(toMigrate);
        }

        // #1509: as demais recusas (validacao etc.) ficavam na fila para sempre. O servidor ja
        // gravou a recusa pelo MutationId e responde igual a cada reenvio.
        const recusadas = result.rejected.filter(r => r && r.mutationId && r.reason
          && !r.reason.startsWith('conflict:') && !r.reason.startsWith('migrate:'));
        if (recusadas.length > 0) {
          await _moverRecusadasParaDeadletter(recusadas);
        }
      }
      localStorage.setItem(LAST_FULL_SYNC_KEY, String(Date.now()));
      updatePendingCount();
      // Sucesso — reseta backoff pra delay normal no proximo tick.
      _consecutiveFlushFailures = 0;
      // F10-C-7: dispara upload de fotos em background apos flush bem-sucedido.
      try {
        if (window.cdbPhotoUpload && typeof window.cdbPhotoUpload.flush === 'function') {
          window.cdbPhotoUpload.flush(); // fire-and-forget
        }
      } catch (_) {}
      return 'ok';
    } catch (e) {
      console.warn('Erro no sync:', e.message);
      _consecutiveFlushFailures = Math.min(_consecutiveFlushFailures + 1, 5);
      if (_consecutiveFlushFailures >= 5) {
        openTicketAuto(
          'Sincronização falhando consecutivamente',
          'Device ' + deviceId + ' acumulou 5+ falhas de flush. Exception: ' + (e && e.message || e),
          'Incidente', 'flush-fail'
        );
      }
      return 'retry';
    }
    // F10-C-1: o reset do flushPromise mora no `.finally(...)` do wrapper flush().
  }

  async function _guardarConflitos(itens, conflicts) {
    const qs = window.cdbQueueStore;
    if (!qs || !qs.ready || qs.degraded || typeof qs.addConflict !== 'function') throw new Error('Não foi possível preservar os conflitos. A fila original foi mantida.');
    const porId = new Map((conflicts || []).map(c => [c.mutationId, c]));
    for (const m of itens) {
      const c = porId.get(m.id) || {};
      await qs.addConflict(Object.assign({}, m, { conflictReason: c.reason || null, winningPayload: c.winningPayload || null }));
    }
  }

  async function _moverRecusadasParaDeadletter(recusadas) {
    const motivos = new Map(recusadas.map(r => [r.mutationId, r.reason]));
    const fila = loadQueue(), itens = fila.filter(m => motivos.has(m.id));
    if (itens.length === 0) return;
    const qs = window.cdbQueueStore;
    if (!qs || !qs.ready || qs.degraded || typeof qs.moveToDeadletter !== 'function') throw new Error('Não foi possível preservar as alterações recusadas. A fila original foi mantida.');
    for (const m of itens) await qs.moveToDeadletter([m], motivos.get(m.id));
    saveQueue(loadQueue().filter(m => !motivos.has(m.id)));
    _trace('flush', 'recusadas -> dead-letter', { items: itens.length });
    try {
      if (window.cdbApp && typeof window.cdbApp.showToast === 'function') window.cdbApp.showToast(itens.length === 1
        ? '1 alteração não foi aceita pelo servidor. Veja em Ajustes > Diagnóstico.'
        : itens.length + ' alterações não foram aceitas pelo servidor. Veja em Ajustes > Diagnóstico.');
    } catch (_) {}
  }

  // ---- Pull: traz mudanças do servidor (outros devices) ----
  // OFFLINE-FIRST: silencioso quando offline ou pairing invalido.
  // F7: contador de falhas consecutivas — abre ticket auto apos 5.
  let _consecutivePullFailures = 0;
  let pullPromise = null;
  let _lastPullAt = 0;
  let _pullDeferred = false;
  // #3325: lote que mudou a memória mas falhou na gravação não recarregou a tela. O lote seguinte, já sem erro, só
  // acha o registro igual e não marcaria mudança: este aviso garante o reload que ficou devendo.
  let _telaDesatualizada = false;
  async function pull() {
    if (pullPromise) return pullPromise;
    // #3735: o pull que gravou o cursor dispara a conferência do conjunto, já com pullPromise liberado.
    // Fire-and-forget (um turno depois, sem disputar com quem aguarda o pull): o retorno e as chamadas do pull seguem as mesmas.
    let gravouCursor = false;
    pullPromise = _pullInner().then(ok => { gravouCursor = ok === true; }).finally(() => { pullPromise = null; });
    pullPromise.then(() => { if (gravouCursor) setTimeout(() => conferir().catch(() => {}), 0); }, () => {});
    return pullPromise;
  }
  const PULL_RETIDOS_KEY = 'cdb-pull-retidos';
  function _chaveDaMutacao(m) {
    return m.type === 'stock.delta' ? 'product:' + m.payload.productId : m.type.split('.')[0] + ':' + m.payload.id;
  }
  function _lerRetidos() {
    try { const v = JSON.parse(localStorage.getItem(PULL_RETIDOS_KEY) || '{}'); return v && typeof v === 'object' ? v : {}; }
    catch (_) { return {}; }
  }
  function _gravarRetidos(v) {
    try { if (Object.keys(v).length) localStorage.setItem(PULL_RETIDOS_KEY, JSON.stringify(v)); else localStorage.removeItem(PULL_RETIDOS_KEY); }
    catch (_) {}
  }
  function _descartarRetidos(mutations) {
    const retidos = _lerRetidos();
    let mudou = false;
    // So mutation que substitui o registro inteiro (*.upsert) torna o retido obsoleto; stock.delta e incremento e cashEntry.delete e lapide.
    mutations.forEach(m => { try { if (!/\.upsert$/.test(m.type)) return; const k = _chaveDaMutacao(m); if (k in retidos) { delete retidos[k]; mudou = true; } } catch (_) {} });
    if (mudou) _gravarRetidos(retidos);
  }
  async function _pullInner() {
    _lastPullAt = Date.now();
    if (syncHeldForImport() || (window.CDB_CONFIG?.isPilot && !getApiKey())) return;
    if (!navigator.onLine) return;
    if (_pairingInvalid) return;
    let since = null;
    try {
      since = readPullCursor();
      const url = API_BASE_URL + API_PREFIX + '/sync/pull?' + new URLSearchParams({ since, deviceId });
      const ctrl = new AbortController();
      const timeoutId = setTimeout(() => ctrl.abort(), since === '0' ? FULL_PULL_TIMEOUT_MS : PULL_TIMEOUT_MS);
      let resp;
      try {
        resp = await fetch(url, { headers: baseHeaders(), signal: ctrl.signal });
      } finally {
        clearTimeout(timeoutId);
      }
      updateServerTimeFromResponse(resp);
      if (resp.status === 401) { _pairingInvalid = true; return; }
      if (!resp.ok) {
        _consecutivePullFailures++;
        if (_consecutivePullFailures >= 5) {
          openTicketAuto(
            'Pull do servidor falhando',
            'Device ' + deviceId + ' acumulou ' + _consecutivePullFailures + ' falhas consecutivas de pull. Ultimo HTTP status: ' + resp.status,
            'Incidente', 'pull-fail'
          );
        }
        return;
      }
      const data = await resp.json();
      // Só confirma o cursor depois de persistir todas as mutações. Se faltar
      // espaço no aparelho, a próxima tentativa precisa receber os mesmos dados.
      const serverTime = data && Number(data.serverTime);
      if (!Number.isFinite(serverTime) || serverTime <= 0 || !Array.isArray(data.mutations))
        throw new Error('Resposta de sincronização inválida.');
      let unresolved = [];
      const qs = window.cdbQueueStore;
      if (qs && qs.ready && !qs.degraded) unresolved = (await qs.getConflicts()).concat(await qs.getDeadletter());
      // #3757 pwa-mobile-8: registro em conflito/deadletter não é aplicado (protege o saldo local, #2069), mas também não
      // pode segurar o cursor: nenhuma tela resolve esses itens. Fica retido e entra quando o conflito sair da fila.
      const retidosAntes = _lerRetidos();
      const bloqueadas = new Set(unresolved.map(_chaveDaMutacao));
      const liberadas = Object.keys(retidosAntes).filter(k => !bloqueadas.has(k)).map(k => retidosAntes[k]);
      const retidosAgora = {};
      if (!applyServerMutations(liberadas.concat(data.mutations), unresolved, retidosAgora)) {
        if (_pullDeferred) return;
        throw new Error('Não foi possível gravar todos os dados recebidos. A sincronização será repetida.');
      }
      const retidos = {};
      Object.keys(retidosAntes).forEach(k => { if (bloqueadas.has(k)) retidos[k] = retidosAntes[k]; });
      _gravarRetidos(Object.assign(retidos, retidosAgora));
      localStorage.setItem(PULL_CURSOR_KEY, String(serverTime));
      localStorage.removeItem(FULL_PULL_TIMEOUTS_KEY);
      _consecutivePullFailures = 0;
      return true; // #3735: cursor gravado (informa sucesso ao pull(), que dispara a conferência)
    } catch (e) {
      _consecutivePullFailures++;
      try {
        if (typeof window !== 'undefined' && typeof window.logError === 'function') {
          window.logError(e, 'sync.pull');
        }
      } catch (_) {}
      console.warn('Pull falhou:', e && e.message);
      if (_consecutivePullFailures >= 5) {
        openTicketAuto(
          'Pull do servidor falhando',
          'Device ' + deviceId + ' acumulou ' + _consecutivePullFailures + ' falhas consecutivas. Exception: ' + (e && e.message || e),
          'Incidente', 'pull-fail'
        );
      }
    }
  }

  // ---- #3735 (#3706, ADR-0073): conferência do conjunto de ids com o servidor ----
  // Só mede: manda o resumo (SHA-256 dos ids) de pedido e cliente e o servidor compara. Não recarrega nada, não abre
  // chamado, não muda o status do sync; qualquer falha (inclusive 401) devolve null sem tocar no pareamento.
  const CONFERENCIA_KEY = 'cdb-conferencia-em';
  const CONFERENCIA_INTERVALO_MS = 10 * 60000;
  const CONFERENCIA_TIMEOUT_MS = 8000;

  async function resumirIds(ids) {
    const unicos = Array.from(new Set((ids || []).map(String))).sort();
    const texto = unicos.map(id => id + '\n').join('');
    const hash = await window.crypto.subtle.digest('SHA-256', new TextEncoder().encode(texto));
    return { contagem: unicos.length, resumo: Array.from(new Uint8Array(hash), b => b.toString(16).padStart(2, '0')).join('') };
  }

  // Dado de demonstração (marca demo + prefixo 'demo-', como isDemoRecord do app) não existe no servidor.
  // Primeiro milissegundo inteiro >= ao instante do servidor (Date.parse trunca as 7 casas); NaN se invalido.
  function inicioDaJanelaEmMs(texto) {
    const ms = typeof texto === 'string' ? Date.parse(texto) : NaN;
    if (!Number.isFinite(ms)) return NaN;
    const m = /\.(\d+)/.exec(texto);
    return m && /[1-9]/.test(m[1].slice(3)) ? ms + 1 : ms;
  }
  function _ehDemo(r) { return r.demo === true && String(r.id).startsWith('demo-'); }
  function idsParaConferir(state, inicioMs) {
    const lista = v => (Array.isArray(v) ? v : []).filter(r => r && r.id != null && !_ehDemo(r));
    const quando = o => Number(o.factAt != null ? o.factAt : o.createdAt);
    return {
      pedido: lista(state && state.orders).filter(o => o.status !== 'cancelado' && quando(o) >= inicioMs).map(o => String(o.id)),
      cliente: lista(state && state.clients).map(c => String(c.id))
    };
  }

  async function _livreParaConferir() {
    if (!navigator.onLine || _pairingInvalid || syncHeldForImport() || !getApiKey()) return false;
    if (loadQueue().length > 0 || pullPromise || _pullDeferred) return false;
    const qs = window.cdbQueueStore;
    if (qs && qs.ready && !qs.degraded && ((await qs.getConflicts()).length || (await qs.getDeadletter()).length)) return false;
    return !(loadQueue().length > 0 || pullPromise || _pullDeferred);
  }

  async function conferir(opts) {
    try {
      if (!window.crypto || !window.crypto.subtle) return null;
      if (!(await _livreParaConferir())) return null;
      const agora = Date.now();
      if (!(opts && opts.forcar)) {
        const ultima = parseInt(localStorage.getItem(CONFERENCIA_KEY) || '0', 10) || 0;
        if (agora - ultima < CONFERENCIA_INTERVALO_MS) return null;
      }
      localStorage.setItem(CONFERENCIA_KEY, String(agora)); // também na falha: não insiste a cada pull
      const chamar = async (url, init) => {
        const ctrl = new AbortController();
        const t = setTimeout(() => ctrl.abort(), CONFERENCIA_TIMEOUT_MS);
        try { return await fetch(API_BASE_URL + API_PREFIX + url, Object.assign({ signal: ctrl.signal }, init)); }
        finally { clearTimeout(t); }
      };
      const r1 = await chamar('/sync/resumo', { headers: baseHeaders() });
      if (!r1.ok) return null;
      const dados = await r1.json();
      const inicioDaJanela = dados && dados.inicioDaJanela;
      const inicioMs = inicioDaJanelaEmMs(inicioDaJanela);
      if (!Number.isFinite(inicioMs)) return null;
      const state = window.cdbApp && window.cdbApp.getState && window.cdbApp.getState();
      if (!state) return null;
      const ids = idsParaConferir(state, inicioMs);
      const tipos = [];
      for (const tipo of ['pedido', 'cliente']) tipos.push(Object.assign({ tipo }, await resumirIds(ids[tipo])));
      if (!(await _livreParaConferir())) return null; // fila ou pull mudaram durante a conversa
      const r2 = await chamar('/sync/conferencia', {
        method: 'POST', headers: baseHeaders({ 'Content-Type': 'application/json' }),
        body: JSON.stringify({ tipos, inicioDaJanela })
      });
      if (!r2.ok) return null;
      try { return (await r2.json()) || {}; } catch (_) { return {}; }
    } catch (_) {
      return null;
    }
  }

  // F7-C: cashClosings vem como state.cashClosings (acessivel via cdbApp).
  // Mapeamento de tipo de mutation → colecao no state + chave localStorage.
  const _SERVER_MUTATION_MAP = {
    product:   { stateKey: 'products',     storage: 'cdb-products' },
    client:    { stateKey: 'clients',      storage: 'cdb-clients'  },
    order:     { stateKey: 'orders',       storage: 'cdb-orders'   },
    cashEntry: { stateKey: 'cashEntries',  storage: 'cdb-cash'     },
    batch:     { stateKey: 'batches',      storage: 'cdb-batches'  },
    // F7-C: fechamento de caixa snapshot. Mobile mantem em cashClosings[].
    closing:   { stateKey: 'cashClosings', storage: 'cdb-cash-closings' }
  };
  const _MARCAS_DE_LOTE = ['deleted', 'deletedAt', 'deletedBy', 'discarded', 'discardedAt', 'discardedBy', 'discardReason', 'legacyImported'];
  let _consecutiveApplyFailures = 0;

  // #2209: número curto do lote (#2199), o da chave de 12 dígitos da barra. Só o servidor o dá
  // (8 dígitos, 10 depois de 99.999.999). Gravá-lo não é mudança do aparelho: o snapshot também
  // o recebe, para o próximo save não devolver o lote ao servidor, e a tela não recarrega.
  const _NUMERO_CURTO = /^(\d{8}|\d{10})$/;
  function _numeroCurtoValido(n) { return typeof n === 'string' && _NUMERO_CURTO.test(n); }
  function _numeroNoSnapshot(id, n) {
    const s = lastSnapshot && Array.isArray(lastSnapshot.batches) ? lastSnapshot.batches.find(x => x && x.id === id) : null;
    if (s) s.numeroCurto = n;
  }
  function _gravarNumerosCurtos(numeros) {
    if (!window.cdbApp) return;
    const state = window.cdbApp.getState();
    if (!state || !Array.isArray(state.batches)) return;
    let mudou = false;
    state.batches.forEach(b => {
      if (!b || !Object.prototype.hasOwnProperty.call(numeros, b.id)) return;
      const n = numeros[b.id];
      if (!_numeroCurtoValido(n) || b.numeroCurto === n) return;
      b.numeroCurto = n;
      _numeroNoSnapshot(b.id, n);
      mudou = true;
    });
    if (mudou) localStorage.setItem(_SERVER_MUTATION_MAP.batch.storage, JSON.stringify(state.batches));
  }

  // #3325: o servidor devolve a folga de 30 s do cursor, então o mesmo registro volta em pulls seguidos.
  // "Contém": cada campo do servidor já está no registro local. Campo só do aparelho (count, photo) não
  // conta, null do servidor vale ausente no local e array exige o mesmo tamanho.
  function _localContem(local, srv) {
    if (srv === null || srv === undefined) return local === null || local === undefined;
    if (Array.isArray(srv)) return Array.isArray(local) && local.length === srv.length && srv.every((v, i) => _localContem(local[i], v));
    if (typeof srv === 'object') return !!local && typeof local === 'object' && Object.keys(srv).every(k => _localContem(local[k], srv[k]));
    return local === srv;
  }
  // migrateClientsApt (app-nucleo.js) grava "Apto X" no local a cada abertura; o servidor manda address nulo.
  function _paraComparar(type, payload) {
    return type === 'client' && payload.apt && !payload.address ? Object.assign({}, payload, { address: 'Apto ' + payload.apt }) : payload;
  }

  // #3424: o registro que veio do servidor entra também na base do diff. Com a recarga adiada, um save da
  // operadora no meio devolveria ao servidor a venda de outro canal como edição deste aparelho.
  const _CHAVE_NO_SNAPSHOT = { client: 'clients', order: 'orders', cashEntry: 'cashEntries', batch: 'batches' };
  function _espelharNoSnapshot(type, registro) {
    const base = lastSnapshot && lastSnapshot[_CHAVE_NO_SNAPSHOT[type]];
    if (!Array.isArray(base)) return;
    const copia = JSON.parse(JSON.stringify(type === 'batch' ? stripBatchPhotoBytes(registro) : registro));
    const i = base.findIndex(x => x && x.id === registro.id);
    if (i >= 0) base[i] = copia; else base.push(copia);
  }

  // #3424: a recarga que mostra a mudança do servidor espera a tela ficar livre (cdbApp.telaOcupada). Recarregar
  // com modal aberto ou pedido em construção fechava o que a operadora fazia. O dado já está no estado e no
  // armazenamento; só o redesenho espera, e várias mudanças no meio tempo viram uma recarga.
  const _ESPERA_TELA_LIVRE_MS = 500;
  let _recargaPendente = false;
  let _recargaAgora = false;
  function _telaOcupada() {
    try { return !!(window.cdbApp && typeof window.cdbApp.telaOcupada === 'function' && window.cdbApp.telaOcupada()); }
    catch (_) { return false; }
  }
  // Registro que o servidor mudou e que está aberto num formulário de edição: esperar seria pior que recarregar,
  // porque salvar o formulário devolveria ao servidor o valor antigo dos campos que a operadora não tocou.
  // Campos que o save do formulário de edição grava (app-nucleo.js: saveNewProduct, saveNewClient e o save do lançamento de caixa).
  // Só mudança do servidor num deles corre risco de ser desfeita pelo save; o resto (saldo, última compra) o save
  // conserva, porque grava no próprio objeto ou faz spread dele.
  const _CAMPOS_DO_FORMULARIO = {
    product: ['name', 'emoji', 'category', 'unit', 'price', 'cost', 'minStock', 'defaultValidityDays'],
    client: ['name', 'address', 'phone', 'document', 'documentType'],
    cashEntry: ['type', 'amount', 'description', 'metodo']
  };
  function _mudouCampoDoFormulario(type, local, doServidor) {
    const servidor = _paraComparar(type, doServidor);
    return (_CAMPOS_DO_FORMULARIO[type] || []).some(k => Object.prototype.hasOwnProperty.call(servidor, k)
      && !(local[k] == null && servidor[k] == null) && JSON.stringify(local[k]) !== JSON.stringify(servidor[k]));
  }
  function _emEdicao(type, id) {
    try {
      const abertos = window.cdbApp && typeof window.cdbApp.registrosEmEdicao === 'function' ? window.cdbApp.registrosEmEdicao() : null;
      return !!(abertos && abertos[type] != null && abertos[type] === id);
    } catch (_) { return false; }
  }
  function _recarregarQuandoLivre(agora) {
    if (_recargaPendente) { if (agora) _recargaAgora = true; return; }
    _recargaPendente = true;
    _recargaAgora = !!agora;
    const tentar = async () => {
      if (_recargaAgora || !_telaOcupada()) {
        try { await flush(); } catch (e) { console.warn('flush before reload falhou', e); }
        if (_recargaAgora || !_telaOcupada()) { _recargaPendente = false; _recargaAgora = false; location.reload(); return; }
      }
      setTimeout(tentar, _ESPERA_TELA_LIVRE_MS);
    };
    setTimeout(tentar, 100);
  }

  function applyServerMutations(mutations, unresolved = [], retidas = {}) {
    _pullDeferred = syncHeldForImport();
    if (_pullDeferred) return false;
    const pending = new Set(loadQueue().map(_chaveDaMutacao));
    const emConflito = new Set(unresolved.map(_chaveDaMutacao));
    if (!mutations.length) return true;
    if (!window.cdbApp) return false;
    const state = window.cdbApp.getState();
    let changed = false;
    let recarregarJa = false;
    let errorsThisBatch = 0;
    mutations.forEach(m => {
      try {
        const [type, op] = m.type.split('.');
        if (pending.has(type + ':' + m.payload.id)) { _pullDeferred = true; return; }
        if (emConflito.has(type + ':' + m.payload.id)) { retidas[type + ':' + m.payload.id] = m; return; }
        const map = _SERVER_MUTATION_MAP[type];
        if (!map) return; // tipo desconhecido — ignora silenciosamente
        const coll = state[map.stateKey];
        if (!coll) throw new Error('Coleção local indisponível: ' + map.stateKey);
        const idx = coll.findIndex(x => x.id === m.payload.id);

        // F7-B: cashEntry com estornado=true → mobile esconde do operador
        // (remove do array). Preserva no localStorage NUNCA — quando vier
        // pull pos-restauracao, server reenvia. Soft-delete visual.
        if (type === 'cashEntry' && m.payload && m.payload.estornado === true) {
          if (idx >= 0) { coll.splice(idx, 1); changed = true; }
          localStorage.setItem(map.storage, JSON.stringify(coll));
          return;
        }

        // #2431: pedido do app pago no console ou no Mercado Pago. Desce so o saldo a receber; trocar o
        // pedido inteiro apagaria o que o aparelho ainda nao enviou. O snapshot do diff recebe o mesmo
        // valor, senao um save antes do reload devolveria o pedido ao servidor como edicao deste aparelho.
        if (type === 'order' && op === 'aReceber') {
          const bruto = m.payload.aReceber;
          const valor = bruto == null ? NaN : Number(bruto);
          if (idx < 0 || !Number.isFinite(valor) || coll[idx].aReceber === valor) return;
          coll[idx].aReceber = valor;
          const base = lastSnapshot && Array.isArray(lastSnapshot.orders)
            ? lastSnapshot.orders.find(x => x && x.id === m.payload.id) : null;
          if (base) base.aReceber = valor;
          changed = true;
          localStorage.setItem(map.storage, JSON.stringify(coll));
          return;
        }

        // #1520: lote que o aparelho ja tem recebe so as marcas de exclusao e descarte, como
        // o servidor faz (itens sao imutaveis). Trocar o lote inteiro apagava a foto e o status
        // locais, que o servidor nao guarda. O saldo vem pelo produto, nao daqui.
        if (type === 'batch' && op === 'upsert' && idx >= 0) {
          const baseLote = lastSnapshot && Array.isArray(lastSnapshot.batches) ? lastSnapshot.batches.find(x => x && x.id === m.payload.id) : null;
          _MARCAS_DE_LOTE.forEach(k => {
            const novo = m.payload[k] == null ? undefined : m.payload[k];
            if (coll[idx][k] == novo || (!coll[idx][k] && !novo)) return;
            if (novo === undefined) delete coll[idx][k]; else coll[idx][k] = novo;
            // #3424: a marca do servidor não é edição deste aparelho; o snapshot a recebe também.
            if (baseLote) { if (novo === undefined) delete baseLote[k]; else baseLote[k] = JSON.parse(JSON.stringify(novo)); }
            changed = true;
          });
          // #2209: o número entra sem recarregar; o servidor antigo, sem o campo, não o apaga.
          const numero = m.payload.numeroCurto;
          if (_numeroCurtoValido(numero) && coll[idx].numeroCurto !== numero) {
            coll[idx].numeroCurto = numero;
            _numeroNoSnapshot(coll[idx].id, numero);
          }
          localStorage.setItem(map.storage, JSON.stringify(coll));
          return;
        }
        if (type === 'batch' && op === 'upsert' && m.payload.numeroCurto != null && !_numeroCurtoValido(m.payload.numeroCurto)) {
          m.payload = Object.assign({}, m.payload);
          delete m.payload.numeroCurto;
        }

        if (op === 'upsert') {
          if (type === 'product' && idx >= 0 && !Object.prototype.hasOwnProperty.call(m.payload, 'photo') && coll[idx].photo) m.payload = { ...m.payload, photo: coll[idx].photo };
          // #3424: a contagem de produção em andamento só existe no aparelho; com a recarga adiada ela continua na tela.
          if (type === 'product' && idx >= 0 && !Object.prototype.hasOwnProperty.call(m.payload, 'count') && coll[idx].count) m.payload = { ...m.payload, count: coll[idx].count };
          // #3325: o aparelho já tem este registro. Não marca mudança, senão a tela recarrega a cada pull enquanto
          // a janela do cursor reenvia a mesma venda. Regrava a coleção porque o registro pode estar só na memória
          // (a gravação da tentativa anterior falhou): se falhar de novo o lote conta erro e o cursor não avança.
          if (idx >= 0 && _localContem(coll[idx], _paraComparar(type, m.payload))) {
            localStorage.setItem(map.storage, JSON.stringify(coll));
            return;
          }
          // #3424: troca no mesmo objeto. Com a recarga adiada, o modal aberto e o cliente escolhido no pedido
          // seguem apontando para ele; um objeto novo deixaria a edição da operadora num registro fora da coleção.
          if (idx >= 0 && _emEdicao(type, m.payload.id) && _mudouCampoDoFormulario(type, coll[idx], m.payload)) recarregarJa = true;
          if (idx >= 0) { Object.keys(coll[idx]).forEach(k => { delete coll[idx][k]; }); Object.assign(coll[idx], m.payload); }
          else coll.push(m.payload);
          changed = true;
          if (type !== 'product') _espelharNoSnapshot(type, idx >= 0 ? coll[idx] : m.payload);
          // #1520: saldo que veio do servidor nao e movimento deste aparelho. Sem isto, um
          // save antes do reload devolvia a diferenca ao servidor como "stock.delta".
          if (type === 'product') {
            const base = lastSnapshot ? lastSnapshot.products : _produtosNoBoot;
            const i = base.findIndex(x => x.id === m.payload.id);
            const { count, photo, ...syncedProduct } = m.payload;
            const copia = JSON.parse(JSON.stringify(syncedProduct));
            if (i >= 0) base[i] = copia; else base.push(copia);
          }
        } else if (op === 'delete') {
          if (idx >= 0) { coll.splice(idx, 1); changed = true; if (_emEdicao(type, m.payload.id)) recarregarJa = true; }
        }
        localStorage.setItem(map.storage, JSON.stringify(coll));
      } catch (e) {
        errorsThisBatch++;
        try {
          if (typeof window.logError === 'function') {
            window.logError(e, 'applyServerMutations:' + (m && m.type));
          }
        } catch (_) {}
      }
    });

    // F7: tickets automaticos se applyServerMutations falhar muito.
    if (errorsThisBatch > 0) {
      _consecutiveApplyFailures++;
      if (_consecutiveApplyFailures >= 5) {
        try {
          openTicketAuto(
            'Sincronização do servidor falhando',
            'Device ' + deviceId + ' falhou ' + _consecutiveApplyFailures
              + ' batches de applyServerMutations consecutivas. '
              + 'Erros no batch atual: ' + errorsThisBatch + '/' + mutations.length,
            'Incidente', 'apply-server-fail');
        } catch (_) {}
      }
    } else if (mutations.length > 0) {
      _consecutiveApplyFailures = 0;
    }

    if (changed && errorsThisBatch > 0) _telaDesatualizada = true;
    if (errorsThisBatch === 0 && _telaDesatualizada) { changed = true; _telaDesatualizada = false; }
    if (changed && errorsThisBatch === 0) {
      console.log('Mudanças do servidor aplicadas, recarregando quando a tela estiver livre...');
      _recarregarQuandoLivre(recarregarJa);
      if (!recarregarJa && mutations.some(m => m && typeof m.type === 'string' && m.type.indexOf('order.') === 0) && _telaOcupada()) {
        try { if (typeof window.cdbApp.redesenharEnquantoEspera === 'function') window.cdbApp.redesenharEnquantoEspera(); }
        catch (e) { console.warn('redesenho enquanto espera falhou', e); }
      }
    }
    return errorsThisBatch === 0 && !_pullDeferred;
  }

  // ---- Hook de persistência: chamado pelo app a cada save ----
  window.cdbOnPersist = function (state) {
    const muts = computeMutations(lastSnapshot, state);
    lastSnapshot = snapshotForSync(state);
    if (muts.length) {
      enqueue(muts);
      // Tenta sincronizar na hora (se online)
      flush();
    }
  };

  // ---- Backoff exponencial ----
  // Calcula o proximo delay baseado no status do ultimo flush:
  //   ok / empty     → 30s (normal)
  //   retry          → 30s * 2^(failures-1), cap 10min (60/120/240/480/600)
  //   auth           → 10min (so re-pareamento destrava; loop checa de vez em quando)
  //   offline / busy / backup-failed → 30s (sem mudar contador — proximo tick vai tentar)
  function computeFlushDelay(status) {
    if (status === 'auth') return FLUSH_DELAY_CAP_MS;
    if (status === 'retry') {
      const exp = Math.pow(2, Math.max(0, _consecutiveFlushFailures - 1));
      const base = Math.min(FLUSH_DELAY_NORMAL_MS * exp, FLUSH_DELAY_CAP_MS);
      // B1: jitter +/-50% pra evitar tempestade quando frota inteira sai do
      // backoff junto (ex: servidor caiu por 10min e volta — N devices em
      // FLUSH_DELAY_CAP_MS sincronizado disparariam todos no mesmo tick).
      // Math.random() em [0, 1) → fator em [0.5, 1.5). Garante delay > 0.
      return Math.max(1000, Math.floor(base * (0.5 + Math.random())));
    }
    return FLUSH_DELAY_NORMAL_MS;
  }

  // ---- Eventos de conectividade ----
  function handleOnline() {
    console.log('Voltei online, sincronizando...');
    // Reseta backoff: nao faz sentido manter delay longo se a rede acabou
    // de voltar. Tambem reagenda o ciclo imediato pra nao esperar o tick
    // longo que ja estava agendado (ex: cap 10min apos varias falhas).
    _consecutiveFlushFailures = 0;
    scheduleNextFlush(0);
    pull().then(fetchAndProcessCommands).then(startRealtime).then(maybeAutoBackup);
  }
  function handleOffline() {
    stopRealtime();
    console.log('Offline, tudo vai pra fila.');
  }
  window.addEventListener('online', handleOnline);
  window.addEventListener('offline', handleOffline);

  // B2: visibilitychange → flush. Android pode matar timers em background;
  // ao voltar pro app o operador espera ate 30s pelo proximo tick. Com este
  // listener, qualquer transicao "background -> foreground" aciona flush
  // imediato. document pode nao existir em ambientes esotericos (tests vm)
  // entao testamos antes.
  if (typeof document !== 'undefined' && typeof document.addEventListener === 'function') {
    document.addEventListener('visibilitychange', function () {
      if (!document.hidden && navigator.onLine) {
        // Reseta backoff: voltar ao foreground sinaliza que ha demanda do
        // operador, vale tentar de novo sem esperar o cap acumulado.
        _consecutiveFlushFailures = 0;
        scheduleNextFlush(0);
      }
    });
  }

  // ---- Inicialização ----
  let flushIntervalId = null;
  // Auto-reagenda apos cada tick com delay computado pelo backoff. Cancela
  // qualquer timer pendente pra evitar duplo agendamento se chamado fora de tick.
  function scheduleNextFlush(delayMs) {
    if (flushIntervalId) { clearTimeout(flushIntervalId); flushIntervalId = null; }
    const delay = typeof delayMs === 'number' ? delayMs : FLUSH_DELAY_NORMAL_MS;
    flushIntervalId = setTimeout(async function flushTick() {
      let status = 'ok';
      try {
        status = await runSyncCycle();
      } catch (e) {
        try { console.warn('[sync] tick falhou:', e && e.message); } catch (_) {}
        status = 'retry';
      } finally {
        scheduleNextFlush(computeFlushDelay(status));
      }
    }, delay);
  }
  // Um ciclo do laço: flush, comandos remotos, regra de impressão e, passado o intervalo mínimo, pull.
  async function runSyncCycle() {
    const status = (await flush()) || 'ok';
    fetchAndProcessCommands();
    // #2209: a regra de impressão da loja; o próprio atualizar segura o intervalo de 10 min.
    atualizarRegraImpressao();
    // #2347: mudança feita no servidor (console, site, pagamento) não gera SSE para este aparelho.
    // Sem 'review'/'auth' (import ou pareamento inválido); falha do pull não vira retry do flush.
    if (status !== 'review' && status !== 'auth' && Date.now() - _lastPullAt >= PERIODIC_PULL_MIN_INTERVAL_MS) {
      pull().catch(() => {});
    }
    if (status !== 'auth') heartbeatSeVencido(); // #3735
    return status;
  }
  function stop() {
    if (flushIntervalId) { clearTimeout(flushIntervalId); flushIntervalId = null; }
    stopRealtime();
    window.removeEventListener('online', handleOnline);
    window.removeEventListener('offline', handleOffline);
  }
  // Cleanup no unload — em Capacitor o pagehide dispara antes de descarregar
  // a webview; no browser puro tambem cobre fechamento de aba.
  window.addEventListener('pagehide', stop);

  // F10-C-5: limpa locks de OTA expirados (TTL 60s). Se app fechou durante
  // OTA, heartbeat parou e o lock expirou — boot limpa.
  try {
    const lockTs = parseInt(localStorage.getItem(UPDATE_LOCK_KEY) || '0', 10);
    if (lockTs && (Date.now() - lockTs > UPDATE_LOCK_TTL_MS)) {
      localStorage.removeItem(UPDATE_LOCK_KEY);
      localStorage.removeItem('cdb-mutations-blocked');
      _trace('boot', 'OTA lock expirado — limpando');
    }
  } catch (_) {}

  let resolveLocalReady;
  const localReady = new Promise(resolve => { resolveLocalReady = resolve; });
  setTimeout(() => {
    try {
      if (window.cdbApp) {
        const s = window.cdbApp.getState();
        lastSnapshot = JSON.parse(JSON.stringify({
          products: s.products.map(({count, photo, ...r}) => r),
          clients: s.clients,
          orders: s.orders,
          cashEntries: s.cashEntries,
          // A6: snapshot inicial tambem stripado, senao o primeiro diff
          // gerado por cdbOnPersist comparar inflated vs stripped e enfileirar
          // batch inteira como "novidade".
          batches: s.batches.map(stripBatchPhotoBytes)
        }));
      }
      updatePendingCount();
      // #1520: exclusao de lancamento que ficou no "Desfazer" quando o app fechou.
      confirmarExclusoesPendentes();
      // A5: detecta reinstalacao + oferece restore via backup local. Roda em
      // paralelo com o resto do boot — emite evento cdb-restore-prompt que o
      // index.html escuta. Falha silenciosa nao bloqueia o app.
      maybeOfferRestoreOnReinstall();
      // #2066: modo da fila na sessao anterior, gravado pela queue-store. Lido antes do
      // init, que o sobrescreve. 'ls-fallback' indica aparelho que ja operava sem IDB.
      let filaAnterior = null;
      try { filaAnterior = localStorage.getItem('cdb-queue-storage'); } catch (_) {}
      // F10-C-2: inicializa queue-store IDB antes do primeiro flush.
      const queueReady = _initQueueStore().then(function (result) {
        updatePendingCount();
        if (!_queueStoreReady || !Array.isArray(_queueCache)) return 'unavailable';
        if (result.storage === 'idb' && !result.degraded
          && window.cdbQueueStore.ready && !window.cdbQueueStore.degraded) return 'ready';
        // Falha que ja existia antes desta versao e do aparelho, nao do pacote novo.
        return filaAnterior === 'ls-fallback' ? 'degraded' : 'unavailable';
      }).catch(function (e) {
        _trace('boot', 'queue-store init error (continuing with localStorage)', { error: e && e.message });
        return 'unavailable';
      });
      // init de fotos pode resolver mesmo em falha; confira o estado ao concluir.
      const photoReady = Promise.resolve().then(async function () {
        const store = window.cdbPhotoStore;
        if (!store || typeof store.init !== 'function') return false;
        await store.init();
        return store.ready === true;
      }).catch(function (e) {
        _trace('boot', 'photo-store init error (fotos nao persistirao)', { error: e && e.message });
        return false;
      });
      // Confirma apenas o bootstrap local. Rede, pareamento e fila vazia nao sao gates de OTA.
      // Sem IDB no aparelho, as fotos tambem nao abrem: o modo degradado ja era o da versao anterior.
      Promise.all([queueReady, photoReady]).then(function ([fila, fotos]) {
        if (fila === 'ready' && fotos) resolveLocalReady({ ready: true });
        else if (fila === 'degraded') resolveLocalReady({ ready: true, degraded: true });
        else resolveLocalReady({ ready: false, reason: 'local-storage-unavailable' });
      });
      flush().then(pull).then(fetchAndProcessCommands).then(startRealtime).then(maybeAutoBackup)
        .then(function () { atualizarRegraImpressao(); });
      // Loop self-rescheduling com backoff exponencial em erro (substitui o
      // antigo setInterval(30000) fixo). Em rede OK fica a 30s; em incidente
      // longo do server escala ate 10min entre tentativas, economizando
      // bateria/rede sem perder mutations (fila persiste).
      scheduleNextFlush(FLUSH_DELAY_NORMAL_MS);
    } catch (error) {
      resolveLocalReady({ ready: false, reason: 'local-bootstrap-failed' });
      throw error;
    }
  }, 500);

  // ---- Version ping (Onda 0): verifica compat + capabilities do servidor ----
  // Resposta vai pro localStorage pra Diagnóstico exibir e pra UI
  // condicional (ex: avisar quando ApiKeyEnforced virar true).
  // Falha silenciosa: se offline ou rede ruim, deixa cache antigo.
  // ---- Backup automatico (Onda 8) ----
  // Coleta todas as chaves cdb-* do localStorage e envia pro servidor.
  // Auto-trigger 1x/dia (rastreado em cdb-last-backup-at). Manual via
  // Diagnostico. Servidor mantem os 7 ultimos por device.
  const LAST_BACKUP_KEY = 'cdb-last-backup-at';
  const BACKUP_INTERVAL_MS = 24 * 60 * 60 * 1000; // 24h

  function _collectSnapshot() {
    const snap = {};
    try {
      for (let i = 0; i < localStorage.length; i++) {
        const k = localStorage.key(i);
        if (k && k.startsWith('cdb-')) {
          // Pula sensiveis: api-key (do pairing) e bt-trail (debug verboso).
          if (k === 'cdb-pairing' || k === 'cdb-bt-trail') continue;
          snap[k] = localStorage.getItem(k);
        }
      }
    } catch (e) {}
    return snap;
  }

  async function uploadBackup(note) {
    if (syncHeldForImport()) throw new Error('Confira a loja dos dados importados antes de enviar backup ao servidor.');
    if (!navigator.onLine) throw new Error('sem rede');
    if (!getApiKey()) throw new Error('nao pareado');
    const snap = _collectSnapshot();
    const json = JSON.stringify({
      schema: 'cdb-backup-v1',
      capturedAt: Date.now(),
      deviceId,
      // #3638: a loja em que o aparelho estava na hora da captura. O backup nao tem coluna de loja,
      // e aparelho que troca de loja (switchLoja) mantem os backups da loja antiga: sem isso, a copia
      // de impressora de uma loja poderia aparecer na outra. Backup antigo nao tem o campo e por isso
      // nao serve de origem de copia.
      lojaId: (loadPairing() || {}).lojaId || null,
      data: snap
    });
    const url = API_BASE_URL + API_PREFIX + '/devices/me/backup';
    const ctrl = new AbortController();
    const timeoutId = setTimeout(() => ctrl.abort(), 30000);
    let resp;
    try {
      resp = await fetch(url, {
        method: 'POST',
        headers: baseHeaders({ 'Content-Type': 'application/json' }),
        body: JSON.stringify({
          snapshotJson: json,
          bundleVersion: (window.__BUNDLE_INFO__ && window.__BUNDLE_INFO__.version) || null,
          operatorName: (window.cdbApp && window.cdbApp.getOperator)
            ? window.cdbApp.getOperator()
            : null,
          note: note || 'auto'
        }),
        signal: ctrl.signal
      });
    } finally { clearTimeout(timeoutId); }
    if (resp.status === 401) { _pairingInvalid = true; throw new Error('pareamento invalidado'); }
    if (!resp.ok) throw new Error('servidor recusou: ' + resp.status);
    const data = await resp.json();
    try { localStorage.setItem(LAST_BACKUP_KEY, String(Date.now())); } catch (e) {}
    return data;
  }

  // Tenta backup automatico se passou >24h desde o ultimo. Falha silenciosa.
  async function maybeAutoBackup() {
    if (syncHeldForImport()) return;
    if (!navigator.onLine) return;
    if (!getApiKey()) return;
    if (_pairingInvalid) return;
    let last = 0;
    try { last = parseInt(localStorage.getItem(LAST_BACKUP_KEY) || '0', 10) || 0; } catch (e) {}
    if (Date.now() - last < BACKUP_INTERVAL_MS) return;
    try {
      await uploadBackup('auto');
      console.log('[backup] auto OK');
    } catch (e) {
      try { console.warn('[backup] auto falhou:', e && e.message); } catch (_) {}
    }
  }

  // ---- Backup local em arquivo (offline-first) ----
  // Escreve snapshot JSON em pasta Documents do dispositivo, NAO depende de
  // servidor nem de rede. Sobrevive ao app crashar ou WebView limpar cache.
  // Em Android com Capacitor Filesystem v6, Directory.Documents usa scoped
  // storage e nao requer permissao runtime. Em Android 11+ o arquivo eh
  // criado em /storage/emulated/0/Documents/casa-da-baba/, visivel ao usuario
  // pelo gerenciador de arquivos e (na maioria dos OEMs) preservado mesmo
  // apos uninstall do app.
  //
  // Retorna { ok: bool, uri?: string, reason?: string }. Falha silenciosa
  // — nunca interrompe trabalho do operador.
  const LOCAL_BACKUP_DIR = 'casa-da-baba';
  const LOCAL_BACKUP_FILE = LOCAL_BACKUP_DIR + '/backup-latest.json';
  const LAST_LOCAL_BACKUP_KEY = 'cdb-last-local-backup-at';

  function _getFilesystemPlugin() {
    try {
      var Cap = window.Capacitor;
      if (!Cap || !Cap.Plugins) return null;
      return Cap.Plugins.Filesystem || null;
    } catch (e) { return null; }
  }

  // Plugin custom (Java) que escreve em MediaStore Documents/Downloads
  // PUBLICOS — sobrevive uninstall do app. Em ultima instancia, oferece
  // SAF picker pro user selecionar arquivo manualmente.
  function _getPublicBackupPlugin() {
    try {
      var Cap = window.Capacitor;
      if (!Cap || !Cap.Plugins) return null;
      return Cap.Plugins.PublicBackup || null;
    } catch (e) { return null; }
  }

  function _buildBackupPayload(note) {
    return {
      schema: 'cdb-backup-v1',
      capturedAt: Date.now(),
      capturedAtIso: new Date().toISOString(),
      deviceId: deviceId,
      bundleVersion: (window.__BUNDLE_INFO__ && window.__BUNDLE_INFO__.version) || null,
      operatorName: (window.cdbApp && window.cdbApp.getOperator)
        ? window.cdbApp.getOperator()
        : null,
      note: note || 'auto',
      data: _collectSnapshot()
    };
  }

  async function localBackupToFile(note) {
    var json = JSON.stringify(_buildBackupPayload(note));

    // Estimativa de espaco: so aviso (#2877). StorageEstimate mede a quota da
    // origin, nao o disco do aparelho; abortar aqui travava o envio da fila
    // (#2184) mesmo com disco livre. Quem decide e a gravacao real abaixo.
    var falhas = [];
    try {
      if (navigator.storage && navigator.storage.estimate) {
        var est = await navigator.storage.estimate();
        if (est && typeof est.quota === 'number' && typeof est.usage === 'number') {
          var livre = est.quota - est.usage;
          if (livre < Math.max(json.length * 4, 1024 * 1024)) {
            console.warn('[localBackup] estimativa de espaco baixa (livre=' + livre + 'B). Tentando gravar.');
            falhas.push('estimativa: livre=' + livre + 'B');
          }
        }
      }
    } catch (_) { /* nao bloqueia se API indisponivel */ }

    var anyOk = false;
    var details = { publicUris: null, scopedUri: null, internalUri: null };

    // CAMINHO 1 (PRIORITARIO): MediaStore publico via plugin custom.
    // Sobrevive uninstall — esse e o ponto crucial.
    var PB = _getPublicBackupPlugin();
    if (PB) {
      try {
        var pubRes = await PB.writePublicBackup({
          filename: 'backup-latest.json',
          json: json
        });
        details.publicUris = {
          documents: pubRes && pubRes.documentsUri,
          downloads: pubRes && pubRes.downloadsUri
        };
        anyOk = true;
        console.log('[localBackup] publico OK', details.publicUris);
      } catch (e) {
        console.warn('[localBackup] publico falhou:', e && e.message);
        falhas.push('publico: ' + _mensagemDeErro(e));
      }
    }

    // CAMINHO 2 (defensa em profundidade): Filesystem scoped do app.
    // NAO sobrevive uninstall, mas protege contra crash do WebView, limpeza
    // de cache, etc. Roda mesmo se o plugin custom estiver fora do APK
    // (compatibilidade com versoes antigas).
    var FS = _getFilesystemPlugin();
    if (FS) {
      try {
        var res = await FS.writeFile({
          path: LOCAL_BACKUP_FILE,
          data: json,
          directory: 'DOCUMENTS',
          encoding: 'utf8',
          recursive: true
        });
        details.scopedUri = res && res.uri;
        anyOk = true;
      } catch (e) {
        console.warn('[localBackup] scoped falhou:', e && e.message);
        falhas.push('documents: ' + _mensagemDeErro(e));
      }
    }

    // CAMINHO 3 (#2877): memoria interna do app (Directory.Data). So quando
    // os anteriores falharam. Nao precisa de permissao nem de MediaStore, e
    // garante que o backup pre-sync (#2184) nao trave a fila para sempre.
    if (!anyOk && FS) {
      try {
        var resInterno = await FS.writeFile({
          path: LOCAL_BACKUP_FILE,
          data: json,
          directory: 'DATA',
          encoding: 'utf8',
          recursive: true
        });
        details.internalUri = resInterno && resInterno.uri;
        anyOk = true;
        console.log('[localBackup] memoria interna OK', details.internalUri);
      } catch (e) {
        console.warn('[localBackup] memoria interna falhou:', e && e.message);
        falhas.push('interno: ' + _mensagemDeErro(e));
      }
    }

    if (anyOk) {
      try { localStorage.setItem(LAST_LOCAL_BACKUP_KEY, String(Date.now())); } catch (e) {}
      return { ok: true, details: details, avisos: falhas };
    }
    return { ok: false, reason: 'no-storage-available', falhas: falhas };
  }

  function _mensagemDeErro(e) {
    var m = (e && (e.message || e.code)) || String(e);
    return String(m).slice(0, 200);
  }

  // Le backup local existente. Retorna o JSON parseado ou null.
  // Usado no boot pra detectar reinstalacao + oferecer restore.
  // Tenta MediaStore publico primeiro (sobrevive uninstall), fallback Filesystem.
  async function readLocalBackup() {
    // CAMINHO 1: MediaStore publico — funciona se mesmo install, e em alguns
    // OEMs Android tambem apos reinstall (depende do MediaStore preservar
    // entries do uninstall).
    var PB = _getPublicBackupPlugin();
    if (PB) {
      try {
        var res = await PB.readPublicBackup({ filename: 'backup-latest.json' });
        if (res && res.found && res.content) {
          var parsed = JSON.parse(res.content);
          if (parsed && parsed.schema === 'cdb-backup-v1' && parsed.data) {
            return parsed;
          }
        }
      } catch (e) {
        console.warn('[readLocalBackup] publico falhou:', e && e.message);
      }
    }

    // CAMINHO 2: scoped storage — pode nao existir apos reinstall em Android 11+,
    // mas funciona pra recovery de crash do WebView no mesmo install.
    var FS = _getFilesystemPlugin();
    if (FS) {
      try {
        var res2 = await FS.readFile({
          path: LOCAL_BACKUP_FILE,
          directory: 'DOCUMENTS',
          encoding: 'utf8'
        });
        if (res2 && res2.data) {
          var parsed2 = JSON.parse(res2.data);
          if (parsed2 && parsed2.schema === 'cdb-backup-v1' && parsed2.data) {
            return parsed2;
          }
        }
      } catch (e) {
        // Silencioso — arquivo nao existe.
      }
    }
    return null;
  }

  // ---- A5: deteccao de reinstalacao + oferta de restore ----
  // Em Android, quando o usuario desinstala/reinstala o APK, o localStorage
  // do WebView eh limpo — todos os dados de negocio (pedidos, lotes, caixa)
  // somem. Antes desta entrega o operador descobria isso somente quando
  // notava o app vazio (e ai a fila ja era perdida tambem).
  //
  // Agora: no boot, se nao houver dados de negocio E houver backup local
  // preservado em MediaStore publico (que SOBREVIVE a uninstall em muitos
  // OEMs Android), dispara o evento window 'cdb-restore-prompt' com payload
  // do backup. O index.html escuta esse evento e mostra modal pro operador
  // confirmar o restore. Sem confirmacao explicita, dados nao sao escritos
  // — operador pode optar por comecar zerado se a perda foi intencional.
  function _localStorageHasBusinessData() {
    // Boot pos-reinstall = sem chaves de negocio (ou apenas '[]' vazio).
    // cdb-device-id pode existir pq foi recriado no getDeviceId() acima,
    // entao ignoramos. Mesmo pra cdb-pwa-installed-version e cdb-pairing.
    const businessKeys = [
      'cdb-products', 'cdb-orders', 'cdb-clients',
      'cdb-batches', 'cdb-cash', 'cdb-cash-closings'
    ];
    for (let i = 0; i < businessKeys.length; i++) {
      const v = localStorage.getItem(businessKeys[i]);
      if (v && v !== '[]' && v !== 'null' && v !== '{}') return true;
    }
    return false;
  }

  async function maybeOfferRestoreOnReinstall() {
    try {
      if (_localStorageHasBusinessData()) return; // boot normal
      const backup = await readLocalBackup();
      if (!backup || !backup.data) return;
      try { console.log('[restore] backup local detectado pos-reinstall — emitindo cdb-restore-prompt'); } catch (_) {}
      try {
        window.dispatchEvent(new CustomEvent('cdb-restore-prompt', {
          detail: {
            backup: backup,
            capturedAt: backup.capturedAt || null,
            capturedAtIso: backup.capturedAtIso || null,
            deviceId: backup.deviceId || null,
            source: 'local-mediastore'
          }
        }));
      } catch (_) {}
    } catch (e) {
      try { console.warn('[restore] maybeOfferRestoreOnReinstall falhou:', e && e.message); } catch (_) {}
    }
  }

  // Aplica o snapshot do backup escrevendo as chaves cdb-* no localStorage.
  // index.html chama isto apos o operador confirmar no modal de restore.
  // Forca reload em seguida pra que o app re-hidrate de cdb-* e reflita
  // os dados restaurados. Retorna { restored: number, skipped: number }.
  function applyBackupSnapshot(backup) {
    if (!backup || !backup.data || typeof backup.data !== 'object') {
      throw new Error('backup invalido');
    }
    let restored = 0, skipped = 0;
    const data = backup.data;
    Object.keys(data).forEach(k => {
      if (k.indexOf('cdb-') !== 0) { skipped++; return; }
      // Nunca sobrescrever pairing nem device-id no restore — se este device
      // foi re-pareado depois do backup, o pairing atual eh o correto.
      if (k === 'cdb-pairing' || k === 'cdb-device-id') { skipped++; return; }
      try {
        localStorage.setItem(k, String(data[k]));
        restored++;
      } catch (e) { skipped++; }
    });
    return { restored, skipped };
  }

  // ULTIMA LINHA DE DEFESA: SAF picker. Em Android 11+ apos reinstall, o
  // app perde ownership dos arquivos publicos que ele criou. SAF deixa o
  // user selecionar manualmente o arquivo (`backup-latest.json` ou backup
  // exportado mais antigo) e o sistema concede acesso temporario.
  async function pickBackupViaSAF() {
    var PB = _getPublicBackupPlugin();
    if (!PB) return null;
    try {
      var res = await PB.pickBackupFile();
      if (!res || res.cancelled || !res.content) return null;
      var parsed = JSON.parse(res.content);
      // Aceita 2 formatos: cdb-backup-v1 (auto) e o do exportBackup manual
      // (que tem .state e .localStorage). Devolve normalizado pra
      // applySnapshot saber o que fazer.
      if (parsed && parsed.schema === 'cdb-backup-v1' && parsed.data) {
        return { kind: 'snapshot', filename: res.filename, payload: parsed };
      }
      if (parsed && parsed.appId === 'casa-da-baba' && parsed.state) {
        return { kind: 'export', filename: res.filename, payload: parsed };
      }
      // Fallback: aceita objeto plano de chaves cdb-* (snapshot direto)
      if (parsed && typeof parsed === 'object') {
        var keys = Object.keys(parsed);
        if (keys.some(function (k) { return k.startsWith('cdb-'); })) {
          return {
            kind: 'snapshot',
            filename: res.filename,
            payload: { schema: 'cdb-backup-v1', data: parsed, capturedAt: Date.now() }
          };
        }
      }
      return null;
    } catch (e) {
      console.warn('[pickBackupViaSAF]', e);
      return null;
    }
  }

  // Throttled: chamado apos mutacoes (criar pedido, fechar caixa, etc).
  // Min 60s entre escritas pra nao martelar IO em rajadas de operacao.
  var _localBackupTimer = null;
  var LOCAL_BACKUP_MIN_INTERVAL = 60 * 1000;
  var _ultimaAcaoLocal = 0;
  function scheduleLocalBackup(reason, espera) {
    if (!espera) _ultimaAcaoLocal = Date.now();
    if (_localBackupTimer) return;
    _localBackupTimer = setTimeout(function () {
      _localBackupTimer = null;
      var last = 0;
      try { last = parseInt(localStorage.getItem(LAST_LOCAL_BACKUP_KEY) || '0', 10) || 0; } catch (e) {}
      if (last > Date.now()) last = 0; // relógio voltou ou valor restaurado: grava já
      if (last >= _ultimaAcaoLocal) return; // o pre-sync (ou outra gravação) já levou a ação
      var falta = LOCAL_BACKUP_MIN_INTERVAL - (Date.now() - last);
      // #3257: dentro do intervalo mínimo, reagenda para o fim dele. Antes a última ação da
      // rajada ficava fora do arquivo até a próxima ação.
      if (falta > 0) { scheduleLocalBackup(reason, falta); return; }
      localBackupToFile(reason || 'mutation').catch(function () {});
    }, espera || 5000);
  }

  // ---- Dado só neste aparelho (#3257) ----
  // Dado sem cópia no servidor: o health check avisa. Produtos e clientes não contam (o PWA
  // semeia exemplos); pedido, caixa, lote ou fila contam.
  var FILA_ANTIGA_MS = 24 * 60 * 60 * 1000;
  function dadoSoNoAparelho(e) {
    var fila = e.fila || [];
    var n = fila.length;
    function plural(q, um, varios) { return q + ' ' + (q === 1 ? um : varios); }
    if (!e.pareado && (n > 0 || e.pedidos > 0 || e.caixa > 0 || e.lotes > 0))
      return { motivo: 'sem-pareamento', mensagem: 'Estes dados existem só neste aparelho: ele não está conectado ao servidor. Em Diagnóstico, exporte um backup ou conecte o aparelho.' };
    if (e.pareamentoInvalido && n > 0)
      return { motivo: 'pareamento-invalido', mensagem: 'O servidor não reconhece mais este aparelho. ' + plural(n, 'alteração está', 'alterações estão') + ' só aqui. Conecte o aparelho de novo.' };
    if (e.retidoPorImportacao && n > 0)
      return { motivo: 'importacao-retida', mensagem: 'O envio está parado até você conferir a loja dos dados importados. ' + plural(n, 'alteração está', 'alterações estão') + ' só neste aparelho.' };
    // Recusadas e conflitos ficam fora: não há tela para resolver, e o alerta seria permanente.
    var antigas = fila.filter(function (m) { var t = m && (m.createdAt || m.ts); return t && e.agora - t > FILA_ANTIGA_MS; }).length;
    if (antigas > 0)
      return { motivo: 'fila-antiga', mensagem: plural(antigas, 'alteração está', 'alterações estão') + ' só neste aparelho há mais de um dia. Conecte à internet para enviar.' };
    return null;
  }

  async function avaliarDadoSoNoAparelho() {
    try { await localReady; } catch (e) {}
    function conta(chave) {
      try { var v = JSON.parse(localStorage.getItem(chave) || '[]'); return Array.isArray(v) ? v.length : 0; } catch (e) { return 0; }
    }
    var pairing = loadPairing();
    return dadoSoNoAparelho({
      agora: Date.now(), pareado: !!(pairing && pairing.apiKey), pareamentoInvalido: _pairingInvalid,
      retidoPorImportacao: syncHeldForImport(), fila: loadQueue(),
      pedidos: conta('cdb-orders'), caixa: conta('cdb-cash'), lotes: conta('cdb-batches')
    });
  }

  // ---- Multi-loja (Onda 6) ----
  // App pareado pode trocar de loja sem re-parear. Empresa fixa (vem
  // do pareamento original); só lojaId muda. Após trocar, força flush
  // + pull pra alinhar dados da loja nova (estoque, pedidos, etc).
  async function listLojasDisponiveis() {
    if (!navigator.onLine) throw new Error('sem rede');
    if (!getApiKey()) throw new Error('nao pareado');
    const url = API_BASE_URL + API_PREFIX + '/devices/me/lojas-disponiveis';
    const ctrl = new AbortController();
    const timeoutId = setTimeout(() => ctrl.abort(), 10000);
    try {
      const resp = await fetch(url, { headers: baseHeaders(), signal: ctrl.signal });
      if (resp.status === 401) { _pairingInvalid = true; throw new Error('pareamento invalidado'); }
      if (!resp.ok) throw new Error('servidor recusou: ' + resp.status);
      return await resp.json();
    } finally { clearTimeout(timeoutId); }
  }

  // #2209 (F4): regra de impressão da loja do pareamento, por GET api/mobile/impressao. O servidor
  // acha a loja pela chave do aparelho; aqui só se confere que a resposta é da loja pareada. Sem
  // rede, 404 ou resposta de outra loja, fica a regra guardada; a loja sem regra (null) volta ao
  // padrão do aparelho. Uma busca por vez e no máximo uma a cada 10 min, salvo forcar; a que
  // falhou tenta de novo em 1 min. A forçada durante outra espera a outra acabar e busca de novo,
  // para a troca de loja não ficar com a resposta da loja antiga.
  const REGRA_IMPRESSAO_KEY = 'cdb-regra-impressao.v1';
  const REGRA_IMPRESSAO_INTERVALO_MS = 10 * 60 * 1000;
  const REGRA_IMPRESSAO_RETRY_MS = 60 * 1000;
  let _regraImpressaoProxima = 0;
  let _regraImpressaoPromise = null;
  function esquecerRegraImpressao() {
    _regraImpressaoProxima = 0;
    try { localStorage.removeItem(REGRA_IMPRESSAO_KEY); } catch (_) {}
  }
  function atualizarRegraImpressao(opts) {
    const forcar = !!(opts && opts.forcar);
    if (_regraImpressaoPromise) return forcar ? _regraImpressaoPromise.then(() => atualizarRegraImpressao(opts)) : _regraImpressaoPromise;
    if (!forcar && Date.now() < _regraImpressaoProxima) return Promise.resolve(false);
    _regraImpressaoProxima = Date.now() + REGRA_IMPRESSAO_RETRY_MS;
    _regraImpressaoPromise = _buscarRegraImpressao()
      .then(ok => { if (ok) _regraImpressaoProxima = Date.now() + REGRA_IMPRESSAO_INTERVALO_MS; return ok; })
      .catch(e => { console.warn('[impressao] regra da loja:', e && e.message); return false; })
      .finally(() => { _regraImpressaoPromise = null; });
    return _regraImpressaoPromise;
  }
  async function _buscarRegraImpressao() {
    const pareamento = loadPairing();
    if (!pareamento || !pareamento.apiKey || !pareamento.lojaId) return false;
    // A loja é a do pareamento de agora, não a do começo da busca: o switchLoja pode trocá-la no meio.
    const mesmaLoja = id => { const atual = loadPairing(); return !!(atual && atual.lojaId) && String(id || '').toLowerCase() === String(atual.lojaId).toLowerCase(); };
    try {
      const guardada = JSON.parse(localStorage.getItem(REGRA_IMPRESSAO_KEY) || 'null');
      if (guardada && guardada.lojaId && !mesmaLoja(guardada.lojaId)) localStorage.removeItem(REGRA_IMPRESSAO_KEY);
    } catch (_) {}
    const ctrl = typeof AbortController === 'function' ? new AbortController() : null;
    const limite = ctrl ? setTimeout(() => ctrl.abort(), 10000) : null;
    let resp;
    try {
      // #2321: a carga chama antes do login Google; baseHeaders() então sai sem a chave e o servidor responde 401.
      // A chave é a do pareamento, a mesma credencial do aparelho nas outras chamadas mobile.
      resp = await fetch(API_BASE_URL + API_PREFIX + '/impressao', { method: 'GET', headers: { 'X-Device-Id': deviceId, 'X-Mobile-Api-Key': pareamento.apiKey }, signal: ctrl ? ctrl.signal : undefined });
    } finally { if (limite) clearTimeout(limite); }
    if (!resp || !resp.ok) return false;
    const corpo = await resp.json();
    const d = corpo && corpo.data;
    if (!d || !mesmaLoja(d.lojaId)) return false;
    if (d.impressao == null) { localStorage.removeItem(REGRA_IMPRESSAO_KEY); return true; }
    const I = window.cdbImpressoras;
    if (!I || typeof I.normalizarRegra !== 'function') return false;
    localStorage.setItem(REGRA_IMPRESSAO_KEY, JSON.stringify(Object.assign({}, I.normalizarRegra(d.impressao),
      { lojaId: d.lojaId, versao: d.versao, alteradoEm: d.alteradoEm || null })));
    return true;
  }

  // #3638: perfil de impressora que outro aparelho da loja guardou no backup. Só leitura, e só
  // quando o operador pede na tela: nada se aplica sozinho, porque a impressora é deste aparelho.
  async function _lerCopiaDeImpressoras(rota) {
    const pareamento = loadPairing();
    if (!pareamento || !pareamento.apiKey) throw new Error('nao pareado');
    if (!navigator.onLine) throw new Error('sem rede');
    const ctrl = typeof AbortController === 'function' ? new AbortController() : null;
    const limite = ctrl ? setTimeout(() => ctrl.abort(), 15000) : null;
    let resp;
    try {
      resp = await fetch(API_BASE_URL + API_PREFIX + rota, {
        method: 'GET',
        headers: { 'X-Device-Id': deviceId, 'X-Mobile-Api-Key': pareamento.apiKey },
        signal: ctrl ? ctrl.signal : undefined
      });
    } finally { if (limite) clearTimeout(limite); }
    if (resp && resp.status === 404) return null;
    if (!resp || !resp.ok) throw new Error('servidor respondeu ' + (resp ? resp.status : 'nada'));
    const corpo = await resp.json();
    return corpo && corpo.data !== undefined ? corpo.data : null;
  }

  function listarCopiasDeImpressoras() {
    return _lerCopiaDeImpressoras('/impressoras/copias').then(d => (Array.isArray(d) ? d : []));
  }

  function lerCopiaDeImpressoras(outroDeviceId) {
    if (!outroDeviceId) throw new Error('aparelho obrigatorio');
    return _lerCopiaDeImpressoras('/impressoras/copias/' + encodeURIComponent(outroDeviceId));
  }

  async function switchLoja(lojaId) {
    if (!navigator.onLine) throw new Error('sem rede');
    if (!getApiKey()) throw new Error('nao pareado');
    if (!lojaId) throw new Error('lojaId obrigatorio');
    if (lojaId !== loadPairing()?.lojaId) guardPilotContextChange();

    // Pre-drain: se fila tem mutations pendentes, drenar ANTES do switch.
    // Sem isto, mutations da loja antiga sobem APOS o POST switch-loja e
    // sao atribuidas (pelo servidor) ao pairing atual = loja nova. Drama
    // silencioso de cross-loja: vendas/lotes da loja A aparecem na loja B.
    // Drenagem tem cap de 40s (5x8s); se nao drenar, aborta com erro claro
    // pra o operador decidir (conectar rede melhor / esperar / cancelar).
    const pendingBefore = loadQueue().length;
    if (pendingBefore > 0) {
      const drainResult = await drainQueueWithBackoff(5, 8000);
      if (!drainResult.drained) {
        throw new Error(
          'Fila tem ' + drainResult.remaining + ' mutacao(oes) pendente(s) da loja atual. ' +
          'Conecte a uma rede estavel e tente sincronizar antes de trocar de loja.'
        );
      }
    }

    const url = API_BASE_URL + API_PREFIX + '/devices/me/switch-loja';
    const ctrl = new AbortController();
    const timeoutId = setTimeout(() => ctrl.abort(), 10000);
    let resp;
    try {
      resp = await fetch(url, {
        method: 'POST',
        headers: baseHeaders({ 'Content-Type': 'application/json' }),
        body: JSON.stringify({ lojaId }),
        signal: ctrl.signal
      });
    } finally { clearTimeout(timeoutId); }
    if (resp.status === 401) { _pairingInvalid = true; throw new Error('pareamento invalidado'); }
    if (!resp.ok) {
      let msg = 'falha ao trocar loja';
      try { const e = await resp.json(); const m = motivoDoErro(e); if (m) msg = m; } catch (_) {}
      throw new Error(msg);
    }
    const data = await resp.json();
    // Atualiza pairing local com nova loja
    if (data.changed) {
      const p = loadPairing();
      if (p) {
        p.lojaId = data.lojaId;
        p.label = p.label; // preserva
        savePairing(p);
      }
      // #2209: a regra de impressão era da loja antiga; a da nova vem logo depois do pull.
      esquecerRegraImpressao();
      // #1474: loja nova = pull completo, nao a partir do cursor da antiga.
      resetPullCursor();
      // Drena fila atual + pega dados da loja nova
      try { await flush(); } catch (_) {}
      try { await pull(); } catch (_) {}
      atualizarRegraImpressao({ forcar: true });
      // Reinicia SSE pra pegar grupo da nova loja
      try { stopRealtime(); startRealtime(); } catch (_) {}
    }
    return data;
  }

  // ---- Realtime via SSE (Onda 5) ----
  // Conecta no /api/mobile/operation/stream?apiKey=... e escuta eventos
  // server-pushed. Quando outro device da mesma loja sincroniza, recebe
  // evento mutations-applied e faz pull imediato (sem esperar 30s).
  //
  // FAIL-SAFE: se servidor offline / pairing inválido / browser sem
  // EventSource, app continua funcionando com polling 30s normal.
  // Reconnect com backoff exponencial em caso de drop. O reconnect nativo
  // do EventSource é ~1s — em servidor down isso vira 3600 reconnects/h por
  // device. Aqui fechamos no onerror e religamos com 2s → 30s, e ainda
  // abortamos depois de 8 falhas consecutivas (polling 30s segue como
  // fallback até o usuário voltar pro app).
  //
  // Auth: pedimos um token JWT efemero (5min) via POST /operation/sse-token
  // com header X-Mobile-Api-Key, e usamos esse token na URL do EventSource.
  // Antes a apiKey ia direto na URL — ficava em log de proxy, historico de
  // browser, telemetria. Servidor velho sem o endpoint cai no fallback de
  // ?apiKey= legado.
  let _sseSource = null;
  let _sseRetryCount = 0;
  let _sseRetryTimer = null;
  const SSE_MAX_RETRIES = 8;

  async function fetchSseToken() {
    const apiKey = getApiKey();
    if (!apiKey) return null;
    try {
      const ctrl = new AbortController();
      const timeoutId = setTimeout(() => ctrl.abort(), 8000);
      let resp;
      try {
        resp = await fetch(API_BASE_URL + API_PREFIX + '/operation/sse-token', {
          method: 'POST',
          headers: baseHeaders({ 'Content-Type': 'application/json' }),
          body: '{}',
          signal: ctrl.signal,
        });
      } finally { clearTimeout(timeoutId); }
      if (!resp.ok) return null;
      const data = await resp.json();
      return (data && typeof data.token === 'string' && data.token) ? data.token : null;
    } catch (_) {
      return null;
    }
  }

  async function startRealtime() {
    if (syncHeldForImport() || (window.CDB_CONFIG?.isPilot && !getApiKey())) return;
    if (_sseSource) return; // já conectado
    if (!navigator.onLine) return;
    if (typeof EventSource === 'undefined') return; // browser sem suporte
    const apiKey = getApiKey();
    if (!apiKey) return; // só pareados

    // Tenta token efemero. Se servidor antigo (404) ou rede falha, cai no
    // fallback ?apiKey= pra nao perder realtime durante a transicao.
    const token = await fetchSseToken();
    if (apiKey !== getApiKey()) return;
    const queryParam = token ? ('token=' + encodeURIComponent(token))
                              : ('apiKey=' + encodeURIComponent(apiKey));

    try {
      const url = API_BASE_URL + API_PREFIX + '/operation/stream?' + queryParam;
      _sseSource = new EventSource(url);
      _sseSource.onopen = function () { _sseRetryCount = 0; };
      _sseSource.onmessage = function (ev) {
        try {
          const data = JSON.parse(ev.data);
          if (data && data.type === 'mutations-applied') {
            // Outro device sincronizou — puxa atualizações.
            console.log('[realtime] mutations-applied de', data.originDeviceId);
            pull();
            try {
              window.dispatchEvent(new CustomEvent('cdb-mutations-applied', { detail: data }));
            } catch (_) {}
          } else if (data && data.type === 'command-queued') {
            console.log('[realtime] command-queued', data.commandType);
            fetchAndProcessCommands();
          } else if (data && data.type === 'order.ready') {
            // C4: pedido ficou pronto em outro device — alerta garcom aqui.
            // Custom event pra index.html mostrar UX (toast/beep/badge).
            try {
              window.dispatchEvent(new CustomEvent('cdb-order-ready', { detail: data }));
            } catch (_) {}
            // Notification API: dispara so quando aba/app esta em background
            // (operador no foreground ja viu via UX in-app). Permission
            // tem que ter sido concedida previamente — sem prompt aqui.
            try {
              if (typeof Notification !== 'undefined'
                  && Notification.permission === 'granted'
                  && typeof document !== 'undefined' && document.hidden) {
                const body = (data.clientName ? data.clientName + ' — ' : '')
                  + (data.itemCount || 0) + ' item(s) — R$ ' + (data.total || 0);
                // tag: dedup notificacoes do mesmo pedido (substitui em vez de empilhar)
                new Notification('Pedido pronto', {
                  body: body,
                  tag: 'cdb-order-ready-' + data.orderId,
                  renotify: false
                });
              }
            } catch (_) {}
          }
        } catch (e) {}
      };
      _sseSource.onerror = function () {
        try { _sseSource.close(); } catch (_) {}
        _sseSource = null;
        if (_sseRetryCount >= SSE_MAX_RETRIES) {
          try { console.warn('[realtime] SSE desligado apos', SSE_MAX_RETRIES, 'tentativas — polling segue'); } catch (_) {}
          return;
        }
        const delay = Math.min(2000 * Math.pow(2, _sseRetryCount), 30000);
        _sseRetryCount++;
        if (_sseRetryTimer) clearTimeout(_sseRetryTimer);
        _sseRetryTimer = setTimeout(function () {
          _sseRetryTimer = null;
          startRealtime();
        }, delay);
      };
    } catch (e) {
      try { console.warn('[realtime] startRealtime falhou:', e && e.message); } catch (_) {}
      _sseSource = null;
    }
  }
  function stopRealtime() {
    if (_sseRetryTimer) { clearTimeout(_sseRetryTimer); _sseRetryTimer = null; }
    _sseRetryCount = 0;
    if (_sseSource) {
      try { _sseSource.close(); } catch (e) {}
      _sseSource = null;
    }
  }

  // ---- Comandos remotos (Onda 4) ----
  // Servidor pode enfileirar comandos pra este device (flush_now, pull_now,
  // reload, message). Processamos sempre que online + pareado, depois do
  // ciclo flush+pull. Falha silenciosa pra não interferir offline-first.
  async function fetchAndProcessCommands() {
    if (syncHeldForImport() || (window.CDB_CONFIG?.isPilot && !getApiKey())) return;
    if (!navigator.onLine) return;
    if (_pairingInvalid) return;
    if (!getApiKey()) return; // só pareados recebem comandos
    try {
      const url = API_BASE_URL + API_PREFIX + '/operation/pending-commands';
      const ctrl = new AbortController();
      const timeoutId = setTimeout(() => ctrl.abort(), 10000);
      let resp;
      try {
        resp = await fetch(url, { headers: baseHeaders(), signal: ctrl.signal });
      } finally {
        clearTimeout(timeoutId);
      }
      if (resp.status === 401) { _pairingInvalid = true; return; }
      if (!resp.ok) return;
      const cmds = await resp.json();
      if (!Array.isArray(cmds) || cmds.length === 0) return;
      cmds.forEach(executeRemoteCommand);
    } catch (e) {
      try { console.warn('fetchCommands falhou:', e && e.message); } catch (_) {}
    }
  }

  function executeRemoteCommand(cmd) {
    if (!cmd || !cmd.commandType) return;
    const type = String(cmd.commandType).toLowerCase();
    try {
      if (type === 'flush_now') {
        flush();
      } else if (type === 'pull_now') {
        pull();
      } else if (type === 'reload') {
        // Flush antes de reload pra não perder fila local
        flush().finally(() => setTimeout(() => location.reload(), 800));
      } else if (type === 'message') {
        let text = '(mensagem do gestor)';
        try {
          const p = cmd.payloadJson ? JSON.parse(cmd.payloadJson) : null;
          if (p && p.text) text = String(p.text).slice(0, 200);
        } catch (_) {}
        if (window.cdbApp && typeof window.cdbApp.showToast === 'function') {
          try { window.cdbApp.showToast(text); } catch (_) {}
        } else if (typeof window.showToast === 'function') {
          try { window.showToast(text); } catch (_) {}
        }
      } else if (type === 'pwa_update') {
        // Onda 9 — gestor força atualizacao do bundle pelo painel web.
        // Drena fila antes; trigger com {force:true} limpa caches e reload.
        if (window.CDB_CONFIG?.isPilot) {
          triggerPwaUpdate({ reason: 'remote-command', force: true }).catch(() => {});
        } else {
          flush().finally(() => triggerPwaUpdate({ reason: 'remote-command', force: true }));
        }
      } else if (type === 'clear_cache') {
        // Debug remoto: limpa caches do SW sem reload (operador continua trabalhando).
        try {
          if (typeof caches !== 'undefined' && caches.keys) {
            caches.keys().then(ks => Promise.all(ks.map(k => caches.delete(k)))).catch(() => {});
          }
          const ctrl = navigator.serviceWorker && navigator.serviceWorker.controller;
          if (ctrl) ctrl.postMessage({ type: 'CLEAR_CACHE' });
        } catch (e) {}
      }
    } catch (e) {
      console.warn('Comando remoto falhou:', type, e && e.message);
    }
  }

  // F5: heartbeat enviado junto com pingVersion. Mantem visivel no dashboard de
  // logs qual fracao da frota esta em qual CACHE_VERSION/schema, e o tamanho da
  // fila local. Nao bloqueia o boot; falha silenciosa.
  const HEARTBEAT_INTERVALO_MS = 10 * 60000;
  let _lastHeartbeatAt = 0;

  // #3735: o que este aparelho roda. O cache vem só do instalado: o valor que o servidor devolve em /version não é
  // o que o aparelho tem (o eco escondia aparelho atrasado).
  function versoesDoAparelho() {
    const cfg = window.CDB_CONFIG || {};
    let cacheVersion = null;
    try { cacheVersion = localStorage.getItem('cdb-pwa-installed-version') || null; } catch (_) {}
    return {
      appVersion: cfg.version || null,
      bundleVersion: cfg.bundleVersion || (window.__BUNDLE_INFO__ && window.__BUNDLE_INFO__.version) || null,
      cacheVersion
    };
  }

  // #3735: no ciclo do laço, no máximo 1 a cada 10 min, nunca com pareamento inválido; falha é silenciosa.
  function heartbeatSeVencido() {
    try {
      if (_pairingInvalid || !navigator.onLine || Date.now() - _lastHeartbeatAt < HEARTBEAT_INTERVALO_MS) return;
      let servidor = null;
      try { servidor = JSON.parse(localStorage.getItem('cdb-server-version') || 'null'); } catch (_) {}
      sendHeartbeat(servidor);
    } catch (_) {}
  }

  function sendHeartbeat(versionPayload) {
    if (!navigator.onLine) return;
    try {
      _lastHeartbeatAt = Date.now();
      const versoes = versoesDoAparelho();
      const lastSync = (function () {
        try { return parseInt(localStorage.getItem(LAST_FULL_SYNC_KEY) || '0', 10) || 0; } catch (_) { return 0; }
      })();
      const body = {
        deviceId,
        cacheVersion: versoes.cacheVersion,
        appVersion: versoes.appVersion,
        bundleVersion: versoes.bundleVersion,
        schemaVersion: (versionPayload && versionPayload.MobileSchemaVersion) || 0,
        queueSize: loadQueue().length,
        lastSyncAt: lastSync,
        online: !!navigator.onLine,
        // D2: alerta Diagnostico quando WebView nao tem suporte a Service
        // Worker (cache offline ausente). Sync.js segue funcional.
        degraded: !_swSupported
      };
      fetch(API_BASE_URL + API_PREFIX + '/diagnostics/heartbeat', {
        method: 'POST',
        headers: baseHeaders({ 'Content-Type': 'application/json' }),
        body: JSON.stringify(body),
        keepalive: true
      }).catch(() => {});
    } catch (_) {}
  }

  async function pingVersion() {
    if (!navigator.onLine) return null;
    try {
      const url = API_BASE_URL + API_PREFIX + '/version';
      const ctrl = new AbortController();
      const timeoutId = setTimeout(() => ctrl.abort(), 8000);
      let resp;
      try {
        resp = await fetch(url, { headers: baseHeaders(), signal: ctrl.signal });
      } finally {
        clearTimeout(timeoutId);
      }
      // B3: calibra serverTimeOffset.
      updateServerTimeFromResponse(resp);
      if (!resp.ok) return null;
      const data = await resp.json();
      try {
        localStorage.setItem('cdb-server-version', JSON.stringify({
          fetchedAt: Date.now(),
          ...data
        }));
      } catch (e) {}
      // Onda 9 — auto-update OTA orquestrado pelo servidor.
      // Se PwaCacheVersion mudou desde a ultima instalacao confirmada, dispara
      // update do SW + reload assim que o novo SW assumir controle. Falha
      // silenciosa: app continua funcionando offline com o bundle atual.
      try { await maybeApplyPwaUpdate(data); } catch (e) {}
      // F5: heartbeat best-effort — alimenta dashboard de versao lag por device.
      try { sendHeartbeat(data); } catch (e) {}
      return data;
    } catch (e) {
      // Sem rede / timeout / DNS / TLS — silencioso. PWA continua offline.
      try { console.warn('pingVersion falhou:', e && e.message); } catch (_) {}
      return null;
    }
  }

  // ---- OTA: atualizacao do bundle PWA controlada pelo servidor (Onda 9) ----
  // O backend reporta no /version qual o CACHE_VERSION servido pelo sw.js. O PWA
  // guarda em cdb-pwa-installed-version o ultimo valor que ja viu. Quando o
  // servidor anuncia versao diferente, pedimos pro browser refazer fetch do
  // sw.js (registration.update()): se o conteudo mudou, o navegador instala o
  // novo SW. O install_listener original ja chama skipWaiting() — entao o
  // controllerchange dispara em seguida e o listener no index.html recarrega.
  // Caso o SW novo trave em "waiting" por algum motivo, mandamos SKIP_WAITING
  // explicito como ultimo recurso.
  const PWA_INSTALLED_VERSION_KEY = 'cdb-pwa-installed-version';
  let _pwaUpdating = false;

  // ---- F4: Drenagem segura pré-update + lock persistente + schema gate ----
  //
  // Antes de aplicar SKIP_WAITING + reload garantimos:
  //   1. fila cdb-sync-queue drenada (nao perde venda em curso)
  //   2. backup remoto pre-update feito (defesa contra corrupcao de storage)
  //   3. nenhuma operacao critica em andamento (caixa aberto / venda em curso)
  //
  // cdb-update-in-progress mora no localStorage — sobrevive a reload e impede
  // que um segundo ciclo dispare se o reload do controllerchange demorar.
  const UPDATE_LOCK_KEY = 'cdb-update-in-progress';
  // F10-C-5: TTL reduzido pra 60s + heartbeat 5s. Se app fechar durante OTA,
  // TTL expira rapido e boot seguinte limpa o lock.
  const UPDATE_LOCK_TTL_MS = 60 * 1000;
  const UPDATE_HEARTBEAT_MS = 5000;
  let _updateHeartbeatTimer = null;

  function startUpdateHeartbeat() {
    stopUpdateHeartbeat();
    _updateHeartbeatTimer = setInterval(function () {
      try { localStorage.setItem(UPDATE_LOCK_KEY, String(Date.now())); } catch (_) {}
    }, UPDATE_HEARTBEAT_MS);
  }

  function stopUpdateHeartbeat() {
    if (_updateHeartbeatTimer) {
      clearInterval(_updateHeartbeatTimer);
      _updateHeartbeatTimer = null;
    }
  }

  // F10-C-5: flag que bloqueia enqueues nao-criticas durante OTA.
  let _mutationsBlocked = false;
  const CRITICAL_MUTATION_TYPES = {
    'order.upsert': true, 'order.update': true,
    'cashEntry.upsert': true, 'cashEntry.update': true, 'cashEntry.delete': true,
    'batch.upsert': true, 'batch.update': true,
    'cashClosing.upsert': true,
    // #1520: movimento de estoque descartado nao tem como ser refeito depois.
    'stock.delta': true
  };
  // Schema minimo do servidor que esta versao do PWA requer. Bate com
  // MobileVersionController.mobileSchemaVersion. Bump quando o PWA passar a
  // depender de mutations/comandos novos.
  const PWA_REQUIRED_API_VERSION = 2;

  function acquireUpdateLock() {
    try {
      const raw = localStorage.getItem(UPDATE_LOCK_KEY);
      if (raw) {
        const ts = parseInt(raw, 10) || 0;
        if (Date.now() - ts < UPDATE_LOCK_TTL_MS) return false;
      }
      localStorage.setItem(UPDATE_LOCK_KEY, String(Date.now()));
      return true;
    } catch (e) { return true; }
  }

  function releaseUpdateLock() {
    try { localStorage.removeItem(UPDATE_LOCK_KEY); } catch (e) {}
  }

  function isCriticalOperationActive() {
    try {
      if (localStorage.getItem('cdb-caixa-aberto') === '1') return true;
      if (localStorage.getItem('cdb-venda-em-curso') === '1') return true;
    } catch (e) {}
    return false;
  }

  // Loop ate fila vazia ou tentativas esgotadas. flush() ja tem seu proprio
  // guard (flushing flag); aqui so esperamos entre tentativas e re-checamos
  // o tamanho da fila persistida.
  //
  // Retorna { drained: bool, remaining: number }. Defaults 5x8000ms — antes
  // eram 3x5000ms, insuficiente em rede ruim com fila >100 mutations
  // (cenario observado em frota voltando online junto: tempestade de POSTs
  // no servidor faz flush demorar). 5x8s = 40s no pior caso, ainda cabe
  // dentro da janela aceitavel pra OTA e switchLoja.
  async function drainQueueWithBackoff(maxAttempts, perAttemptMs) {
    maxAttempts = maxAttempts || 5;
    perAttemptMs = perAttemptMs || 8000;
    for (let i = 0; i < maxAttempts; i++) {
      if (loadQueue().length === 0) return { drained: true, remaining: 0 };
      try { await flush(); } catch (e) { /* flush eh defensivo */ }
      await new Promise(r => setTimeout(r, perAttemptMs));
    }
    const remaining = loadQueue().length;
    return { drained: remaining === 0, remaining };
  }

  // Telemetria best-effort do ciclo de update. Em F5 vira POST formal pra
  // /api/mobile/diagnostics/update — por ora envia como erro generico pro
  // endpoint ja existente, com payload estruturado, sem bloquear o update.
  async function logUpdateApplied(info) {
    try {
      if (!getApiKey() || !navigator.onLine) return;
      const body = {
        deviceId,
        category: 'pwa.update.applied',
        oldVersion: getInstalledPwaVersion() || null,
        newVersion: (function () {
          try {
            const sv = JSON.parse(localStorage.getItem('cdb-server-version') || 'null');
            return sv && sv.Ota && sv.Ota.PwaCacheVersion ? sv.Ota.PwaCacheVersion : null;
          } catch (_) { return null; }
        })(),
        queueSize: loadQueue().length,
        drainedOk: !!(info && info.drainedOk),
        backupOk: !!(info && info.backupOk),
        force: !!(info && info.force),
        at: Date.now()
      };
      // Endpoint existente aceita payload livre; em F5 viramos pra rota dedicada.
      fetch(API_BASE_URL + API_PREFIX + '/diagnostics/errors', {
        method: 'POST',
        headers: baseHeaders({ 'Content-Type': 'application/json' }),
        body: JSON.stringify({ message: 'pwa.update', context: body }),
        keepalive: true
      }).catch(() => {});
    } catch (e) {}
  }

  function getInstalledPwaVersion() {
    try { return localStorage.getItem(PWA_INSTALLED_VERSION_KEY) || null; } catch (e) { return null; }
  }

  function setInstalledPwaVersion(v) {
    try { if (v) localStorage.setItem(PWA_INSTALLED_VERSION_KEY, String(v)); } catch (e) {}
  }

  async function maybeApplyPwaUpdate(versionPayload) {
    // No piloto o conteúdo segue o canal OTA do APK, que já checa sozinho; PwaCacheVersion é do Console.
    if (window.CDB_CONFIG?.isPilot) return;
    if (_pwaUpdating) return;
    if (!navigator.serviceWorker || !navigator.serviceWorker.getRegistration) return;

    // F4 Gate: se a API estiver em schema menor do que este PWA requer, NAO
    // atualiza ainda. Render publica os 3 services em momentos diferentes;
    // sem este gate, o PWA novo pode aterrissar antes do API novo e chamar
    // endpoints que ainda nao existem.
    const apiSchema = versionPayload && versionPayload.MobileSchemaVersion;
    if (typeof apiSchema === 'number' && apiSchema < PWA_REQUIRED_API_VERSION) {
      try { console.warn('[OTA] api schema', apiSchema, '< PWA requer', PWA_REQUIRED_API_VERSION, '— adiando update'); } catch (_) {}
      return;
    }

    const remote = versionPayload && versionPayload.Ota && versionPayload.Ota.PwaCacheVersion;
    if (!remote || typeof remote !== 'string') return;

    const installed = getInstalledPwaVersion();
    if (installed === null) {
      // Primeira execucao com Onda 9 — apenas registra a versao corrente; nao
      // dispara update (assumimos que o que esta cached eh o que o servidor servia
      // ate agora; bump real no proximo deploy gera divergencia).
      setInstalledPwaVersion(remote);
      return;
    }
    if (installed === remote) return;

    console.log('[OTA] versao do servidor', remote, 'difere da instalada', installed, '— atualizando');
    await triggerPwaUpdate({ reason: 'version-bump', force: false });
  }

  // Forca atualizacao do bundle PWA: dispara registration.update() e, se o novo
  // SW ficar em waiting, manda SKIP_WAITING. controllerchange listener no
  // index.html cuida do reload. Se {force:true} (comando remoto pwa_update),
  // limpa caches antes pra garantir que ate index.html cacheado seja descartado.
  async function triggerPwaUpdate(opts) {
    if (window.CDB_CONFIG?.isPilot) {
      const updater = window.Capacitor?.Plugins?.PilotUpdater;
      return updater?.check ? updater.check() : { prepared: false, reason: 'updater-unavailable' };
    }
    opts = opts || {};
    if (_pwaUpdating) return;

    // F4: operacao critica em andamento? Adia 5min (a nao ser que force).
    if (!opts.force && isCriticalOperationActive()) {
      try { console.log('[OTA] caixa/venda em andamento — adiando update por 5min'); } catch (_) {}
      setTimeout(() => triggerPwaUpdate(opts), 5 * 60 * 1000);
      return;
    }

    // F4: lock persistente em localStorage — sobrevive a reload e impede
    // re-entry quando o controllerchange demora pra acontecer.
    if (!acquireUpdateLock()) {
      try { console.log('[OTA] update lock ja segurado — ignorando trigger'); } catch (_) {}
      return;
    }

    _pwaUpdating = true;
    // F10-C-5: bloqueia mutations nao-criticas + heartbeat
    _mutationsBlocked = true;
    localStorage.setItem('cdb-mutations-blocked', 'true');
    startUpdateHeartbeat();
    try {
      if (window.cdbApp && typeof window.cdbApp.showToast === 'function') {
        window.cdbApp.showToast('Atualizando — aguarde 10s...', 'info');
      }
    } catch (_) {}

    let drainedOk = false;
    let drainRemaining = 0;
    let backupOk = false;
    try {
      // F4: 1) drena a fila antes de aplicar (anti-perda de venda).
      const drainResult = await drainQueueWithBackoff(5, 8000);
      drainedOk = drainResult.drained;
      drainRemaining = drainResult.remaining;
      if (!drainedOk && !opts.force) {
        try { console.warn('[OTA] fila com', drainRemaining, 'pendencias — postergando update 5min'); } catch (_) {}
        releaseUpdateLock();
        _pwaUpdating = false;
        setTimeout(() => triggerPwaUpdate(opts), 5 * 60 * 1000);
        return;
      }

      // F4: 2) backup remoto pre-update (defesa em profundidade).
      try {
        if (getApiKey() && navigator.onLine) {
          await uploadBackup('pre-update');
          backupOk = true;
        }
      } catch (e) {
        try { console.warn('[OTA] backup pre-update falhou:', e && e.message); } catch (_) {}
      }

      // D1: se device pareado mas backup falhou (e nao e' force), adia.
      // Pareado + online + backup falhando indica problema transitorio
      // (servidor instavel, rede ruim, quota). SE este OTA corromper o
      // localStorage e nao houver snapshot recente, perda potencial. O
      // commando remoto pwa_update com force:true ignora esse gate pra
      // dar ao gestor controle manual em casos extremos. Devices nao
      // pareados nao tentam backup, entao prosseguem normalmente.
      if (getApiKey() && !backupOk && !opts.force) {
        try { console.warn('[OTA] backup pre-update falhou em device pareado — postergando update 5min'); } catch (_) {}
        releaseUpdateLock();
        _pwaUpdating = false;
        setTimeout(() => triggerPwaUpdate(opts), 5 * 60 * 1000);
        return;
      }

      // F4: 3) telemetria do ciclo (best-effort).
      try { logUpdateApplied({ drainedOk, backupOk, force: !!opts.force }); } catch (_) {}

      const reg = await navigator.serviceWorker.getRegistration();
      if (!reg) {
        if (opts.force) location.reload();
        return;
      }

      if (opts.force) {
        // Limpa caches por dois caminhos: API direta da window (suficiente quando
        // o SW responde) e via mensagem ao SW (caminho oficial). Ambos best-effort.
        try {
          if (typeof caches !== 'undefined' && caches.keys) {
            const ks = await caches.keys();
            await Promise.all(ks.map(k => caches.delete(k).catch(() => {})));
          }
        } catch (e) {}
        try {
          const ctrl = navigator.serviceWorker.controller;
          if (ctrl) ctrl.postMessage({ type: 'CLEAR_CACHE' });
        } catch (e) {}
      }

      try { await reg.update(); } catch (e) { console.warn('[OTA] reg.update() falhou', e); }

      // Se ja existe um SW novo aguardando (waiting), pede skipWaiting.
      if (reg.waiting) {
        try { reg.waiting.postMessage({ type: 'SKIP_WAITING' }); } catch (e) {}
      }

      // Se a versao remota foi passada e nao havia waiting, marca a remota como
      // installed agora pra evitar loop de update enquanto o browser instala.
      // Caso o reload do controllerchange nao dispare (sem SW novo), o estado
      // local fica consistente.
      try {
        const sv = JSON.parse(localStorage.getItem('cdb-server-version') || 'null');
        if (sv && sv.Ota && sv.Ota.PwaCacheVersion) {
          setInstalledPwaVersion(sv.Ota.PwaCacheVersion);
        }
      } catch (e) {}

      // Force: garantia final de reload depois de um delay curto.
      if (opts.force) {
        setTimeout(() => { try { location.reload(); } catch (e) {} }, 1500);
      }
    } finally {
      // Libera os locks depois de um pequeno tempo — evita reentry mas nao trava
      // pra sempre se o reload nao acontecer. Tambem libera o lock persistente
      // (cdb-update-in-progress) caso a pagina nao recarregue (ex: registration
      // ja era nula). Em fluxo normal o reload limpa tudo via TTL.
      setTimeout(() => {
        _pwaUpdating = false;
        _mutationsBlocked = false;
        try { localStorage.removeItem('cdb-mutations-blocked'); } catch (_) {}
        stopUpdateHeartbeat();
        releaseUpdateLock();
      }, 5000);
    }
  }

  // ---- Auto-provisionamento via token compartilhado ----
  // APK pre-configurado (Casa da Baba) embute o secret no config.js. No
  // primeiro boot o sync.js troca o secret por apiKey + contexto via
  // POST /api/mobile/devices/pair-auto, sem operador digitar nada.
  // Idempotente no server (mesmo deviceId rotaciona apiKey).
  async function pairAuto(provisioningSecret, label) {
    if (!navigator.onLine) {
      _trace('pair-auto', 'abort: offline', null);
      throw new Error('sem rede');
    }
    guardPilotContextChange();
    const url = API_BASE_URL + API_PREFIX + '/devices/pair-auto';
    _trace('pair-auto', 'fetch ' + url, { secretLen: (provisioningSecret || '').length, deviceId });
    const ctrl = new AbortController();
    const timeoutId = setTimeout(() => ctrl.abort(), 12000);
    const startT = Date.now();
    let resp;
    try {
      resp = await fetch(url, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Device-Id': deviceId },
        body: JSON.stringify({
          provisioningSecret: String(provisioningSecret || '').trim(),
          deviceId,
          label: label || null
        }),
        signal: ctrl.signal
      });
    } catch (e) {
      _trace('pair-auto', 'network FAIL ' + (Date.now() - startT) + 'ms: ' + (e && e.message || e), null);
      throw new Error('servidor inacessivel');
    } finally {
      clearTimeout(timeoutId);
    }
    _trace('pair-auto', 'http ' + resp.status + ' ' + (Date.now() - startT) + 'ms', null);
    if (!resp.ok) {
      let msg = 'auto-provisioning rejeitado';
      try { const e = await resp.json(); if (e && e.error) msg = e.error; } catch (_) {}
      _trace('pair-auto', 'rejeitado: ' + msg, null);
      throw new Error(msg);
    }
    const data = await resp.json();
    _trace('pair-auto', 'OK pareado', { empresaId: data.empresaId, lojaId: data.lojaId });
    savePairing({
      apiKey: data.apiKey,
      empresaId: data.empresaId,
      lojaId: data.lojaId,
      label: data.label,
      defaultOperatorName: data.defaultOperatorName,
      pairedAt: data.pairedAt,
      deviceId: data.deviceId,
      empresaNome: data.empresaNome || null,
      lojaNome: data.lojaNome || null
    });
    // #1474: pareamento novo (ou re-pareamento em outra empresa/loja) parte
    // de pull completo — o catalogo do ERP precisa chegar inteiro.
    resetPullCursor();
    applyEmpresaNomeDoPareamento(data.empresaNome);
    _pairingInvalid = false;
    try { await pingVersion(); } catch (_) {}
    // Marca a UI pra mostrar modal de relatorio apos o pull inicial.
    // Sobrevive ao location.reload() que applyServerMutations dispara
    // quando o pull trouxe dados — boot do index.html le a flag e
    // renderiza o modal com contadores atualizados.
    try { localStorage.setItem('cdb-pull-report-pending', '1'); } catch (_) {}
    try { flush(); } catch (_) {}
    try { await pull(); } catch (_) {}
    // Pull rodou sem causar reload (nenhuma mutation) — dispara evento
    // manual pra UI mostrar modal "sem novidades" tambem.
    if (typeof window !== 'undefined') {
      try {
        if (localStorage.getItem('cdb-pull-report-pending') === '1') {
          window.dispatchEvent(new CustomEvent('cdb-initial-pull-done', { detail: { reloaded: false } }));
        }
      } catch (_) {}
    }
    return data;
  }

  // ---- Pareamento (Onda 1) ----
  // Troca codigo de 6 digitos por apiKey + contexto (empresa/loja).
  // Ao pareamento bem-sucedido, persiste em cdb-pairing e proximas chamadas
  // ja saem com X-Mobile-Api-Key automaticamente.
  // #1474: a API responde {error:"texto"} nos endpoints mobile antigos e
  // {error:{message, detail}} no GlobalExceptionHandler; o operador lê o motivo.
  function motivoDoErro(e) {
    if (!e || !e.error) return null;
    if (typeof e.error === 'string') return e.error;
    return e.error.detail || e.error.message || null;
  }

  async function pairWithCode(code, label) {
    if (!navigator.onLine) throw new Error('sem rede');
    guardPilotContextChange();
    const url = API_BASE_URL + API_PREFIX + '/devices/pair';
    const ctrl = new AbortController();
    const timeoutId = setTimeout(() => ctrl.abort(), 12000);
    let resp;
    try {
      resp = await fetch(url, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Device-Id': deviceId },
        body: JSON.stringify({
          pairingCode: String(code || '').trim(),
          deviceId,
          label: label || null
        }),
        signal: ctrl.signal
      });
    } catch (e) {
      throw new Error('servidor inacessivel');
    } finally {
      clearTimeout(timeoutId);
    }
    if (!resp.ok) {
      let msg = 'codigo invalido';
      try { const e = await resp.json(); const m = motivoDoErro(e); if (m) msg = m; } catch (_) {}
      throw new Error(msg);
    }
    const data = await resp.json();
    savePairing({
      apiKey: data.apiKey,
      empresaId: data.empresaId,
      lojaId: data.lojaId,
      label: data.label,
      defaultOperatorName: data.defaultOperatorName,
      pairedAt: data.pairedAt,
      deviceId: data.deviceId,
      empresaNome: data.empresaNome || null,
      lojaNome: data.lojaNome || null
    });
    // #1474: pareamento novo (ou re-pareamento em outra empresa/loja) parte
    // de pull completo — o catalogo do ERP precisa chegar inteiro.
    resetPullCursor();
    applyEmpresaNomeDoPareamento(data.empresaNome);
    // Pareou com sucesso — destrava flush/pull caso estavam bloqueados
    // por pairing invalidado em sessao anterior.
    _pairingInvalid = false;
    // Re-pinga version pra atualizar info no diagnostico
    try { await pingVersion(); } catch (_) {}
    // Marca a UI pra mostrar modal de relatorio apos o pull inicial.
    try { localStorage.setItem('cdb-pull-report-pending', '1'); } catch (_) {}
    // Tenta drenar fila imediatamente — pode ter mutations acumuladas
    // do periodo offline / sem pairing.
    try { flush(); } catch (_) {}
    // Pull inicial pra trazer produtos/clientes/pedidos. Sem isso a UI
    // fica vazia ate o laço periódico (a cada 60s no minimo) puxar de novo.
    try { await pull(); } catch (_) {}
    if (typeof window !== 'undefined') {
      try {
        if (localStorage.getItem('cdb-pull-report-pending') === '1') {
          window.dispatchEvent(new CustomEvent('cdb-initial-pull-done', { detail: { reloaded: false } }));
        }
      } catch (_) {}
    }
    return data;
  }

  // ---- Upload de error log (Onda 0): opt-in via Ajustes/Diagnóstico ----
  // Manda o cdb-error-log pro endpoint /diagnostics/errors. Servidor loga
  // via Serilog (sem migration). Não é automático — operador clica.
  async function uploadErrorLog(errors, meta) {
    if (!navigator.onLine) {
      throw new Error('sem rede');
    }
    if (!Array.isArray(errors) || errors.length === 0) {
      throw new Error('sem erros pra enviar');
    }
    const url = API_BASE_URL + API_PREFIX + '/diagnostics/errors';
    const body = {
      deviceId,
      operatorName: (meta && meta.operatorName) || null,
      bundleVersion: (meta && meta.bundleVersion) || null,
      errors: errors.map(e => ({
        timestamp: e.t || Date.now(),
        context: e.ctx || null,
        message: e.msg || null,
        stack: e.stack || null,
        screen: e.screen || null,
        operator: e.operator || null
      }))
    };
    const resp = await fetch(url, {
      method: 'POST',
      headers: baseHeaders({ 'Content-Type': 'application/json' }),
      body: JSON.stringify(body)
    });
    if (!resp.ok) throw new Error('servidor recusou: ' + resp.status);
    return await resp.json().catch(() => ({}));
  }

  // ---- Bootstrap push: enfileira o state ATUAL inteiro como upserts ----
  // Diferente do fluxo normal (cdbOnPersist computa diff vs lastSnapshot),
  // esta funcao re-envia todos os registros locais como if-new. Necessario
  // no primeiro pareamento de um device que ja tem dados acumulados offline
  // — sem isto o servidor so receberia mutations dos proximos saves e o
  // historico ficaria orfao no localStorage.
  //
  // Idempotente no servidor: SyncController faz upsert por (Id, EmpresaId).
  // Mutations ja na fila NAO sao removidas — bootstrap adiciona por cima.
  function pushAll() {
    if (syncHeldForImport()) throw new Error('Revise a importação antes de reenviar os cadastros. A fila original foi mantida.');
    if (!window.cdbApp || typeof window.cdbApp.getState !== 'function') {
      throw new Error('cdbApp.getState indisponivel');
    }
    const s = window.cdbApp.getState();
    const muts = [];
    const stripProd = (p) => { const { count, photo, ...r } = p; return r; };
    (s.products || []).forEach(p => { if (p && p.id) muts.push({ type: 'product.upsert', payload: stripProd(p) }); });
    (s.clients || []).forEach(c => { if (c && c.id) muts.push({ type: 'client.upsert', payload: c }); });
    (s.orders || []).forEach(o => { if (o && o.id) muts.push({ type: 'order.upsert', payload: o }); });
    // A6: pushAll tambem stripa fotos pesadas antes de enfileirar.
    (s.batches || []).forEach(b => { if (b && b.id) muts.push({ type: 'batch.upsert', payload: stripBatchPhotoBytes(b) }); });
    (s.cashEntries || []).forEach(c => { if (c && c.id) muts.push({ type: 'cashEntry.upsert', payload: c }); });
    if (muts.length === 0) return { enqueued: 0, queueSize: loadQueue().length };
    // #1520: aqui o cadastro vai sem stockByDelta, entao o servidor grava o saldo deste
    // aparelho. Os movimentos pendentes ja estao dentro desse saldo; mandar os dois contava em dobro.
    saveQueue(loadQueue().filter(q => q.type !== 'stock.delta'));
    enqueue(muts);
    return { enqueued: muts.length, queueSize: loadQueue().length };
  }

  // Combina pushAll + flush. Retorna Promise com { enqueued, queueSizeBefore,
  // queueSizeAfter }. Usado pelo botao "Sincronizar tudo agora" do Diagnostico.
  async function pushAllAndFlush() {
    const before = pushAll();
    await flush();
    return { enqueued: before.enqueued, queueSizeBefore: before.queueSize, queueSizeAfter: loadQueue().length };
  }

  // Ping inicial — não bloqueia, dispara em paralelo com primeiro flush.
  setTimeout(pingVersion, 700);

  // ---- Abertura automatica de tickets (erros graves) ----
  // Criterios:
  //   - flush: 5+ falhas consecutivas (server fora, schema mismatch, etc)
  //   - window.onerror: exception nao capturada (handler em index.html chama
  //     window.cdbSync.openTicketAuto)
  // Anti-spam: cooldown 1h por tipo de evento + maximo 5 tickets/dia/device.
  // Precondicao: device JA pareado. Sem pairing nao consegue autenticar a
  // chamada POST /tickets — falha de pareamento fica so no cdb-error-log local.
  const TICKET_COOLDOWN_KEY = 'cdb-ticket-cooldown';
  const TICKET_DAILY_KEY = 'cdb-ticket-daily';
  const TICKET_COOLDOWN_MS = 60 * 60 * 1000;   // 1h por tipo
  const TICKET_MAX_PER_DAY = 5;
  let _flushFailTicketArmed = false;

  function _canOpenTicket(tipo) {
    try {
      const cd = JSON.parse(localStorage.getItem(TICKET_COOLDOWN_KEY) || '{}');
      if (cd[tipo] && Date.now() - cd[tipo] < TICKET_COOLDOWN_MS) return false;
      const daily = JSON.parse(localStorage.getItem(TICKET_DAILY_KEY) || '{}');
      const today = new Date().toISOString().slice(0, 10);
      if ((daily[today] || 0) >= TICKET_MAX_PER_DAY) return false;
      return true;
    } catch (_) { return true; }
  }

  function _markTicketOpened(tipo) {
    try {
      const cd = JSON.parse(localStorage.getItem(TICKET_COOLDOWN_KEY) || '{}');
      cd[tipo] = Date.now();
      localStorage.setItem(TICKET_COOLDOWN_KEY, JSON.stringify(cd));
      const daily = JSON.parse(localStorage.getItem(TICKET_DAILY_KEY) || '{}');
      const today = new Date().toISOString().slice(0, 10);
      daily[today] = (daily[today] || 0) + 1;
      // Limpa datas antigas para nao crescer indefinidamente.
      Object.keys(daily).forEach(k => { if (k !== today) delete daily[k]; });
      localStorage.setItem(TICKET_DAILY_KEY, JSON.stringify(daily));
    } catch (_) {}
  }

  async function openTicketAuto(titulo, descricao, categoria, tipo) {
    if (!loadPairing()) return null;
    if (!navigator.onLine) return null;
    const tipoKey = tipo || titulo;
    if (!_canOpenTicket(tipoKey)) return null;
    let errorLogJson = null;
    try {
      const errors = JSON.parse(localStorage.getItem('cdb-error-log') || '[]');
      if (errors.length > 0) errorLogJson = JSON.stringify(errors.slice(-5), null, 2);
    } catch (_) {}
    try {
      const resp = await fetch(API_BASE_URL + API_PREFIX + '/tickets', {
        method: 'POST',
        headers: baseHeaders(),
        body: JSON.stringify({
          titulo: String(titulo || 'Erro detectado no app').slice(0, 200),
          descricao: String(descricao || '').slice(0, 10000),
          categoria: categoria || 'Bug',
          errorLogJson: errorLogJson
        })
      });
      if (!resp.ok) return null;
      const data = await resp.json();
      _markTicketOpened(tipoKey);
      try {
        window.dispatchEvent(new CustomEvent('cdb-ticket-opened', {
          detail: { ticketId: data.ticketId, titulo: data.titulo }
        }));
      } catch (_) {}
      return data;
    } catch (_) { return null; }
  }

  // Auto-pair on first boot. Dois modos exclusivos (provisioning prefere):
  //  1. forcedProvisioningSecret (preferido) — token de longa vida embutido
  //     no APK + 3 env vars no server (AppProvisioning:Secret/EmpresaId/LojaId).
  //     APK pareia sozinho na primeira execucao, sem operador digitar nada.
  //  2. forcedPairingCode (legacy) — codigo de 6 digitos gerado no Admin e
  //     embutido pelo workflow build-casadababa-release.yml. Expira em ~10min.
  // No PWA padrao ambos sao undefined — bloco vira no-op.
  // Idempotente: se cdb-pairing ja existe (ex: APK atualizado por cima de
  // instalacao previamente pareada), pula.
  // Retry com backoff (60s, 2min, 5min) ate succeed - cobre cenarios onde
  // primeira tentativa falha por CORS/network e a segunda passa.
  let _autoPairAttempt = 0;
  // Retry agressivo: 5s, 15s, 30s, 1min, 2min, 5min, 10min. Antes era
  // 60s, 2min, 5min — primeira tentativa demorava demais quando a
  // primeira falha era CORS transitorio que se resolvia em segundos.
  const _autoPairDelays = [5000, 15000, 30000, 60000, 120000, 300000, 600000];
  function _logAutoPairError(msg) {
    _trace('auto-pair', msg, null);
    try {
      if (typeof window !== 'undefined' && typeof window.logError === 'function') {
        window.logError(new Error(msg), 'auto-pair');
      }
    } catch (_) {}
    try { console.warn('[auto-pair]', msg); } catch (_) {}
  }
  // Healthcheck do servidor antes de qualquer tentativa de pareamento.
  // Resolve `true` se servidor responde, `false` se 4xx/5xx/timeout.
  async function _serverHealthOk() {
    if (!navigator.onLine) return false;
    try {
      const ctrl = new AbortController();
      const t = setTimeout(() => ctrl.abort(), 8000);
      const r = await fetch(API_BASE_URL + '/health/live', { signal: ctrl.signal });
      clearTimeout(t);
      return r.ok;
    } catch (_) { return false; }
  }
  setTimeout(async function autoPairFromForcedCode() {
    _autoPairAttempt++;
    try {
      if (loadPairing()) {
        if (_autoPairAttempt === 1) _trace('auto-pair', 'skip: ja pareado', null);
        return;
      }
      const cfg = window.CDB_CONFIG || {};
      const provisioningSecret = cfg.forcedProvisioningSecret;
      const code = cfg.forcedPairingCode;

      // CONTINGÊNCIA: APK gerado sem o secret embutido = problema do build,
      // não da rede. Para de tentar e deixa diagnóstico óbvio.
      if (!provisioningSecret && !code) {
        if (_autoPairAttempt === 1) {
          if (typeof window.CDB_CONFIG === 'undefined') {
            _trace('auto-pair', 'ABORT: window.CDB_CONFIG undefined — config.js nao foi carregado pelo index.html', null);
          } else {
            _trace('auto-pair', 'ABORT: sem forcedProvisioningSecret nem forcedPairingCode no config.js — APK gerado sem secret embutido', null);
          }
        }
        return;
      }

      if (!navigator.onLine) {
        _trace('auto-pair', 'tentativa ' + _autoPairAttempt + ' offline — retry em 30s', null);
        setTimeout(autoPairFromForcedCode, 30000);
        return;
      }

      // Pré-flight: server respondendo? Evita acumular tentativas inúteis
      // quando o servidor está down (e tickets falsos por sync.flush failure).
      const healthy = await _serverHealthOk();
      if (!healthy) {
        _trace('auto-pair', 'tentativa ' + _autoPairAttempt + ' health probe FAIL em ' + API_BASE_URL + '/health/live', null);
        const delay = _autoPairDelays[Math.min(_autoPairAttempt - 1, _autoPairDelays.length - 1)];
        setTimeout(autoPairFromForcedCode, delay);
        return;
      }
      _trace('auto-pair', 'tentativa ' + _autoPairAttempt + ' health probe OK', null);

      // Modo 1: provisioning secret (preferido)
      if (provisioningSecret) {
        try {
          await pairAuto(provisioningSecret, cfg.forcedProvisioningLabel || cfg.forcedPairingLabel || 'Casa da Baba');
          _trace('auto-pair', 'SUCESSO via provisioning secret tentativa ' + _autoPairAttempt, null);
          return;
        } catch (e) {
          _logAutoPairError('tentativa ' + _autoPairAttempt + ' provisioning falhou: ' + (e && e.message || e));
          if (!code) {
            const delay = _autoPairDelays[Math.min(_autoPairAttempt - 1, _autoPairDelays.length - 1)];
            _trace('auto-pair', 'retry em ' + delay + 'ms', null);
            setTimeout(autoPairFromForcedCode, delay);
            return;
          }
        }
      }
      // Modo 2: pairing code legacy
      try {
        await pairWithCode(code, cfg.forcedPairingLabel || 'Casa da Baba');
        _trace('auto-pair', 'SUCESSO via pairing code tentativa ' + _autoPairAttempt, null);
      } catch (e) {
        _logAutoPairError('pairing code falhou: ' + (e && e.message || e));
        const delay = _autoPairDelays[Math.min(_autoPairAttempt - 1, _autoPairDelays.length - 1)];
        setTimeout(autoPairFromForcedCode, delay);
      }
    } catch (e) {
      _logAutoPairError('boot exception: ' + (e && e.message || e));
    }
  }, 2000);

  // Expõe utilitários pra debug + integração com Diagnóstico
  window.cdbSync = {
    flush, pull, stop, localReady,
    pingVersion, uploadErrorLog,
    pairWithCode, pairAuto, applySessionPairing, runSyncCycle,
    getDeviceId: () => deviceId,
    getDataContext: pilotDataContext,
    openTicketAuto,
    // Contingência: trace + diagnóstico expostos pro Diagnóstico UI usar
    getTrace, clearTrace, exportTraceText,
    serverHealthOk: _serverHealthOk,
    // Força um único ciclo de pareamento manualmente (botão Diagnóstico).
    forcePairNow: function () { _autoPairAttempt = 0; return (async function () {
      const cfg = window.CDB_CONFIG || {};
      const secret = cfg.forcedProvisioningSecret;
      const code = cfg.forcedPairingCode;
      if (secret) return await pairAuto(secret, cfg.forcedProvisioningLabel || 'Casa da Baba');
      if (code) return await pairWithCode(code, cfg.forcedPairingLabel || 'Casa da Baba');
      throw new Error('Nenhum secret/codigo embutido no APK — não é possível parear automaticamente.');
    })(); },
    importReview, confirmImportedDataContext, beginBackupImport, finishBackupImport, endBackupImport, isSyncHeldForImport: syncHeldForImport,
    getImportedMigrationState, migrateImportedLegacyData, getLastLegacyMigration, getLegacyHistoryRules,
    getBackupQueue: () => JSON.parse(JSON.stringify(loadQueue())),
    getPairing: loadPairing,
    clearPairing,
    isPairingInvalid: () => _pairingInvalid,
    fetchCommands: fetchAndProcessCommands,
    startRealtime, stopRealtime,
    realtimeConnected: () => _sseSource && _sseSource.readyState === 1,
    listLojasDisponiveis, switchLoja,
    atualizarRegraImpressao, esquecerRegraImpressao,
    listarCopiasDeImpressoras, lerCopiaDeImpressoras, // #3638
    uploadBackup, maybeAutoBackup,
    localBackupToFile, readLocalBackup, scheduleLocalBackup,
    dadoSoNoAparelho, avaliarDadoSoNoAparelho, // #3257
    pickBackupViaSAF,
    // A5: restore-on-reinstall — index.html chama applyBackupSnapshot
    // depois de o operador confirmar no modal disparado por cdb-restore-prompt.
    maybeOfferRestoreOnReinstall, applyBackupSnapshot,
    // A6: stripBatchPhotoBytes exposto pra testes — retorna copia do batch
    // sem bytes de fotos pesadas (substituidos por *Hash). Estado local
    // permanece intacto.
    computeStrippedBatch: stripBatchPhotoBytes,
    // B/C/D: hooks de inspecao pra testes e diagnostico runtime. Nao parte
    // do contrato publico — uso em UI deve ser raro/justificado.
    conferir, versoesDoAparelho,
    _internal: {
      resumirIds, idsParaConferir, inicioDaJanelaEmMs, heartbeatSeVencido, sendHeartbeat, versoesDoAparelho, // #3735
      falhasConsecutivas: () => _consecutiveFlushFailures,
      saveQueue, setPullDeferred: v => { _pullDeferred = !!v; }, pairingInvalid: () => _pairingInvalid,
      setPairingInvalid: v => { _pairingInvalid = !!v; }, setLastPullAt: v => { _lastPullAt = v; },
      setLastHeartbeatAt: v => { _lastHeartbeatAt = v; },
      cancelarBackupLocalAgendado: () => { clearTimeout(_localBackupTimer); _localBackupTimer = null; }, // #3257
      nowSafe: nowSafe,                                   // B3
      getServerTimeOffsetMs: () => _serverTimeOffsetMs,   // B3
      getLastSeenServerTs: () => _lastSeenServerTs,       // B3
      mutationMigrators: mutationMigrators,               // B4 (mutable: register migrators)
      mutationSchemaVersion: PWA_MUTATION_SCHEMA_VERSION, // B4
      swSupported: () => _swSupported,                    // D2
      initQueueStore: _initQueueStore,                    // #1509
      bloquearMutations: (v) => { _mutationsBlocked = !!v; }, // #1520 (teste do bloqueio de OTA)
      confirmarExclusoesPendentes: confirmarExclusoesPendentes, // #1520
      resetAvisosBackup: () => { _ultimoAvisoBackupFalhou = 0; _ultimoRelatoBackupFalhou = 0; } // #2877
    },
    hasPublicBackupPlugin: () => !!_getPublicBackupPlugin(),
    lastLocalBackupAt: () => parseInt(localStorage.getItem(LAST_LOCAL_BACKUP_KEY) || '0', 10) || 0,
    lastBackupAt: () => parseInt(localStorage.getItem(LAST_BACKUP_KEY) || '0', 10) || 0,
    queueSize: () => loadQueue().length,
    clearQueue: () => { saveQueue([]); updatePendingCount(); },
    // F10-C-2: acesso ao queue-store pra diagnostico e export/import
    queueStore: typeof window.cdbQueueStore !== 'undefined' ? window.cdbQueueStore : null,
    getQueueStats: async () => {
      if (typeof window.cdbQueueStore !== 'undefined' && window.cdbQueueStore.ready) {
        return window.cdbQueueStore.getStats();
      }
      var q = loadQueue();
      return { queueCount: q.length, deadletterCount: 0, conflictCount: 0, storage: 'localStorage', degraded: true };
    },
    pushAll, pushAllAndFlush,
    // #1520: exclusao de lancamento de caixa (index.html > deleteCashEntry).
    agendarExclusaoLancamento, cancelarExclusaoLancamento, confirmarExclusaoLancamento,
    // Onda 9 — OTA do PWA: ver maybeApplyPwaUpdate() no fluxo de pingVersion().
    forceUpdate: (opts) => triggerPwaUpdate(Object.assign({ reason: 'manual', force: true }, opts || {})),
    installedPwaVersion: getInstalledPwaVersion,
    deviceId,
    apiBaseUrl: API_BASE_URL
  };
})();
