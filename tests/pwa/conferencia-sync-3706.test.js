// Testes - #3735 (PR6b do #3706, ADR-0073): o aparelho confere o conjunto de ids com o servidor.
// resumirIds (SHA-256 do Node como referencia), idsParaConferir, conferir (guardas, fluxo, falhas) e o gancho no pull.
'use strict';

const nodeCrypto = require('crypto');

module.exports = function ({ test, sandbox, assert }) {
  const INICIO = '2026-11-11T12:00:00.000Z';
  const INICIO_MS = Date.parse(INICIO);
  const DIA = 86400000;
  const esperado = ids => nodeCrypto.createHash('sha256')
    .update([...new Set(ids.map(String))].sort().map(i => i + '\n').join(''), 'utf8').digest('hex');
  const resp = (body, status = 200) => ({ ok: status < 400, status, headers: { get() { return null; } }, json: async () => body });
  const assentar = () => new Promise(r => setTimeout(r, 40));
  const I = () => sandbox.window.cdbSync._internal;
  const S = () => sandbox.window.cdbSync;

  test('#3735 resumirIds bate com o SHA-256 do Node (vazio, acento, caixa, ordem embaralhada, repetidos)', async () => {
    const casos = [[], ['a'], ['b', 'a', 'c'], ['Zé', 'ze', 'ZE', 'zé'], ['ped-10', 'ped-2', 'PED-1'], ['x', 'x', 'y'], [3, 1, 2]];
    for (const ids of casos) {
      const r = await I().resumirIds(ids);
      assert.strictEqual(r.resumo, esperado(ids), 'resumo de ' + JSON.stringify(ids));
      assert.strictEqual(r.contagem, new Set(ids.map(String)).size);
    }
    assert.strictEqual((await I().resumirIds(['b', 'a'])).resumo, (await I().resumirIds(['a', 'b'])).resumo);
    assert.notStrictEqual((await I().resumirIds(['A'])).resumo, (await I().resumirIds(['a'])).resumo);
    assert.strictEqual((await I().resumirIds([])).resumo, 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855');
  });

  test('#3735 idsParaConferir: exclui cancelado, fora da janela e demonstracao; borda inclusiva; factAt nulo usa createdAt', () => {
    const state = {
      orders: [
        { id: 'ok-fact', status: 'novo', factAt: INICIO_MS + DIA, createdAt: 1 },
        { id: 'ok-borda', status: 'entregue', factAt: INICIO_MS, createdAt: 1 },
        { id: 'ok-criado', status: 'novo', factAt: null, createdAt: INICIO_MS + 5 },
        { id: 'fora-fact', status: 'novo', factAt: INICIO_MS - 1, createdAt: INICIO_MS + DIA },
        { id: 'fora-criado', status: 'novo', createdAt: INICIO_MS - DIA },
        { id: 'cancelado', status: 'cancelado', factAt: INICIO_MS + DIA },
        { id: 'demo-p1', demo: true, status: 'novo', factAt: INICIO_MS + DIA },
        { id: 'sem-data', status: 'novo' },
      ],
      clients: [{ id: 'c1' }, { id: 'c2', status: 'cancelado' }, { id: 'demo-c1', demo: true }, { id: 'demo-sem-marca' }],
    };
    const r = I().idsParaConferir(state, INICIO_MS);
    assert.strictEqual(JSON.stringify(r.pedido.slice().sort()), JSON.stringify(['ok-borda', 'ok-criado', 'ok-fact']));
    assert.strictEqual(JSON.stringify(r.cliente.slice().sort()), JSON.stringify(['c1', 'c2', 'demo-sem-marca']));
    assert.strictEqual(JSON.stringify(I().idsParaConferir({}, INICIO_MS)), JSON.stringify({ pedido: [], cliente: [] }));
  });

  // ---- conferir ----
  async function ambiente(fn, { fila = 0, pareado = true } = {}) {
    const w = sandbox.window;
    const antes = {
      fetch: sandbox.fetch, online: sandbox.navigator.onLine, qs: w.cdbQueueStore, app: w.cdbApp,
      pair: sandbox.localStorage.getItem('cdb-pairing'), em: sandbox.localStorage.getItem('cdb-conferencia-em'),
      ac: sandbox.AbortController, usp: sandbox.URLSearchParams,
    };
    const chamadas = [];
    const cfg = { resumo: () => resp({ inicioDaJanela: INICIO, tipos: [{ tipo: 'pedido', contagem: 0, resumo: 'x' }, { tipo: 'cliente', contagem: 1, resumo: 'y' }] }), post: () => resp({ tipos: [], ignorados: [] }) };
    sandbox.AbortController = AbortController;
    sandbox.URLSearchParams = URLSearchParams;
    sandbox.fetch = async (url, init) => {
      const u = String(url), m = (init && init.method) || 'GET';
      chamadas.push({ url: u, m, body: init && init.body });
      if (u.indexOf('/sync/resumo') >= 0) return cfg.resumo();
      if (u.indexOf('/sync/conferencia') >= 0) return cfg.post();
      if (u.indexOf('/sync/pull') >= 0) return resp({ serverTime: 5, mutations: [] });
      return resp({ acceptedIds: [] });
    };
    sandbox.navigator.onLine = true;
    w.cdbQueueStore = { ready: true, degraded: false, saveAll: async () => {}, getConflicts: async () => [], getDeadletter: async () => [] };
    w.cdbApp = Object.assign({}, w.cdbApp, { getState: () => ({ orders: [{ id: 'p1', status: 'novo', factAt: INICIO_MS + DIA }], clients: [{ id: 'c1' }] }) });
    if (pareado) sandbox.localStorage.setItem('cdb-pairing', JSON.stringify({ apiKey: 'k', empresaId: 'e', lojaId: 'l' }));
    else sandbox.localStorage.removeItem('cdb-pairing');
    sandbox.localStorage.removeItem('cdb-conferencia-em');
    I().saveQueue(Array.from({ length: fila }, (_, i) => ({ id: 'q' + i, type: 'order.create', payload: {} })));
    I().setPullDeferred(false);
    const ctx = { chamadas, cfg, rede: () => chamadas.filter(c => /\/sync\/(resumo|conferencia)/.test(c.url)) };
    try { await fn(ctx); } finally {
      sandbox.fetch = antes.fetch; sandbox.navigator.onLine = antes.online; w.cdbQueueStore = antes.qs; w.cdbApp = antes.app;
      sandbox.AbortController = antes.ac; sandbox.URLSearchParams = antes.usp;
      I().saveQueue([]); I().setPullDeferred(false);
      if (antes.pair === null) sandbox.localStorage.removeItem('cdb-pairing'); else sandbox.localStorage.setItem('cdb-pairing', antes.pair);
      if (antes.em === null) sandbox.localStorage.removeItem('cdb-conferencia-em'); else sandbox.localStorage.setItem('cdb-conferencia-em', antes.em);
    }
  }

  test('#3735 conferir: GET e POST com o mesmo inicioDaJanela, sem reformatar, e resumo por tipo', async () => {
    await ambiente(async (c) => {
      c.cfg.resumo = () => resp({ inicioDaJanela: '2026-11-11T12:00:00.1234567Z', tipos: [] });
      const r = await S().conferir();
      assert.ok(r, 'devolve o resultado');
      const [get, post] = c.rede();
      assert.strictEqual(get.m, 'GET');
      assert.strictEqual(post.m, 'POST');
      const corpo = JSON.parse(post.body);
      assert.strictEqual(corpo.inicioDaJanela, '2026-11-11T12:00:00.1234567Z');
      assert.deepStrictEqual(corpo.tipos.map(t => t.tipo), ['pedido', 'cliente']);
      assert.deepStrictEqual(corpo.tipos[0], { tipo: 'pedido', contagem: 1, resumo: esperado(['p1']) });
      assert.deepStrictEqual(corpo.tipos[1], { tipo: 'cliente', contagem: 1, resumo: esperado(['c1']) });
    });
  });

  test('#3735 conferir não chama a rede com offline, sem pareamento, fila, conflito, deadletter, pull em voo ou adiado', async () => {
    const semRede = async (c, rotulo) => { assert.strictEqual(await S().conferir({ forcar: true }), null, rotulo); assert.strictEqual(c.rede().length, 0, rotulo); };
    await ambiente(async (c) => { sandbox.navigator.onLine = false; await semRede(c, 'offline'); });
    await ambiente(async (c) => { await semRede(c, 'sem pareamento'); }, { pareado: false });
    await ambiente(async (c) => { await semRede(c, 'fila'); }, { fila: 1 });
    await ambiente(async (c) => { sandbox.window.cdbQueueStore.getConflicts = async () => [{ id: 1 }]; await semRede(c, 'conflito'); });
    await ambiente(async (c) => { sandbox.window.cdbQueueStore.getDeadletter = async () => [{ id: 1 }]; await semRede(c, 'deadletter'); });
    await ambiente(async (c) => { I().setPullDeferred(true); await semRede(c, 'pull adiado'); });
    await ambiente(async (c) => {
      let solta; const preso = new Promise(r => { solta = r; });
      const fetchAnterior = sandbox.fetch;
      sandbox.fetch = async (url, init) => { if (String(url).indexOf('/sync/pull') >= 0) { await preso; return resp({ serverTime: 9, mutations: [] }); } return fetchAnterior(url, init); };
      const p = S().pull();
      await assentar();
      await semRede(c, 'pull em voo');
      solta(); await p;
    });
  });

  test('#3735 conferir: no máximo 1 a cada 10 min (forcar ignora); recheca a fila antes do POST', async () => {
    await ambiente(async (c) => {
      assert.ok(await S().conferir());
      const n = c.rede().length;
      assert.strictEqual(await S().conferir(), null, 'dentro de 10 min');
      assert.strictEqual(c.rede().length, n);
      sandbox.localStorage.setItem('cdb-conferencia-em', String(Date.now() - 11 * 60000));
      assert.ok(await S().conferir(), 'passados 10 min');
      assert.ok(await S().conferir({ forcar: true }), 'forcar');
    });
    await ambiente(async (c) => {
      c.cfg.resumo = () => { I().saveQueue([{ id: 'q', type: 'order.create', payload: {} }]); return resp({ inicioDaJanela: INICIO, tipos: [] }); };
      assert.strictEqual(await S().conferir(), null);
      assert.deepStrictEqual(c.rede().map(x => x.m), ['GET'], 'fila nova no meio: sem POST');
    });
  });

  test('#3735 conferir: falha, timeout, 4xx/5xx, 401 e JSON ruim devolvem null, sem lançar nem invalidar o pareamento', async () => {
    const falhas = [
      ['rede', c => { c.cfg.resumo = () => { throw new Error('rede caiu'); }; }],
      ['500 no GET', c => { c.cfg.resumo = () => resp({}, 500); }],
      ['401 no GET', c => { c.cfg.resumo = () => resp({}, 401); }],
      ['resposta sem data', c => { c.cfg.resumo = () => resp({ tipos: [] }); }],
      ['data inválida', c => { c.cfg.resumo = () => resp({ inicioDaJanela: 'lixo', tipos: [] }); }],
      ['400 no POST', c => { c.cfg.post = () => resp({}, 400); }],
      ['401 no POST', c => { c.cfg.post = () => resp({}, 401); }],
      ['502 no POST', c => { c.cfg.post = () => resp({}, 502); }],
    ];
    for (const [nome, prep] of falhas) {
      await ambiente(async (c) => {
        prep(c);
        const estadoAntes = sandbox.window.cdbSync.getSyncStatus ? sandbox.window.cdbSync.getSyncStatus() : null;
        assert.strictEqual(await S().conferir({ forcar: true }), null, nome);
        assert.strictEqual(I().pairingInvalid(), false, nome + ': não invalida o pareamento');
        if (estadoAntes !== null) assert.deepStrictEqual(sandbox.window.cdbSync.getSyncStatus(), estadoAntes, nome);
        assert.ok(!c.chamadas.some(x => /ticket|logs\/|tickets/i.test(x.url)), nome + ': sem chamado automático');
      });
    }
  });

  test('#3735 conferir: timeout de 8 s aborta a requisição (null)', async () => {
    await ambiente(async (c) => {
      const realSet = sandbox.setTimeout;
      sandbox.fetch = (url, init) => new Promise((_, rej) => { init.signal.addEventListener('abort', () => rej(new Error('abortado'))); });
      sandbox.setTimeout = (fn, ms, ...a) => realSet(fn, ms === 8000 ? 5 : ms, ...a);
      try { assert.strictEqual(await S().conferir({ forcar: true }), null); } finally { sandbox.setTimeout = realSet; }
    });
  });

  test('#3735 conferir: depois de falha (500, 401, fila nova antes do POST) nao insiste em 10 min e volta depois', async () => {
    const cenarios = [
      ['500 no GET', c => { c.cfg.resumo = () => resp({}, 500); }],
      ['401 no GET', c => { c.cfg.resumo = () => resp({}, 401); }],
      ['fila nova entre GET e POST', c => { c.cfg.resumo = () => { I().saveQueue([{ id: 'q', type: 'order.create', payload: {} }]); return resp({ inicioDaJanela: INICIO, tipos: [] }); }; }],
    ];
    for (const [nome, prep] of cenarios) {
      await ambiente(async (c) => {
        prep(c);
        assert.strictEqual(await S().conferir(), null, nome);
        const n = c.rede().length;
        assert.ok(n >= 1, nome + ': a primeira tentativa foi a rede');
        I().saveQueue([]);
        c.cfg.resumo = () => resp({ inicioDaJanela: INICIO, tipos: [] });
        assert.strictEqual(await S().conferir(), null, nome + ': dentro de 10 min');
        assert.strictEqual(c.rede().length, n, nome + ': sem rede dentro de 10 min');
        sandbox.localStorage.setItem('cdb-conferencia-em', String(Date.now() - 11 * 60000));
        assert.ok(await S().conferir(), nome + ': passados 10 min volta a chamar');
        assert.ok(c.rede().length > n, nome);
      });
    }
  });

  test('#3735 inicioDaJanelaEmMs: primeiro ms inteiro >= instante do servidor; invalido e NaN', () => {
    const base = Date.parse('2026-11-11T12:00:00.000Z');
    assert.strictEqual(I().inicioDaJanelaEmMs('2026-11-11T12:00:00.1234567Z') - base, 124);
    assert.strictEqual(I().inicioDaJanelaEmMs('2026-11-11T12:00:00.1230000Z') - base, 123);
    assert.strictEqual(I().inicioDaJanelaEmMs('2026-11-11T12:00:00.123Z') - base, 123);
    assert.strictEqual(I().inicioDaJanelaEmMs('2026-11-11T12:00:00Z') - base, 0);
    for (const ruim of ['lixo', '', null, undefined, 5]) assert.ok(Number.isNaN(I().inicioDaJanelaEmMs(ruim)), String(ruim));
  });

  // ---- gancho no pull ----
  async function ciclo(resumoFalha) {
    let r;
    await ambiente(async (c) => {
      if (resumoFalha === 'lanca') c.cfg.resumo = () => { throw new Error('boom'); };
      if (resumoFalha === '500') c.cfg.resumo = () => resp({}, 500);
      I().setLastPullAt(0);
      const status = await S().runSyncCycle();
      await assentar(); await assentar();
      r = { status, rede: c.chamadas.map(x => x.m + ' ' + x.url.replace(/\?.*/, '')).filter(x => /\/sync\//.test(x) && !/sync\/(resumo|conferencia)/.test(x)), conf: c.rede().map(x => x.m) };
    });
    I().setLastPullAt(0);
    return r;
  }

  test('#3735 gancho: pull com sucesso dispara a conferência; falhar não muda retorno nem chamadas de push/pull', async () => {
    const ok = await ciclo(null);
    const lanca = await ciclo('lanca');
    const erro = await ciclo('500');
    assert.deepStrictEqual(ok.conf, ['GET', 'POST'], 'conferiu após o pull');
    assert.deepStrictEqual(lanca.conf, ['GET']);
    assert.strictEqual(lanca.status, ok.status);
    assert.strictEqual(erro.status, ok.status);
    assert.deepStrictEqual(lanca.rede, ok.rede);
    assert.deepStrictEqual(erro.rede, ok.rede);
  });

  test('#3735 gancho: pull que falha (500) não dispara a conferência', async () => {
    await ambiente(async (c) => {
      const f = sandbox.fetch;
      sandbox.fetch = async (u, i) => String(u).indexOf('/sync/pull') >= 0 ? resp({}, 500) : f(u, i);
      await S().pull(); await assentar();
      assert.strictEqual(c.rede().length, 0);
    });
  });
};
