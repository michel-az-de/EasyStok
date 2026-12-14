/* eslint-disable no-console */
// Prova da #3767 (F12b, lote 2): dia financeiro igual ao de formato.js, botoes em voo por sku e Ctrl+K so com modulos prontos.
//
//   node ferramentas/prova-3767-lote2.mjs

process.env.TZ = 'Asia/Tokyo' // aparelho fora do fuso da loja
import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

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

const financeiro = await import('../src/dominio/financeiro.js')
const { diaFinanceiro } = financeiro
const { dataIsoNoFuso, somarDiasIso } = await import('../src/dominio/formato.js')

const INSTANTES = ['2026-12-14T02:00:00Z', '2026-12-14T03:00:00Z', '2026-12-14T02:59:59.999Z', '2026-03-01T01:00:00Z', '2027-01-01T02:00:00Z', '2026-11-01T12:00:00Z'].map(Date.parse)
await confere('console-estado-3: diaFinanceiro e dataIsoNoFuso dao o mesmo dia (aparelho em Toquio)', () => {
  for (const ms of INSTANTES) assert.equal(diaFinanceiro(ms), dataIsoNoFuso(ms), new Date(ms).toISOString())
})
await confere('console-estado-3: somarDiasIso cobre virada de mes, ano e bissexto e a copia diaMais saiu', () => {
  for (const [dia, n, esperado] of [['2026-12-31', 1, '2027-01-01'], ['2026-12-14', 7, '2026-12-21'], ['2028-02-28', 1, '2028-02-29'], ['2026-03-01', -1, '2026-02-28'], ['2026-01-01', -1, '2025-12-31'], ['2026-12-14', 0, '2026-12-14']]) {
    assert.equal(somarDiasIso(dia, n), esperado, `${dia} ${n}`)
  }
  assert.equal(financeiro.diaMais, undefined)
})

await confere('console-gestao-2: o botao de B segue desabilitado ate a chamada de B terminar', async () => {
  const { entrarEmVoo, sairDeVoo } = await import('../src/dominio/estadoDeTela.js')
  let voo = new Set()
  voo = entrarEmVoo(voo, 'A')
  voo = entrarEmVoo(voo, 'B')
  voo = sairDeVoo(voo, 'A')
  assert.equal(voo.has('A'), false)
  assert.equal(voo.has('B'), true)
  voo = sairDeVoo(voo, 'B')
  assert.equal(voo.size, 0)
})

await confere('navegacao-3: Ctrl+K e ignorado ate os modulos carregarem', async () => {
  const { deveAbrirBusca } = await import('../src/dominio/estadoDeTela.js')
  const k = { ctrlKey: true, key: 'K', altKey: false }
  assert.equal(deveAbrirBusca(k, false), false)
  assert.equal(deveAbrirBusca(k, true), true)
  assert.equal(deveAbrirBusca({ metaKey: true, key: 'k' }, true), true)
  assert.equal(deveAbrirBusca({ ctrlKey: true, key: 'k', altKey: true }, true), false)
  assert.equal(deveAbrirBusca({ key: 'k' }, true), false)
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
