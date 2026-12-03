// #3611: na tela Pedidos do app real, o menu "Cancelar pedido" segue o `exigeGerenciaParaCancelar` da linha do servidor.
// Pedido pago só com cupom (totalPago 0) fica "só a gerência cancela" para o operador; a gerência cancela; sem pagamento, livre.
//   node ferramentas/rodar-provas.mjs 3611-lista
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const pasta = resolve(import.meta.dirname, '../.build/3611/lista')
mkdirSync(pasta, { recursive: true })
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const SO_GERENCIA = 'Pedido com pagamento: só a gerência cancela'

const agora = new Date().toISOString()
const linha = (n, nome, exigeGerenciaParaCancelar) => ({
  id: `pedido-${n}`, numeroDoDia: n, clienteId: `cli-${n}`, clienteNome: nome, clienteTelefone: '11999990000',
  status: 'aguardando', total: 33, totalPago: 0, origem: 'web', criadoEm: agora, exigeGerenciaParaCancelar,
})
const pedidos = [linha(1, 'Ana Cupom', true), linha(2, 'Bruno Sem Pagamento', false)]

const browser = await chromium.launch({ headless: true })
const erros = []
async function abrir(acoes) {
  const contexto = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja 3611' }, usuario: { id: 'u', nome: 'Pessoa de teste' } })))
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    assert.equal(route.request().method(), 'GET', `Escrita inesperada: ${path}`)
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, ...acoes } })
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
  await page.getByRole('table').locator('tbody tr').nth(1).waitFor()
  return { contexto, page }
}
async function itemCancelar(page, nome) {
  await page.getByRole('button', { name: new RegExp(`^Mais opções do .*, ${nome}$`) }).click()
  const item = page.getByRole('menuitem', { name: /Cancelar pedido/ })
  await item.waitFor()
  const estado = { desabilitado: await item.isDisabled(), texto: await page.getByRole('menu').innerText() }
  return estado
}

// Operador: o pedido pago só com cupom não cancela; o sem pagamento cancela.
{
  const { contexto, page } = await abrir({})
  const cupom = await itemCancelar(page, 'Ana Cupom')
  assert.equal(cupom.desabilitado, true, 'pago só com cupom: o operador não cancela')
  assert.ok(cupom.texto.includes(SO_GERENCIA), `o menu explica: ${cupom.texto}`)
  await page.screenshot({ path: `${pasta}/operador-cupom.png` })
  await page.keyboard.press('Escape')
  const livre = await itemCancelar(page, 'Bruno Sem Pagamento')
  assert.equal(livre.desabilitado, false, 'sem pagamento: cancela')
  assert.ok(!livre.texto.includes(SO_GERENCIA))
  await contexto.close()
}
// Gerência: cancela o pago só com cupom.
{
  const { contexto, page } = await abrir({ cancelarPedidoPago: true })
  const cupom = await itemCancelar(page, 'Ana Cupom')
  assert.equal(cupom.desabilitado, false, 'a gerência cancela o pago só com cupom')
  await contexto.close()
}
await browser.close()
assert.deepEqual(erros, [], 'sem erro de página')
console.log('prova-3611-lista: na tela Pedidos, o menu Cancelar segue a regra do servidor (cupom conta como pagamento)')
