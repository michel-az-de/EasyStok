// Bateria negativa da comanda: ações reais `criarAcoesComandaApi` (escolher janela e gerar o pedido).
import { ligar, assentar, caso, rodar, assert, json, erroApi } from './neg-agendamento-base.mjs'

ligar()
const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')

const PEDIDO = '11111111-1111-1111-1111-111111111111'
const vaga = (janelaId) => ({ janelaId, data: '2030-01-10', label: janelaId, horaInicio: '12:00:00', horaFim: '13:00:00' })
const respostaPedido = { pedidoId: PEDIDO, status: 'aguardando', total: 25, frete: 0, itens: [], totalPago: 0, janela: vaga('A') }
function montar(conversa) {
  const despachos = []
  const acoes = criarAcoesComandaApi({}, { despachar: (a) => despachos.push(a), estadoRef: { current: { conversas: [conversa] } } })
  const gerar = () => acoes.gerarCobranca(conversa.id, conversa.pedido, 'maquininha', false)
  return { acoes, gerar }
}
const criada = () => ({ id: 'c', pedido: { pedidoId: PEDIDO, janela: 'A|2030-01-10', estado: 'pago' } })
const rascunho = (janela = 'A|2030-01-10') => ({
  id: 'c', clienteId: 'cli', vinculoRevisao: 1,
  pedido: { janela, estado: 'aguardando', meio: 'maquininha', itens: [{ sku: 'x', qtd: 1, obs: '' }], identidadeProposta: { clienteId: 'cli', vinculoRevisao: 1 } },
})
function servidor(responder) {
  const chamadas = []
  globalThis.fetch = async (url, o) => { chamadas.push({ url, metodo: o.method, corpo: o.body }); return responder(o.method, url) }
  return chamadas
}

caso('C01 segunda janela escolhida com a primeira em voo', 'a 2a é enviada ou recusada; nunca devolve sucesso de janela que não saiu', async () => {
  let soltar
  const espera = new Promise((r) => { soltar = r })
  const chamadas = servidor(async (m) => {
    if (m !== 'PATCH') return json(respostaPedido)
    await espera
    return json({ alterado: true, janela: vaga('B'), avisoEnfileirado: false })
  })
  const { acoes } = montar(criada())
  const um = acoes.escolherJanela('c', 'B|2030-01-10', false)
  const dois = acoes.escolherJanela('c', 'C|2030-01-10', false)
  await assentar(); soltar()
  const [, r2] = await Promise.all([um, dois])
  const enviados = chamadas.filter((c) => c.metodo === 'PATCH').map((c) => JSON.parse(c.corpo).janelaId)
  assert.ok(r2?.erro || enviados.includes('C'), `PATCHs=${enviados}; pedido da C resolveu com alterado=${r2?.alterado}, janela=${r2?.janela?.janelaId}`)
})
caso('C02 Ficha: 409 ao reagendar', 'a Ficha relê o pedido (estado do servidor)', async () => {
  const chamadas = servidor((m) => (m === 'PATCH' ? erroApi(409, 'CONFLICT', 'Esta janela ficou sem vagas.') : json(respostaPedido)))
  const { acoes } = montar(criada())
  await assert.rejects(acoes.escolherJanela('c', 'B|2030-01-10', false), /sem vagas/)
  await assentar()
  assert.ok(chamadas.some((c) => c.metodo === 'GET'), `chamadas=${chamadas.map((c) => c.metodo)} (nenhum GET depois da recusa)`)
})
caso('C03 gerar pedido: janela deixou de estar disponível (409 CONFLICT)', 'depois de reler e não achar pedido, mostra o motivo da API', async () => {
  const motivo = 'A janela de entrega escolhida não está mais disponível. Escolha outro horário.'
  servidor((m) => (m === 'POST' ? erroApi(409, 'CONFLICT', motivo) : json(null)))
  const { gerar } = montar(rascunho())
  const r = await gerar()
  assert.match(r?.erro ?? '', /janela/i)
})
caso('C04 gerar pedido: janela esgotada (409 JANELA_ESGOTADA)', 'diz "Pedido não criado" com o motivo', async () => {
  servidor(() => erroApi(409, 'JANELA_ESGOTADA', 'Janela de entrega esgotada.'))
  const { gerar } = montar(rascunho())
  const r = await gerar()
  assert.match(r.erro, /Pedido não criado.*esgotada/)
})
caso('C05 gerar pedido sem janela', 'não chama a API', async () => {
  const chamadas = servidor(() => json(null))
  const { gerar } = montar(rascunho(null))
  const r = await gerar()
  assert.match(r.erro, /Escolha a janela/)
  assert.equal(chamadas.filter((c) => c.metodo === 'POST').length, 0)
})
caso('C06 gerar pedido: janela malformada sem data', 'não chama a API', async () => {
  const chamadas = servidor(() => json(null))
  const { gerar } = montar(rascunho('A|'))
  const r = await gerar()
  assert.ok(r?.erro)
  assert.equal(chamadas.length, 0)
})
caso('C07 duplo clique em gerar pedido', '1 único POST', async () => {
  const chamadas = servidor((m) => json(m === 'POST' ? { pedidoId: PEDIDO, cobranca: null } : respostaPedido))
  const { gerar } = montar(rascunho())
  await Promise.all([gerar(), gerar()])
  assert.equal(chamadas.filter((c) => c.metodo === 'POST').length, 1)
})
caso('C08 rede cai ao gerar pedido', 'avisa resultado incerto e não reenvia sozinho', async () => {
  const chamadas = servidor((m) => { if (m === 'POST') throw new TypeError('fetch failed'); return json(null) })
  const { gerar } = montar(rascunho())
  const r = await gerar()
  assert.match(r.erro, /Não foi possível confirmar/)
  assert.equal(chamadas.filter((c) => c.metodo === 'POST').length, 1)
})
caso('C09 PATCH de reagendamento sem resposta no prazo de 15 s', 'avisa que ficou sem resposta e manda conferir; não afirma falta de conexão', async () => {
  const original = AbortSignal.timeout
  AbortSignal.timeout = () => AbortSignal.abort(new DOMException('prazo', 'TimeoutError'))
  try {
    globalThis.fetch = async (_url, o) => { if (o.signal?.aborted) throw o.signal.reason; return json(respostaPedido) }
    const { acoes } = montar(criada())
    const erro = await acoes.escolherJanela('c', 'B|2030-01-10', false).then(() => null, (e) => e)
    assert.doesNotMatch(erro.message, /Sem conex/)
  } finally { AbortSignal.timeout = original }
})
await rodar()
