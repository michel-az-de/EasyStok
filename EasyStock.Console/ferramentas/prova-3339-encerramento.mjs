/* eslint-disable no-console */
// Prova da #3339 (R1D-01, `docs/dev/anexos-estresse-atendimento-2026-11-25/r1-devolucao-reclamacao.md`): Concluir
// marcava "Enviar mensagem de encerramento" para quem ainda espera estorno. Otávio pediu R$ 85,00 de volta,
// o estorno não estava marcado, e o clique em Concluir mandou "Por hoje é só". Desde a #3745 a caixa nasce sempre
// desmarcada (sem automação de despedida), e o modal diz qual estorno falta.
//
//   node ferramentas/prova-3339-encerramento.mjs

import assert from 'node:assert/strict'
import fs from 'node:fs'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

let ok = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); ok++; console.log(`ok  ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA  ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

const dominio = await import('../src/dominio/resumoAtendimento.js')
const { avisoDoEstornoAoEncerrar } = dominio

// Caso do R1D-01: pedido pago, estorno de R$ 85,00 pedido na reclamação e ainda não marcado.
const otavio = {
  pedido: {
    numero: 41,
    estado: 'pronto',
    cobranca: { pagaEm: 1, valorPago: 85, estornadaEm: null },
    ocorrencia: { estado: 'em_apuracao', encerradaEm: null, estorno: null, historico: [{ autor: 'cliente', texto: 'Quero o dinheiro de volta' }] },
  },
}

// Sem pendência: pedido pago sem reclamação, e pedido com estorno já marcado.
const semPendencia = { pedido: { numero: 42, estado: 'pronto', cobranca: { pagaEm: 1, valorPago: 60, estornadaEm: null }, ocorrencia: null } }
const estornado = {
  pedido: {
    numero: 43,
    estado: 'pronto',
    cobranca: { pagaEm: 1, valorPago: 85, estornadaEm: 2, valorEstornado: 85 },
    ocorrencia: { estado: 'encerrada_com_estorno', encerradaEm: 2, estorno: { motivo: 'lasanha virada', valor: 85, em: 2 }, historico: [] },
  },
}

// #3745: sem regra de despedida automática, a caixa nasce desmarcada para todo mundo, como no master antes da remoção.
caso('#3745: a caixa "Enviar mensagem de encerramento" nasce desmarcada', () => {
  assert.equal(dominio.despedirAoEncerrar, undefined, 'despedirAoEncerrar voltou: a caixa não pode nascer marcada')
  const modal = fs.readFileSync(new URL('../src/features/encerramento/ModalEncerrar.jsx', import.meta.url), 'utf8')
  assert.match(modal, /\[enviarMensagem, setEnviarMensagem\] = useState\(false\)/)
})

caso('o resumo conta como "Você" só o que a equipe escreveu', () => {
  const trecho = [{ dir: 'in' }, { dir: 'out' }, { dir: 'out', automatica: true }, { dir: 'sistema' }]
  assert.deepEqual(dominio.mensagensDoTrecho(trecho), { cliente: 1, voce: 1, total: 2 })
})

caso('R1D-01: o modal mostra a linha do estorno não marcado', () => {
  assert.equal(typeof avisoDoEstornoAoEncerrar, 'function', 'avisoDoEstornoAoEncerrar não existe')
  assert.match(avisoDoEstornoAoEncerrar(otavio), /^Estorno de R\$\s85,00 não marcado$/)
})

caso('sem pendência, nenhuma linha de estorno', () => {
  assert.equal(avisoDoEstornoAoEncerrar(semPendencia), null)
})

caso('estorno já marcado não gera linha', () => {
  assert.equal(avisoDoEstornoAoEncerrar(estornado), null)
})

// No modo API a conversa não traz a ocorrência: o modal lê as do pedido em `GET /api/ocorrencias?pedidoId=` e passa a lista
// (formato do OcorrenciaDto). Sem a lista (ainda carregando, ou a leitura falhou), vale o que a conversa já tem.
const doPedido = (extra = {}) => ({ id: 'o1', status: 'aberta', reembolsoValor: null, reembolsoEm: null, reembolsoSituacao: null, ...extra })

caso('modo API: o modal diz o estorno que a ocorrência aberta ainda não concluiu', () => {
  const pedido = [doPedido({ reembolsoValor: 85, reembolsoSolicitadoEm: '2026-11-25T12:00:00Z' })]
  assert.match(avisoDoEstornoAoEncerrar(semPendencia, pedido), /^Estorno de R\$\s85,00 não marcado$/)
})

// Revisão da PR: o estorno online confirmado pelo provedor chega com `reembolsoSituacao: 'confirmado'` e `reembolsoEm`
// ainda nulo enquanto a ocorrência segue aberta; dizer "não marcado" levaria a devolver o dinheiro duas vezes.
caso('modo API: estorno confirmado, recusado ou sem valor não gera a linha', () => {
  for (const o of [doPedido({ reembolsoValor: 85, reembolsoEm: '2026-11-25T13:00:00Z' }), doPedido({ reembolsoValor: 85, reembolsoSituacao: 'recusado' }), doPedido({ reembolsoValor: 85, reembolsoSituacao: 'confirmado' }), doPedido(), doPedido({ status: 'resolvida', reembolsoValor: 85 })]) {
    assert.equal(avisoDoEstornoAoEncerrar(semPendencia, [o]), null)
  }
})

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
