'use strict';
// #3656: na tela o lote tem nome (dia, hora e os 8 finais que saem no papel); o código inteiro segue na etiqueta e no ERP.
module.exports = function ({ test, runInSandbox, assert }) {
  const run = body => JSON.parse(runInSandbox('(function(){ ' + body + ' })()'));
  const HEX32 = /[0-9A-F]{32}/;
  const novo = `{ id: 'b2-a9bf7120-5f72-4973-a631-4efaf58f0e8e', lote: 'LOT-261205', createdAt: new Date(2026, 11, 5, 14, 32).getTime(), items: [{ productId: 'p1', name: 'Pao', qty: 1, unit: 'un' }] }`;
  const antigo = `{ id: 'b-1728412345678', lote: 'LOT-261008', createdAt: new Date(2026, 9, 8, 9, 5).getTime(), items: [] }`;

  test('#3656 nome do lote: dia, hora e o código curto do papel', () => {
    const r = run(`const b = ${novo}; return JSON.stringify({ nome: nomeDoLote(b), papel: loteImpresso(codigoDoLote(b)), inteiro: codigoDoLote(b), legado: nomeDoLote(${antigo}) });`);
    assert.strictEqual(r.nome, 'Lote 05/12 às 14:32 · F58F0E8E');
    assert.strictEqual(r.papel, 'F58F0E8E', 'o curto da tela é o do papel');
    assert.match(r.inteiro, /^[0-9A-F]{32}$/, 'etiqueta e ERP seguem com o código inteiro');
    assert.strictEqual(r.legado, 'Lote 08/10 às 09:05 · LOT-261008-345678', 'lote legado segue com o código inteiro');
  });

  test('#3656 cartão do lote: cabeçalho e menu com o nome, sem o código de 32', () => {
    const html = run(`
      const antes = { cfg: window.CDB_CONFIG, products };
      try {
        window.CDB_CONFIG = { ...(antes.cfg || {}), isPilot: true };
        products = [{ id: 'p1', name: 'Pao', sku: 'PAO', archived: false }];
        return JSON.stringify(batchCardHtml(${novo}));
      } finally { window.CDB_CONFIG = antes.cfg; products = antes.products; }
    `);
    const cabecalho = html.match(/<div class="bc-lote">([^<]+)/)[1].trim();
    assert.strictEqual(cabecalho, 'Lote 05/12 às 14:32 · F58F0E8E');
    assert.match(html, /<summary aria-label="Mais ações do lote 05\/12 às 14:32 · F58F0E8E">/);
    assert.ok(!HEX32.test(html.replace(/b2-[0-9a-f-]{36}/g, '')), 'nenhum código de 32 na tela');
  });

  test('#3656 confirmar produção: subtítulo usa o mesmo nome', () => {
    const r = run(`return JSON.stringify(subtituloDoLote(new Date(2026, 11, 5, 14, 32), 'b2-a9bf7120-5f72-4973-a631-4efaf58f0e8e'));`);
    assert.strictEqual(r, 'lote 05/12 às 14:32 · F58F0E8E');
  });

  test('#3656 resumo antigo: só "Lote <32>" encurta, e só na exibição', () => {
    const r = run(`return JSON.stringify([
      resumoComLoteCurto('Lote A9BF71205F724973A6314EFAF58F0E8E · 2x Pao'),
      resumoComLoteCurto('Pedido A9BF71205F724973A6314EFAF58F0E8E pago'),
      resumoComLoteCurto('Lote LOT-261008-345678 · 1x Pao'),
      resumoComLoteCurto(undefined)
    ]);`);
    assert.deepStrictEqual(r, ['Lote F58F0E8E · 2x Pao', 'Pedido A9BF71205F724973A6314EFAF58F0E8E pago', 'Lote LOT-261008-345678 · 1x Pao', '']);
  });

  test('#3656 reimprimir: a prévia de etiquetas leva o código curto', () => {
    const r = run(`
      const antes = { previa: showEtiquetasPreview, batches, products };
      let titulo = null;
      try {
        showEtiquetasPreview = (e, k, t) => { titulo = t; };
        products = [{ id: 'p1', name: 'Pao', sku: 'PAO', archived: false }];
        batches = [${novo}];
        reprintFromBatchId(batches[0].id);
        return JSON.stringify(titulo);
      } finally { showEtiquetasPreview = antes.previa; batches = antes.batches; products = antes.products; }
    `);
    assert.strictEqual(r, 'Lote F58F0E8E · 1 etiqueta');
  });

  test('#3656 movimentos: lote sem registro de auditoria também aparece com o curto', () => {
    const r = run(`
      const antes = { log: loadAuditLog, batches, orders };
      try {
        loadAuditLog = () => [];
        orders = [];
        batches = [${novo}, { id: 'b-12', code: 'BATCH-X', items: [] }];
        return JSON.stringify(buildHistoryEvents().map(e => e.summary));
      } finally { loadAuditLog = antes.log; batches = antes.batches; orders = antes.orders; }
    `);
    assert.deepStrictEqual(r.sort(), ['Lote BATCH-X (0 produto(s))', 'Lote F58F0E8E (1 produto(s))']);
  });

  test('#3656 movimentos: evento antigo de lote aparece com o curto; outro tipo fica como está', () => {
    const r = run(`
      const old = { get: document.getElementById, batches, eventos: buildHistoryEvents, filtro: histFilter };
      const nodes = {};
      document.getElementById = id => nodes[id] || (nodes[id] = { innerHTML: '', style: {} });
      try {
        histFilter = 'all';
        const texto = 'Lote A9BF71205F724973A6314EFAF58F0E8E · 2x Pao';
        buildHistoryEvents = () => [
          { type: 'batch', entityId: 'x', ts: Date.now(), label: 'Produção', icon: '', summary: texto },
          { type: 'order', ts: Date.now(), label: 'Pedido', icon: '', summary: texto }
        ];
        batches = [];
        renderHistoricoScreen();
        return JSON.stringify(nodes.histList.innerHTML);
      } finally { document.getElementById = old.get; batches = old.batches; buildHistoryEvents = old.eventos; histFilter = old.filtro; }
    `);
    const itens = [...r.matchAll(/<div class="mov-items">([^<]*)/g)].map(m => m[1]);
    assert.deepStrictEqual(itens, ['Lote F58F0E8E · 2x Pao', 'Lote A9BF71205F724973A6314EFAF58F0E8E · 2x Pao']);
  });
};
