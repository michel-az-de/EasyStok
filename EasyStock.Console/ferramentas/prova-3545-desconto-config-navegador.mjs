// #3545: desconto no primeiro pedido, em Entregas › Janelas de entrega › Frete. Console real com HTTP controlado:
// valida a tela e o corpo enviado a `PUT api/minha-vitrine/configuracao`, não a API.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5197'
const evidencias = process.env.EVIDENCIAS_UX ?? resolve(import.meta.dirname, '../.build/3545-ux')
mkdirSync(evidencias, { recursive: true })
const browser = await chromium.launch({ headless: true })
const context = await browser.newContext({ viewport: { width: 1280, height: 1000 }, reducedMotion: 'reduce' })
const erros = [], gravacoes = []
let configuracao = { descontoPrimeiroPedidoPercentual: null, descontoPrimeiroPedidoAte: null }
await context.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-local', expiraEm: Date.now() + 3600000, empresa: { id: '11111111-1111-4111-8111-111111111111' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona' } })))
await context.route('**/api/**', async (route) => {
  const r = route.request(), path = new URL(r.url()).pathname
  if (!path.startsWith('/api/')) return route.continue()
  const ok = (data) => route.fulfill({ json: { data } })
  if (path === '/api/minha-vitrine/configuracao') {
    if (r.method() === 'PUT') { const corpo = r.postDataJSON(); gravacoes.push(corpo); configuracao = { ...configuracao, ...corpo }; return ok(configuracao) }
    return ok(configuracao)
  }
  if (path === '/api/auth/me/modulos') return ok({ modulos: ['entregas', 'atendimento', 'gestao'].map(id => ({ id, liberado: true })), acoes: { ajustarEntrega: true, gerenciarCaixa: true, editarAtendimento: true } })
  if (path === '/api/auth/google/config') return ok({ habilitado: false })
  if (path === '/api/notificacoes/badge') return ok({ count: 0 })
  if (path === '/api/minha-vitrine/entrega/raio') return route.fulfill({ status: 404, json: { error: { message: 'Sem rota.' } } })
  if (r.method() !== 'GET') throw new Error(`Escrita inesperada ${r.method()} ${path}`)
  return ok([])
})
const page = await context.newPage()
page.on('pageerror', e => erros.push(e.message))
page.setDefaultTimeout(30000)
const abrir = async () => {
  await page.goto(origem + '/#/m/entregas/janelas', { waitUntil: 'domcontentloaded' })
  await page.reload()
  await page.getByRole('tab', { name: /^Frete/ }).click()
  return page.getByRole('region', { name: 'Desconto no primeiro pedido' })
}
try {
  // (a) a API não devolve percentual: campos vazios, nada inventado.
  let secao = await abrir()
  await secao.waitFor()
  assert.equal(await secao.getByLabel('Percentual (%)').inputValue(), '')
  assert.equal(await secao.getByLabel('Vale até').inputValue(), '')
  await page.screenshot({ path: `${evidencias}/a-vazio.png`, fullPage: true })

  // (d) percentual sem data: erro em role=alert e nenhuma gravação.
  await secao.getByLabel('Percentual (%)').fill('10')
  await secao.getByRole('button', { name: 'Salvar desconto' }).click()
  await secao.getByRole('alert').waitFor()
  assert.match(await secao.getByRole('alert').innerText(), /data/iu)
  assert.equal(gravacoes.length, 0)
  await page.screenshot({ path: `${evidencias}/d-sem-data.png`, fullPage: true })

  // (e) mais de 2 casas no percentual (o banco guarda 2): erro em role=alert e nenhuma gravação.
  await secao.getByLabel('Percentual (%)').fill('0,001')
  await secao.getByLabel('Vale até').fill('2026-12-20')
  await secao.getByRole('button', { name: 'Salvar desconto' }).click()
  await secao.getByRole('alert').waitFor()
  assert.match(await secao.getByRole('alert').innerText(), /2 casas/iu)
  assert.equal(gravacoes.length, 0)
  await page.screenshot({ path: `${evidencias}/e-tres-casas.png`, fullPage: true })

  // (b) 10% até 20/12/2026: corpo exato.
  await secao.getByLabel('Percentual (%)').fill('10')
  await secao.getByLabel('Vale até').fill('2026-12-20')
  await secao.getByRole('button', { name: 'Salvar desconto' }).click()
  await page.waitForFunction(() => !document.querySelector('[role=region][aria-label="Desconto no primeiro pedido"] [role=alert]'))
  await page.waitForTimeout(300)
  assert.deepEqual(gravacoes, [{ descontoPrimeiroPedidoPercentual: 10, descontoPrimeiroPedidoAte: '2026-12-20' }])
  await page.screenshot({ path: `${evidencias}/b-salvo.png`, fullPage: true })

  // (c) a API devolve 10 e a data: campos preenchidos.
  configuracao = { descontoPrimeiroPedidoPercentual: 10, descontoPrimeiroPedidoAte: '2026-12-20' }
  secao = await abrir()
  await secao.waitFor()
  assert.equal(await secao.getByLabel('Percentual (%)').inputValue(), '10')
  assert.equal(await secao.getByLabel('Vale até').inputValue(), '2026-12-20')
  await page.screenshot({ path: `${evidencias}/c-preenchido.png`, fullPage: true })

  // Desligar: percentual vazio manda 0 e a data nula.
  await secao.getByLabel('Percentual (%)').fill('')
  await secao.getByRole('button', { name: 'Salvar desconto' }).click()
  await page.waitForTimeout(300)
  assert.equal(gravacoes.length, 2)
  assert.equal(gravacoes[1].descontoPrimeiroPedidoPercentual, 0)
  assert.deepEqual(erros, [])
  console.log('OK: (a) vazio sem inventar; (d) sem data barra a gravação; (b) corpo exato; (c) valores da API; desligar manda 0. HTTP controlado, não a API real.')
} catch (erro) {
  console.error(erros); console.error((await page.locator('body').innerText()).slice(0, 1200))
  throw erro
} finally { await browser.close() }
