// #3862 (F1.6): capturas do modal "Fechar o caixa" e do resumo do dia com a linha "Pago no iFood", em 375, 768 e 1280 px.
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
const VALOR_IFOOD = 1284.9
const prefixo = process.env.PREFIXO_UX ?? ''
const soImagem = process.env.CAPTURA_SO_IMAGEM === '1'
const falhas = []
const afirmar = (condicao, texto) => { if (!condicao && !soImagem) { falhas.push(texto); console.log(`FALHA ${texto}`) } }

const servidor = await createServer({ root: new URL('..', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1'), logLevel: 'error', server: { host: '127.0.0.1', port: 5791, strictPort: false } })
await servidor.listen()
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const browser = await chromium.launch({ headless: true })
try {
  for (const largura of [375, 768, 1280]) {
    for (const valorIfood of [VALOR_IFOOD, 0]) {
      const cenario = valorIfood > 0 ? '' : 'sem-'
      const context = await browser.newContext({ viewport: { width: largura, height: largura < 500 ? 812 : 900 }, reducedMotion: 'reduce' })
      await context.addInitScript(({ empresaId }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'captura-3862', expiraEm: Date.now() + 3 * 86400000, empresa: { id: empresaId, nome: 'Casa da Baba' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })), { empresaId })
      await context.route('**/api/**', async (route) => {
        const url = new URL(route.request().url()), caminho = url.pathname
        if (!caminho.startsWith('/api/')) return route.continue()
        const ok = (data, meta = {}) => route.fulfill({ json: { data, meta } })
        if (caminho === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map(({ id }) => ({ id, liberado: true })), acoes })
        if (caminho === '/api/caixa/dia') {
          const data = url.searchParams.get('data') ?? hoje
          return ok(data === hoje ? { ...massa.dia(data), pagoNoIfood: valorIfood } : massa.dia(data))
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
      const estourosDeDt = (raiz) => raiz.evaluate((el) => [...el.querySelectorAll('dt')].filter((dt) => dt.scrollWidth > dt.clientWidth).map((dt) => dt.textContent.trim()))
      const transborda = () => page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth)
      const rotulo = `${largura}px ${cenario}ifood`
      // Resumo do dia: o bloco do resumo, com a margem do entorno.
      const resumo = page.locator('[class*="resumoDoDia"]').first()
      await resumo.waitFor({ timeout: 30000 })
      await resumo.scrollIntoViewIfNeeded()
      await pronto()
      const linhaResumo = resumo.getByText('Pago no iFood')
      if (valorIfood > 0) {
        if (!soImagem) await linhaResumo.first().waitFor({ timeout: 30000 })
        afirmar(await linhaResumo.first().isVisible().catch(() => false), `${rotulo}: a linha do iFood não está visível no resumo`)
      } else afirmar(await linhaResumo.count() === 0, `${rotulo}: a linha do iFood apareceu no resumo com pagoNoIfood 0`)
      afirmar((await estourosDeDt(resumo)).length === 0, `${rotulo}: dt do resumo estoura a caixa: ${(await estourosDeDt(resumo)).join(' | ')}`)
      await resumo.screenshot({ path: join(evidencias, `${prefixo}${cenario}resumo-${largura}.png`) })
      await page.screenshot({ path: join(evidencias, `${prefixo}${cenario}resumo-${largura}-pagina.png`) })
      // Modal de fechar.
      await page.getByRole('button', { name: 'Fechar o caixa' }).first().click()
      const modal = page.getByRole('dialog')
      await modal.getByText('Quanto você contou').first().waitFor({ timeout: 30000 })
      await pronto()
      const linhaModal = modal.getByText('Pago no iFood')
      if (valorIfood > 0) afirmar(await linhaModal.first().isVisible(), `${rotulo}: a linha do iFood não está visível no modal`)
      else afirmar(await linhaModal.count() === 0, `${rotulo}: a linha do iFood apareceu no modal com pagoNoIfood 0`)
      const estourosModal = await estourosDeDt(modal)
      afirmar(estourosModal.length === 0, `${rotulo}: dt do modal estoura a caixa: ${estourosModal.join(' | ')}`)
      await modal.screenshot({ path: join(evidencias, `${prefixo}${cenario}modal-${largura}.png`) })
      await page.screenshot({ path: join(evidencias, `${prefixo}${cenario}modal-${largura}-pagina.png`) })
      const estourou = await transborda()
      afirmar(!estourou, `${rotulo}: a página transborda na horizontal`)
      console.log(`${rotulo}: transbordo horizontal=${estourou}`)
      await context.close()
    }
  }
  if (falhas.length) { console.log(`${falhas.length} falha(s)`); process.exitCode = 1 }
  console.log(`captura-3862 em ${evidencias}`)
} finally {
  await browser.close()
  await servidor.close()
}
