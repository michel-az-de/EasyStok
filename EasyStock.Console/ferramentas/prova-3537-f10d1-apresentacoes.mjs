// #3537 F10d1 (item 2, RN-48): em apresentações agrupadas (SKUs distintos) cada cápsula tem o estado dela. A 2ª
// esgotada avisa e AINDA VENDE; prato comum e prato com porções ficam como estavam.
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
const { opcoesDoCartao } = await import('../src/dominio/opcoesDoCartao.js')
const base = { nome: 'Lasanha', disponivelHoje: true, preco: 48 }
const a = { ...base, sku: 'lasanha-600', porcao: '600 g', estoque: 5 }
const b = { ...base, sku: 'lasanha-1kg', porcao: '1 kg', preco: 79, estoque: 0 }
const c = { ...base, sku: 'lasanha-fam', porcao: 'Família', preco: 110, estoque: 1 }
const d = { ...base, sku: 'lasanha-ind', porcao: 'Individual', preco: 20, disponivelHoje: false }

const grupo = opcoesDoCartao([a, b, c, d])
assert.deepEqual(grupo.map((o) => o.aviso), [null, 'esgotada', 'só 1', 'fora do dia'])
assert.equal(grupo[1].situacao.vendavel, true, 'a esgotada ainda vende (RN-48)')
assert.equal(grupo[1].livre, true, 'a esgotada não fica desabilitada')
assert.equal(grupo[3].situacao.vendavel, false, 'a fora do dia não soma')

assert.deepEqual(opcoesDoCartao([a]).map((o) => o.aviso), [null], 'prato comum igual')
const comPorcoes = { ...a, porcoes: [{ id: 'p1', rotulo: '600 g', preco: 48, disponivel: true }, { id: 'p2', rotulo: 'Família', preco: 110, disponivel: false }] }
assert.deepEqual(opcoesDoCartao([comPorcoes]).map((o) => [o.rotulo, o.livre, o.aviso]), [['600 g', true, null], ['Família', false, 'esgotada']], 'prato com porções igual')
console.log('ok prova-3537-f10d1-apresentacoes: cada apresentação agrupada avisa o próprio estado e a esgotada vende')
