// Testes: Detalhes do lote abre e mostra o historico do lote (#3642)
//
// openBatchDetails lia uma variavel `logs` que nunca existiu: tocar em Detalhes lancava ReferenceError.
'use strict';

module.exports = function ({ test, reset, assert, runInSandbox }) {
  test('#3642: Detalhes do lote mostra os 10 eventos mais novos do lote, do mais novo ao mais antigo', () => {
    reset();
    const html = runInSandbox(`(function () {
      const original = document.getElementById;
      const corpo = { innerHTML: '' };
      document.getElementById = function (id) { return id === 'batchDetailsBody' ? corpo : original.apply(document, arguments); };
      try {
        batches = [{ id: 'b-3642', code: 'L1', createdAt: 1000, items: [] }];
        // logAction grava o mais novo no inicio da lista.
        const eventos = [];
        for (let n = 12; n >= 1; n--) eventos.push({ ts: n * 1000, entityType: 'batch', entityId: 'b-3642', summary: 'evento-' + n + ';' });
        eventos.unshift({ ts: 99000, entityType: 'batch', entityId: 'outro', summary: 'de-outro-lote' });
        localStorage.setItem('cdb-audit-log', JSON.stringify(eventos));
        openBatchDetails('b-3642');
        return corpo.innerHTML;
      } finally {
        document.getElementById = original;
        localStorage.removeItem('cdb-audit-log');
      }
    })()`);
    const vistos = (html.match(/evento-\d+;/g) || []).map(s => Number(s.slice(7, -1)));
    assert.deepStrictEqual(vistos, [12, 11, 10, 9, 8, 7, 6, 5, 4, 3]);
    assert.ok(html.indexOf('de-outro-lote') < 0);
  });
};
