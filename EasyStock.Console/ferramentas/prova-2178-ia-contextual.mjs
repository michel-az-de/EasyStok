// Chave de contexto da IA por clique da ficha: só dado material (identidade, vínculo, situação, mensagem,
// transcrição, item, pagamento) muda a chave. Reler a API, imprimir ou marcar como lida não gasta outra consulta.
//
//   node ferramentas/prova-2178-ia-contextual.mjs
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(nome, contexto, proximo) {
    if (nome.startsWith('.') && !/\.[a-z]+$/i.test(nome)) {
      try { return proximo(nome + '.js', contexto) } catch { /* resolução padrão */ }
    }
    return proximo(nome, contexto)
  },
})

const { revisaoDoContexto } = await import('../src/dominio/contextoDaSugestao.js')
const { chaveDaAssistencia } = await import('../src/aplicacao/contextoAssistencia.js')

const conversa = { id: 'c1', estado: 'Em atendimento', mensagens: [{ id: 'm1', dir: 'in', texto: 'Tem cardápio?', em: '2026-11-01T12:00:00Z' }], pedido: null }
const identidade = 'empresa-a:ana'
const chave = chaveDaAssistencia(conversa, identidade)
assert.ok(chave.includes('m1'))
assert.notEqual(chave, chaveDaAssistencia(conversa, 'empresa-b:ana'))
assert.notEqual(chave, chaveDaAssistencia(conversa, 'empresa-a:bia'))
assert.notEqual(chave, chaveDaAssistencia({ ...conversa, id: 'c2' }, identidade), 'outra conversa, outra chave')
for (const mudanca of [{ clienteId: 'outra-pessoa' }, { vinculoRevisao: 1 }, { estado: 'Assumida' }, { assumidaPorUsuarioId: 'outra-atendente' }])
  assert.notEqual(chave, chaveDaAssistencia({ ...conversa, ...mudanca }, identidade), 'identidade e situação invalidam a sugestão')
assert.notEqual(revisaoDoContexto(conversa), revisaoDoContexto({ ...conversa, mensagens: [...conversa.mensagens, { id: 'm2', dir: 'in', texto: 'Na verdade, quero retirar.' }] }))
assert.notEqual(revisaoDoContexto(conversa), revisaoDoContexto({ ...conversa, mensagens: [{ ...conversa.mensagens[0], transcricao: 'Dois pratos.' }] }))
const comPedido = { ...conversa, pedido: { pedidoId: 'p1', estado: 'aguardando', totalPagoApi: 0, itens: [] } }
assert.notEqual(revisaoDoContexto(comPedido), revisaoDoContexto({ ...comPedido, pedido: { ...comPedido.pedido, totalPagoApi: 40 } }))
assert.equal(revisaoDoContexto(comPedido), revisaoDoContexto({ ...comPedido, naoLidas: 0, pedido: { ...comPedido.pedido, leitura: 4321, canhotoImpresso: true } }), 'polling e impressão não gastam outra consulta')

console.log('OK: chave de contexto da IA por clique da ficha.')
