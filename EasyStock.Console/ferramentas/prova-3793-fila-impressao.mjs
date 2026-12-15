/* eslint-disable no-console */
// Prova da #3793: a fila de confirmacao da impressao automatica e separada por EMPRESA (nao por usuario).
//
//   node ferramentas/prova-3793-fila-impressao.mjs

import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

await import('./ambienteDoVite.mjs')
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

let passou = 0
const falhas = []
const confere = async (descricao, fn) => {
  try {
    await fn()
    passou += 1
    console.log('ok    ' + descricao)
  } catch (erro) {
    falhas.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 3).join(' ')}`)
  }
}

const armazem = () => {
  const m = new Map()
  return { getItem: (k) => m.get(k) ?? null, setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k) }
}
const { lerSemConfirmar, gravarSemConfirmar, confirmarFila } = await import('../src/aplicacao/useImpressaoAutomatica.js')
const CHAVE = 'easystok.impressao.semConfirmar'
const idsEnviados = () => { const enviados = []; return { enviados, confirmar: async (id) => { enviados.push(id) } } }
const erroHttp = (status) => Object.assign(new Error('x'), { status })

await confere('trocar de empresa nao reenvia o id da anterior', async () => {
  globalThis.localStorage = armazem()
  gravarSemConfirmar(['i1'], 'A')
  const { enviados, confirmar } = idsEnviados()
  await confirmarFila('B:u1', new Set(), confirmar)
  assert.deepEqual(enviados, [])
  assert.deepEqual(lerSemConfirmar('A'), ['i1'], 'a empresa dona ainda guarda o seu')
})

await confere('trocar de usuario na mesma empresa mantem o id', async () => {
  globalThis.localStorage = armazem()
  gravarSemConfirmar(['i1'], 'A')
  const { enviados, confirmar } = idsEnviados()
  await confirmarFila('A:u2', new Set(), confirmar)
  assert.deepEqual(enviados, ['i1'])
})

await confere('404 tira o id da fila', async () => {
  globalThis.localStorage = armazem()
  gravarSemConfirmar(['i1', 'i2'], 'A')
  const tentadas = new Set()
  await confirmarFila('A:u1', tentadas, async (id) => { if (id === 'i1') throw erroHttp(404) })
  assert.deepEqual(lerSemConfirmar('A'), [])
  assert.deepEqual([...tentadas], ['i1', 'i2'])
})

await confere('erro de rede ou 500 mantem o id na fila', async () => {
  globalThis.localStorage = armazem()
  gravarSemConfirmar(['i1', 'i2'], 'A')
  await confirmarFila('A:u1', new Set(), async (id) => { throw id === 'i1' ? new TypeError('rede') : erroHttp(500) })
  assert.deepEqual(lerSemConfirmar('A'), ['i1', 'i2'])
})

await confere('folha que termina depois da troca de conta fica na fila da dona', async () => {
  globalThis.localStorage = armazem()
  globalThis.sessionStorage = armazem()
  globalThis.sessionStorage.setItem('easystok.sessao', JSON.stringify({
    token: 't', empresa: { id: 'B' }, usuario: { id: 'u1' }, expiraEm: Date.now() + 3_600_000,
  }))
  const chamadas = []
  globalThis.fetch = async (url) => { chamadas.push(String(url)); return new Response('{}', { status: 404 }) }
  gravarSemConfirmar(['i1'], 'A')
  await confirmarFila('A:u1', new Set())
  assert.deepEqual(chamadas, [], 'a confirmacao da empresa A nao sai com o token da B')
  assert.deepEqual(lerSemConfirmar('A'), ['i1'], 'a folha continua guardada para a dona')
})

await confere('a lista global antiga e aproveitada na primeira leitura', async () => {
  globalThis.localStorage = armazem()
  globalThis.localStorage.setItem(CHAVE, JSON.stringify(['i1', 'i2']))
  const { enviados, confirmar } = idsEnviados()
  await confirmarFila('A:u1', new Set(), confirmar)
  assert.deepEqual(enviados, ['i1', 'i2'])
  assert.deepEqual(lerSemConfirmar('A'), [])
  globalThis.localStorage.setItem(CHAVE, JSON.stringify(['i3']))
  assert.deepEqual(lerSemConfirmar('A'), ['i3'])
  assert.deepEqual(lerSemConfirmar('B'), [], 'depois de adotada, a lista e so da empresa que leu')
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
process.exit(falhas.length ? 1 : 0)
