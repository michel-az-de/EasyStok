'use strict';
// #3644: nas listas, a ação destrutiva fica dentro do menu "Mais ações"; as do dia a dia seguem na linha.
module.exports = function ({ test, runInSandbox, assert }) {
  const run = body => JSON.parse(runInSandbox('(function(){ ' + body + ' })()'));
  const partes = html => {
    const m = html.match(/<details class="k-more-actions">([\s\S]*?)<\/details>/);
    assert.ok(m, 'a linha tem o menu Mais ações');
    return { menu: m[1], linha: html.slice(0, m.index) + html.slice(m.index + m[0].length) };
  };
  const confere = (html, noMenu, naLinha) => {
    const { menu, linha } = partes(html);
    noMenu.forEach(h => {
      assert.ok(menu.includes(h + '('), h + ' fica dentro do menu');
      assert.ok(!linha.includes(h + '('), h + ' não fica solto na linha');
    });
    naLinha.forEach(h => assert.ok(linha.includes(h + '('), h + ' segue na linha'));
    return menu;
  };
  const telas = `
    const old = { get: document.getElementById, orders, batches, eventos: buildHistoryEvents, filtro: histFilter, periodo: finPeriod, status: finStatusFilter };
    const nodes = {};
    document.getElementById = id => nodes[id] || (nodes[id] = { innerHTML: '', style: {} });
    const volta = () => { document.getElementById = old.get; orders = old.orders; batches = old.batches; buildHistoryEvents = old.eventos; histFilter = old.filtro; finPeriod = old.periodo; finStatusFilter = old.status; };
  `;

  test('#3644 produção: Excluir vai para o menu e Editar segue no cartão', () => {
    const html = run(`return JSON.stringify(productTileHtml({id:'p1',name:'Nhoque <batata>',unit:'kg',count:2,stock:5,photo:''}));`);
    const menu = confere(html, ['archiveProduct'], ['openProductModalForEdit', 'incProduct', 'decProduct']);
    assert.match(html, /<summary aria-label="Mais ações de Nhoque &lt;batata&gt;">Mais ações<\/summary>/);
    assert.match(menu, />Excluir<\/button>/);
  });

  test('#3644 produção: tocar ou segurar o menu não soma nem abre a quantidade', () => {
    const r = run(`
      const old = { grid: renderProductGrid, timeout: setTimeout };
      const ouvintes = {}; let timers = 0, redesenhos = 0;
      const tile = { dataset: {}, addEventListener: (nome, fn) => { ouvintes[nome] = fn; } };
      const p = { id: 'p1', name: 'Nhoque', count: 2 };
      const noMenu = { target: { closest: sel => /\\bdetails\\b/.test(sel) ? {} : null } };
      try {
        renderProductGrid = () => { redesenhos++; };
        setTimeout = () => { timers++; return 0; };
        attachTileHandlers(tile, p);
        ouvintes.click(noMenu); ouvintes.pointerdown(noMenu);
        return JSON.stringify({ count: p.count, timers, redesenhos });
      } finally { renderProductGrid = old.grid; setTimeout = old.timeout; }
    `);
    assert.deepStrictEqual(r, { count: 2, timers: 0, redesenhos: 0 });
  });

  test('#3644 lotes: Descartar vai para o menu, aberto ou fechado; Reverter segue à vista', () => {
    const r = run(`
      const base = { id: 'b-3644', createdAt: Date.now(), items: [{ productId: 'p1', name: 'Nhoque', qty: 2 }] };
      return JSON.stringify({
        aberto: batchCardHtml(base),
        fechado: batchCardHtml(Object.assign({}, base, { status: 'closed' })),
        descartado: batchCardHtml(Object.assign({}, base, { discarded: true, discardReason: 'queimou' })),
      });
    `);
    confere(r.aberto, ['openBatchDiscardModal'], ['appendProductionToBatch', 'editBatchFlow', 'toggleBatchStatus']);
    assert.match(r.aberto, /<summary aria-label="Mais ações do lote [^"]+">Mais ações<\/summary>/);
    if (r.fechado.includes('>Reabrir<')) confere(r.fechado, ['openBatchDiscardModal'], ['toggleBatchStatus', 'openBatchHistory', 'openBatchDetails']);
    assert.ok(r.descartado.includes('revertBatchDiscard('), 'Reverter não é destrutivo');
    assert.ok(!r.descartado.includes('k-more-actions'), 'lote descartado não precisa de menu');
  });

  test('#3644 movimentos: Excluir lote vai para o menu; Recuperar segue à vista', () => {
    const r = run(telas + `
      try {
        histFilter = 'all';
        buildHistoryEvents = () => [{ type: 'batch', entityId: 'b1', ts: Date.now(), label: 'Produção', icon: '' }];
        batches = [{ id: 'b1', createdAt: Date.now(), items: [] }];
        renderHistoricoScreen(); const vivo = nodes.histList.innerHTML;
        batches = [{ id: 'b1', createdAt: Date.now(), items: [], deleted: true }];
        renderHistoricoScreen(); const apagado = nodes.histList.innerHTML;
        return JSON.stringify({ vivo, apagado });
      } finally { volta(); }
    `);
    const menu = confere(r.vivo, ['deleteBatch'], ['reprintFromBatchId', 'openBatchDetails']);
    assert.match(menu, /Excluir lote<\/button>/);
    assert.ok(r.apagado.includes('restoreBatch('), 'Recuperar não é destrutivo');
    assert.ok(!r.apagado.includes('k-more-actions'), 'lote apagado não precisa de menu');
  });

  test('#3644 finalizados: Cancelar e Excluir do registro vão para o menu; Ver detalhes segue', () => {
    const r = run(telas + `
      try {
        finPeriod = 'hoje'; finStatusFilter = 'todos';
        const pedido = status => ({ id: 'pedido-' + status, status, total: 34, updatedAt: Date.now(), clientSnapshot: { name: 'Ana <b>' } });
        orders = [pedido(STATUS.ENTREGUE)]; renderFinalizadosScreen(); const entregue = nodes.finList.innerHTML;
        orders = [pedido(STATUS.CANCELADO)]; renderFinalizadosScreen(); const cancelado = nodes.finList.innerHTML;
        return JSON.stringify({ entregue, cancelado });
      } finally { volta(); }
    `);
    const m1 = confere(r.entregue, ['cancelOrder'], ['openHistorico']);
    assert.match(m1, />Cancelar pedido<\/button>/, 'cancelamento tem rótulo explícito');
    assert.match(r.entregue, /<summary aria-label="Mais ações do pedido de Ana &lt;b&gt;">Mais ações<\/summary>/);
    const m2 = confere(r.cancelado, ['purgeOrderRecord'], ['openHistorico']);
    assert.match(m2, />Excluir do registro<\/button>/);
  });
};
