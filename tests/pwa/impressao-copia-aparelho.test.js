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
    // A mídia é da impressora física e tem de viajar inteira: papel medido lá vale aqui.
    assert.deepStrictEqual(puro(r.v2.impressoras[OASIS].midia), puro(copiaDoOutro().impressoras[OASIS].midia));
    assert.strictEqual(r.v2.impressoras[OASIS].midiaConfirmada, true);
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
  // #3638 (revisão): o toque na impressora não pode forçar um envio de backup. O servidor guarda só
  // os 7 últimos por aparelho; 7 toques nas setas do ajuste fino apagariam o histórico de recuperação.
  test('#3638 mexer na impressora pede o backup do dia, nunca um envio forçado', async () => {
    const HORA = 60 * 60 * 1000;
    const LAST = 'cdb-last-backup-at';
    const pairing = sandbox.localStorage.getItem('cdb-pairing');
    const anterior = sandbox.localStorage.getItem(LAST);
    const enviados = [];
    sandbox.localStorage.setItem('cdb-pairing', JSON.stringify({ apiKey: 'chave-de-teste', deviceId: 'd', lojaId: 'loja-1' }));
    sandbox.AbortController = AbortController;
    // Só o POST de backup interessa: o sandbox tem outras rotinas de rede em curso.
    sandbox.fetch = async (url, opcoes) => {
      if (String(url).endsWith('/devices/me/backup')) enviados.push({ url: String(url), corpo: JSON.parse(opcoes.body) });
      return { ok: true, status: 200, headers: { get() { return null; } }, json: async () => ({ id: 'b1' }) };
    };
    try {
      const guardar = sandbox.window.guardarCopiaDeImpressoras;
      assert.strictEqual(typeof guardar, 'function', 'guardarCopiaDeImpressoras precisa existir');

      // guardar() devolve a promessa do envio: o teste espera o fim, não um relógio.
      sandbox.localStorage.setItem(LAST, String(Date.now() - 2 * HORA));
      await guardar();
      assert.strictEqual(enviados.length, 0, 'backup recente: nada sobe, senão o FIFO de 7 gira');

      sandbox.localStorage.setItem(LAST, String(Date.now() - 25 * HORA));
      await guardar();
      assert.strictEqual(enviados.length, 1, 'passou das 24h: sobe uma vez');

      // #3638: a loja da captura vai no envelope, senão o aparelho que trocou de loja entregaria
      // o perfil da loja antiga (o backup não tem coluna de loja).
      const envelope = JSON.parse(enviados[0].corpo.snapshotJson);
      assert.strictEqual(envelope.lojaId, 'loja-1');
    } finally {
      if (pairing === null) sandbox.localStorage.removeItem('cdb-pairing'); else sandbox.localStorage.setItem('cdb-pairing', pairing);
      if (anterior === null) sandbox.localStorage.removeItem(LAST); else sandbox.localStorage.setItem(LAST, anterior);
      sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
    }
  });

  test('#3638 perfil de versão desconhecida ou sem versão não é copiado', () => {
    const semVersao = copiaDoOutro();
    delete semVersao.versao;

    for (const estranho of [Object.assign(copiaDoOutro(), { versao: 3 }), semVersao]) {
      const r = I().aplicarCopia(vazio(), estranho);

      assert.strictEqual(r.adicionadas, 0, 'o servidor não entende o formato; forçar versao:2 seria mentira');
      assert.deepStrictEqual(Object.keys(r.v2.impressoras), []);
    }
  });
};
