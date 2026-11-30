/* eslint-disable no-console */
// Prova da #3509 no console: a tela consulta o link que o cliente já tem antes de enviar o cardápio, só gera
// outro (`novo=true`) por escolha explícita e diz em palavra simples por que não dá para reenviar. A tela em si
// está em `prova-3509-link-vigente-navegador.mjs`.
//
//   node ferramentas/prova-3509-link-vigente.mjs
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* resolução padrão */ }
    }
    return proximo(especificador, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" }
    if (url.endsWith('.json')) return { format: 'module', shortCircuit: true, source: 'export default ' + readFileSync(new URL(url), 'utf8') }
    return proximo(url, contexto)
  },
})

let ok = 0
const falhas = []
const caso = async (nome, fn) => {
  try { await fn(); ok++; console.log(`ok  ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA  ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now() + 60000, empresa: { id: 'empresa' } }), setItem() {}, removeItem() {} }
const chamadas = []
let recusar = false
globalThis.fetch = async (url, opcoes = {}) => {
  chamadas.push(`${opcoes.method ?? 'GET'} ${url}`)
  if (recusar) return new Response(JSON.stringify({ error: { message: 'Sem permissão para atender.' } }), { status: 403 })
  return new Response(JSON.stringify({ data: { url: 'https://loja.test/comanda.html?c=abc', numeroComanda: 72, reaproveitado: true } }))
}

const { criarAcoes } = await import('../src/aplicacao/criarAcoes.js')
const { comApi } = await import('../src/aplicacao/acoesApi.js')
const agoraRef = { current: Date.now() }
const estadoRef = { current: { conversas: [] } }
const despachar = () => {}
const locais = criarAcoes({
  despachar, agoraRef, estadoRef, pendentes: { current: [] },
  consultarAgente: async () => {}, perguntarAssistente: async () => '', pedirNotificacaoDoNavegador: async () => {},
})
const api = comApi(locais, { despachar, agoraRef, estadoRef })
const ROTA = '/api/atendimento/conversas/c1/link-cardapio'

await caso('consultar o link é GET e não gera nada', async () => {
  chamadas.length = 0
  const dados = await api.consultarLinkCardapio('c1')
  assert.deepEqual(chamadas, [`GET ${ROTA}`])
  assert.equal(dados.numeroComanda, 72)
})

await caso('a consulta recusada (403) chega à tela com a frase da API', async () => {
  recusar = true
  try { await assert.rejects(async () => api.consultarLinkCardapio('c1'), /Sem permissão para atender/) } finally { recusar = false }
})

await caso('gerar sem escolha explícita não pede link novo', async () => {
  chamadas.length = 0
  const link = await api.obterLinkCardapio('c1')
  assert.deepEqual(chamadas, [`POST ${ROTA}`])
  assert.equal(link.reaproveitado, true, 'a tela precisa saber que voltou o mesmo link')
})

await caso('"Gerar novo" manda novo=true', async () => {
  chamadas.length = 0
  await api.obterLinkCardapio('c1', { novo: true })
  assert.deepEqual(chamadas, [`POST ${ROTA}?novo=true`])
})

await caso('o modo demonstração não consulta link e segue gerando o local', async () => {
  const { criarAcoesDaDemonstracao } = await import('../src/aplicacao/acoes/demonstracao.js')
  const demo = criarAcoesDaDemonstracao({ despachar, agoraRef, estadoRef, pendentes: { current: [] } })
  assert.equal(demo.consultarLinkCardapio, undefined)
  globalThis.window = { location: { origin: 'http://demo.test', pathname: '/' } }
  try { assert.match((await demo.obterLinkCardapio('c1', { novo: true })).url, /^http:\/\/demo\.test\//) } finally { delete globalThis.window }
})

const dominio = await import('../src/dominio/linkVigente.js').catch(() => ({}))
const situacao = (dados) => {
  assert.equal(typeof dominio.situacaoDoLink, 'function', 'situacaoDoLink não existe')
  return dominio.situacaoDoLink(dados)
}
const URL_VIGENTE = 'https://loja.test/comanda.html?c=abc'

await caso('sem consulta ou sem link: nada a reenviar nem a invalidar', () => {
  for (const dados of [null, undefined, { url: null, motivo: 'sem_link', podeReenviar: false }]) {
    const s = situacao(dados)
    assert.deepEqual([s.temLink, s.mesmoLink, s.encerrada, s.aviso], [false, false, false, null])
  }
})

await caso('link válido: reenvia o mesmo, sem aviso', () => {
  const s = situacao({ url: URL_VIGENTE, podeReenviar: true, motivo: null })
  assert.deepEqual([s.temLink, s.mesmoLink, s.janelaFechada, s.aviso], [true, true, false, null])
})

await caso('janela fechada: o mesmo link continua, mas não sai, com o motivo', () => {
  const s = situacao({ url: URL_VIGENTE, podeReenviar: false, motivo: 'janela_fechada' })
  assert.deepEqual([s.mesmoLink, s.janelaFechada], [true, true])
  assert.match(s.aviso, /janela.*WhatsApp.*fechou/i)
})

for (const [motivo, url, frase] of [
  ['nao_enviado', null, /não saiu pela conversa.*gerado ou só copiado/i],
  ['perto_de_vencer', URL_VIGENTE, /menos de 2 horas/i],
  ['outro_dia', URL_VIGENTE, /outro dia/i],
  ['motivo_que_ainda_nao_existe', URL_VIGENTE, /não pode ser reenviado/i],
]) {
  await caso(`${motivo}: não reenvia, e outro link invalida este`, () => {
    const s = situacao({ url, podeReenviar: false, motivo })
    assert.deepEqual([s.temLink, s.mesmoLink, s.encerrada], [true, false, false])
    assert.match(s.aviso, frase)
  })
}

await caso('conversa encerrada: nada sai e nada é gerado', () => {
  const s = situacao({ url: URL_VIGENTE, podeReenviar: false, motivo: 'conversa_encerrada' })
  assert.deepEqual([s.encerrada, s.mesmoLink], [true, false])
  assert.match(s.aviso, /encerrada.*reabra/i)
})

await caso('a ação do assistente não promete link sempre novo e não pede novo=true', async () => {
  const { ACOES_DO_ASSISTENTE, descreverAcaoDoAssistente, executarAcaoDoAssistente } = await import('../src/dominio/acoesDoAssistente.js')
  const acao = { tipo: ACOES_DO_ASSISTENTE.ENVIAR_CARDAPIO }
  assert.doesNotMatch(JSON.stringify(descreverAcaoDoAssistente(acao, 'Maria')), /nov[oa]/i)
  const pedidos = []
  await executarAcaoDoAssistente(acao, { id: 'c1', nome: 'Maria' }, {
    obterLinkCardapio: async (...args) => { pedidos.push(args); return { url: URL_VIGENTE } }, enviar: async () => true,
  })
  assert.deepEqual(pedidos, [['c1']])
})

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
