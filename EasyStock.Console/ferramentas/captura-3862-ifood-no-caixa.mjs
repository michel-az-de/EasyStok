// #3862 (F1.6): capturas do modal "Fechar o caixa" e do resumo do dia com a linha "A receber do iFood", em 375, 768 e 1280 px.
// A API é simulada por page.route; o Vite sobe e morre dentro do script. Não afirma comportamento (a prova é a prova-3862).
// Roda com: EVIDENCIAS_UX=<pasta> node ferramentas/captura-3862-ifood-no-caixa.mjs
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
process.env.VITE_FONTE_DADOS = 'api'
const { MODULOS } = await import('../src/dominio/modulos.js')
const { massaDoCaixa } = await import('./apoio-3574-massa-caixa.mjs')
const { createServer } = await import('vite')
const { chromium } = require('playwright')
const evidencias = process.env.EVIDENCIAS_UX ?? 'builds/captura-3862'
mkdirSync(evidencias, { recursive: true })

const empresaId = '11111111-1111-4111-8111-111111111111'
const hoje = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' }).format(new Date())
const massa = massaDoCaixa(hoje, 'aberto')
const acoes = Object.fromEntries(['visualizarContasPagar', 'visualizarContasReceber', 'gerenciarCaixa', 'verFechamentosLegados'].map((nome) => [nome, true]))
const A_RECEBER = 1284.9

const servidor = await createServer({ root: new URL('..', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1'), logLevel: 'error', server: { host: '127.0.0.1', port: 5791, strictPort: false } })
await servidor.listen()
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const browser = await chromium.launch({ headless: true })
try {
  for (const largura of [375, 768, 1280]) {
    const context = await browser.newContext({ viewport: { width: largura, height: largura < 500 ? 812 : 900 }, reducedMotion: 'reduce' })
    await context.addInitScript(({ empresaId }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'captura-3862', expiraEm: Date.now() + 3 * 86400000, empresa: { id: empresaId, nome: 'Casa da Baba' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })), { empresaId })
    await context.route('**/api/**', async (route) => {
      const url = new URL(route.request().url()), caminho = url.pathname
      if (!caminho.startsWith('/api/')) return route.continue()
      const ok = (data, meta = {}) => route.fulfill({ json: { data, meta } })
      if (caminho === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map(({ id }) => ({ id, liberado: true })), acoes })
      if (caminho === '/api/caixa/dia') {
        const data = url.searchParams.get('data') ?? hoje
        return ok(data === hoje ? { ...massa.dia(data), aReceberIfood: A_RECEBER } : massa.dia(data))
      }
      if (caminho === '/api/caixa/fechamentos') return ok(massa.fechamentos)
      return ok([])
    })
    const page = await context.newPage()
    await page.clock.setFixedTime(new Date(massa.relogio))
    await page.goto(`${origem}/#/m/financeiro/caixa`)
    await page.getByRole('main').locator('h1, h2').first().waitFor({ timeout: 60000 })
    await page.waitForLoadState('networkidle')
    const pronto = () => page.evaluate(async () => { await document.fonts.ready; await new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))) })
    // Resumo do dia: o bloco que contém a linha nova, com a margem do entorno.
    const linha = page.getByText('A receber do iFood').first()
    await linha.waitFor({ timeout: 30000 })
    await linha.scrollIntoViewIfNeeded()
    await pronto()
    const bloco = linha.locator('xpath=ancestor::div[contains(@class,"resumoDoDia")][1]')
    await bloco.screenshot({ path: join(evidencias, `resumo-${largura}.png`) })
    await page.screenshot({ path: join(evidencias, `resumo-${largura}-pagina.png`) })
    // Modal de fechar.
    await page.getByRole('button', { name: 'Fechar o caixa' }).first().click()
    const modal = page.getByRole('dialog')
    await modal.getByText('A receber do iFood').waitFor({ timeout: 30000 })
    await pronto()
    await modal.screenshot({ path: join(evidencias, `modal-${largura}.png`) })
    await page.screenshot({ path: join(evidencias, `modal-${largura}-pagina.png`) })
    const transborda = await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth)
    console.log(`${largura}px: transbordo horizontal=${transborda}`)
    await context.close()
  }
  console.log(`captura-3862 em ${evidencias}`)
} finally {
  await browser.close()
  await servidor.close()
}
