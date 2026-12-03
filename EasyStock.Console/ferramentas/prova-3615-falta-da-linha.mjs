/* eslint-disable no-console */
// Prova da #3615: a linha da lista de Pedidos diz o que falta pela conta do servidor (`aReceber`), a mesma da Ficha
// e do detalhe: cupom e devolução entram. Sem o campo (demonstração), vale a conta dos pagamentos.
//
//   node ferramentas/prova-3615-falta-da-linha.mjs

import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'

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

const { situacaoDoPagamento } = await import('../src/dominio/pedidosCadastro.js')
const { moeda } = await import('../src/dominio/formato.js')

// Cupom de 13 num pedido de 33: falta 20, não 33.
assert.deepEqual(situacaoDoPagamento({ status: 'aguardando', total: 33, totalPago: 0, aReceber: 20 }), { texto: `Falta ${moeda(20)}`, falta: 20 })
// Pago e devolvido: o servidor diz que falta tudo de novo, mesmo com o pagamento na lista.
assert.deepEqual(situacaoDoPagamento({ status: 'aguardando', total: 30, totalPago: 30, aReceber: 30 }), { texto: `Falta ${moeda(30)}`, falta: 30 })
// Quitado do histórico: nada pago e nada a receber.
assert.deepEqual(situacaoDoPagamento({ status: 'entregue', total: 50, totalPago: 0, aReceber: 0 }), { texto: 'Quitado', falta: 0 })
// Parte em dinheiro, o resto em cupom: pago.
assert.deepEqual(situacaoDoPagamento({ status: 'pronto', total: 33, totalPago: 20, aReceber: 0 }), { texto: 'Pago', falta: 0 })
// Cancelado e total zero vêm antes do campo do servidor.
assert.equal(situacaoDoPagamento({ status: 'cancelado', total: 33, totalPago: 0, aReceber: 20 }), null)
assert.deepEqual(situacaoDoPagamento({ status: 'cancelado', total: 33, totalPago: 10, aReceber: 23 }), { texto: `Cancelado com ${moeda(10)} recebido`, falta: 0, sobra: 10 })
assert.equal(situacaoDoPagamento({ status: 'rascunho', total: 0, totalPago: 0, aReceber: 0 }), null)
// Recebeu 40 num pedido de 30 e devolveu 20: o servidor diz que faltam 10, não "10 a mais".
assert.deepEqual(situacaoDoPagamento({ status: 'pronto', total: 30, totalPago: 40, aReceber: 10 }), { texto: `Falta ${moeda(10)}`, falta: 10 })
// Recebido a mais continua pela conta dos pagamentos.
assert.deepEqual(situacaoDoPagamento({ status: 'pronto', total: 30, totalPago: 35, aReceber: 0 }), { texto: `Recebido ${moeda(5)} a mais`, falta: 0, sobra: 5 })
// Sem o campo (demonstração): a conta de antes.
assert.deepEqual(situacaoDoPagamento({ status: 'aguardando', total: 33, totalPago: 0 }), { texto: `Falta ${moeda(33)}`, falta: 33 })
assert.deepEqual(situacaoDoPagamento({ status: 'pronto', total: 33, totalPago: 33 }), { texto: 'Pago', falta: 0 })
// Valor quebrado em centavos não deixa sobra de arredondamento.
assert.deepEqual(situacaoDoPagamento({ status: 'aguardando', total: 100.1, totalPago: 0, aReceber: 50.05 }), { texto: `Falta ${moeda(50.05)}`, falta: 50.05 })

console.log('prova-3615: ok (a linha diz o que falta pela conta do servidor)')
