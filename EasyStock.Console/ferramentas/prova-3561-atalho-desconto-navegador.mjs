// #3561: atalho do desconto de primeiro pedido no Início. Console real com HTTP controlado: valida a tela e o
// corpo enviado a `PUT api/minha-vitrine/configuracao`, não a API. Datas sempre calculadas a partir de hoje.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5197'
const evidencias = process.env.EVIDENCIAS_UX ?? resolve(import.meta.dirname, '../.build/3561-ux')
mkdirSync(evidencias, { recursive: true })

// Hoje no fuso da casa (o mesmo do Console) e dias a partir dele, em ISO e em dd/mm/aaaa.
const dia = (deslocamento = 0) => {
  const base = new Date(Date.now() + deslocamento * 86400000)
  const p = Object.fromEntries(new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo', year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(base).map(x => [x.type, x.value]))
  return `${p.year}-${p.month}-${p.day}`
}
const br = (iso) => iso.split('-').reverse().join('/')
const HOJE = dia(0), FUTURA = dia(20), PASSADA = dia(-5)

const browser = await chromium.launch({ headless: true })
const context = await browser.newContext({ viewport: { width: 1280, height: 1000 }, reducedMotion: 'reduce' })
const erros = [], gravacoes = [], leituras = []
let statusConfig = 200
let acoes = { ajustarEntrega: true, gerenciarCaixa: true, editarAtendimento: true }
let configuracao = { descontoPrimeiroPedidoPercentual: null, descontoPrimeiroPedidoAte: null }
await context.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-local', expiraEm: Date.now() + 3600000, empresa: { id: '11111111-1111-4111-8111-111111111111' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona' } })))
await context.route('**/api/**', async (route) => {
  const r = route.request(), path = new URL(r.url()).pathname
  if (!path.startsWith('/api/')) return route.continue()
  const ok = (data) => route.fulfill({ json: { data } })
  if (path === '/api/minha-vitrine/configuracao') {
    if (r.method() === 'PUT') { const corpo = r.postDataJSON(); gravacoes.push(corpo); configuracao = { ...configuracao, ...corpo }; return ok(configuracao) }
    leituras.push(r.method())
    if (statusConfig !== 200) return route.fulfill({ status: statusConfig, json: { error: { message: 'Sem acesso.' } } })
    return ok(configuracao)
  }
  if (path === '/api/auth/me/modulos') return ok({ modulos: ['entregas', 'atendimento', 'gestao'].map(id => ({ id, liberado: true })), acoes })
  if (path === '/api/auth/google/config') return ok({ habilitado: false })
  if (path === '/api/notificacoes/badge') return ok({ count: 0 })
  if (r.method() !== 'GET') throw new Error(`Escrita inesperada ${r.method()} ${path}`)
  return ok([])
})
const page = await context.newPage()
page.on('pageerror', e => erros.push(e.message))
page.setDefaultTimeout(30000)
const abrir = async () => {
  leituras.length = 0
  await page.goto(origem + '/#/', { waitUntil: 'domcontentloaded' })
  await page.reload()
  // Só o Início tem a busca de módulos: sem esperar por ela, "cartão ausente" passaria na tela de carregando.
  await page.getByLabel('Buscar módulo ou tela').first().waitFor()
  return page.getByRole('region', { name: 'Desconto no primeiro pedido' })
}
const estadoDe = (cartao) => cartao.getByRole('status')
const configura = (percentual, ate) => { configuracao = { descontoPrimeiroPedidoPercentual: percentual, descontoPrimeiroPedidoAte: ate ? `${ate}T00:00:00` : null } }
try {
  // (a) desligada: "Desligado" e "Ligar"; abre os dois campos; salva 10 e data futura.
  let cartao = await abrir()
  await cartao.waitFor()
  await estadoDe(cartao).waitFor()
  assert.equal(await estadoDe(cartao).innerText(), 'Desligado')
  const botao = cartao.getByRole('button', { name: 'Ligar' })
  assert.equal(await botao.getAttribute('aria-expanded'), 'false')
  await botao.click()
  await cartao.getByRole('button', { name: 'Fechar' }).waitFor()
  await cartao.getByLabel('Percentual (%)').fill('10')
  await cartao.getByLabel('Vale até').fill(FUTURA)
  await cartao.getByRole('button', { name: 'Salvar desconto' }).click()
  await cartao.getByRole('button', { name: 'Ajustar' }).waitFor()
  assert.deepEqual(gravacoes, [{ descontoPrimeiroPedidoPercentual: 10, descontoPrimeiroPedidoAte: FUTURA }])
  assert.equal(await estadoDe(cartao).innerText(), `Ligado: 10% até ${br(FUTURA)}`)
  assert.equal(await cartao.getByLabel('Percentual (%)').count(), 0, 'formulário fechou')
  await page.screenshot({ path: `${evidencias}/a-ligado.png`, fullPage: true })

  // (b) ligada: "Ajustar" abre com os valores; percentual vazio desliga (0 e data nula).
  gravacoes.length = 0
  configura(10, FUTURA)
  cartao = await abrir()
  await cartao.getByRole('button', { name: 'Ajustar' }).click()
  assert.equal(await cartao.getByLabel('Percentual (%)').inputValue(), '10')
  assert.equal(await cartao.getByLabel('Vale até').inputValue(), FUTURA)
  await cartao.getByLabel('Percentual (%)').fill('')
  await cartao.getByRole('button', { name: 'Salvar desconto' }).click()
  await cartao.getByRole('button', { name: 'Ligar' }).waitFor()
  assert.deepEqual(gravacoes, [{ descontoPrimeiroPedidoPercentual: 0, descontoPrimeiroPedidoAte: null }])
  assert.equal(await estadoDe(cartao).innerText(), 'Desligado')

  // (c) data igual a hoje continua ligado; percentual sem data é "sem data limite".
  gravacoes.length = 0
  configura(10, HOJE)
  cartao = await abrir()
  await estadoDe(cartao).waitFor()
  assert.equal(await estadoDe(cartao).innerText(), `Ligado: 10% até ${br(HOJE)}`)
  assert.equal(await estadoDe(cartao).getAttribute('data-situacao'), 'ligado')
  configura(10, null)
  cartao = await abrir()
  await estadoDe(cartao).waitFor()
  assert.equal(await estadoDe(cartao).innerText(), 'Ligado: 10% sem data limite')

  // (d) data passada: "Venceu em"; "Ajustar" abre com ela e salvar é recusado, sem PUT.
  configura(10, PASSADA)
  cartao = await abrir()
  await estadoDe(cartao).waitFor()
  assert.equal(await estadoDe(cartao).innerText(), `Venceu em ${br(PASSADA)}`)
  assert.equal(await estadoDe(cartao).getAttribute('data-situacao'), 'vencido')
  await cartao.getByRole('button', { name: 'Ajustar' }).click()
  assert.equal(await cartao.getByLabel('Vale até').inputValue(), PASSADA)
  await cartao.getByRole('button', { name: 'Salvar desconto' }).click()
  await cartao.getByRole('alert').waitFor()
  assert.equal(await cartao.getByRole('alert').innerText(), 'Essa data já passou.')
  assert.equal(gravacoes.length, 0, 'data passada não grava')

  // (e) sem a ação: cartão ausente e a configuração nem é lida.
  acoes = { gerenciarCaixa: true }
  cartao = await abrir()
  await page.waitForTimeout(800)
  assert.equal(await cartao.count(), 0, 'sem a ação o cartão não monta')
  assert.deepEqual(leituras, [], 'sem a ação a leitura não é chamada')
  acoes = { ajustarEntrega: true, gerenciarCaixa: true, editarAtendimento: true }

  // (f) 403 e 404 sem cartão; 500 com cartão e alerta.
  statusConfig = 403
  cartao = await abrir()
  await page.waitForTimeout(800)
  assert.equal(await cartao.count(), 0, '403: cartão ausente')
  assert.equal(leituras.length > 0, true, '403: a leitura foi feita')
  statusConfig = 404
  cartao = await abrir()
  await page.waitForTimeout(800)
  assert.equal(await cartao.count(), 0, '404: cartão ausente')
  assert.equal(leituras.length > 0, true, '404: a leitura foi feita')
  statusConfig = 500
  cartao = await abrir()
  await cartao.getByRole('alert').waitFor()
  assert.match(await cartao.getByRole('alert').innerText(), /O desconto não carregou/u)
  assert.equal(await cartao.getByRole('button').count(), 0, '500: sem botão')
  statusConfig = 200

  assert.deepEqual(erros.filter((e) => !/403|404|500/u.test(e)), [])
  console.log('OK: (a) Desligado, Ligar e corpo exato; (b) Ajustar e desligar; (c) hoje e sem data limite; (d) Venceu e recusa sem PUT; (e) sem ação nem lê; (f) 403 e 404 ausente e 500 com alerta. HTTP controlado, não a API real.')
} catch (erro) {
  console.error(erros); console.error((await page.locator('body').innerText()).slice(0, 1200))
  throw erro
} finally { await browser.close() }
