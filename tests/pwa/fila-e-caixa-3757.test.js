// Testes — #3757 (F03) fila de sincronismo e dados de teste do PWA
//
// mobile-sync-9: a fila inteira ia num unico POST com timeout de 15 s; o servidor
//   cancela o lote ao abortar, entao fila grande nunca esvaziava. Agora sai em lotes.
// pwa-mobile-4: clearTestData apaga pedidos e caixa so no aparelho; reverter o estoque
//   gerava stock.delta e o servidor ficava com a venda e com o saldo alterado.
'use strict';

module.exports = function ({ test, sandbox, assert, runInSandbox }) {
  const QUEUE_KEY = 'cdb-sync-queue';

  function fakeResp(body) {
    return { ok: true, status: 200, headers: { get() { return null; } }, json: async () => body, text: async () => JSON.stringify(body) };
  }
  function mut(i) {
    return { id: 'mut_' + i, deviceId: 'd', type: 'order.upsert', payload: { id: 'o-' + i }, ts: 1 };
  }

  test('#3757 mobile-sync-9: fila grande sai em lotes limitados e esvazia', async () => {
    const cdbSync = sandbox.window.cdbSync;
    const app = sandbox.cdbApp;
    const tamanhos = [];
    sandbox.localStorage.setItem(QUEUE_KEY, JSON.stringify(Array.from({ length: 250 }, (_, i) => mut(i))));
    await cdbSync._internal.initQueueStore();
    sandbox.cdbApp = Object.assign({}, app, { showToast() {}, setPendingSync() {}, markAllSynced() {}, onSyncConflict() {} });
    sandbox.AbortController = AbortController;
    sandbox.URLSearchParams = URLSearchParams;
    sandbox.fetch = async (url, opts) => {
      if (String(url).indexOf('/sync/pull') >= 0) return fakeResp({ serverTime: 0, mutations: [] });
      const enviadas = JSON.parse(opts.body).mutations;
      tamanhos.push(enviadas.length);
      return fakeResp({ acceptedIds: enviadas.map(m => m.id) });
    };
    try {
      await cdbSync.flush();
      assert.ok(tamanhos.length > 1, 'mais de um POST: ' + JSON.stringify(tamanhos));
      assert.ok(Math.max(...tamanhos) <= 100, 'nenhum POST passa de 100: ' + JSON.stringify(tamanhos));
      assert.strictEqual(cdbSync.queueSize(), 0, 'fila esvaziou');
    } finally {
      if (app) sandbox.cdbApp = app; else delete sandbox.cdbApp;
      sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
      cdbSync.clearQueue();
    }
  });

  test('#3757 pwa-mobile-4: clearTestData nao sobe estoque revertido ao servidor', () => {
    const cdbSync = sandbox.window.cdbSync;
    runInSandbox(`
      products = [{ id: 'p-3757', name: 'Lasanha', stock: 3, price: 10, createdAt: 1 }];
      orders = [{ id: 'o-3757', status: STATUS.ENTREGUE, total: 20, createdAt: Date.now(), updatedAt: Date.now(),
                  items: [{ productId: 'p-3757', qty: 2, price: 10 }] }];
      batches = []; cashEntries = [];
    `);
    sandbox.window.cdbOnPersist(runInSandbox('({ products, clients: [], orders, cashEntries, batches })'));
    cdbSync.clearQueue();
    const confirmOriginal = sandbox.confirm;
    sandbox.confirm = () => true;
    try {
      runInSandbox('clearTestData()');
    } finally {
      sandbox.confirm = confirmOriginal;
    }
    const fila = JSON.parse(sandbox.localStorage.getItem(QUEUE_KEY) || '[]');
    assert.deepStrictEqual(fila.filter(m => m.type === 'stock.delta'), [], 'nenhum stock.delta saiu');
    assert.strictEqual(runInSandbox("orders.length"), 0, 'pedido de hoje saiu do aparelho');
    cdbSync.clearQueue();
  });

  // pwa-mobile-8: conflito/deadletter sem tela de resolucao segurava o cursor para sempre.
  async function puxarComPendente(pendenteNaFila, naConflitos) {
    const S = sandbox.window.cdbSync;
    const orig = sandbox.window.cdbApp, origQs = sandbox.window.cdbQueueStore, reloadOrig = sandbox.location.reload;
    const state = { products: [], clients: [], orders: [], cashEntries: [], batches: [], cashClosings: [] };
    const alvo = { id: 'o-3757-8', type: 'order.upsert', payload: { id: 'o-3757-8' }, ts: 1 };
    sandbox.location.reload = () => {};
    sandbox.window.cdbApp = Object.assign({}, orig, { getState: () => state, setPendingSync() {}, markAllSynced() {}, showToast() {}, getOperator: () => 'x' });
    sandbox.window.cdbQueueStore = { ready: true, degraded: false, saveAll: async () => {}, getDeadletter: async () => [], getConflicts: async () => naConflitos ? [alvo] : [] };
    sandbox.AbortController = AbortController;
    sandbox.URLSearchParams = URLSearchParams;
    sandbox.fetch = async (url) => fakeResp(String(url).indexOf('/sync/pull') >= 0
      ? { serverTime: 5000, mutations: [{ id: 'm-8', deviceId: 'web', type: 'order.upsert', ts: 1,
          payload: { id: 'o-3757-8', clientId: null, clientSnapshot: { name: 'Ana', phone: null }, items: [], notes: null, total: 20, status: 'aguardando', createdAt: 1000, updatedAt: 1000 } }] }
      : { acceptedIds: [] });
    try {
      cdbSyncLimpa();
      if (pendenteNaFila) sandbox.localStorage.setItem(QUEUE_KEY, JSON.stringify([alvo]));
      await S._internal.initQueueStore();
      sandbox.localStorage.setItem('cdb-pull-cursor', '500');
      await S.pull();
      return { cursor: sandbox.localStorage.getItem('cdb-pull-cursor'), pedidos: state.orders.map(o => o.id) };
    } finally {
      sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
      delete sandbox.AbortController; delete sandbox.URLSearchParams;
      sandbox.location.reload = reloadOrig;
      if (orig) sandbox.window.cdbApp = orig; else delete sandbox.window.cdbApp;
      if (origQs) sandbox.window.cdbQueueStore = origQs; else delete sandbox.window.cdbQueueStore;
      cdbSyncLimpa();
    }
  }
  function cdbSyncLimpa() { sandbox.window.cdbSync.clearQueue(); }

  test('#3757 pwa-mobile-8: registro em conflito nao trava o cursor e o dado do servidor entra', async () => {
    const r = await puxarComPendente(false, true);
    assert.strictEqual(r.cursor, '5000', 'cursor avancou');
    assert.deepStrictEqual(r.pedidos, [], 'registro em conflito nao e aplicado por cima do local (#2069)');
    assert.ok(sandbox.localStorage.getItem('cdb-pull-retidos'), 'registro do servidor ficou retido');
  });

  test('#3757 pwa-mobile-8: conflito resolvido libera o registro retido no pull seguinte', async () => {
    const S = sandbox.window.cdbSync;
    const state = { products: [], clients: [], orders: [], cashEntries: [], batches: [], cashClosings: [] };
    const orig = sandbox.window.cdbApp, origQs = sandbox.window.cdbQueueStore, reloadOrig = sandbox.location.reload;
    sandbox.location.reload = () => {};
    sandbox.window.cdbApp = Object.assign({}, orig, { getState: () => state, setPendingSync() {}, markAllSynced() {}, showToast() {}, getOperator: () => 'x' });
    sandbox.window.cdbQueueStore = { ready: true, degraded: false, saveAll: async () => {}, getDeadletter: async () => [], getConflicts: async () => [] };
    sandbox.AbortController = AbortController; sandbox.URLSearchParams = URLSearchParams;
    sandbox.fetch = async () => fakeResp({ serverTime: 6000, mutations: [] });
    try {
      sandbox.localStorage.setItem('cdb-pull-retidos', JSON.stringify({ 'order:o-3757-8': { id: 'm-8', deviceId: 'web', type: 'order.upsert', ts: 1,
        payload: { id: 'o-3757-8', clientId: null, clientSnapshot: { name: 'Ana', phone: null }, items: [], notes: null, total: 20, status: 'aguardando', createdAt: 1000, updatedAt: 1000 } } }));
      sandbox.localStorage.setItem('cdb-pull-cursor', '5000');
      await S.pull();
      assert.deepStrictEqual(state.orders.map(o => o.id), ['o-3757-8'], 'registro retido foi aplicado');
      assert.strictEqual(sandbox.localStorage.getItem('cdb-pull-retidos'), null, 'retidos esvaziou');
    } finally {
      sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
      delete sandbox.AbortController; delete sandbox.URLSearchParams;
      sandbox.location.reload = reloadOrig;
      if (orig) sandbox.window.cdbApp = orig; else delete sandbox.window.cdbApp;
      if (origQs) sandbox.window.cdbQueueStore = origQs; else delete sandbox.window.cdbQueueStore;
    }
  });

  test('#3757 pwa-mobile-8: registro ainda na fila continua segurando o cursor', async () => {
    const r = await puxarComPendente(true, false);
    assert.strictEqual(r.cursor, '500', 'cursor nao avancou');
    assert.deepStrictEqual(r.pedidos, [], 'nada aplicado por cima da mutacao pendente');
  });

  // pwa-mobile-9: "vendido hoje" usava updatedAt, que o servidor renova a cada edicao.
  test('#3757 pwa-mobile-9: pedido entregue ontem e editado hoje nao entra em vendido hoje', () => {
    const r = JSON.parse(runInSandbox(`(() => {
      const agora = Date.now(), ontem = agora - 26 * 3600 * 1000;
      const base = { status: STATUS.ENTREGUE, total: 50, createdAt: ontem, updatedAt: agora };
      const ped = [
        Object.assign({ id: 'a' }, base, { history: [{ at: ontem, action: STATUS.ENTREGUE }] }),
        Object.assign({ id: 'b' }, base, { history: [{ at: ontem, action: STATUS.ENTREGUE }, { at: agora, action: STATUS.CONFERIDO }] }),
        Object.assign({ id: 'c' }, base, { history: [{ at: agora, action: STATUS.ENTREGUE }] }),
        Object.assign({ id: 'd' }, base, { history: undefined })
      ];
      return JSON.stringify(ped.filter(entregueHoje).map(o => o.id));
    })()`));
    assert.deepStrictEqual(r, ['c', 'd'], 'a e b foram entregues ontem; d (sem historico) cai em updatedAt');
  });

  test('#3757 pwa-mobile-9: o dia conta no fuso de Brasilia', () => {
    const r = runInSandbox(`(() => {
      // 02:30 UTC de 15/12 = 23:30 de 14/12 em Brasilia
      const ms = Date.UTC(2026, 11, 15, 2, 30);
      return [diaBrasilia(ms), diaBrasilia(ms + 3 * 3600 * 1000)].join(',');
    })()`);
    assert.strictEqual(r, '2026-12-14,2026-12-15');
  });
  // pwa-mobile-9 (relatorios e fechamento): mesmo defeito em calcCashSummary, dias em aberto e cancelamento.
  test('#3757 pwa-mobile-9: fechamento e dias em aberto usam o dia da entrega, nao o updatedAt', () => {
    const r = JSON.parse(runInSandbox(`(() => {
      const agora = Date.now(), ontem = agora - 26 * 3600 * 1000;
      const hoje = diaBrasilia(agora), diaOntem = diaBrasilia(ontem);
      const base = { status: STATUS.ENTREGUE, createdAt: ontem, updatedAt: agora };
      orders = [
        Object.assign({ id: 'a', total: 50, history: [{ at: ontem, action: STATUS.ENTREGUE }] }, base),
        Object.assign({ id: 'd', total: 7, history: undefined }, base)
      ];
      cashEntries = []; cashClosings = [];
      return JSON.stringify({
        ontem: calcCashSummary(diaOntem).sold, hoje: calcCashSummary(hoje).sold,
        abertos: getOpenPriorDays(),
        html: cashClosingPrintHtml(diaOntem).indexOf('R$ 50') >= 0 || cashClosingPrintHtml(diaOntem).indexOf('50,00') >= 0
      });
    })()`));
    assert.strictEqual(r.ontem, 50, 'pedido a entra no fechamento de ontem');
    assert.strictEqual(r.hoje, 7, 'so o pedido sem history (updatedAt) entra em hoje');
    assert.ok(r.html, 'a impressao do fechamento de ontem lista o pedido a');
    assert.ok(r.abertos.length >= 1, 'ontem aparece como dia em aberto');
  });

  // ---- Ajustes da revisao independente (#3782) ----
  async function flushLotes(fn) {
    const cdbSync = sandbox.window.cdbSync;
    const app = sandbox.cdbApp;
    sandbox.cdbApp = Object.assign({}, app, { showToast() {}, setPendingSync() {}, markAllSynced() {}, onSyncConflict() {} });
    sandbox.AbortController = AbortController;
    sandbox.URLSearchParams = URLSearchParams;
    try { return await fn(cdbSync); } finally {
      if (app) sandbox.cdbApp = app; else delete sandbox.cdbApp;
      sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
      cdbSync.clearQueue();
    }
  }
  async function enfileirar(n) {
    sandbox.localStorage.setItem(QUEUE_KEY, JSON.stringify(Array.from({ length: n }, (_, i) => mut(i))));
    await sandbox.window.cdbSync._internal.initQueueStore();
  }

  test('#3757 revisao-1: fila de 250 mutations grava um backup pre-sync so', async () => {
    const anterior = sandbox.window.Capacitor;
    let backups = 0;
    sandbox.window.Capacitor = { Plugins: { PublicBackup: { async writePublicBackup() { backups++; return { documentsUri: 'content://documents', downloadsUri: null }; } } } };
    try {
      await enfileirar(250);
      await flushLotes(async (S) => {
        sandbox.fetch = async (url, opts) => {
          if (String(url).indexOf('/sync/pull') >= 0) return fakeResp({ serverTime: 0, mutations: [] });
          if (String(url).indexOf('/diagnostics/') >= 0) return fakeResp(null);
          return fakeResp({ acceptedIds: JSON.parse(opts.body).mutations.map(m => m.id) });
        };
        await S.flush();
        assert.strictEqual(S.queueSize(), 0, 'fila esvaziou');
      });
    } finally { sandbox.window.Capacitor = anterior; }
    assert.strictEqual(backups, 1, 'um backup por ciclo de flush');
  });

  // Lote 1 aceito, lote 2 falha (rede ou 4xx), lote 3 nem chega a sair.
  async function falhaNoLote2(modo) {
    await enfileirar(250);
    return flushLotes(async (S) => {
      let post = 0;
      const vistos = [];
      sandbox.fetch = async (url, opts) => {
        if (String(url).indexOf('/sync/pull') >= 0) return fakeResp({ serverTime: 0, mutations: [] });
        post++;
        const ids = JSON.parse(opts.body).mutations.map(m => m.id);
        vistos.push(ids);
        if (post === 2) {
          if (modo === 'rede') throw new Error('rede caiu');
          return { ok: false, status: 400, headers: { get() { return null; } }, json: async () => ({}), text: async () => '{}' };
        }
        return fakeResp({ acceptedIds: ids });
      };
      const status = await S.flush();
      const fila = JSON.parse(sandbox.localStorage.getItem(QUEUE_KEY) || '[]').map(m => m.id);
      return { status, fila, vistos, falhas: S._internal.falhasConsecutivas() };
    });
  }
  for (const modo of ['rede', '4xx']) {
    test('#3757 revisao-4/5: falha no lote 2 (' + modo + ') nao perde, duplica nem desordena e nao conta falha', async () => {
      const r = await falhaNoLote2(modo);
      assert.strictEqual(r.status, 'retry');
      assert.strictEqual(r.vistos.length, 2, 'lote 3 nao saiu');
      const esperada = Array.from({ length: 150 }, (_, i) => 'mut_' + (i + 100));
      assert.deepStrictEqual(r.fila, esperada, 'so o lote 1 saiu; o resto segue na ordem, sem duplicar');
      assert.deepStrictEqual(r.vistos[1], esperada.slice(0, 100), 'o lote 2 reenvia do inicio da fila');
      assert.strictEqual(r.falhas, 0, 'houve progresso: nao conta falha consecutiva');
    });
  }

  test('#3757 revisao-3: mutation aceita do mesmo item descarta o registro retido', async () => {
    const S = sandbox.window.cdbSync;
    const state = { products: [], clients: [], orders: [{ id: 'o-3757-r3', total: 99, status: 'aguardando', items: [], createdAt: 1, updatedAt: 9 }], cashEntries: [], batches: [], cashClosings: [] };
    const orig = sandbox.window.cdbApp, origQs = sandbox.window.cdbQueueStore, reloadOrig = sandbox.location.reload;
    sandbox.location.reload = () => {};
    sandbox.window.cdbApp = Object.assign({}, orig, { getState: () => state, setPendingSync() {}, markAllSynced() {}, showToast() {}, onSyncConflict() {}, getOperator: () => 'x' });
    sandbox.AbortController = AbortController; sandbox.URLSearchParams = URLSearchParams;
    try {
      sandbox.localStorage.setItem('cdb-pull-retidos', JSON.stringify({ 'order:o-3757-r3': { id: 'm-r3', deviceId: 'web', type: 'order.upsert', ts: 1,
        payload: { id: 'o-3757-r3', clientId: null, clientSnapshot: { name: 'Ana', phone: null }, items: [], notes: null, total: 20, status: 'aguardando', createdAt: 1, updatedAt: 1 } } }));
      sandbox.localStorage.setItem('cdb-pull-cursor', '5000');
      sandbox.localStorage.setItem(QUEUE_KEY, JSON.stringify([{ id: 'mut_r3', deviceId: 'd', type: 'order.upsert', payload: { id: 'o-3757-r3' }, ts: 2 }]));
      await S._internal.initQueueStore();
      sandbox.fetch = async (url, opts) => String(url).indexOf('/sync/pull') >= 0
        ? fakeResp({ serverTime: 6000, mutations: [] }) : fakeResp({ acceptedIds: JSON.parse(opts.body).mutations.map(m => m.id) });
      await S.flush();
      assert.strictEqual(sandbox.localStorage.getItem('cdb-pull-retidos'), null, 'retido do item descartado');
      sandbox.window.cdbQueueStore = { ready: true, degraded: false, saveAll: async () => {}, getDeadletter: async () => [], getConflicts: async () => [] };
      await S.pull();
      assert.strictEqual(state.orders[0].total, 99, 'dado local mais novo nao e sobrescrito pela versao antiga do servidor');
    } finally {
      sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
      delete sandbox.AbortController; delete sandbox.URLSearchParams;
      sandbox.location.reload = reloadOrig;
      sandbox.localStorage.removeItem('cdb-pull-retidos');
      if (orig) sandbox.window.cdbApp = orig; else delete sandbox.window.cdbApp;
      if (origQs) sandbox.window.cdbQueueStore = origQs; else delete sandbox.window.cdbQueueStore;
      S.clearQueue();
    }
  });

  test('#3757 re-revisao-1: stock.delta aceita nao descarta o product.upsert retido do mesmo produto', async () => {
    const S = sandbox.window.cdbSync;
    const state = { products: [], clients: [], orders: [], cashEntries: [], batches: [], cashClosings: [] };
    const orig = sandbox.window.cdbApp, origQs = sandbox.window.cdbQueueStore, reloadOrig = sandbox.location.reload;
    sandbox.location.reload = () => {};
    sandbox.window.cdbApp = Object.assign({}, orig, { getState: () => state, setPendingSync() {}, markAllSynced() {}, showToast() {}, onSyncConflict() {}, getOperator: () => 'x' });
    sandbox.AbortController = AbortController; sandbox.URLSearchParams = URLSearchParams;
    try {
      sandbox.localStorage.setItem('cdb-pull-retidos', JSON.stringify({ 'product:p-3757': { id: 'm-p', deviceId: 'web', type: 'product.upsert', ts: 1,
        payload: { id: 'p-3757', name: 'Nome novo', price: 12 } } }));
      sandbox.localStorage.setItem('cdb-pull-cursor', '5000');
      sandbox.localStorage.setItem(QUEUE_KEY, JSON.stringify([{ id: 'mut_sd', deviceId: 'd', type: 'stock.delta', payload: { id: 'sd_1', productId: 'p-3757', qty: -1 }, ts: 2 }]));
      await S._internal.initQueueStore();
      sandbox.fetch = async (url, opts) => String(url).indexOf('/sync/pull') >= 0
        ? fakeResp({ serverTime: 6000, mutations: [] }) : fakeResp({ acceptedIds: JSON.parse(opts.body).mutations.map(m => m.id) });
      await S.flush();
      assert.ok(sandbox.localStorage.getItem('cdb-pull-retidos'), 'a delta e incremento: o upsert retido do produto continua guardado');
    } finally {
      sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
      delete sandbox.AbortController; delete sandbox.URLSearchParams;
      sandbox.location.reload = reloadOrig;
      sandbox.localStorage.removeItem('cdb-pull-retidos');
      if (orig) sandbox.window.cdbApp = orig; else delete sandbox.window.cdbApp;
      if (origQs) sandbox.window.cdbQueueStore = origQs; else delete sandbox.window.cdbQueueStore;
      S.clearQueue();
    }
  });

  test('#3757 re-revisao-3: lote 1 ok sem acceptedIds (fila igual) e lote 2 falha conta como falha', async () => {
    await enfileirar(250);
    const r = await flushLotes(async (S) => {
      let post = 0;
      sandbox.fetch = async (url) => {
        if (String(url).indexOf('/sync/pull') >= 0) return fakeResp({ serverTime: 0, mutations: [] });
        post++;
        if (post === 1) return fakeResp({});
        throw new Error('rede caiu');
      };
      const status = await S.flush();
      return { status, falhas: S._internal.falhasConsecutivas(), fila: S.queueSize() };
    });
    assert.strictEqual(r.status, 'retry');
    assert.strictEqual(r.fila, 250, 'nada saiu da fila');
    assert.strictEqual(r.falhas, 1, 'sem a fila diminuir nao houve progresso: a falha conta');
  });

  // mobile-sync-12: a trava de cancelar pedido entregue olha o dia da ENTREGA, nao o updatedAt de hoje.
  test('#3757 mobile-sync-12: cancelar pedido entregue em dia de caixa fechado e barrado mesmo com updatedAt de hoje', () => {
    const r = JSON.parse(runInSandbox(`(() => {
      const agora = Date.now(), semana = agora - 7 * 24 * 3600 * 1000;
      const hoje = diaBrasilia(agora), diaEnt = diaBrasilia(semana);
      const toasts = [], salvoOrders = orders, salvoClosings = cashClosings, salvoConfirm = window.confirm, salvoToast = showToast;
      showToast = m => toasts.push(m);
      window.confirm = () => true;
      try {
        const ped = { id: 'x1', status: STATUS.ENTREGUE, total: 40, items: [], createdAt: semana, updatedAt: agora,
          history: [{ at: semana, action: STATUS.ENTREGUE }] };
        orders = [ped];
        cashClosings = [{ dateKey: diaEnt }];
        cancelOrder('x1');
        return JSON.stringify({ status: ped.status, hoje: isCashClosedFor(hoje), toast: toasts[0] || '' });
      } finally { orders = salvoOrders; cashClosings = salvoClosings; window.confirm = salvoConfirm; showToast = salvoToast; }
    })()`));
    assert.strictEqual(r.hoje, false, 'caixa de hoje esta aberto');
    assert.strictEqual(r.status, 'entregue', 'pedido nao foi cancelado');
    assert.ok(/fechado/.test(r.toast), 'avisou do caixa fechado: ' + r.toast);
  });
};
