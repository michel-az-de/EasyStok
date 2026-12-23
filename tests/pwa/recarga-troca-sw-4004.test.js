// Testes: a troca de service worker espera a tela ficar livre para recarregar (#4004)
//
// Depois de um deploy o SW novo assume (skipWaiting) quando o app volta ao primeiro plano e o controllerchange
// recarregava na hora, apagando o pedido em digitação. Agora a recarga passa pela mesma guarda da #3424.
'use strict';

const fs = require('fs');
const path = require('path');

module.exports = function ({ test, sandbox, assert }) {
  const appDoBoot = sandbox.window.cdbApp;
  const pausa = ms => new Promise(r => setTimeout(r, ms));
  const ESPERA = 800; // a tela é conferida a cada 500 ms
  const arranque = fs.readFileSync(path.join(__dirname, '../../EasyStock.Api/wwwroot/pwa/js/app-arranque.js'), 'utf8');

  function montar() {
    const reloadOriginal = sandbox.location.reload;
    const tela = { ocupada: false, reloads: 0 };
    sandbox.location.reload = () => { tela.reloads++; };
    sandbox.window.cdbApp = Object.assign({}, appDoBoot, { telaOcupada: () => tela.ocupada });
    sandbox.fetch = async () => ({ ok: true, status: 200, headers: { get() { return null; } }, json: async () => ({ acceptedIds: [] }) });
    return {
      tela,
      async desmontar() {
        tela.ocupada = false;
        await pausa(ESPERA);
        sandbox.location.reload = reloadOriginal;
        sandbox.fetch = () => Promise.reject(new Error('fetch nao implementado em testes'));
        if (appDoBoot) sandbox.window.cdbApp = appDoBoot; else delete sandbox.window.cdbApp;
      }
    };
  }

  test('#4004 o controllerchange não chama location.reload direto', () => {
    const bloco = arranque.slice(arranque.indexOf("addEventListener('controllerchange'"));
    const listener = bloco.slice(0, bloco.indexOf('});'));
    assert.ok(!/location\.reload\(\)/.test(listener), 'o listener deve usar a recarga com guarda, não location.reload()');
    assert.ok(/cdbRecarregarPorNovoSw/.test(listener), 'o listener chama cdbRecarregarPorNovoSw');
  });

  test('#4004 SW novo com tela ocupada não recarrega; tela livre, recarrega uma vez', async () => {
    await pausa(200);
    const t = montar();
    try {
      t.tela.ocupada = true;
      assert.strictEqual(typeof sandbox.window.cdbRecarregarPorNovoSw, 'function', 'cdbRecarregarPorNovoSw existe');
      sandbox.window.cdbRecarregarPorNovoSw();
      await pausa(ESPERA * 2);
      assert.strictEqual(t.tela.reloads, 0, 'com o pedido em digitação a tela não recarrega');
      t.tela.ocupada = false;
      await pausa(ESPERA);
      assert.strictEqual(t.tela.reloads, 1, 'tela livre: uma recarga');
      await pausa(ESPERA);
      assert.strictEqual(t.tela.reloads, 1, 'e só uma');
    } finally { await t.desmontar(); }
  });

  test('#4004 SW novo com tela livre recarrega como hoje', async () => {
    await pausa(200);
    const t = montar();
    try {
      assert.strictEqual(typeof sandbox.window.cdbRecarregarPorNovoSw, 'function', 'cdbRecarregarPorNovoSw existe');
      sandbox.window.cdbRecarregarPorNovoSw();
      await pausa(ESPERA);
      assert.strictEqual(t.tela.reloads, 1, 'tela livre: recarrega');
    } finally { await t.desmontar(); }
  });
};
