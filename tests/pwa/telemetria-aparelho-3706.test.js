// Testes - #3735 (PR6b do #3706): o heartbeat informa a versão do app e do pacote, de 10 em 10 min, sem eco do servidor.
'use strict';

module.exports = function ({ test, sandbox, assert }) {
  const resp = (body, status = 200) => ({ ok: status < 400, status, headers: { get() { return null; } }, json: async () => body });
  const assentar = () => new Promise(r => setTimeout(r, 40));
  const S = () => sandbox.window.cdbSync;
  const I = () => sandbox.window.cdbSync._internal;
  const CACHE = 'cdb-pwa-installed-version';

  async function ambiente(fn, { cfg = {}, bundle, cache = null } = {}) {
    const w = sandbox.window;
    const antes = { fetch: sandbox.fetch, cfg: w.CDB_CONFIG, bundle: w.__BUNDLE_INFO__, cache: sandbox.localStorage.getItem(CACHE), online: sandbox.navigator.onLine,
      ac: sandbox.AbortController, usp: sandbox.URLSearchParams, pair: sandbox.localStorage.getItem('cdb-pairing') };
    const hb = [];
    let falhaHb = false;
    sandbox.AbortController = AbortController;
    sandbox.URLSearchParams = URLSearchParams;
    sandbox.navigator.onLine = true;
    sandbox.fetch = async (url, init) => {
      if (String(url).indexOf('/diagnostics/heartbeat') >= 0) { hb.push(JSON.parse(init.body)); if (falhaHb) throw new Error('rede'); return resp({}); }
      if (String(url).indexOf('/sync/pull') >= 0) return resp({ serverTime: 1, mutations: [] });
      return resp({ acceptedIds: [] });
    };
    w.CDB_CONFIG = Object.assign({}, antes.cfg, cfg);
    w.__BUNDLE_INFO__ = bundle;
    if (cache === null) sandbox.localStorage.removeItem(CACHE); else sandbox.localStorage.setItem(CACHE, cache);
    sandbox.localStorage.removeItem('cdb-pairing');
    I().setPairingInvalid(false);
    I().setLastHeartbeatAt(0);
    try { await fn({ hb, falhar: v => { falhaHb = v; } }); } finally {
      sandbox.fetch = antes.fetch; w.CDB_CONFIG = antes.cfg; w.__BUNDLE_INFO__ = antes.bundle; sandbox.navigator.onLine = antes.online;
      sandbox.AbortController = antes.ac; sandbox.URLSearchParams = antes.usp;
      if (antes.cache === null) sandbox.localStorage.removeItem(CACHE); else sandbox.localStorage.setItem(CACHE, antes.cache);
      if (antes.pair === null) sandbox.localStorage.removeItem('cdb-pairing'); else sandbox.localStorage.setItem('cdb-pairing', antes.pair);
      I().setPairingInvalid(false); I().setLastHeartbeatAt(0); I().setLastPullAt(0);
    }
  }

  test('#3735 versoesDoAparelho: app, pacote e cache; cache nulo sem eco do servidor', async () => {
    await ambiente(async () => {
      assert.strictEqual(JSON.stringify(I().versoesDoAparelho()), JSON.stringify({ appVersion: '1.2.3', bundleVersion: 'b-9', cacheVersion: 'v77' }));
    }, { cfg: { version: '1.2.3', bundleVersion: 'b-9' }, cache: 'v77' });
    await ambiente(async () => {
      assert.strictEqual(JSON.stringify(I().versoesDoAparelho()), JSON.stringify({ appVersion: '1.0.0', bundleVersion: 'b-info', cacheVersion: null }));
    }, { cfg: { version: '1.0.0', bundleVersion: undefined }, bundle: { version: 'b-info' } });
    await ambiente(async () => {
      assert.strictEqual(JSON.stringify(I().versoesDoAparelho()), JSON.stringify({ appVersion: null, bundleVersion: null, cacheVersion: null }));
    }, { cfg: { version: undefined, bundleVersion: undefined } });
  });

  test('#3735 heartbeat leva appVersion e bundleVersion e não ecoa a versão do servidor no cacheVersion', async () => {
    await ambiente(async (c) => {
      I().sendHeartbeat({ Ota: { PwaCacheVersion: 'eco-do-servidor' }, MobileSchemaVersion: 4 });
      await assentar();
      assert.strictEqual(c.hb.length, 1);
      assert.strictEqual(c.hb[0].appVersion, '2.0.1');
      assert.strictEqual(c.hb[0].bundleVersion, 'b-2');
      assert.strictEqual(c.hb[0].cacheVersion, null, 'sem cache instalado: nulo, não o eco');
      assert.strictEqual(c.hb[0].schemaVersion, 4);
      assert.ok('queueSize' in c.hb[0] && 'deviceId' in c.hb[0]);
    }, { cfg: { version: '2.0.1', bundleVersion: 'b-2' } });
    await ambiente(async (c) => {
      I().sendHeartbeat({ Ota: { PwaCacheVersion: 'eco' } });
      await assentar();
      assert.strictEqual(c.hb[0].cacheVersion, 'v5', 'cache instalado vai no corpo');
    }, { cache: 'v5' });
  });

  test('#3735 heartbeatSeVencido: 1 a cada 10 min; nunca com auth; falha não muda o status do ciclo', async () => {
    await ambiente(async (c) => {
      I().heartbeatSeVencido(); await assentar();
      assert.strictEqual(c.hb.length, 1);
      I().heartbeatSeVencido(); await assentar();
      assert.strictEqual(c.hb.length, 1, 'dentro de 10 min');
      I().setLastHeartbeatAt(Date.now() - 11 * 60000);
      I().heartbeatSeVencido(); await assentar();
      assert.strictEqual(c.hb.length, 2, 'vencido');
    });
    await ambiente(async (c) => {
      sandbox.navigator.onLine = false;
      I().heartbeatSeVencido(); await assentar();
      assert.strictEqual(c.hb.length, 0, 'offline não envia');
    });
    // no ciclo: pareamento inválido (status auth) não envia
    await ambiente(async (c) => {
      I().setPairingInvalid(true);
      I().setLastPullAt(Date.now());
      const status = await S().runSyncCycle(); await assentar();
      assert.strictEqual(status, 'auth');
      assert.strictEqual(c.hb.length, 0, 'auth não envia');
    });
    // falha do heartbeat não muda o status do ciclo
    let semFalha, comFalha;
    await ambiente(async (c) => { I().setLastPullAt(Date.now()); semFalha = await S().runSyncCycle(); await assentar(); assert.strictEqual(c.hb.length, 1, 'o ciclo envia'); });
    await ambiente(async (c) => { c.falhar(true); I().setLastPullAt(Date.now()); comFalha = await S().runSyncCycle(); await assentar(); assert.strictEqual(c.hb.length, 1); });
    assert.strictEqual(comFalha, semFalha);
  });
};
