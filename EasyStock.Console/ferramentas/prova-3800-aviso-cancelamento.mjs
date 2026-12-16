// #3800: o cancelamento que deixa valor recebido na conta mostra o aviso do servidor ao operador, na comanda e no painel de Pedidos.
//   node ferramentas/prova-3800-aviso-cancelamento.mjs
import { assert, caso, fim, fonte } from './prova-2944-base.mjs'

globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now() + 60000, empresa: { id: 'empresa' } }) }
const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')
const pedidoId = '11111111-1111-1111-1111-111111111111'
const AVISO = 'Pedido cancelado, mas a conta tem R$ 25,00 recebidos. Estorne o pagamento em Financeiro, Contas a receber, Parcelas e histórico.'
const json = (dados) => new Response(JSON.stringify(dados), { status: 200 })

const cancelar = async (corpo) => {
  const despachos = []
  const estadoRef = { current: { conversas: [{ id: 'c', pedido: { pedidoId, estado: 'pago' } }] } }
  globalThis.fetch = async (_url, o) => o.method === 'POST' ? json({ data: corpo })
    : json({ data: { pedidoId, status: 'cancelado', total: 25, frete: 0, itens: [], totalPago: 25 } })
  const resultado = await criarAcoesComandaApi({}, { despachar: (a) => despachos.push(a), estadoRef }).cancelarPedido('c', 'Cliente desistiu')
  return { resultado, despachos }
}

await caso('comanda: o aviso do servidor fica na faixa de avisos depois do cancelamento', async () => {
  const { resultado, despachos } = await cancelar({ status: 'cancelado', avisos: [AVISO] })
  assert.equal(resultado.ok, true, 'o cancelamento continua valendo')
  assert.equal(despachos.at(-1).mensagem, AVISO)
  assert.equal(resultado.aviso, AVISO, 'o aviso volta para quem encerra o atendimento')
})
await caso('comanda: sem aviso do servidor, nenhuma mensagem fica na faixa', async () => {
  const { resultado, despachos } = await cancelar({ status: 'cancelado' })
  assert.equal(resultado.ok, true)
  assert.ok(despachos.every((a) => !a.mensagem), 'sem aviso, sem mensagem')
})
await caso('painel de Pedidos: lê o aviso da resposta e o mostra na faixa de avisos da tela', () => {
  const painel = fonte('features/gestao/cadastros/PainelPedidos.jsx')
  assert.match(painel, /const resposta = await cancelarPedido\(/)
  assert.match(painel, /avisar\(resposta\?\.avisos\?\.\[0\] \?\? null\)/)
  assert.match(painel, /<output className=\{base\.avisoDuplicado\}>/, 'faixa neutra, não a de erro')
})
await caso('painel de Pedidos (#3839): cancelar outro pedido limpa o aviso do anterior, no início e no fim', () => {
  const painel = fonte('features/gestao/cadastros/PainelPedidos.jsx')
  const confirmar = painel.slice(painel.indexOf('async function confirmarCancelamento'), painel.indexOf('const abridorDaConversa'))
  assert.match(confirmar, /ocupado: true, erro: null \}\)\s*avisar\(null\)/, 'ao começar o cancelamento o aviso velho sai')
  assert.match(confirmar, /avisar\(resposta\?\.avisos\?\.\[0\] \?\? null\)/, 'sem aviso na resposta, a faixa fica limpa')
  assert.doesNotMatch(confirmar, /if \(resposta\?\.avisos\?\.\[0\]\) avisar/, 'não pode só ligar o aviso')
})
await caso('Entregas: a recusa lê o aviso da resposta e a tela o mostra fora da faixa de erro', () => {
  const hook = fonte('aplicacao/useEntregasApi.js')
  assert.match(hook, /api\.recusarPedido\(id, 'operacional'\)\.then\(\(r\) => setAviso\(r\?\.avisos\?\.\[0\] \?\? null\)\)/)
  assert.match(hook, /erro, aviso, aoVivo/)
  const tela = fonte('features/entregas/ConteudoEntregasApi.jsx')
  assert.match(tela, /\{aviso && \(\s*<output className=\{css\.faixa\}>/)
})
await caso('Encerrar atendimento: o aviso do cancelamento entra nas ressalvas e não é apagado', () => {
  const modal = fonte('features/encerramento/ModalEncerrar.jsx')
  assert.match(modal, /avisoDoCancelamento\.current = cancelamento\?\.aviso \?\? null/)
  assert.match(modal, /avisoDoCancelamento: avisoDoCancelamento\.current/)
  const encerramento = fonte('aplicacao/api/encerramentoEMidia.js')
  assert.match(encerramento, /if \(avisoDoCancelamento\) ressalvas\.push\(avisoDoCancelamento\)/)
  assert.match(encerramento, /if \(ressalvas\.length > 0\) avisar\(/)
})
fim()
