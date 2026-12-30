import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* resolução padrão */ }
    }
    return proximo(especificador, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" }
    return proximo(url, contexto)
  },
})
const { pedidoDaApi } = await import('../src/infra/api/comandaApi.js')
const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')
const { totalPago, extratoDoPedido } = await import('../src/dominio/pagamento.js')
const { caixaDiaDaApi } = await import('../src/infra/api/caixaApi.js')
const { lancamentosEmOrdem } = await import('../src/dominio/caixa.js')
const { situacaoDaCobranca, podeDesfazerPagamento } = await import('../src/dominio/cobranca.js')
const agora = '2026-10-06T15:00:00Z'
const dados = { pedidoId: '11111111-1111-1111-1111-111111111111', status: 'aguardando', total: 25, frete: 5,
  itens: [], totalPago: 25, pagamentos: [{ id: 'pagamento', valor: 25, metodo: 'dinheiro', pagoEm: agora, registradoPorNome: 'Dona da prova' }],
  cobranca: { cobrancaId: 'cobranca', provedor: 'na_entrega', status: 'Paga', valor: 25, valorPago: 25,
    criadaEm: agora, pagaEm: agora, metodoPagamento: 'dinheiro' } }
const pedido = pedidoDaApi(dados)
assert.equal(extratoDoPedido(pedido).pagamentos[0].autorNome, 'Dona da prova', 'o extrato preserva a autoria confirmada pelo servidor')
assert.equal(extratoDoPedido(pedidoDaApi({ ...dados, pagamentos: [{ ...dados.pagamentos[0], registradoPorNome: null }] })).pagamentos[0].autorNome,
  undefined, 'não atribui o pagamento legado à pessoa atualmente logada')
const caixa = caixaDiaDaApi({ totalVendas: 25, totalPagamentosPedidos: 25, saldoEsperado: 25,
  linhasExtras: [{ hora: agora, tipo: 'pagamento', valor: 25, registradoPorNome: 'Dona da prova', pedidoNumeroDoDia: 7 }],
  movimentos: [{ id: 'saida', tipo: 'saida', valor: 10, dataMovimento: agora, registradoPorNome: 'Gerente da prova' }] })
assert.deepEqual(lancamentosEmOrdem(caixa).map(l => [l.autorNome, l.valor]), [['Gerente da prova', 10], ['Dona da prova', 25]],
  'Caixa preserva autoria e valores tanto da movimentação como do pagamento do pedido')
assert.equal(caixa.linhasExtras[0].pedidoNumeroDoDia, 7, 'a autoria não perde a correlação com a comanda')
assert.deepEqual([caixa.totalVendas, caixa.totalPagamentosPedidos, caixa.saldoEsperado], [25, 25, 25])
assert.equal(totalPago(pedido), 25, 'não soma cobrança com o mesmo lançamento manual')
assert.equal(situacaoDaCobranca(pedido.cobranca, Date.now()).chave, 'paga', 'manual não é conciliação bancária')
assert.equal(podeDesfazerPagamento(pedido), true)
assert.equal(podeDesfazerPagamento({ ...pedido, statusApi: 'preparando' }), false)
const parcial = pedidoDaApi({ ...dados, totalPago: 10, pagamentos: [{ ...dados.pagamentos[0], valor: 10 }],
  cobranca: { ...dados.cobranca, status: 'Pendente', pagaEm: null, valorPago: null } })
assert.equal(totalPago(parcial), 10)
assert.equal(podeDesfazerPagamento(parcial), true)
const chamadas = [], despachados = []
globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now()+60000, empresa: { id: 'empresa' } }) }
let liberar
const espera = new Promise(resolve => { liberar = resolve })
globalThis.fetch = async (url, opcoes) => {
  chamadas.push({ url, ...opcoes })
  if (opcoes.method === 'POST') await espera
  return new Response(JSON.stringify({ data: dados }))
}
const acoes = criarAcoesComandaApi({}, { despachar: a => despachados.push(a), estadoRef: { current: { conversas: [{ id: 'conversa', pedido }] } } })
const primeiro = acoes.confirmarPagamento('conversa', 25, 'dinheiro')
const repetido = acoes.confirmarPagamento('conversa', 25, 'dinheiro')
liberar()
await Promise.all([primeiro, repetido])
assert.equal(chamadas.filter(c => c.method === 'POST').length, 1, 'duplo clique não repete o POST')
assert.equal(chamadas[0].method, 'GET', 'o pedido é lido antes de enviar (#4136)')
assert.deepEqual(JSON.parse(chamadas.find(c => c.method === 'POST').body), { empresaId: 'empresa', pedidoId: dados.pedidoId, valor: 25, metodo: 'dinheiro' })
assert.equal(despachados.at(-1).pedido.totalPagoApi, 25, 'saldo vem da recarga da API')
await acoes.desfazerPagamento('conversa', 'Lançamento incorreto')
assert.ok(chamadas.some(c => c.url.endsWith('/pagamento-manual/desfazer') && JSON.parse(c.body).motivo === 'Lançamento incorreto'))
despachados.length = 0
const falha = () => new Response(JSON.stringify({ error: { message: 'Falha ao gravar' } }), { status: 500 })
const avisos = () => despachados.map(a => a.mensagem).filter(Boolean)
let leituras = 0
globalThis.fetch = async (_url, opcoes) => (opcoes.method === 'GET' && (leituras += 1) === 1 ? new Response(JSON.stringify({ data: dados })) : falha())
await acoes.confirmarPagamento('conversa', 25, 'dinheiro')
assert.equal(leituras, 2, 'sem resposta: relê o pedido')
assert.deepEqual(avisos(), Array(2).fill(avisos()[0]), 'a mesma frase na queda e no fim da conferência (#4136)')
assert.match(avisos()[0], /Não foi possível confirmar o registro do pagamento/)
assert.doesNotMatch(avisos()[0], /Pagamento não registrado/)
console.log('Pagamento manual: saldo, conciliação, desfazer, duplo clique e erro de persistência verificados.')
