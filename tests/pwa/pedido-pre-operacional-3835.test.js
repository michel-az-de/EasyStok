// Testes: pedido que volta a ser pre-operacional sai do aparelho por order.delete e nunca volta ao ERP (#3835)
//
// O servidor tirava da fila o pedido que passou a aguardar a Baba mandando-o como "cancelado"; o pushAll do aparelho
// o reenviava e o ERP o cancelava de verdade. Agora o servidor manda order.delete: o PWA remove da lista e o
// pushAll (que so manda o state) nao tem o que reenviar.
'use strict';

module.exports = function ({ test, sandbox, assert }) {
  const appDoBoot = sandbox.window.cdbApp;
  const pausa = ms => new Promise(r => setTimeout(r, ms));
  function resp(body) { return { ok: true, status: 200, headers: { get() { return null; } }, json: async () => body }; }
  const pedido = id => ({
    id, clientId: null, clientSnapshot: { name: 'Ana', phone: null }, items: [{ productId: 'p1', name: 'Talharim', qty: 2, unitPrice: 10 }],
    notes: null, total: 20, status: 'aguardando', createdAt: 1000, updatedAt: 1000
  });

  test('#3835 order.delete tira o pedido da lista e o pushAll nao o reenvia', async () => {
    const S = sandbox.window.cdbSync;
    const state = { products: [], clients: [], orders: [pedido('o-3835-a'), pedido('o-3835-b')], cashEntries: [], batches: [], cashClosings: [] };
    const reloadOriginal = sandbox.location.reload;
    sandbox.location.reload = () => {};
    sandbox.window.cdbApp = Object.assign({}, appDoBoot, {
      getState: () => state, setPendingSync() {}, markAllSynced() {}, showToast() {}, getOperator: () => 'Thati',
      telaOcupada: () => false, registrosEmEdicao: () => ({}), redesenharEnquantoEspera() {}
    });
    sandbox.AbortController = AbortController;
    sandbox.URLSearchParams = URLSearchParams;
    sandbox.fetch = async (url) => String(url).indexOf('/sync/pull') >= 0
      ? resp({ serverTime: 2000, mutations: [{ id: 'm-3835', deviceId: 'web', type: 'order.delete', ts: 1, payload: { id: 'o-3835-a' } }] })
      : resp({ acceptedIds: [] });
    sandbox.window.cdbOnPersist(state);
    S.clearQueue();
    sandbox.localStorage.setItem('cdb-pull-cursor', '500');
    try {
      await S.pull();
      assert.deepStrictEqual(state.orders.map(o => o.id), ['o-3835-b'], 'o pedido removido sai da lista');
      S.pushAll();
      const enviados = S.getBackupQueue().filter(m => m.type.startsWith('order.')).map(m => m.payload.id);
      assert.deepStrictEqual(enviados, ['o-3835-b'], 'so o pedido que continua no aparelho vai ao servidor');
    } finally {
      await pausa(900);
      sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
      delete sandbox.AbortController;
      delete sandbox.URLSearchParams;
      sandbox.location.reload = reloadOriginal;
      if (appDoBoot) sandbox.window.cdbApp = appDoBoot; else delete sandbox.window.cdbApp;
      S.clearQueue();
    }
  });
};
