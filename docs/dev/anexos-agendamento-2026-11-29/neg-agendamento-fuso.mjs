// Bateria negativa de datas e fuso. Rodar com TZ=America/Sao_Paulo, UTC e Asia/Tokyo: o esperado é sempre o dia da loja.
import { ligar, montarHook, assentar, caso, rodar, assert, json, erroApi } from './neg-agendamento-base.mjs'

ligar({ reactFalso: true })
const { dataIsoNoFuso, somarDiasIso } = await import('../src/dominio/formato.js')
const { janelaDaApi, janelaDoId } = await import('../src/infra/api/comandaApi.js')
const { janelaEncerrada, nomeDaJanela } = await import('../src/dominio/agendaDeEntrega.js')
const { quandoEntregar, consultaDePedidos } = await import('../src/dominio/pedidosCadastro.js')
const { diaDoPedido, rotuloDaData } = await import('../src/dominio/roteiroDoDia.js')
const { avisoDeSinalAntesDeGerar } = await import('../src/dominio/resumoPedido.js')
const { useAgendaEncomendasApi } = await import('../src/aplicacao/useAgendaEncomendasApi.js')
const { useReagendamentoPedido } = await import('../src/aplicacao/useReagendamentoPedido.js')

const NOITE = Date.parse('2026-11-30T01:30:00Z') // 22:30 de 29/11 na loja; já é 30/11 em UTC e Tóquio

caso('F01 dia da loja à noite', '2026-11-29', () => assert.equal(dataIsoNoFuso(NOITE), '2026-11-29'))
caso('F02 soma de dias na virada de mês e ano', '2026-12-01 e 2027-01-01', () => {
  assert.equal(somarDiasIso('2026-11-29', 2), '2026-12-01')
  assert.equal(somarDiasIso('2026-12-31', 1), '2027-01-01')
})
caso('F03 rótulo da janela', 'dom 29/11 em qualquer fuso', () =>
  assert.match(janelaDaApi({ janelaId: 'A', data: '2026-11-29', label: 'x', horaInicio: '09:00:00', horaFim: '11:00:00' }).rotulo, /^dom 29\/11 · 09:00 às 11:00/))
caso('F04 id de janela malformado', 'nulo para vazio, sem data e sem id', () => {
  for (const v of [null, undefined, '', 'A', 'A|', '|2026-11-29']) assert.equal(janelaDoId(v), null)
})
caso('F05 janela encerrada à noite', 'hoje 22:00 encerrada, 23:00 aberta, amanhã aberta', () => {
  assert.equal(janelaEncerrada({ data: '2026-11-29', fim: '22:00:00' }, NOITE), true)
  assert.equal(janelaEncerrada({ data: '2026-11-29', fim: '23:00:00' }, NOITE), false)
  assert.equal(janelaEncerrada({ data: '2026-11-30', fim: '09:00:00' }, NOITE), false)
})
caso('F06 nome repetido e nome nulo', 'nulo nos dois', () => {
  assert.equal(nomeDaJanela('12h00 às 14h00', '12:00:00', '14:00:00'), null)
  assert.equal(nomeDaJanela(null, '12:00:00', '14:00:00'), null)
})
caso('F07 quando entregar (instante com Z)', 'Hoje, 22h30', () =>
  assert.match(quandoEntregar({ agendadoParaEm: '2026-11-30T01:30:00Z' }, NOITE), /^Hoje, 22[h:]30/))
caso('F08 quando entregar com data inválida', 'Na hora, sem quebrar', () => assert.equal(quandoEntregar({ agendadoParaEm: 'abc' }, NOITE), 'Na hora'))
caso('F09 dia do pedido no roteiro', '2026-11-29', () => assert.equal(diaDoPedido({ agendadoParaEm: '2026-11-30T01:30:00Z' }), '2026-11-29'))
caso('F10 cabeçalho do roteiro', 'domingo 29/11/2026', () => assert.match(rotuloDaData('2026-11-29'), /domingo.*29\/11\/2026/))
caso('F11 filtro Entrega hoje à noite', 'entregaDesde=entregaAte=2026-11-29', () => {
  const q = consultaDePedidos({ entrega: 'hoje' }, NOITE)
  assert.deepEqual([q.entregaDesde, q.entregaAte], ['2026-11-29', '2026-11-29'])
})
caso('F12 sinal da encomenda à noite', 'amanhã sem sinal, depois de amanhã com sinal', () => {
  const p = (data) => ({ estado: 'aguardando', itens: [{}], janela: `A|${data}`, meio: 'maquininha' })
  assert.equal(avisoDeSinalAntesDeGerar(p('2026-11-30'), { fonteApi: true, agora: NOITE }), null)
  assert.match(avisoDeSinalAntesDeGerar(p('2026-12-01'), { fonteApi: true, agora: NOITE }), /sinal/)
})
caso('F13 limites do campo de data do reagendamento à noite', 'min 2026-11-29, max 2026-12-13', async () => {
  Date.now = () => NOITE
  globalThis.fetch = async () => json({ lojaDisponivel: true, janelas: [], atual: null })
  const h = montarHook(() => useReagendamentoPedido('p'))
  await assentar()
  assert.deepEqual([h.atual.min, h.atual.max], ['2026-11-29', '2026-12-13'])
})
async function agenda() {
  const urls = []
  globalThis.fetch = async (url) => { urls.push(url); return json({ lojaDisponivel: true, dias: [] }) }
  const h = montarHook(() => useAgendaEncomendasApi())
  await assentar()
  return { h, urls }
}
caso('F14 agenda abre no dia da loja', 'de=2026-11-29&ate=2026-12-05', async () => {
  Date.now = () => NOITE
  const { urls } = await agenda()
  assert.match(urls[0], /de=2026-11-29&ate=2026-12-05/)
})
caso('F15 Semana anterior nunca antes de hoje', 'para em 2026-11-29', async () => {
  Date.now = () => NOITE
  const { h } = await agenda()
  h.atual.mudarInicio('2026-12-02'); await assentar()
  h.atual.voltar(); await assentar()
  assert.equal(h.atual.inicio, '2026-11-29')
})
caso('F16 ano com 5 dígitos no campo Primeiro dia', 'a agenda ignora ou avisa, sem derrubar a tela', async () => {
  const { h } = await agenda()
  assert.doesNotThrow(() => h.atual.mudarInicio('20266-11-29'))
})
caso('F17 agenda aberta vira a meia-noite', 'ao atualizar, hoje passa a 2026-11-30', async () => {
  Date.now = () => Date.parse('2026-11-30T02:59:00Z')
  const { h } = await agenda()
  Date.now = () => Date.parse('2026-11-30T03:05:00Z')
  h.atual.atualizar(); await assentar()
  assert.equal(h.atual.hoje, '2026-11-30')
})
caso('F18 recarga ao vivo falha', 'mantém a agenda anterior e mostra o erro', async () => {
  const { h } = await agenda()
  globalThis.fetch = async () => erroApi(503, 'X', 'fora do ar')
  globalThis.__negRecarregar(); await assentar()
  assert.ok(h.atual.agenda)
  assert.match(h.atual.erro, /A agenda não carregou/)
})
await rodar()
