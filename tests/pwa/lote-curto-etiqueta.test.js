// Testes — hotfix: a etiqueta imprime o lote curto, não o UUID de 32 caracteres (#3432; código b2 da #2317).
'use strict';

module.exports = function ({ test, runInSandbox, assert }) {
  const UUID = 'b2-6fc11854-2675-4b6c-9f0a-1ddc10129aa9';

  test('hotfix lote: etiqueta de lote b2 imprime só os 8 últimos caracteres', () => {
    const r = JSON.parse(runInSandbox(`(function(){
      const et = { lote: codigoDoLote({ id: '${UUID}' }), productName: 'Ravioli', codigoBarras: 'X' };
      return JSON.stringify({ campo: camposDaEtiqueta(et).lote, cheio: et.lote });
    })()`));
    assert.strictEqual(r.cheio, '6FC1185426754B6C9F0A1DDC10129AA9', 'identidade segue com o UUID inteiro');
    assert.strictEqual(r.campo, '10129AA9');
  });

  test('hotfix lote: bitmap da térmica de 58 mm recebe o lote curto', () => {
    const r = runInSandbox(`(function(){
      const T = window.cdbEtiquetaTermica;
      let visto = null;
      window.cdbEtiquetaTermica = Object.assign({}, T, { gerar: (et) => { visto = et.lote; return {}; } });
      try { etiquetaTermica({ lote: codigoDoLote({ id: '${UUID}' }), productName: 'Ravioli' }); }
      finally { window.cdbEtiquetaTermica = T; }
      return visto;
    })()`);
    assert.strictEqual(r, '10129AA9');
  });

  test('hotfix lote: código legado curto sai inteiro na etiqueta', () => {
    const r = runInSandbox(`camposDaEtiqueta({ lote: 'LOT-260514-abc123', productName: 'X' }).lote`);
    assert.strictEqual(r, 'LOT-260514-abc123');
  });
};
