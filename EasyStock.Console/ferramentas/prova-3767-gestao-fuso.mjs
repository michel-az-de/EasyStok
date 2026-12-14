/* eslint-disable no-console */
// Prova da #3767 (F12b): quantidade com milhar na perda e fuso de Brasilia na janela de entrega e nos avisos.
//
//   node ferramentas/prova-3767-gestao-fuso.mjs

process.env.TZ = 'Asia/Tokyo' // aparelho fora do fuso da loja: o dia de Brasilia nao pode vazar daqui
import { registerHooks } from 'node:module'
import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) {
      return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true\nexport const API_BASE = ''\n" }
    }
    if (url.endsWith('.json')) {
      return { format: 'module', shortCircuit: true, source: 'export default ' + readFileSync(new URL(url), 'utf8') }
    }
    return proximo(url, contexto)
  },
})

const { criarGestaoPerdas } = await import('../src/aplicacao/perdas.js')
const { janelaVisivelHoje } = await import('../src/dominio/entrega.js')
const { agruparAvisos } = await import('../src/dominio/avisosDaSessao.js')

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

const corposEnviados = async (quantidade) => {
  const corpos = []
  globalThis.fetch = async (url, { body } = {}) => {
    if (body) corpos.push(JSON.parse(body))
    return new Response(JSON.stringify({ data: null }), { status: 200 })
  }
  const gestao = criarGestaoPerdas({ recarregar: async () => {}, aoErro: () => {}, aoFeito: () => {} })
  await gestao.lancar({ produtoId: 'p-1', quantidade, motivo: 'PerdaNoPreparo', nome: 'Farinha' })
  return corpos
}

await confere('perda: "1.500" e mil e quinhentos, como o custo (console-gestao-1)', async () => {
  assert.equal((await corposEnviados('1.500'))[0]?.quantidade, 1500)
})
await confere('perda: "1,5", "1.5" e "0.500" seguem decimais', async () => {
  assert.equal((await corposEnviados('1,5'))[0]?.quantidade, 1.5)
  assert.equal((await corposEnviados('1.5'))[0]?.quantidade, 1.5)
  assert.equal((await corposEnviados('0.500'))[0]?.quantidade, 0.5)
})

// 14/12/2026 02:00 UTC = domingo 13/12 23:00 em Brasilia (e segunda 11:00 em Toquio).
const NOITE_DE_DOMINGO = Date.parse('2026-12-14T02:00:00Z')
await confere('janela de entrega usa o dia da semana de Brasilia (morto-front-2)', () => {
  assert.equal(janelaVisivelHoje({ diasSemana: [0] }, NOITE_DE_DOMINGO), true)
  assert.equal(janelaVisivelHoje({ diasSemana: [1] }, NOITE_DE_DOMINGO), false)
})
await confere('avisos: Hoje e Ontem contam pelo dia de Brasilia (morto-front-1)', () => {
  const grupos = agruparAvisos([
    { id: 'a', createdAt: '2026-12-13T12:00:00Z' }, // domingo 09:00 em Brasilia
    { id: 'b', createdAt: '2026-12-12T15:00:00Z' }, // sabado 12:00 em Brasilia
    { id: 'c', createdAt: '2026-12-11T15:00:00Z' },
  ], NOITE_DE_DOMINGO)
  const por = Object.fromEntries(grupos.map((g) => [g.titulo, g.avisos.map((x) => x.id)]))
  assert.deepEqual(por, { Hoje: ['a'], Ontem: ['b'], Anteriores: ['c'] })
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
