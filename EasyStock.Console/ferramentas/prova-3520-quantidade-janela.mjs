// #3520: quantidade digitável na janela "Novo pedido". Regras puras: a janela manda a quantidade desejada, o saldo local
// nunca é criado pelo sobe e desce, o aviso sai uma vez por ajuste e o rascunho volta sem uma soma por unidade.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(s, c, next) { if (s.startsWith('.') && !/\.[a-z]+$/i.test(s)) { try { return next(s + '.js', c) } catch { /* resolução original */ } } return next(s, c) },
  load(url, c, next) { return url.endsWith('/infra/fonteDados.js') ? { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" } : next(url, c) },
})
const j = await import('../src/aplicacao/janelaDoPedido.js')
const { casosRascunhoDaComanda: casos } = await import('../src/aplicacao/casos/rascunhoDaComanda.js')
const acao = await import('../src/aplicacao/acoes.js')
const { itemPorSku } = await import('../src/dominio/cardapio.js')
const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')

let n = 0
const bolo = (estoque) => ({ sku: 'bolo', nome: 'Bolo de pote', preco: 12, estoque })
const inicio = (estoque) => ({ conversas: [{ id: 'c', mensagens: [], pedido: null }], catalogo: { cardapio: [bolo(estoque)] }, producao: { lotes: [], descobertos: [] }, alertasEstoque: [] })
const somar = (estado, qtd) => casos[acao.ADICIONAR_ITEM](estado, { id: 'c', item: itemPorSku(estado.catalogo.cardapio, 'bolo'), numeroPedido: '1', alertaId: `a${n += 1}`, agora: 0, qtd })
const ajustar = (estado, mudanca) => casos[acao.AJUSTAR_QUANTIDADE](estado, { id: 'c', chave: 'bolo', alertaId: `a${n += 1}`, agora: 0, ...mudanca })
const remover = (estado) => casos[acao.REMOVER_ITEM](estado, { id: 'c', chave: 'bolo' })
const linhas = (estado) => estado.conversas[0].pedido.itens
const saldo = (estado) => estado.catalogo.cardapio[0].estoque

// 1. Quantidade desejada além do saldo e de volta: o saldo termina onde começou, com um aviso só.
{
  let e = somar(inicio(6))
  e = ajustar(e, { para: 15 })
  assert.equal(linhas(e)[0].qtd, 15)
  assert.equal(saldo(e), 0)
  assert.equal(linhas(e)[0].semSaldo, 9, 'o que passou do saldo fica marcado na linha')
  assert.equal(e.alertasEstoque.length, 1)
  e = ajustar(e, { para: 1 })
  assert.equal(saldo(e), 5, 'descer devolve só o que saiu do estoque')
  assert.equal('semSaldo' in linhas(e)[0], false, 'sem excesso, a linha volta ao formato de antes')
  assert.equal(e.alertasEstoque.length, 1, 'descer não avisa')
  assert.equal(saldo(remover(e)), 6)
}

// 2. Os botões seguem: 1 unidade em estoque não avisa; a segunda avisa; tirar não cria saldo.
{
  let e = somar(inicio(1))
  assert.equal(e.alertasEstoque.length, 0)
  e = ajustar(e, { delta: 1 })
  assert.equal(e.alertasEstoque.length, 1)
  e = ajustar(e, { delta: -1 })
  assert.equal(saldo(e), 0, 'a unidade vendida sem saldo não volta ao estoque')
  assert.equal(saldo(remover(e)), 1)
}

// 3. Remover uma linha com excesso devolve só o que saiu.
{
  const e = somar(inicio(5), 1200)
  assert.deepEqual(linhas(e).map((l) => [l.qtd, l.semSaldo]), [[1200, 1195]])
  assert.equal(e.alertasEstoque.length, 1, 'um aviso por ajuste, não um por unidade')
  assert.equal(saldo(remover(e)), 5)
}

// 4. Item sem controle de saldo não avisa nem marca excesso.
{
  const e = ajustar(somar(inicio(null)), { para: 500 })
  assert.equal(saldo(e), null)
  assert.equal(e.alertasEstoque.length, 0)
  assert.equal('semSaldo' in linhas(e)[0], false)
}

// 5. A conta sai da linha no momento do ajuste, não do que a tela mostrava; igual ao atual não faz nada.
{
  const e = ajustar(somar(inicio(20)), { delta: 6 })
  assert.equal(linhas(e)[0].qtd, 7)
  const depois = ajustar(e, { para: 3 })
  assert.equal(linhas(depois)[0].qtd, 3)
  assert.equal(saldo(depois), 17)
  assert.equal(ajustar(depois, { para: 3 }), depois)
}

// 6. O mesmo prato com e sem observação continua em duas linhas quando o rascunho volta.
{
  let e = somar(inicio(20), 2)
  e = casos[acao.AJUSTAR_OBSERVACAO](e, { id: 'c', chave: 'bolo', texto: 'sem coco' })
  e = somar(e, 3)
  assert.deepEqual(linhas(e).map((l) => [l.qtd, l.obs]), [[2, 'sem coco'], [3, '']])
}

// 6b. A marca e o aviso saem do saldo de agora, não do item que a tela leu antes da primeira soma.
{
  const lido = bolo(3)
  const somarLido = (estado) => casos[acao.ADICIONAR_ITEM](estado, { id: 'c', item: lido, numeroPedido: '1', alertaId: `a${n += 1}`, agora: 0, qtd: 2 })
  let e = somarLido(inicio(3))
  e = somarLido(casos[acao.AJUSTAR_OBSERVACAO](e, { id: 'c', chave: 'bolo', texto: 'sem coco' }))
  assert.equal(linhas(e)[1].semSaldo, 1)
  assert.equal(e.alertasEstoque.length, 1, 'a segunda linha passou do saldo e avisa')
}

// 7. Janela: manda a quantidade desejada; vazio, zero e fração não passam; a restauração soma de uma vez.
{
  const chamadas = []
  const acoes = { adicionarItem: (...a) => chamadas.push(['+', ...a]), definirQuantidade: (...a) => chamadas.push(['=', ...a]) }
  const janela = { conversaId: 'c', clienteId: 'x' }
  assert.equal(j.definirNaJanela(acoes, janela, 'bolo', 150), true)
  for (const invalida of [0, -1, 1.5, NaN]) assert.equal(j.definirNaJanela(acoes, janela, 'bolo', invalida), false)
  assert.equal(j.definirNaJanela(acoes, null, 'bolo', 2), false)
  assert.equal(j.somarNaJanela(acoes, janela, { sku: 'bolo' }, 1200), true)
  assert.deepEqual(chamadas, [['=', 'c', 'bolo', 150], ['+', 'c', { sku: 'bolo' }, 1200]])
  const jsx = readFileSync(new URL('../src/app/NovoPedidoJanela.jsx', import.meta.url), 'utf8')
  assert.match(jsx, /remontarNaJanela\(acoes, janela, volta\.itens, cardapio\)/)
  assert.doesNotMatch(jsx, /i < linha\.qtd/, 'a restauração não soma de um em um')
}

// 8. Com o pedido já criado no EasyStok, definir quantidade também não mexe na comanda.
{
  const montar = (pedido) => {
    const despachos = [], locais = []
    const estadoRef = { current: { conversas: [{ id: 'c', pedido }] } }
    const api = criarAcoesComandaApi(new Proxy({}, { get: (_, nome) => (...a) => { locais.push([nome, ...a]) } }), { despachar: (a) => despachos.push(a), estadoRef })
    api.definirQuantidade('c', 'bolo', 4)
    return { despachos, locais }
  }
  const criado = montar({ pedidoId: 'p', itens: [] })
  assert.deepEqual(criado.locais, [])
  assert.deepEqual(criado.despachos.map((d) => d.tipo), [acao.AVISO_API])
  assert.deepEqual(montar({ itens: [] }).locais, [['definirQuantidade', 'c', 'bolo', 4]])
}

console.log('prova-3520-quantidade-janela: ok')
