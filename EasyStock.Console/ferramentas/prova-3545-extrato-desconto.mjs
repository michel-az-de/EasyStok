// #3545: o extrato da Ficha com o desconto de primeiro pedido, sem navegador. O total da API já vem líquido
// (pratos + frete - desconto): "Itens" volta a ser a soma dos pratos e o desconto ganha a própria linha.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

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
const { extratoDoPedido } = await import('../src/dominio/pagamento.js')
const { pedidoDaApi } = await import('../src/infra/api/comandaApi.js')

const base = { pedidoId: 'p1', frete: 8, estado: 'aguardando', totalPagoApi: 0 }

// Pratos 125, frete 8, desconto 12,50: a API manda total 120,50.
const com = extratoDoPedido({ ...base, totalApi: 120.5, desconto: 12.5 })
assert.equal(com.itens, 125)
assert.equal(com.desconto, 12.5)
assert.equal(com.frete, 8)
assert.equal(com.total, 120.5)
assert.equal(com.saldo, 120.5)

// Sem desconto (campo ausente ou 0): a saída é a de antes, com desconto 0.
const antes = extratoDoPedido({ ...base, totalApi: 133 })
assert.equal(antes.itens, 125)
assert.equal(antes.desconto, 0)
assert.deepEqual(extratoDoPedido({ ...base, totalApi: 133, desconto: 0 }), antes)

// A leitura da API leva o desconto até o pedido (0 quando a API não manda).
const api = { pedidoId: 'p1', status: 'Confirmado', itens: [], total: 120.5, frete: 8, totalPago: 0 }
assert.equal(pedidoDaApi({ ...api, desconto: 12.5 }).desconto, 12.5)
assert.equal(pedidoDaApi(api).desconto, 0)

console.log('OK: extrato com desconto (itens 125, desconto 12,50, total 120,50) e sem desconto igual ao de antes.')
