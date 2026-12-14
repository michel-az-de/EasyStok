/* eslint-disable no-console */
// Prova da #3766 (F12a, lote 3): canhoto "a conferir" por empresa e usuario; recusa parcial do lote de papel.
//
//   node ferramentas/prova-3766-lote3.mjs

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
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) {
      return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true\nexport const API_BASE = ''\n" }
    }
    return proximo(url, contexto)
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
const entrarComo = (empresaId, usuarioId) => {
  globalThis.sessionStorage = armazem()
  globalThis.sessionStorage.setItem('easystok.sessao', JSON.stringify({
    empresa: { id: empresaId }, usuario: { id: usuarioId }, expiraEm: Date.now() + 3600000,
  }))
}

await confere('conferir: canhoto de uma empresa/usuario nao aparece para outra sessao e volta para a dona', async () => {
  globalThis.localStorage = armazem()
  const { lerConferir, gravarConferir } = await import('../src/aplicacao/useImpressaoAutomatica.js')
  entrarComo('A', 'u1')
  gravarConferir([{ id: 'i1', pedidoId: 'p1' }])
  entrarComo('B', 'u1')
  assert.deepEqual(lerConferir(), [], 'outra empresa nao ve')
  gravarConferir([{ id: 'i2', pedidoId: 'p2' }])
  entrarComo('A', 'u2')
  assert.deepEqual(lerConferir(), [], 'outro usuario da mesma empresa nao ve')
  entrarComo('A', 'u1')
  assert.deepEqual(lerConferir(), [{ id: 'i1', pedidoId: 'p1' }], 'a dona ve o seu, sem o da B')
  entrarComo('B', 'u1')
  assert.deepEqual(lerConferir(), [{ id: 'i2', pedidoId: 'p2' }], 'gravar na A nao apagou a B')
  gravarConferir([])
  entrarComo('A', 'u1')
  assert.equal(lerConferir().length, 1, 'esvaziar a B nao apaga a A')
})

await confere('conferir: sem sessao (demonstracao) tem escopo proprio, teto de 50 e JSON corrompido', async () => {
  globalThis.localStorage = armazem()
  globalThis.sessionStorage = armazem()
  const { lerConferir, gravarConferir, escopoDaSessao } = await import('../src/aplicacao/useImpressaoAutomatica.js')
  assert.equal(escopoDaSessao(null, false), 'demo')
  gravarConferir(Array.from({ length: 60 }, (_, i) => ({ id: `i${i}`, pedidoId: 'p' })), 'demo')
  assert.equal(lerConferir('demo').length, 50)
  entrarComo('A', 'u1')
  assert.deepEqual(lerConferir(), [], 'a sessao nao ve o da demonstracao')
  globalThis.localStorage.setItem('easystok.impressao.conferir', '{nao e json')
  assert.deepEqual(lerConferir(), [])
})

await confere('conferir: impressao iniciada na A e resultado depois da troca para a B nao entra na B e nao some da A', async () => {
  globalThis.localStorage = armazem()
  const { lerConferir, gravarConferir, escopoDaSessao, destinoDoConferir } = await import('../src/aplicacao/useImpressaoAutomatica.js')
  const sessaoA = { empresa: { id: 1 }, usuario: { id: 'u1' } }
  const origem = escopoDaSessao(sessaoA, true)
  entrarComo(2, 'u1')
  const atual = escopoDaSessao(JSON.parse(globalThis.sessionStorage.getItem('easystok.sessao')), true)
  const destino = destinoDoConferir(origem, atual)
  assert.equal(destino.mostrar, false, 'a B nao ve o resultado da A')
  assert.equal(destino.gravarEm, origem, 'grava na fatia da A')
  gravarConferir([{ id: 'iA', pedidoId: 'pA' }], destino.gravarEm)
  assert.deepEqual(lerConferir(), [], 'o que lerConferir devolve para a B continua vazio')
  entrarComo(1, 'u1')
  assert.deepEqual(lerConferir(), [{ id: 'iA', pedidoId: 'pA' }], 'a A ve quando volta')
  assert.deepEqual(destinoDoConferir(origem, origem), { mostrar: true, gravarEm: origem })
})

await confere('conferir: sessao ausente com fonte API nao grava (a fatia demo e so da demonstracao)', async () => {
  globalThis.localStorage = armazem()
  globalThis.sessionStorage = armazem()
  const { lerConferir, gravarConferir, escopoDaSessao, destinoDoConferir } = await import('../src/aplicacao/useImpressaoAutomatica.js')
  assert.equal(escopoDaSessao(null, true), null)
  assert.deepEqual(destinoDoConferir(null, null), { mostrar: false, gravarEm: null })
  gravarConferir([{ id: 'x', pedidoId: 'p' }], null)
  assert.equal(globalThis.localStorage.getItem('easystok.impressao.conferir'), null, 'nada gravado')
  assert.deepEqual(lerConferir(), [])
})

// ── Lote de papel: recusa parcial ────────────────────────────────────────────
const AGORA = Date.parse('2026-10-08T15:00:00Z')
const conversa = (id, numero, estado, pedidoId) => ({ id, nome: id, mensagens: [], pedido: { numero, estado, pedidoId, janela: null } })
const ROTA_LOTE = (m, u) => m === 'POST' && u.endsWith('/api/atendimento/esteira/lote')

function montarFetch(rotas) {
  const chamadas = []
  globalThis.fetch = async (url, { method = 'GET', body } = {}) => {
    chamadas.push({ metodo: method, url, corpo: body ? JSON.parse(body) : null })
    for (const [teste, resposta] of rotas) {
      if (teste(method, url)) return new Response(JSON.stringify({ data: resposta.data }), { status: resposta.status ?? 200 })
    }
    return new Response(JSON.stringify({ error: 'falhou' }), { status: 500 })
  }
  return chamadas
}

await confere('lote parcial da API: fica aberto so o recusado e a nova tentativa manda so o que falta', async () => {
  const { criarAcoesLoteApi } = await import('../src/aplicacao/api/lote.js')
  const acao = await import('../src/aplicacao/acoes.js')
  const { reducer, estadoInicial } = await import('../src/aplicacao/reducer.js')
  const chamadas = montarFetch([[ROTA_LOTE, { data: {
    aplicados: 1, rejeitados: 1,
    linhas: [
      { linha: 1, sucesso: true, motivo: null },
      { linha: 2, sucesso: false, motivo: 'Transição inválida' },
    ],
  } }]]) // a releitura do pedido cai em 500
  const conversas = [conversa('c1', '#A1', 'pago', 'p-1'), conversa('c2', '#A2', 'preparo', 'p-2')]
  let estado = {
    ...estadoInicial({ conversas }),
    conexao: { online: true, offlineDesde: 'x', voltouEm: '2026-10-08T14:40:00Z', pedidosAbertos: ['#A1', '#A2'] },
  }
  const estadoRef = { get current() { return estado } }
  const { lancarLotePapel } = criarAcoesLoteApi({ despachar: (a) => { estado = reducer(estado, a) }, estadoRef })
  const selecoes = { c1: 'preparo', c2: 'embalado' }
  const r = await lancarLotePapel(selecoes, AGORA)
  assert.deepEqual(r.rejeitados.map((x) => x.numero), ['#A2'])
  assert.deepEqual(estado.conexao.pedidosAbertos, ['#A2'], 'a pendencia e so o recusado, a faixa conta 1')
  assert.ok(!estado.conexao.pedidosAbertos.includes('#A1'))
  assert.ok(acao.LOTE_PAPEL_LANCADO_API)

  chamadas.length = 0
  await lancarLotePapel(selecoes, AGORA)
  const post = chamadas.find((c) => c.metodo === 'POST')
  assert.deepEqual(post.corpo.linhas.map((l) => [l.pedidoId, l.passo]), [['p-2', 'pronto']], 'nenhum passo ja aplicado e reenviado')
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
process.exit(falhas.length ? 1 : 0)
