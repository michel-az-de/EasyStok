// #3537 F16: aviso da soma (cada campo num só destino) e escolhas da cliente apagadas só com o POST do pedido confirmado.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" }
    return proximo(url, contexto)
  },
})
const falhas = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 4).join(' ').slice(0, 300)}`) } }
const memoria = new Map([['easystok.sessao', JSON.stringify({ token: 't', expiraEm: Date.now() + 600000, empresa: { id: 'e' }, usuario: { id: 'u' } })]])
globalThis.sessionStorage = { getItem: (k) => memoria.get(k) ?? null, setItem: (k, v) => memoria.set(k, v), removeItem: (k) => memoria.delete(k) }
const { lerSessao } = await import('../src/infra/api/sessao.js')
const { gravarRascunhoDoPedido, lerRascunhoDoPedido } = await import('../src/infra/api/rascunhosDoPedido.js')
const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')
const montagem = await import('../src/aplicacao/montagemSemCliente.js')

const avisar = (antes, montado, final, itens = '1x Lasanha') => montagem.avisoDaSoma({ nome: 'Ana', antes, montado, final, itens })?.replace(/\s/g, ' ')
for (const [nome, antes, montado, final, esperado] of [
  ['nada antes: sem aviso', null, { meio: 'pix' }, { meio: 'pix' }, null],
  ['troco some', { itens: [{}], meio: 'd', trocoPara: 100 }, { meio: 'd' }, { meio: 'd' }, 'Somei ao rascunho de Ana o que você já tinha montado: 1x Lasanha. Retirei: troco de R$ 100,00. Ficou: forma de pagamento.'],
  ['troca e herda', { itens: [{}], janela: 'j1', meio: 'd', trocoPara: 100 }, { janela: 'j2' }, { janela: 'j2', meio: 'd', trocoPara: 100 }, 'Somei ao rascunho de Ana o que você já tinha montado: 1x Lasanha. Troquei: janela de entrega. Ficou: forma de pagamento e troco de R$ 100,00.'],
  ['troco mudou', { itens: [], meio: 'd', trocoPara: 100 }, { meio: 'd', trocoPara: 50 }, { meio: 'd', trocoPara: 50 }, 'Juntei ao que já estava escolhido para Ana o que você tinha montado: 1x Lasanha. Troquei: troco de R$ 100,00 para R$ 50,00. Ficou: forma de pagamento.'],
  ['novo entra uma vez só', { itens: [{}] }, { janela: 'j', meio: 'd', trocoPara: 10 }, { janela: 'j', meio: 'd', trocoPara: 10 }, 'Somei ao rascunho de Ana o que você já tinha montado: 1x Lasanha, janela de entrega, forma de pagamento e troco.'],
]) await conferir(`aviso, ${nome}`, () => assert.equal(avisar(antes, montado, final) ?? null, esperado))

const so = { clienteId: 'c1', nome: 'Ana', itens: [], janela: 'jan-1|2030-01-01', meio: 'dinheiro-entrega', trocoPara: 100 }
const json = (corpo, status = 200) => new Response(JSON.stringify(corpo), { status, headers: { 'content-type': 'application/json' } })
for (const [nome, post, leitura, fica] of [
  ['POST confirmado', () => json({ data: { pedidoId: 'p1' } }), () => json({ data: { pedidoId: 'p1', itens: [] } }), false],
  ['POST confirmado e recarga com falha', () => json({ data: { pedidoId: 'p1' } }), () => json({ error: { message: 'x' } }, 500), false],
  ['POST recusado', () => json({ error: { code: 'X', message: 'recusado' } }, 422), () => json({ data: null }), true],
]) await conferir(`escolhas guardadas, ${nome}`, async () => {
  gravarRascunhoDoPedido(lerSessao(), 'escolhas:c1', so, { semItens: true })
  gravarRascunhoDoPedido(lerSessao(), 'escolhas:c2', { ...so, clienteId: 'c2' }, { semItens: true })
  assert.ok(lerRascunhoDoPedido(lerSessao(), 'escolhas:c1', { semItens: true }), 'a prova não guardou as escolhas')
  let posts = 0
  globalThis.fetch = async (_url, o = {}) => { if ((o.method ?? 'GET') === 'GET') return leitura(); posts += 1; return post() }
  const pedido = { numero: 1, itens: [{ sku: 'lasanha', qtd: 1 }], janela: 'jan-1|2030-01-01', meio: 'dinheiro-entrega', identidadeProposta: { clienteId: 'c1', vinculoRevisao: 1 } }
  const acoes = criarAcoesComandaApi({}, { despachar: () => {}, estadoRef: { current: { conversas: [{ id: 'conv', clienteId: 'c1', vinculoRevisao: 1, pedido }] } } })
  await acoes.gerarPedido('conv', 'dinheiro-entrega', false)
  assert.equal(posts, 1, 'o POST não saiu')
  assert.equal(Boolean(lerRascunhoDoPedido(lerSessao(), 'escolhas:c1', { semItens: true })), fica)
  assert.ok(lerRascunhoDoPedido(lerSessao(), 'escolhas:c2', { semItens: true }), 'apagou as escolhas de outra cliente')
})
if (falhas.length) { console.error(falhas.map((f) => `FALHA ${f}`).join('\n')); process.exit(1) }
console.log('ok prova-3537-f16-dominio: aviso da soma e escolhas apagadas com o POST confirmado')
