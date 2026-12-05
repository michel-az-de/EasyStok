'use strict';

// #3638: copiar o perfil de impressora de outro aparelho da mesma loja. Aqui vai só a decisão
// de o que entra e o que fica; a busca no servidor é da tela (sync.listarCopiasDeImpressoras).
module.exports = function ({ test, sandbox, assert }) {
  const puro = v => JSON.parse(JSON.stringify(v));
  const OASIS = 'AA:BB:CC:DD:EE:01';
  const WTP = 'BB:BB:CC:DD:EE:02';

  const I = () => sandbox.window.cdbImpressoras;
  const P = () => sandbox.window.cdbPapeis;

  function impressora(mac, nome, linguagem) {
    return {
      address: mac, nome, apelido: '', linguagem, linguagemManual: false,
      midia: P().paraMidia(linguagem === 'tspl' ? P().PADRAO_TSPL : P().PADRAO_ESCPOS),
      midiaConfirmada: true, densidade: 10, velocidade: 3, inverter: false,
      calibradaEm: '2026-11-30T12:00:00.000Z', offsetMm: { x: 1.5, y: -2 }
    };
  }

  const vazio = () => ({ versao: 2, impressoras: {}, papeis: { etiqueta: null, cupom: null } });

  const copiaDoOutro = () => ({
    versao: 2,
    impressoras: { [OASIS]: impressora(OASIS, 'OIA-8381-B', 'tspl'), [WTP]: impressora(WTP, 'WTP05', 'escpos') },
    papeis: { etiqueta: OASIS, cupom: WTP }
  });

  test('#3638 aparelho sem impressora recebe tudo, com papel e ajuste fino', () => {
    const r = I().aplicarCopia(vazio(), copiaDoOutro());

    assert.strictEqual(r.adicionadas, 2);
    assert.strictEqual(r.mantidas, 0);
    assert.deepStrictEqual(Object.keys(r.v2.impressoras).sort(), [OASIS, WTP].sort());
    assert.strictEqual(r.v2.papeis.etiqueta, OASIS);
    assert.strictEqual(r.v2.papeis.cupom, WTP);
    assert.deepStrictEqual(puro(r.v2.impressoras[OASIS].offsetMm), { x: 1.5, y: -2 });
    assert.strictEqual(r.v2.impressoras[OASIS].calibradaEm, '2026-11-30T12:00:00.000Z');
  });

  test('#3638 impressora que já existe aqui não é sobrescrita pela cópia', () => {
    const local = vazio();
    local.impressoras[OASIS] = impressora(OASIS, 'OIA-8381-B', 'tspl');
    local.impressoras[OASIS].apelido = 'Cozinha';
    local.impressoras[OASIS].densidade = 7;
    local.papeis.etiqueta = OASIS;

    const r = I().aplicarCopia(local, copiaDoOutro());

    assert.strictEqual(r.adicionadas, 1);
    assert.strictEqual(r.mantidas, 1);
    assert.strictEqual(r.v2.impressoras[OASIS].apelido, 'Cozinha');
    assert.strictEqual(r.v2.impressoras[OASIS].densidade, 7);
    assert.strictEqual(r.v2.papeis.cupom, WTP);
  });

  test('#3638 papel já escolhido aqui não muda', () => {
    const local = vazio();
    local.impressoras[WTP] = impressora(WTP, 'WTP05', 'escpos');
    local.papeis.etiqueta = WTP;
    local.papeis.cupom = WTP;

    const r = I().aplicarCopia(local, copiaDoOutro());

    assert.strictEqual(r.v2.papeis.etiqueta, WTP);
    assert.strictEqual(r.v2.papeis.cupom, WTP);
  });

  test('#3638 cópia estranha ou vazia não muda nada e não derruba', () => {
    const local = vazio();
    local.impressoras[WTP] = impressora(WTP, 'WTP05', 'escpos');
    local.papeis.cupom = WTP;

    for (const ruim of [null, undefined, {}, { versao: 2 }, { versao: 2, impressoras: {}, papeis: {} }, 'texto', []]) {
      const r = I().aplicarCopia(local, ruim);
      assert.strictEqual(r.adicionadas, 0);
      assert.deepStrictEqual(Object.keys(r.v2.impressoras), [WTP]);
      assert.strictEqual(r.v2.papeis.cupom, WTP);
    }
  });

  test('#3638 aplicar a mesma cópia duas vezes dá o mesmo resultado', () => {
    const uma = I().aplicarCopia(vazio(), copiaDoOutro());
    const duas = I().aplicarCopia(uma.v2, copiaDoOutro());

    assert.strictEqual(duas.adicionadas, 0);
    assert.deepStrictEqual(puro(duas.v2), puro(uma.v2));
  });
};
