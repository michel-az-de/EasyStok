// #4168, Ajuda no menu do celular: o ⋮ do topo de cada tela termina em "Ajuda", que abre o mesmo diálogo do menu
// da conta. Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4168-ajuda-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const AGORA = new Date('2026-12-30T15:00:00Z')
const TELAS = [['Pedidos', 'cadastros/pedidos'], ['Caixa', 'financeiro/caixa'], ['Cardápio', 'cardapio/itens']]
const ACOES = Object.fromEntries(['verPedidos', 'verCadastrosProdutos', 'verCadastrosFinanceiros', 'gerenciarCaixa', 'atenderConversas'].map((n) => [n, true]))

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrirCena(largura, tela) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', serviceWorkers: 'block' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.parse('2027-01-01'), empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  await contexto.route('**/api/**', (route) => {
    const url = new URL(route.request().url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data, meta: { total: 0, totalCount: 0 } } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'cardapio', 'financeiro'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path === '/api/pedidos/resumo') return ok({ pedidos: 0, vendas: 0, vendido: 0, aReceber: { valor: 0, pedidos: 0 }, aguardandoPagamento: 0, aguardandoAprovacao: 0, emAndamento: 0, atrasados: 0, cancelados: { valor: 0, pedidos: 0 }, primeiraCompra: 0, recompra: 0, maisVendidos: [] })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    // Caixa aberto: é quando a tela tem as ações que viram menu.
    if (path === '/api/caixa/dia') return ok({ data: url.searchParams.get('data') ?? '2026-12-30', abertoDesde: '2026-12-30', aberto: true, fechado: false, fechamento: null, saldoInicial: 100, saldoEsperado: 100, totalVendas: 0, movimentos: [], linhasExtras: [] })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(6000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.clock.setFixedTime(AGORA)
  await page.goto(`${URL_CONSOLE}/#/m/${tela}`, { timeout: 45000 })
  await page.locator('header h1').waitFor({ timeout: 45000 })
  return { contexto, page }
}

const caso = (nome, largura, tela, fn) => async () => {
  let c
  try {
    c = await abrirCena(largura, tela)
    await fn(c.page); console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    falhas.push(nome)
    console.log(`FALHA ${largura} ${nome}\n      ${e.message.split('\n').filter(Boolean).slice(0, 4).join(' | ').slice(0, 260)}`)
  } finally { await c?.contexto.close() }
}
const emTrios = async (lista) => { for (let i = 0; i < lista.length; i += 3) await Promise.all(lista.slice(i, i + 3).map((rodar) => rodar())) }

const gatilho = (page) => page.getByRole('button', { name: 'Mais opções da tela' })
const menu = (page) => page.getByRole('dialog', { name: 'Mais opções da tela' })
const ajuda = (page) => page.getByRole('dialog', { name: 'Ajuda', exact: true })

await emTrios([
  ...TELAS.map(([nome, tela]) => caso(`${nome}: o ⋮ termina em "Ajuda", que abre o diálogo e devolve o foco`, 390, tela, async (page) => {
    await gatilho(page).tap()
    const item = menu(page).getByRole('button').last()
    assert.equal((await item.innerText()).trim(), 'Ajuda', 'último item do menu')
    assert.equal(await item.getAttribute('aria-haspopup'), 'dialog')
    assert.ok((await item.boundingBox()).height >= 44, 'alvo com 44 px')
    await item.tap()
    await ajuda(page).waitFor()
    assert.equal(await menu(page).count(), 0, 'o menu fecha')
    await page.keyboard.press('Escape')
    await ajuda(page).waitFor({ state: 'detached' })
    await page.waitForFunction(() => document.activeElement?.getAttribute('aria-label') === 'Mais opções da tela' && document.activeElement.checkVisibility(), null, { timeout: 3000 })
  })),
  caso('tela com uma ação só não ganha menu por causa da Ajuda', 390, 'cadastros/pagamentos', async (page) => {
    await page.locator('header').getByRole('button', { name: 'Atualizar' }).waitFor()
    assert.equal(await gatilho(page).count(), 0)
  }),
  caso('na mesa não há menu e a Ajuda fica no menu da conta', 1440, 'cadastros/pedidos', async (page) => {
    await page.locator('header').getByRole('button').first().waitFor()
    assert.equal(await gatilho(page).count(), 0, 'sem ⋮')
    await page.getByRole('button', { name: /^Conta de / }).click()
    await page.getByRole('group', { name: 'Conta' }).getByRole('button', { name: 'Ajuda' }).click()
    await ajuda(page).waitFor()
  }),
])

if (erros.length) { falhas.push('pageerror'); console.log('FALHA pageerror ' + [...new Set(erros)].join(' | ').slice(0, 300)) }
await browser.close()
console.log(falhas.length ? `\n${falhas.length} falha(s)` : '\nok    4168 ajuda no menu')
process.exit(falhas.length ? 1 : 0)
