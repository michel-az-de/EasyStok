// #3962: pedido de canal ainda nao aceito (aguardando_aceite_canal) e conhecido do Console: cai em "aguardando" (nao paga, nao
// cozinha) e NAO e status desconhecido (que bloquearia a Ficha com o status cru).
import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* resolução padrão */ }
    }
    return proximo(especificador, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" }
    return proximo(url, contexto)
  },
})
const { pedidoDaApi } = await import('../src/infra/api/comandaApi.js')

const pedido = status => pedidoDaApi({ pedidoId: '11111111-2222-3333-4444-555555555555', status, total: 50, itens: [] })

const canal = pedido('aguardando_aceite_canal')
assert.equal(canal.estado, 'aguardando')
assert.equal(canal.statusApi, 'aguardando_aceite_canal')
assert.equal(canal.statusDesconhecido, false)
// Controle: um status que o servidor inventar amanha continua marcado como desconhecido.
assert.equal(pedido('status_do_futuro').statusDesconhecido, true)
console.log('prova-3962-status-canal ok')
