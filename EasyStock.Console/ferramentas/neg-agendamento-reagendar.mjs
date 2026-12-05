// Bateria negativa do reagendamento: hook real `useReagendamentoPedido` sobre `comandaApi` e `cliente` reais.
import { ligar, montarHook, assentar, caso, rodar, assert, json, erroApi } from './neg-agendamento-base.mjs'

ligar({ reactFalso: true })
const { useReagendamentoPedido } = await import('../src/aplicacao/useReagendamentoPedido.js')

const PEDIDO = '11111111-1111-1111-1111-111111111111'
const vaga = (janelaId, data = '2030-01-10') => ({ janelaId, data, label: janelaId, horaInicio: '12:00:00', horaFim: '13:00:00', vagasRestantes: 1, capacidade: 3 })
const lista = (ids = ['B', 'C']) => ({ lojaDisponivel: true, janelas: ids.map((i) => vaga(i)), atual: vaga('A') })
const ID_B = 'B|2030-01-10'

function servidor({ get = () => json(lista()), patch = () => json({ alterado: true, janela: vaga('B'), avisoEnfileirado: false }) } = {}) {
  const chamadas = []
  globalThis.fetch = async (url, o) => {
    const metodo = o.method
    chamadas.push({ url, metodo, corpo: o.body })
    return metodo === 'PATCH' ? patch() : get(chamadas.filter((c) => c.metodo === 'GET').length, url)
  }
  return { chamadas, gets: () => chamadas.filter((c) => c.metodo === 'GET'), patches: () => chamadas.filter((c) => c.metodo === 'PATCH') }
}
async function aberto(opcoes, aoAlterado = null) {
  const s = servidor(opcoes)
  const h = montarHook(() => useReagendamentoPedido(PEDIDO, null, aoAlterado))
  await assentar()
  return { s, h }
}
async function salvarB(h) { h.atual.escolher(ID_B); await h.atual.salvar(); await assentar() }

caso('R01 duplo clique em Confirmar', '1 único PATCH', async () => {
  const { s, h } = await aberto()
  h.atual.escolher(ID_B)
  await Promise.all([h.atual.salvar(), h.atual.salvar()])
  assert.equal(s.patches().length, 1)
})
caso('R02 contrato do PATCH', 'corpo {janelaId,data,avisarCliente} na rota /janela', async () => {
  const { s, h } = await aberto()
  await salvarB(h)
  assert.equal(s.patches()[0].url, `/api/pedidos/${PEDIDO}/janela`)
  assert.deepEqual(JSON.parse(s.patches()[0].corpo), { janelaId: 'B', data: '2030-01-10', avisarCliente: false })
})
caso('R03 409 janela lotou depois de listada', 'relê as vagas e solta a escolha lotada', async () => {
  const { s, h } = await aberto({ patch: () => erroApi(409, 'CONFLICT', 'Esta janela ficou sem vagas. Escolha outra janela.') })
  await salvarB(h)
  assert.match(h.atual.erro, /sem vagas/)
  assert.ok(s.gets().length > 1 && h.atual.escolhida === '', `GETs=${s.gets().length}, escolhida="${h.atual.escolhida}" continua selecionada e o botão ligado`)
})
caso('R04 queda de rede no PATCH (resultado incerto)', 'relê o pedido para mostrar o agendamento real', async () => {
  let avisouLista = 0
  const { s, h } = await aberto({ patch: () => { throw new TypeError('fetch failed') } }, () => { avisouLista += 1 })
  await salvarB(h)
  assert.ok(s.gets().length > 1 || avisouLista > 0, `erro="${h.atual.erro}", releituras=${s.gets().length - 1}, lista avisada=${avisouLista}`)
})
caso('R05 Atualizar vagas e a escolhida sumiu', 'a escolha é limpa e Confirmar desliga', async () => {
  const { s, h } = await aberto({ get: (n) => json(lista(n === 1 ? ['B', 'C'] : ['C'])) })
  h.atual.escolher(ID_B)
  h.atual.recarregar(); await assentar()
  const oferecidas = h.atual.leitura.janelas.map((j) => j.id)
  await h.atual.salvar()
  assert.ok(!s.patches().length && h.atual.escolhida === '', `ofertadas=${oferecidas} e mesmo assim saiu PATCH de ${s.patches()[0]?.corpo}`)
})
caso('R06 troca de dia depois de um sucesso', 'mensagem de sucesso antiga some', async () => {
  const { h } = await aberto()
  await salvarB(h)
  h.atual.mudarData('2030-01-11'); await assentar()
  assert.equal(h.atual.aviso, null)
})
caso('R07 PATCH 200 sem corpo (proxy/204)', 'mensagem em português, sem erro interno do JavaScript', async () => {
  const { h } = await aberto({ patch: () => new Response('', { status: 200 }) })
  await salvarB(h)
  assert.doesNotMatch(h.atual.erro ?? '', /Cannot read|undefined|null/)
})
caso('R08 GET 200 com data nula', 'mensagem em português, sem erro interno do JavaScript', async () => {
  const { h } = await aberto({ get: () => new Response('', { status: 200 }) })
  assert.ok(h.atual.erro, 'há aviso')
  assert.doesNotMatch(h.atual.erro, /Cannot read|undefined|null/)
})
caso('R09 resposta velha chega depois da nova', 'vale a leitura do dia atual', async () => {
  let soltar
  const velha = new Promise((r) => { soltar = r })
  const { h } = await aberto({ get: (n) => (n === 1 ? velha : json(lista(['C']))) })
  h.atual.mudarData('2030-01-10'); await assentar()
  soltar(json(lista(['B']))); await assentar()
  assert.deepEqual(h.atual.leitura.janelas.map((j) => j.id), ['C|2030-01-10'])
})
caso('R10 lista externa falha após salvar', 'avisa que salvou e não desfaz o sucesso', async () => {
  const { h } = await aberto({}, async () => { throw new Error('503') })
  await salvarB(h)
  assert.match(h.atual.erro, /Agendamento salvo/)
  assert.match(h.atual.aviso, /Agendamento alterado/)
})
caso('R11 data passada digitada (fura o min)', '400 do servidor aparece e nada fica selecionável', async () => {
  const { h } = await aberto({ get: (n) => (n === 1 ? json(lista()) : erroApi(400, 'VALIDATION', 'A data de entrega deve ser entre hoje e os próximos 14 dias.')) })
  h.atual.mudarData('2020-01-01'); await assentar()
  assert.match(h.atual.erro, /entre hoje/)
  assert.equal(h.atual.leitura, null)
  assert.equal(h.atual.escolhida, '')
})
caso('R12 falha ao listar e depois Atualizar vagas', 'erro some quando a leitura volta', async () => {
  const { h } = await aberto({ get: (n) => (n === 1 ? erroApi(503, 'X', 'fora') : json(lista())) })
  assert.match(h.atual.erro, /Janelas não carregaram/)
  h.atual.recarregar(); await assentar()
  assert.equal(h.atual.erro, null)
})
caso('R13 modal aberto vira a meia-noite da loja', 'o mínimo do campo vira o dia novo ao redesenhar', async () => {
  Date.now = () => Date.parse('2026-11-30T02:59:00Z') // 23:59 de 29/11 na loja
  const { h } = await aberto()
  assert.equal(h.atual.min, '2026-11-29')
  Date.now = () => Date.parse('2026-11-30T03:05:00Z') // 00:05 de 30/11
  h.atual.recarregar(); await assentar()
  assert.equal(h.atual.min, '2026-11-30')
})
caso('R14 confirmar sem escolher', 'nenhum PATCH', async () => {
  const { s, h } = await aberto()
  await h.atual.salvar()
  assert.equal(s.patches().length, 0)
})
await rodar()
