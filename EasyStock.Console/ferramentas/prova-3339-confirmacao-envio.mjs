/* eslint-disable no-console */
// Prova do texto da confirmação de "Enviar e assumir": diz com quem a conversa está e que enviar assume,
// sem repetir fala da conversa.
//
//   node ferramentas/prova-3339-confirmacao-envio.mjs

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
    if (url.endsWith('.json')) return { format: 'module', shortCircuit: true, source: 'export default ' + readFileSync(new URL(url), 'utf8') }
    return proximo(url, contexto)
  },
})

const { descricaoDaConfirmacao } = await import('../src/features/atendimento/confirmacaoDeEnvioAssumindo.js')

const agora = new Date('2026-11-25T10:00:00-03:00').getTime()
const iso = (m) => new Date(agora - m * 60_000).toISOString()
const base = {
  id: 'c1', nome: 'Maria Souza', canal: 'WhatsApp', estado: 'Aberto', responsavel: null, passagem: null,
  cliente: { tags: [], notas: [] }, pedido: null,
}

let passou = 0
const falhas = []
const caso = (descricao, fn) => {
  try {
    fn()
    passou += 1
    console.log('ok    ' + descricao)
  } catch (erro) {
    falhas.push(descricao)
    console.log('FALHA ' + descricao + '\n      ' + (erro.message ?? erro).split('\n')[0])
  }
}

const conversaCom = (mensagens, extra = {}) => ({ ...base, mensagens, ...extra })

caso('sem responsável: a confirmação diz que a conversa ainda não tem dono e que enviar assume', () => {
  const descricao = descricaoDaConfirmacao(conversaCom([{ id: 'm1', dir: 'in', texto: 'Oi, a entrega é que horas?', em: iso(5) }]))
  assert.match(descricao, /Maria ainda não tem responsável/)
  assert.match(descricao, /você assume a conversa/)
})

caso('com responsável: a confirmação diz com quem a conversa está', () => {
  const descricao = descricaoDaConfirmacao(conversaCom([{ id: 'm1', dir: 'in', texto: 'Oi', em: iso(5) }], { responsavel: 'Thati' }))
  assert.match(descricao, /A conversa de Maria está com Thati/)
})

caso('última fala da atendente ou aviso da esteira não entram na confirmação', () => {
  const atendente = conversaCom([
    { id: 'm1', dir: 'in', texto: 'Oi', em: iso(5) },
    { id: 'm2', dir: 'out', texto: 'Oi, já te respondo', em: iso(4) },
  ])
  assert.doesNotMatch(descricaoDaConfirmacao(atendente), /Oi, já te respondo/)
  const esteira = conversaCom([
    { id: 'm1', dir: 'in', texto: 'Oi', em: iso(5) },
    { id: 'm2', dir: 'out', automatica: true, regra: 'esteira-saiu', texto: 'Pedido saiu para entrega', em: iso(4) },
  ])
  assert.doesNotMatch(descricaoDaConfirmacao(esteira), /Pedido saiu/)
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
