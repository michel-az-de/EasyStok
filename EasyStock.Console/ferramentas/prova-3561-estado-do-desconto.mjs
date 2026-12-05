// #3561: estado do desconto de primeiro pedido para o cartão do Início, sem navegador. Percentual e data vêm
// da configuração da casa; a data vale no próprio dia e depois dela o desconto está vencido.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})
const { estadoDoDesconto } = await import('../src/dominio/entregasApi.js')

const HOJE = '2026-12-20'
const estado = (c) => estadoDoDesconto(c, HOJE)

// Carregando: sem estado.
assert.equal(estado(null), null)

// Desligado: percentual nulo ou 0, com ou sem data.
const desligado = { situacao: 'desligado', texto: 'Desligado' }
assert.deepEqual(estado({ percentual: null, ate: null }), desligado)
assert.deepEqual(estado({ percentual: 0, ate: null }), desligado)
assert.deepEqual(estado({ percentual: 0, ate: '2026-12-25T00:00:00' }), desligado)

// Ligado sem data, com data futura e com data igual a hoje (vale no próprio dia).
assert.deepEqual(estado({ percentual: 10, ate: null }), { situacao: 'ligado', texto: 'Ligado: 10% sem data limite' })
assert.deepEqual(estado({ percentual: 10, ate: '2026-12-25T00:00:00' }), { situacao: 'ligado', texto: 'Ligado: 10% até 25/12/2026' })
assert.deepEqual(estado({ percentual: 10, ate: '2026-12-20T00:00:00' }), { situacao: 'ligado', texto: 'Ligado: 10% até 20/12/2026' })
assert.deepEqual(estado({ percentual: 10, ate: '2026-12-20' }), { situacao: 'ligado', texto: 'Ligado: 10% até 20/12/2026' })

// Percentual com vírgula.
assert.deepEqual(estado({ percentual: 7.5, ate: null }), { situacao: 'ligado', texto: 'Ligado: 7,5% sem data limite' })

// Vencido: a data passou.
assert.deepEqual(estado({ percentual: 10, ate: '2026-12-19T00:00:00' }), { situacao: 'vencido', texto: 'Venceu em 19/12/2026' })

console.log('OK: estado do desconto (carregando, desligado, ligado com e sem data, no próprio dia, vencido, vírgula).')
