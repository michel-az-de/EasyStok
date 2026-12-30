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

const { lancamentosIguais, rotuloDoCanal } = await import('../src/dominio/pedidosCadastro.js')

const lista = [{ valor: 30, metodo: 'pix' }, { valor: 30.001, metodo: 'PIX' }, { valor: 30, metodo: 'dinheiro' }, { valor: 10, metodo: 'pix' }]
assert.equal(lancamentosIguais(lista, { valor: 30, metodo: 'pix' }), 2, 'P2 conta só mesmo valor (em centavos) e mesma forma')
assert.equal(lancamentosIguais(lista, { valor: 0.1 + 0.2, metodo: 'pix' }), 0)
assert.equal(lancamentosIguais(undefined, { valor: 30, metodo: 'pix' }), 0, 'P2 pedido sem lançamentos')
assert.deepEqual(['mobile-import', 'storefront-guest'].map(rotuloDoCanal), ['Aplicativo', 'Site'], 'P10')
console.log('ok    4133 pedidos: regra')
