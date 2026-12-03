/* eslint-disable no-console */
// Prova da #3611: o console lê do servidor o que falta receber e se cancelar exige a gerência.
//   - a lista de Pedidos usa `exigeGerenciaParaCancelar` da linha (pedido pago só com cupom: "só a gerência");
//   - a Ficha (acoesDoPedido) usa o `exigeGerenciaParaCancelar` da comanda;
//   - `saldoApi`, a Barra e o extrato mostram o mesmo `aReceber` do servidor (zero no quitado do histórico);
//   - sem os campos (demonstração), vale a conta de antes.
//
//   node ferramentas/prova-3611-saldo-e-cancelamento-do-servidor.mjs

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
    if (url.endsWith('/infra/fonteDados.js')) {
      return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true\nexport const API_BASE = ''\n" }
    }
    if (url.endsWith('.json')) {
      return { format: 'module', shortCircuit: true, source: 'export default ' + readFileSync(new URL(url), 'utf8') }
    }
    return proximo(url, contexto)
  },
})

const { motivoParaNaoCancelarPedido } = await import('../src/dominio/pedidosCadastro.js')
const { saldoApi, extratoDoPedido, exigeGerenciaParaCancelar } = await import('../src/dominio/pagamento.js')
const { acoesDoPedido } = await import('../src/features/ficha-cliente/apresentacaoDaFicha.js')
const { pedidoDaApi } = await import('../src/infra/api/comandaApi.js')

const operador = { permitido: true, capacidades: { cancelarPedidoPago: false } }
const SO_GERENCIA = 'Pedido com pagamento: só a gerência cancela'

// Lista: a linha do servidor manda; sem o campo, o total pago (o comportamento de antes).
assert.equal(motivoParaNaoCancelarPedido({ status: 'aguardando', totalPago: 0, exigeGerenciaParaCancelar: true }, operador), SO_GERENCIA,
  'pedido pago só com cupom: a lista não oferece cancelar ao operador')
assert.equal(motivoParaNaoCancelarPedido({ status: 'aguardando', totalPago: 0, exigeGerenciaParaCancelar: false }, operador), null)
assert.equal(motivoParaNaoCancelarPedido({ status: 'aguardando', totalPago: 10, exigeGerenciaParaCancelar: false }, operador), null,
  'o false do servidor vale sobre a conta local (?? e não ||)')
assert.equal(exigeGerenciaParaCancelar({ totalPagoApi: 10, exigeGerenciaApi: false }), false, 'idem na Ficha')
assert.equal(motivoParaNaoCancelarPedido({ status: 'aguardando', totalPago: 10 }, operador), SO_GERENCIA, 'sem o campo vale o total pago')
assert.equal(motivoParaNaoCancelarPedido({ status: 'aguardando', totalPago: 0 }, operador), null)

// Comanda da API: os campos chegam ao pedido do console.
const daApi = (extra) => pedidoDaApi({
  pedidoId: '11111111-1111-1111-1111-111111111111', status: 'aguardando', total: 33, frete: 0, itens: [],
  totalPago: 0, alocado: 13, ...extra,
})
const soCupom = daApi({ aReceber: 20, exigeGerenciaParaCancelar: true })
assert.equal(soCupom.aReceberApi, 20)
assert.equal(soCupom.exigeGerenciaApi, true)
assert.equal(exigeGerenciaParaCancelar(soCupom), true)
const ficha = acoesDoPedido({ pedido: soCupom, fonteApi: true, capacidades: { cancelarPedidoPago: false } })
assert.equal(ficha.podeCancelar, false, 'a Ficha segue a mesma regra da lista')
assert.equal(acoesDoPedido({ pedido: soCupom, fonteApi: true, capacidades: { cancelarPedidoPago: true } }).podeCancelar, true)

// Saldo: Barra (saldoApi) e extrato mostram o mesmo número do servidor, inclusive o zero do quitado do histórico.
const quitado = daApi({ status: 'entregue', alocado: 0, aReceber: 0, exigeGerenciaParaCancelar: false })
assert.equal(saldoApi(quitado), 0, 'quitado do histórico não tem saldo, mesmo sem alocado')
assert.equal(extratoDoPedido(quitado).saldo, 0, 'o extrato diz o mesmo que a Barra')
assert.equal(saldoApi(soCupom), 20)
assert.equal(extratoDoPedido(soCupom).saldo, saldoApi(soCupom))

// Sem os campos (servidor sem saldo financeiro ou demonstração): a conta de antes.
const semCampos = daApi({})
assert.equal(semCampos.aReceberApi, undefined)
assert.equal(saldoApi(semCampos), 20, '33 menos 13 de alocado')
assert.equal(exigeGerenciaParaCancelar(semCampos), true, 'o alocado conta como pagamento')
assert.equal(exigeGerenciaParaCancelar({ totalPagoApi: 0 }), false)

console.log('prova-3611: lista, Ficha, Barra e extrato leem a regra do servidor; sem ela, a conta de antes')
