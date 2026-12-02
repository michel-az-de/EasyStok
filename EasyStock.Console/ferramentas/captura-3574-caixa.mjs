// #3574: capturas do Caixa do dia com massa de loja de verdade (dia aberto, 6 dias anteriores, Pix, dinheiro e cartão
// ao longo do dia, suprimento, sangria e despesas) para a crítica impeccable e o antes/depois. Não afirma comportamento.
// CONSOLE_URL aponta o Vite em modo API; EVIDENCIAS_UX a pasta das capturas; CENARIO=aberto|sem-abertura|fechado.
//
// Roda com: CONSOLE_URL=http://127.0.0.1:5874 node ferramentas/captura-3574-caixa.mjs
import { createRequire, registerHooks } from 'node:module'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
const require = createRequire(import.meta.url)
registerHooks({ resolve(spec, contexto, proximo) {
  if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
    try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
  }
  return proximo(spec, contexto)
} })
const { MODULOS } = await import('../src/dominio/modulos.js')
const { massaDoCaixa } = await import('./apoio-3574-massa-caixa.mjs')
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5874'
const evidencias = process.env.EVIDENCIAS_UX ?? 'builds/captura-3574'
const cenario = process.env.CENARIO ?? 'aberto'
mkdirSync(evidencias, { recursive: true })

const empresaId = '11111111-1111-4111-8111-111111111111'
const hoje = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' }).format(new Date())
const massa = massaDoCaixa(hoje, cenario)
const acoes = Object.fromEntries(['visualizarContasPagar', 'visualizarContasReceber', 'gerenciarCaixa', 'verFechamentosLegados'].map((nome) => [nome, true]))

const browser = await chromium.launch({ headless: true })
try {
  for (const [nome, viewport, tema] of [['1440', { width: 1440, height: 960 }, 'light'], ['1366x700', { width: 1366, height: 700 }, 'light'], ['390', { width: 390, height: 844 }, 'light'], ['escuro', { width: 1440, height: 960 }, 'dark'], ['longa', { width: 1440, height: 2700 }, 'light']]) {
    const context = await browser.newContext({ viewport, reducedMotion: 'reduce', colorScheme: tema })
    await context.grantPermissions(['local-network-access'], { origin: origem }).catch(() => {})
    await context.addInitScript(({ empresaId }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'captura-3574', expiraEm: Date.now() + 3 * 86400000, empresa: { id: empresaId, nome: 'Padaria de teste' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })), { empresaId })
    await context.route('**/api/**', async (route) => {
      const url = new URL(route.request().url()), caminho = url.pathname
      if (!caminho.startsWith('/api/')) return route.continue()
      const ok = (data, meta = {}) => route.fulfill({ json: { data, meta } })
      if (caminho === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map(({ id }) => ({ id, liberado: true })), acoes })
      if (caminho === '/api/caixa/dia') return ok(massa.dia(url.searchParams.get('data') ?? hoje))
      if (caminho === '/api/caixa/fechamentos') return ok(massa.fechamentos)
      return ok([])
    })
    const page = await context.newPage()
    await page.clock.setFixedTime(new Date(massa.relogio))
    await page.goto(`${origem}/#/m/financeiro/caixa`)
    await page.getByRole('main').locator('h1, h2').first().waitFor({ timeout: 60000 })
    await page.waitForLoadState('networkidle')
    await page.evaluate(async () => { await document.fonts.ready; await new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))) })
    await page.screenshot({ path: join(evidencias, `caixa-${cenario}-${nome}.png`), fullPage: true })
    if (nome === '1366x700') await page.screenshot({ path: join(evidencias, `caixa-${cenario}-${nome}-dobra.png`) })
    await context.close()
  }
  console.log(`captura-3574: ${cenario} em ${evidencias}`)
} finally {
  await browser.close()
}
