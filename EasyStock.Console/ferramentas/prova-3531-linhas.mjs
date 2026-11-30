// #3531: o mesmo prato em duas linhas da comanda em rascunho. Cada linha muda sozinha (quantidade, observação e
// remoção), o saldo local segue a linha tocada e as linhas continuam separadas ao reabrir o rascunho e ao recarregar.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(s, c, next) { if (s.startsWith('.') && !/\.[a-z]+$/i.test(s)) { try { return next(s + '.js', c) } catch { /* resolução original */ } } return next(s, c) },
  load(url, c, next) { return url.endsWith('/infra/fonteDados.js') ? { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" } : next(url, c) },
})
const guardado = new Map()
globalThis.sessionStorage = { getItem: (k) => guardado.get(k) ?? null, setItem: (k, v) => guardado.set(k, String(v)), removeItem: (k) => guardado.delete(k) }

const dominio = await import('../src/dominio/pedido.js')
const j = await import('../src/aplicacao/janelaDoPedido.js')
const { casosRascunhoDaComanda: casos } = await import('../src/aplicacao/casos/rascunhoDaComanda.js')
const { criarAcoesLocais } = await import('../src/aplicacao/criarAcoes.js')
const { itemPorSku } = await import('../src/dominio/cardapio.js')
const { corpoDoPedido, pedidoDaApi } = await import('../src/infra/api/comandaApi.js')
const { gravarVisita, lerVisita } = await import('../src/infra/api/visitaDaSessao.js')

// Antes da correção a linha era o sku: a prova roda lá e falha pelo comportamento.
const chaveDaLinha = dominio.chaveDaLinha ?? ((l) => l.sku)
const bolo = (estoque) => ({ sku: 'bolo', nome: 'Bolo de pote', preco: 12, estoque })

function mesa(estoque = 20) {
  const m = { estado: { conversas: [{ id: 'c', mensagens: [], pedido: null }], catalogo: { cardapio: [bolo(estoque)] }, producao: { lotes: [], descobertos: [] }, alertasEstoque: [] } }
  m.acoes = criarAcoesLocais({
    despachar: (a) => { m.estado = casos[a.tipo](m.estado, a) },
    agoraRef: { current: 0 }, estadoRef: { get current() { return m.estado } },
  })
  m.linhas = () => m.estado.conversas[0].pedido.itens
  m.ver = () => m.linhas().map((l) => [l.qtd, l.obs])
  m.chave = (i) => chaveDaLinha(m.linhas()[i])
  m.saldo = () => m.estado.catalogo.cardapio[0].estoque
  m.somar = (qtd) => m.acoes.adicionarItem('c', itemPorSku(m.estado.catalogo.cardapio, 'bolo'), qtd)
  return m
}
// O cenário da issue: {2, 'sem coco'} e {3, ''}.
function duasLinhas(estoque) {
  const m = mesa(estoque)
  m.somar(2)
  m.acoes.ajustarObservacao('c', m.chave(0), 'sem coco')
  m.somar(3)
  assert.deepEqual(m.ver(), [[2, 'sem coco'], [3, '']])
  return m
}
const chavesUnicas = (itens) => assert.equal(new Set(itens.map(chaveDaLinha)).size, itens.length, `chaves repetidas: ${itens.map(chaveDaLinha)}`)

const falhas = []
let total = 0
function caso(nome, rodar) {
  total += 1
  try { rodar() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 6).join(' ')}`) }
}

caso('o +1 na segunda linha muda só ela', () => {
  const m = duasLinhas()
  m.acoes.ajustarQuantidade('c', m.chave(1), 1)
  assert.deepEqual(m.ver(), [[2, 'sem coco'], [4, '']])
  assert.equal(m.saldo(), 14)
})

caso('a quantidade digitada vale só para a linha', () => {
  const m = duasLinhas()
  m.acoes.definirQuantidade('c', m.chave(1), 7)
  assert.deepEqual(m.ver(), [[2, 'sem coco'], [7, '']])
  assert.equal(m.saldo(), 11)
  m.acoes.definirQuantidade('c', m.chave(0), 1)
  assert.deepEqual(m.ver(), [[1, 'sem coco'], [7, '']])
  assert.equal(m.saldo(), 12)
})

caso('anotar a segunda não reescreve a primeira', () => {
  const m = duasLinhas()
  m.acoes.ajustarObservacao('c', m.chave(1), 'sem calda')
  assert.deepEqual(m.ver(), [[2, 'sem coco'], [3, 'sem calda']])
})

for (const [indice, sobra, saldo] of [[0, [[3, '']], 17], [1, [[2, 'sem coco']], 18]]) {
  caso(`remover a linha ${indice + 1} deixa a outra e devolve só a quantidade dela`, () => {
    const m = duasLinhas()
    m.acoes.removerItem('c', m.chave(indice))
    assert.deepEqual(m.ver(), sobra)
    assert.equal(m.saldo(), saldo)
  })
}

caso('o "−" até zerar tira só a linha tocada', () => {
  const m = duasLinhas()
  for (let i = 0; i < 3; i += 1) m.acoes.ajustarQuantidade('c', m.chave(1), -1)
  assert.deepEqual(m.ver(), [[2, 'sem coco']])
  assert.equal(m.saldo(), 18)
})

caso('descartar o pedido zera as duas linhas e devolve o saldo das duas', () => {
  const m = duasLinhas()
  for (const chave of m.linhas().map(chaveDaLinha)) m.acoes.removerItem('c', chave)
  assert.deepEqual(m.ver(), [])
  assert.equal(m.saldo(), 20)
})

caso('excesso de saldo fica na linha que passou', () => {
  const m = duasLinhas(4)
  assert.equal(m.saldo(), 0)
  m.acoes.removerItem('c', m.chave(1))
  assert.equal(m.saldo(), 2, 'da segunda só 2 unidades tinham saído do estoque')
  m.acoes.removerItem('c', m.chave(0))
  assert.equal(m.saldo(), 4)
})

caso('observações iguais não fundem linhas, e o "+" do cardápio soma na primeira igual', () => {
  const m = duasLinhas()
  m.acoes.ajustarObservacao('c', m.chave(0), '')
  m.acoes.ajustarQuantidade('c', m.chave(1), 1)
  assert.deepEqual(m.ver(), [[2, ''], [4, '']])
  m.somar()
  assert.deepEqual(m.ver(), [[3, ''], [4, '']])
  chavesUnicas(m.linhas())
})

caso('tirar e somar de novo não repete a identidade da linha', () => {
  const m = duasLinhas()
  m.acoes.removerItem('c', m.chave(0))
  m.acoes.ajustarObservacao('c', m.chave(0), 'sem calda')
  m.somar()
  assert.deepEqual(m.ver(), [[3, 'sem calda'], [1, '']])
  chavesUnicas(m.linhas())
  m.acoes.ajustarQuantidade('c', m.chave(1), 1)
  assert.deepEqual(m.ver(), [[3, 'sem calda'], [2, '']])
})

caso('o cartão do cardápio conta todas as linhas e o "−" age na linha que o "+" soma', () => {
  const m = duasLinhas()
  const pedido = () => m.estado.conversas[0].pedido
  assert.equal(dominio.quantidadeNoPedido(pedido(), 'bolo'), 5)
  m.acoes.ajustarQuantidade('c', dominio.chaveDoToque(pedido(), 'bolo'), -1)
  assert.deepEqual(m.ver(), [[2, 'sem coco'], [2, '']])
  m.acoes.removerItem('c', m.chave(0))
  m.acoes.ajustarQuantidade('c', dominio.chaveDoToque(pedido(), 'bolo'), -1)
  assert.deepEqual(m.ver(), [[1, '']], 'a única linha restante é a segunda, e o "−" ainda a alcança')
})

caso('sem linha lisa, o "−" do cartão age na última do prato', () => {
  const m = duasLinhas()
  m.acoes.ajustarObservacao('c', m.chave(1), 'sem calda')
  m.acoes.ajustarQuantidade('c', dominio.chaveDoToque(m.estado.conversas[0].pedido, 'bolo'), -1)
  assert.deepEqual(m.ver(), [[2, 'sem coco'], [2, 'sem calda']])
})

for (const ordem of [[[2, 'sem coco'], [3, '']], [[3, ''], [2, 'sem coco']]]) {
  caso(`reabrir o rascunho devolve as linhas (${ordem.map(([q]) => q).join(' e ')})`, () => {
    const montado = { itens: ordem.map(([qtd, obs]) => ({ sku: 'bolo', qtd, obs })) }
    const guardadas = j.rascunhoDaMontagem({ clienteId: 'x' }, montado, 'itens', [bolo(20)]).itens
    assert.deepEqual(guardadas.map((l) => [l.qtd, l.obs]), ordem)
    const volta = mesa()
    j.remontarNaJanela(volta.acoes, { conversaId: 'c' }, guardadas, volta.estado.catalogo.cardapio)
    assert.deepEqual(volta.ver(), ordem)
    assert.equal(volta.saldo(), 15)
    chavesUnicas(volta.linhas())
  })
}

const sessao = { empresa: { id: 'e' }, usuario: { id: 'u' } }
const gravarELer = (itens) => {
  gravarVisita(sessao, { comandas: { c: { numero: '1', itens } } })
  return lerVisita(sessao).comandas.c.itens
}

caso('recarregar a página mantém a identidade de cada linha', () => {
  const m = duasLinhas()
  const volta = gravarELer(m.linhas())
  assert.deepEqual(volta.map(chaveDaLinha), m.linhas().map(chaveDaLinha))
  chavesUnicas(volta)
  // A segunda linha sozinha também volta com a mesma identidade.
  m.acoes.removerItem('c', m.chave(0))
  assert.deepEqual(gravarELer(m.linhas()).map(chaveDaLinha), m.linhas().map(chaveDaLinha))
})

caso('comanda guardada antes, sem identidade, volta com linhas distintas', () => {
  const antiga = (qtd, idLinha) => ({ sku: 'bolo', qtd, obs: '', ...(idLinha ? { idLinha } : {}) })
  for (const itens of [[antiga(1), antiga(2), antiga(3)], [antiga(1), antiga(2, 2), antiga(3)], [antiga(1), antiga(2), antiga(3, 2)]]) {
    const volta = gravarELer(itens)
    assert.deepEqual(volta.map((l) => l.qtd), [1, 2, 3])
    chavesUnicas(volta)
  }
})

caso('o pedido lido do servidor volta com linhas distintas', () => {
  const item = (quantidade, observacao) => ({ cardapioItemId: 'bolo', quantidade, observacao, nome: 'Bolo de pote', precoUnitario: 12 })
  const lido = pedidoDaApi({ pedidoId: '11111111-2222', status: 'Rascunho', total: 60, itens: [item(2, 'sem coco'), item(3, null)] })
  assert.deepEqual(lido.itens.map((l) => [l.qtd, l.obs]), [[2, 'sem coco'], [3, '']])
  chavesUnicas(lido.itens)
})

caso('o pedido enviado à API continua uma linha por item, sem a identidade local', () => {
  const itens = corpoDoPedido(duasLinhas().estado.conversas[0].pedido).itens
  assert.deepEqual(itens, [
    { cardapioItemId: 'bolo', qtd: 2, observacao: 'sem coco' },
    { cardapioItemId: 'bolo', qtd: 3, observacao: null },
  ])
})

assert.equal(falhas.length, 0, `\n${falhas.length} de ${total} casos falharam:\n- ${falhas.join('\n- ')}`)
console.log(`prova-3531-linhas: ok (${total} casos)`)
