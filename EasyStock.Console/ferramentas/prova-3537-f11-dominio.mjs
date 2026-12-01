// #3537 F11: regras puras da montagem sem cliente. (3) escolhas sem itens sobrevivem na chave sem-cliente e só nela;
// (4) o troco da montagem nova vale quando ela escolheu o meio; (6) a abertura do pedido do cliente é descartável.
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
const memoria = new Map()
globalThis.sessionStorage = { getItem: (k) => memoria.get(k) ?? null, setItem: (k, v) => memoria.set(k, String(v)), removeItem: (k) => memoria.delete(k) }
const sessao = { empresa: { id: 'e1' }, usuario: { id: 'u1' } }
const { somarRascunhos } = await import('../src/aplicacao/montagemSemCliente.js')
const { lerRascunhoDoPedido, gravarRascunhoDoPedido, temRascunhoDoPedido } = await import('../src/infra/api/rascunhosDoPedido.js')

const falhas = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0].slice(0, 200)}`) } }
const ana = { clienteId: 'c1', nome: 'Ana' }
const soEscolhas = { itens: [], janela: 'jan-1', meio: 'dinheiro-entrega', trocoPara: 100 }

await conferir('(3) somar escolhas sem itens leva janela, meio e troco', () => {
  const r = somarRascunhos(null, soEscolhas, ana)
  assert.ok(r, 'devolveu null')
  assert.equal(r.janela, 'jan-1'); assert.equal(r.meio, 'dinheiro-entrega'); assert.equal(r.trocoPara, 100)
  assert.deepEqual(r.itens, [])
})
await conferir('(3) sem itens e sem escolhas não soma nada', () => {
  assert.equal(somarRascunhos(null, { itens: [] }, ana), null)
  assert.deepEqual(somarRascunhos({ itens: [{ sku: 'a', qtd: 1 }] }, { itens: [] }, ana), { itens: [{ sku: 'a', qtd: 1 }] })
})
await conferir('(3) a chave sem-cliente guarda escolhas sem itens e lê de volta', () => {
  gravarRascunhoDoPedido(sessao, 'sem-cliente', soEscolhas, { semItens: true })
  const lido = lerRascunhoDoPedido(sessao, 'sem-cliente', { semItens: true })
  assert.equal(lido?.janela, 'jan-1'); assert.equal(lido?.trocoPara, 100)
})
await conferir('(3) a chave sem-cliente sem nada apaga', () => {
  gravarRascunhoDoPedido(sessao, 'sem-cliente', { itens: [] }, { semItens: true })
  assert.equal(lerRascunhoDoPedido(sessao, 'sem-cliente', { semItens: true }), null)
})
await conferir('(3) rascunho de cliente sem itens continua apagando, e a leitura comum não vê escolhas sem itens', () => {
  gravarRascunhoDoPedido(sessao, 'c1', soEscolhas)
  assert.equal(lerRascunhoDoPedido(sessao, 'c1'), null)
  gravarRascunhoDoPedido(sessao, 'sem-cliente', soEscolhas, { semItens: true })
  assert.equal(lerRascunhoDoPedido(sessao, 'sem-cliente'), null, 'a leitura sem a opção não pode enxergar')
  assert.equal(temRascunhoDoPedido(sessao, 'sem-cliente'), false, 'não pode virar "Continuar pedido"')
  gravarRascunhoDoPedido(sessao, 'c2', soEscolhas, { semItens: true })
  assert.equal(lerRascunhoDoPedido(sessao, 'c2', { semItens: true }), null, 'a opção só vale na chave sem-cliente')
})
await conferir('(4) meio escolhido na montagem nova: o troco dela vale, mesmo vazio', () => {
  const antigo = { itens: [], trocoPara: 30, meio: 'dinheiro-entrega' }
  const r = somarRascunhos(antigo, { itens: [{ sku: 'c', qtd: 1 }], meio: 'dinheiro-entrega' }, ana)
  assert.equal(r.trocoPara ?? null, null)
  assert.equal(somarRascunhos(antigo, { itens: [{ sku: 'c', qtd: 1 }], meio: 'pix' }, ana).trocoPara ?? null, null)
  assert.equal(somarRascunhos(antigo, { itens: [{ sku: 'c', qtd: 1 }], meio: 'dinheiro-entrega', trocoPara: 50 }, ana).trocoPara, 50)
})
await conferir('(4) meio não escolhido na montagem nova: o troco antigo fica', () => {
  const antigo = { itens: [], trocoPara: 30, meio: 'dinheiro-entrega' }
  const r = somarRascunhos(antigo, { itens: [{ sku: 'c', qtd: 1 }] }, ana)
  assert.equal(r.trocoPara, 30); assert.equal(r.meio, 'dinheiro-entrega')
})
await conferir('(6) abertura nova descarta a anterior e cancelar descarta a atual', async () => {
  const { novaAbertura } = await import('../src/aplicacao/aberturaDoPedido.js')
  const a = novaAbertura(); assert.equal(a.vale(), true)
  const b = novaAbertura(); assert.equal(a.vale(), false, 'a anterior ainda valia'); assert.equal(b.vale(), true)
  b.cancelar(); assert.equal(b.vale(), false)
  const c = novaAbertura(); assert.equal(c.vale(), true)
})
if (falhas.length) { console.error(falhas.map((f) => `FALHA ${f}`).join('\n')); process.exit(1) }
console.log('ok prova-3537-f11-dominio: escolhas sem itens, troco da montagem nova e abertura descartável')
