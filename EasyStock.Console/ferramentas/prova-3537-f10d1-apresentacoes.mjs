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
const { opcoesDoCartao, itemDoEstado } = await import('../src/dominio/opcoesDoCartao.js')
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
// Décima revisão: o prato avulso mostra o tamanho que o nome não traz; se o nome já traz, não repete.
assert.equal(opcoesDoCartao([{ ...a, nome: 'Caldo verde', porcao: '500 ml' }])[0].rotulo, '500 ml', 'dois tamanhos com o mesmo nome ficam iguais')
assert.equal(opcoesDoCartao([{ ...a, nome: 'Caldo verde 500 ml', porcao: '500 ml' }])[0].rotulo, null)
assert.equal(opcoesDoCartao([{ ...a, nome: 'Caldo verde', porcao: '' }])[0].rotulo, null)
// Nona revisão: o estado do cartão agrupado é o do melhor tamanho, não o do primeiro da lista.
assert.equal(itemDoEstado([a, b]).sku, a.sku, 'o primeiro disponível continua valendo')
assert.equal(itemDoEstado([d, a]).sku, a.sku, 'fora do dia não esconde o tamanho que vende')
assert.equal(itemDoEstado([b, c]).sku, c.sku, 'esgotado não esconde o tamanho com saldo')
assert.equal(itemDoEstado([d, b]).sku, b.sku, 'o esgotado ainda vende (RN-48)')
assert.equal(itemDoEstado([d]).sku, d.sku, 'tudo fora do dia fica fora do dia')
console.log('ok prova-3537-f10d1-apresentacoes: cada apresentação agrupada avisa o próprio estado e a esgotada vende')
