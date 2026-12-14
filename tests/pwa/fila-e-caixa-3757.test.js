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
};
