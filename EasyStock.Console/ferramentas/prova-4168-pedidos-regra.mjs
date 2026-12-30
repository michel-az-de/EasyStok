// #4168, área Pedidos: a frase de quem voltou a comprar.
//   node ferramentas/prova-4168-pedidos-regra.mjs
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

const { clientesQueVoltaram, fraseDeQuemVoltou } = await import('../src/dominio/pedidosCadastro.js')

const frase = (recompra, primeiraCompra, vendas) => fraseDeQuemVoltou(clientesQueVoltaram({ recompra, primeiraCompra }), vendas)
assert.equal(frase(54, 50), '54 das 104 compras são de quem já comprou antes')
assert.equal(frase(1, 2), '1 das 3 compras é de quem já comprou antes')
assert.equal(frase(0, 104), 'As 104 compras são de clientes novos')
assert.equal(frase(0, 1), 'A única compra é de cliente novo')
assert.equal(frase(104, 0), 'As 104 compras são de quem já comprou antes')
assert.equal(frase(1, 0), 'A única compra é de quem já comprou antes')
// Venda de balcão não tem cliente e entra no "Vendido": aí a frase diz de quais compras fala, para as contas não brigarem.
assert.equal(frase(54, 50, 104), '54 das 104 compras são de quem já comprou antes')
assert.equal(frase(54, 50, 105), '54 das 104 compras com cliente são de quem já comprou antes')
assert.equal(frase(0, 90, 104), 'As 90 compras com cliente são de clientes novos')
assert.equal(frase(90, 0, 104), 'As 90 compras com cliente são de quem já comprou antes')
assert.equal(frase(0, 1, 2), 'A única compra com cliente é de cliente novo')
console.log('ok    4168 pedidos: regra')
