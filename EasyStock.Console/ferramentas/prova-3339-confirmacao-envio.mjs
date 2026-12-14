/* eslint-disable no-console */
// Prova do texto da confirmação de "Enviar e assumir": diz com quem a conversa está e que enviar assume.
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

const base = {
  id: 'c1', nome: 'Maria Souza', canal: 'WhatsApp', estado: 'Aberto', responsavel: null, passagem: null,
  cliente: { tags: [], notas: [] }, pedido: null, mensagens: [],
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

caso('sem responsável: a confirmação diz que a conversa ainda não tem dono e que enviar assume', () => {
  const descricao = descricaoDaConfirmacao(base)
  assert.match(descricao, /Maria ainda não tem responsável/)
  assert.match(descricao, /você assume a conversa/)
})

caso('com responsável: a confirmação diz com quem a conversa está', () => {
  const descricao = descricaoDaConfirmacao({ ...base, responsavel: 'Thati' })
  assert.match(descricao, /A conversa de Maria está com Thati/)
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
