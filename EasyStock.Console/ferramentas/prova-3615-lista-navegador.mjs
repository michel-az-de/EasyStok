// #3615: na tela Pedidos do app real, a coluna do pagamento diz o que falta pela conta do servidor (`aReceber`).
// Pedido de R$ 33 com cupom de R$ 13: "Falta R$ 20,00", não R$ 33; pago e devolvido: falta tudo; sem o campo, a conta de antes.
//   node ferramentas/rodar-provas.mjs 3615-lista
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const pasta = resolve(import.meta.dirname, '../.build/3615/lista')
mkdirSync(pasta, { recursive: true })
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'

const agora = new Date().toISOString()
const linha = (n, nome, totalPago, aReceber) => ({
  id: `pedido-${n}`, numeroDoDia: n, clienteId: `cli-${n}`, clienteNome: nome, clienteTelefone: '11999990000',
  status: 'aguardando', total: 33, totalPago, aReceber, origem: 'web', criadoEm: agora, exigeGerenciaParaCancelar: totalPago > 0,
})
const pedidos = [linha(1, 'Ana Cupom', 0, 20), linha(2, 'Bruno Devolvido', 33, 33), linha(3, 'Caio Demonstracao', 10, undefined)]

const browser = await chromium.launch({ headless: true })
const erros = []
const contexto = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja 3615' }, usuario: { id: 'u', nome: 'Pessoa de teste' } })))
await contexto.route('**/api/**', async (route) => {
  const path = new URL(route.request().url()).pathname
  if (!path.startsWith('/api/')) return route.continue()
  assert.equal(route.request().method(), 'GET', `Escrita inesperada: ${path}`)
  const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
  if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true } })
  if (path === '/api/pedidos') return ok(pedidos, { meta: { totalCount: pedidos.length } })
  if (path === '/api/pedidos/resumo') return ok({ pedidos: 0, vendas: 0, vendido: 0, ticketMedio: 0, aReceber: { valor: 0, pedidos: 0 }, aguardandoPagamento: 0, aguardandoAprovacao: 0, emAndamento: 0, atrasados: 0, cancelados: { valor: 0, pedidos: 0 }, primeiraCompra: 0, recompra: 0, maisVendidos: [], anterior: null })
  if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
  if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
  if (path === '/api/atendimento/comanda/cardapio') return ok({ itens: [], porcoes: {} })
  if (path === '/api/notificacoes/badge') return ok({ count: 0 })
  return ok([])
})
const page = await contexto.newPage()
page.setDefaultTimeout(12000)
page.on('pageerror', (e) => erros.push(e.message))
await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`)
const linhas = page.getByRole('table').locator('tbody tr')
await linhas.nth(2).waitFor()
const textoDa = async (nome) => (await linhas.filter({ hasText: nome }).innerText()).replace(/[\s\u00a0]+/g, ' ')
const falta = (v) => new RegExp(`Falta R\\$ ${v}`)

const ana = await textoDa('Ana Cupom')
assert.match(ana, falta('20,00'), `cupom de 13 num pedido de 33: ${ana}`)
assert.doesNotMatch(ana, falta('33,00'))
assert.match(await textoDa('Bruno Devolvido'), falta('33,00'), 'pago e devolvido: falta tudo')
assert.match(await textoDa('Caio Demonstracao'), falta('23,00'), 'sem o campo: total menos o pago')
await page.screenshot({ path: `${pasta}/lista.png` })
await contexto.close()
await browser.close()
assert.deepEqual(erros, [], 'sem erro de página')
console.log('prova-3615-lista: na tela Pedidos, a linha diz o que falta pela conta do servidor (cupom e devolução)')
