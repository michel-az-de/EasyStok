// #3800: o cancelamento que deixa valor recebido na conta mostra o aviso do servidor ao operador, na comanda e no painel de Pedidos.
//   node ferramentas/prova-3800-aviso-cancelamento.mjs
import { assert, caso, fim, fonte } from './prova-2944-base.mjs'

globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now() + 60000, empresa: { id: 'empresa' } }) }
const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')
const pedidoId = '11111111-1111-1111-1111-111111111111'
const AVISO = 'Pedido cancelado, mas a conta tem R$ 25,00 recebidos. Estorne o pagamento em Devoluções.'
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
})
await caso('comanda: sem aviso do servidor, nenhuma mensagem fica na faixa', async () => {
  const { resultado, despachos } = await cancelar({ status: 'cancelado' })
  assert.equal(resultado.ok, true)
  assert.ok(despachos.every((a) => !a.mensagem), 'sem aviso, sem mensagem')
})
await caso('painel de Pedidos: lê o aviso da resposta e o mostra na faixa de avisos da tela', () => {
  const painel = fonte('features/gestao/cadastros/PainelPedidos.jsx')
  assert.match(painel, /const resposta = await cancelarPedido\(/)
  assert.match(painel, /resposta\?\.avisos\?\.\[0\]\) falhar\(resposta\.avisos\[0\]\)/)
})
fim()
