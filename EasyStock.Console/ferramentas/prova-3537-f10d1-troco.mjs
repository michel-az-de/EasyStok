// #3537 F10d1 (item 1): o troco digitado sem cliente não se perde. Mora na montagem local, vai ao rascunho, soma ao
// rascunho do cliente, volta ao restaurar e chega ao corpo do pedido (observações) no registro.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})
const { acoesDaMontagem, somarRascunhos, ID_SEM_CLIENTE } = await import('../src/aplicacao/montagemSemCliente.js')
const { rascunhoDaMontagem, restaurarRascunho } = await import('../src/aplicacao/janelaDoPedido.js')
const { corpoDoPedido } = await import('../src/infra/api/comandaApi.js')

let estado = { itens: [{ sku: 'coxinha', qtd: 2, obs: '' }] }
const locais = acoesDaMontagem((f) => { estado = f(estado) })
assert.equal(typeof locais.definirTroco, 'function', 'a montagem sem cliente tem a ação de troco')
locais.escolherMeioPagamento(ID_SEM_CLIENTE, 'dinheiro-entrega')
locais.definirTroco(ID_SEM_CLIENTE, 50)
assert.equal(estado.trocoPara, 50, 'o troco fica na montagem local')
assert.equal(estado.meio, 'dinheiro-entrega')

const somado = somarRascunhos(null, estado, { clienteId: 'c1', nome: 'Ana' })
assert.equal(somado.trocoPara, 50, 'somar ao rascunho do cliente leva o troco')
// #3537 F11 (troca da asserção): montagem nova que escolheu o meio traz o troco dela, mesmo vazio; sem meio novo, o antigo fica.
assert.equal(somarRascunhos({ itens: [], trocoPara: 30, meio: 'dinheiro-entrega' }, { ...estado, trocoPara: undefined }, { clienteId: 'c1', nome: 'Ana' }).trocoPara ?? null, null, 'meio novo sem troco: o troco antigo não volta')
assert.equal(somarRascunhos({ itens: [], trocoPara: 30, meio: 'dinheiro-entrega' }, { ...estado, meio: undefined, trocoPara: undefined }, { clienteId: 'c1', nome: 'Ana' }).trocoPara, 30, 'sem meio novo vale o troco do cliente')

const rascunho = rascunhoDaMontagem({ clienteId: 'c1', nome: 'Ana' }, estado, 'revisar', [])
assert.equal(rascunho.trocoPara, 50, 'o rascunho guarda o troco')
assert.equal(restaurarRascunho(rascunho, []).trocoPara, 50, 'restaurar devolve o troco')
assert.equal(rascunhoDaMontagem({ clienteId: 'c1', nome: 'Ana' }, { ...estado, meio: 'pix', trocoPara: undefined }, 'revisar', []).trocoPara ?? null, null)

assert.match(corpoDoPedido({ ...estado, itens: estado.itens }).observacoes, /troco para .*50,00/, 'o registro leva o troco nas observações')
console.log('ok prova-3537-f10d1-troco: troco sem cliente sobrevive à montagem, ao rascunho, à soma, à restauração e ao registro')
