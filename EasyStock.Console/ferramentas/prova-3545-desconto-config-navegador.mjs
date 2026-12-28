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
let statusConfig = 200
let configuracao = { descontoPrimeiroPedidoPercentual: null, descontoPrimeiroPedidoAte: null }
let janelas = [], soltarGravacao = null
const mudancasDeJanela = []
await context.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-local', expiraEm: Date.now() + 3600000, empresa: { id: '11111111-1111-4111-8111-111111111111' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona' } })))
await context.route('**/api/**', async (route) => {
  const r = route.request(), path = new URL(r.url()).pathname
  if (!path.startsWith('/api/')) return route.continue()
  const ok = (data) => route.fulfill({ json: { data } })
  if (path === '/api/minha-vitrine/configuracao') {
    if (r.method() === 'PUT') { const corpo = r.postDataJSON(); gravacoes.push(corpo); configuracao = { ...configuracao, ...corpo }; return ok(configuracao) }
    if (statusConfig !== 200) return route.fulfill({ status: statusConfig, json: { error: { message: 'Sem acesso.' } } })
    return ok(configuracao)
  }
  if (path === '/api/auth/me/modulos') return ok({ modulos: ['entregas', 'atendimento', 'gestao'].map(id => ({ id, liberado: true })), acoes: { ajustarEntrega: true, gerenciarCaixa: true, editarAtendimento: true } })
  if (path === '/api/auth/google/config') return ok({ habilitado: false })
  if (path === '/api/notificacoes/badge') return ok({ count: 0 })
  if (path === '/api/minha-vitrine/entrega/raio') return route.fulfill({ status: 404, json: { error: { message: 'Sem rota.' } } })
  if (path === '/api/minha-vitrine/entrega/janelas' && r.method() === 'GET') return ok(janelas)
  if (/\/entrega\/janelas\/[^/]+\/ativa$/.test(path)) {
    mudancasDeJanela.push(path)
    await new Promise((soltar) => { soltarGravacao = soltar })
    return ok({})
  }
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
  await secao.getByLabel('Vale até').fill('2099-12-20')
  await secao.getByRole('button', { name: 'Salvar desconto' }).click()
  await secao.getByRole('alert').waitFor()
  assert.match(await secao.getByRole('alert').innerText(), /2 casas/iu)
  assert.equal(gravacoes.length, 0)
  await page.screenshot({ path: `${evidencias}/e-tres-casas.png`, fullPage: true })

  // (b) 10% até 20/12/2026: corpo exato.
  await secao.getByLabel('Percentual (%)').fill('10')
  await secao.getByLabel('Vale até').fill('2099-12-20')
  await secao.getByRole('button', { name: 'Salvar desconto' }).click()
  await page.waitForFunction(() => !document.querySelector('[role=region][aria-label="Desconto no primeiro pedido"] [role=alert]'))
  await page.waitForTimeout(300)
  assert.deepEqual(gravacoes, [{ descontoPrimeiroPedidoPercentual: 10, descontoPrimeiroPedidoAte: '2099-12-20' }])
  await page.screenshot({ path: `${evidencias}/b-salvo.png`, fullPage: true })

  // (c) a API devolve 10 e a data: campos preenchidos.
  configuracao = { descontoPrimeiroPedidoPercentual: 10, descontoPrimeiroPedidoAte: '2099-12-20' }
  secao = await abrir()
  await secao.waitFor()
  assert.equal(await secao.getByLabel('Percentual (%)').inputValue(), '10')
  assert.equal(await secao.getByLabel('Vale até').inputValue(), '2099-12-20')
  await page.screenshot({ path: `${evidencias}/c-preenchido.png`, fullPage: true })

  // (e2) texto que o Number aceitaria por engano: "1.000" não vira 1 nem grava.
  await secao.getByLabel('Percentual (%)').fill('1.000')
  await secao.getByRole('button', { name: 'Salvar desconto' }).click()
  await secao.getByRole('alert').waitFor()
  assert.match(await secao.getByRole('alert').innerText(), /Use um número como 10 ou 7,5/u)
  assert.equal(gravacoes.length, 1)
  await secao.getByLabel('Percentual (%)').fill('10')

  // Desligar: percentual vazio manda 0 e a data nula.
  await secao.getByLabel('Percentual (%)').fill('')
  await secao.getByRole('button', { name: 'Salvar desconto' }).click()
  await page.waitForTimeout(300)
  assert.equal(gravacoes.length, 2)
  assert.equal(gravacoes[1].descontoPrimeiroPedidoPercentual, 0)
  // (f) sem permissão (403) ou loja sem vitrine (404): a seção não é desenhada e o resto da aba Frete segue normal.
  for (const status of [403, 404]) {
    statusConfig = status
    await abrir()
    await page.getByRole('heading', { name: 'Zonas de frete' }).waitFor()
    assert.equal(await page.getByRole('region', { name: 'Desconto no primeiro pedido' }).count(), 0, `${status}: seção ausente`)
    assert.equal(await page.getByText('O desconto não carregou').count(), 0, `${status}: sem alerta`)
    await page.screenshot({ path: `${evidencias}/f-${status}-sem-secao.png`, fullPage: true })
  }
  // (g) outro erro (500) mantém o alerta.
  statusConfig = 500
  await abrir()
  await page.getByText(/O desconto não carregou/u).waitFor()
  // (h) #3553: depois do 500 a seção oferece tentar de novo, sem recarregar a tela; com a API de volta o formulário habilita.
  await page.getByRole('button', { name: 'Tentar de novo' }).waitFor()
  // (h2) nova tentativa que falha de novo: o alerta e o botão voltam; (h3) nova tentativa que volta 403: a seção some.
  await page.getByRole('button', { name: 'Tentar de novo' }).click()
  await page.getByText(/O desconto não carregou/u).waitFor()
  await page.getByRole('button', { name: 'Tentar de novo' }).waitFor()
  statusConfig = 403
  await page.getByRole('button', { name: 'Tentar de novo' }).click()
  await page.getByRole('region', { name: 'Desconto no primeiro pedido' }).waitFor({ state: 'detached' })
  statusConfig = 500
  await abrir()
  await page.getByText(/O desconto não carregou/u).waitFor()
  statusConfig = 200
  await page.getByRole('button', { name: 'Tentar de novo' }).click()
  secao = page.getByRole('region', { name: 'Desconto no primeiro pedido' })
  await page.waitForFunction(() => !document.body.innerText.includes('O desconto não carregou'))
  assert.equal(await secao.getByLabel('Percentual (%)').isDisabled(), false)
  assert.equal(await page.getByRole('button', { name: 'Tentar de novo' }).count(), 0)

  // (i) Janelas, só com o teclado: sem janela cadastrada, desistir de criar devolve o foco ao botão que abriu o formulário.
  await page.getByRole('tab', { name: /^Horários/ }).click()
  const novaJanela = page.getByRole('button', { name: 'Nova janela', exact: true })
  await novaJanela.press('Enter')
  await page.getByRole('button', { name: 'Criar janela', exact: true }).waitFor()
  await page.getByRole('button', { name: 'Cancelar', exact: true }).press('Enter')
  await novaJanela.waitFor()
  // O foco volta depois de o botão reaparecer: espera por ele; sem voltar, a cobrança abaixo falha.
  await novaJanela.and(page.locator(':focus')).waitFor({ timeout: 3000 }).catch(() => {})
  assert.equal(await novaJanela.evaluate((e) => e === document.activeElement), true, 'desistir da primeira janela perdeu o foco')
  // (j) enquanto uma gravação corre, o menu das janelas fica desligado: a escolha feita ali seria descartada sem aviso.
  janelas = [['j1', '12:00:00', '14:00:00'], ['j2', '18:00:00', '20:00:00']].map(([id, horaInicio, horaFim]) => ({ id, diaDaSemana: 1, horaInicio, horaFim, capacidadeMaxima: 4, ativa: true, label: '' }))
  await page.reload()
  const menuDaJanela = (faixa) => page.getByRole('button', { name: `Mais opções da janela ${faixa}`, exact: true })
  await menuDaJanela('12h00 às 14h00').click()
  await page.getByRole('menuitem', { name: 'Pausar', exact: true }).click()
  // A gravação chegou à API e segue presa: só então o menu da outra janela é medido.
  for (const fim = Date.now() + 3000; !mudancasDeJanela.length && Date.now() < fim;) await page.waitForTimeout(50)
  await menuDaJanela('18h00 às 20h00').and(page.locator(':disabled')).waitFor({ timeout: 3000 }).catch(() => {})
  assert.equal(mudancasDeJanela.length, 1)
  assert.equal(await menuDaJanela('18h00 às 20h00').isDisabled(), true, 'o menu da outra janela continuou ligado durante a gravação')
  soltarGravacao()
  await page.waitForFunction(() => ![...document.querySelectorAll('button')].some((b) => b.disabled && /^Mais opções da janela/.test(b.getAttribute('aria-label') ?? '')))

  assert.deepEqual(erros.filter((e) => !/403|404|500/u.test(e)), [])
  console.log('OK: (a) vazio sem inventar; (d) sem data barra a gravação; (e) 0,001 e 1.000 recusados; (b) corpo exato; (c) valores da API; desligar manda 0; (f) 403 e 404 sem seção; (g) 500 com alerta; (h) tentar de novo habilita o formulário, falha de novo mantém alerta e botão, 403 tira a seção. HTTP controlado, não a API real.')
} catch (erro) {
  console.error(erros); console.error((await page.locator('body').innerText()).slice(0, 1200))
  throw erro
} finally { await browser.close() }
