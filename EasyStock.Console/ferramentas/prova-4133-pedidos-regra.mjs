// #4133, área Pedidos: a regra que reconhece na releitura o pagamento que ficou sem resposta.
//   node ferramentas/prova-4133-pedidos-regra.mjs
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

const { lancamentosIguais, pagamentoEntrou, rotuloDoCanal } = await import('../src/dominio/pedidosCadastro.js')

const lista = [{ id: 'c', valor: 30, metodo: 'pix' }, { id: 'a', valor: 30.001, metodo: 'PIX' }, { id: 'b', valor: 30, metodo: 'dinheiro' }, { id: 'd', valor: 10, metodo: 'pix' }]
for (const pagamentos of [lista, lista.toReversed()])
  assert.deepEqual(lancamentosIguais(pagamentos, { valor: 30, metodo: 'pix' }), ['a', 'c'], 'P2 só mesmo valor (em centavos) e mesma forma, em ordem fixa')
assert.deepEqual(lancamentosIguais(lista, { valor: 0.1 + 0.2, metodo: 'pix' }), [])
assert.deepEqual(lancamentosIguais(undefined, { valor: 30, metodo: 'pix' }), [], 'P2 pedido sem lançamentos')
// #4170: entrou é um igual que não estava lá e que não é de outra pessoa.
const pix = (id, registradoPorUserId) => ({ id, valor: 30, metodo: 'pix', registradoPorUserId })
for (const [agora, entrou, caso, quem = 'eu'] of [
  [[pix('a', 'eu')], false, 'só o que já estava'],
  [[pix('a', 'eu'), pix('b', 'eu')], true, 'um a mais'],
  [[pix('b', 'eu')], true, 'o de antes foi desfeito em outro aparelho'],
  [[pix('a', 'eu'), pix('b', 'colega')], false, 'o novo é de um colega'],
  [[pix('a'), pix('b')], false, 'sem o autor, é o cliente pelo link'],
  [[pix('b', 'colega')], true, 'sem o usuário da sessão, vale o id novo', null],
  [[{ ...pix('b', 'eu'), metodo: 'dinheiro' }], false, 'outra forma'],
  [undefined, false, 'sem lançamentos'],
]) assert.equal(pagamentoEntrou(agora, { valor: 30, metodo: 'pix', iguaisAntes: ['a'] }, quem), entrou, `4170 ${caso}`)
assert.deepEqual(['mobile-import', 'storefront-guest'].map(rotuloDoCanal), ['Aplicativo', 'Site'], 'P10')
console.log('ok    4133 pedidos: regra')
