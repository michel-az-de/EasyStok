// JS/CSS reais com API controlada, sem alterar os dados da loja.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5193'
const evidencias = process.env.EVIDENCIAS_UX ?? 'builds/prova-hub'
mkdirSync(evidencias, { recursive: true })
const catalogo = ['cardapio', 'producao', 'atendimento', 'cozinha', 'financeiro', 'campanhas', 'configuracoes', 'entregas']
const empresa = '11111111-1111-4111-8111-111111111111'
const usuario = '22222222-2222-4222-8222-222222222222'
const chave = `easystok.hall.v1:${empresa}:${usuario}`
const browser = await chromium.launch({ headless: true })
let ultimaPagina
// #2814: a leitura fica presa num portão que a prova solta, em vez de demorar 900 ms de relógio real. Com a
// máquina carregada, os 900 ms acabavam antes de a prova olhar e o "carregando" nunca era visto.
function segurar(controle) {
  let soltar
  controle.portao = new Promise((resolve) => { soltar = resolve })
  return () => { controle.portao = null; soltar() }
}
async function preparar({ permitidos = catalogo, modo = 'normal', segura = false, bloqueiaStorage = false, saldoEsperado = 300.03 } = {}) {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, reducedMotion: 'reduce', hasTouch: true })
  const controle = { modo, portao: null, chamadas: [] }
  const soltar = segura ? segurar(controle) : () => {}
  await context.addInitScript(({ empresa, usuario, bloqueiaStorage }) => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000, empresa: { id: empresa }, usuario: { id: usuario, nome: 'Felipe' } }))
    if (bloqueiaStorage) {
      const original = Storage.prototype.setItem
      Storage.prototype.setItem = function (key, value) {
        if (key.startsWith('easystok.hall')) throw new Error('Storage bloqueado na prova')
        return original.call(this, key, value)
      }
    }
  }, { empresa, usuario, bloqueiaStorage })
  await context.route('**/api/**', async (route) => {
    const request = route.request(), url = new URL(request.url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    controle.chamadas.push({ path, metodo: request.method() })
    assert.equal(request.method(), 'GET', 'Hub não pode alterar operações')
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: catalogo.map((id) => ({ id, liberado: permitidos.includes(id) })), acoes: {} })
    if (['/api/atendimento/conversas', '/api/kds/pedidos', '/api/caixa/dia'].includes(path) && controle.portao) await controle.portao
    if (path === '/api/atendimento/conversas') {
      if (controle.modo === 'erro' || controle.modo === 'revogado') return route.fulfill({ status: controle.modo === 'revogado' ? 403 : 503, json: { error: { message: 'Leitura indisponível na prova' } } })
      if (controle.modo === 'parcial') return ok(Array.from({ length: 100 }, (_, i) => ({ id: `${url.searchParams.get('pagina')}-${i}`, ultimaMensagemEm: new Date().toISOString(), ultimaMensagemEntradaEm: new Date().toISOString(), situacao: 'Assumida', aguardaResposta: true })))
      return ok(controle.modo === 'vazio' ? [] : [
        { id: 'humano-1', ultimaMensagemEm: new Date().toISOString(), ultimaMensagemEntradaEm: new Date().toISOString(), situacao: 'Assumida', aguardaResposta: true, assumidaPorUsuarioId: usuario },
        { id: 'humano-2', ultimaMensagemEm: new Date().toISOString(), ultimaMensagemEntradaEm: new Date().toISOString(), situacao: 'Assumida', aguardaResposta: false },
        { id: 'encerrada', ultimaMensagemEm: new Date().toISOString(), ultimaMensagemEntradaEm: new Date().toISOString(), situacao: 'Encerrada', aguardaResposta: true },
      ])
    }
    if (path === '/api/kds/pedidos') return ok(controle.modo === 'parcial'
      ? Array.from({ length: 200 }, (_, i) => ({ id: String(i), status: 'pronto' }))
      : [{ id: 'a', status: 'aguardando' }, { id: 'b', status: 'preparando' }, { id: 'c', status: 'pronto' }])
    if (path === '/api/caixa/dia') return ok({ saldoEsperado: saldoEsperado + 50, saldoInicial: saldoEsperado, aberto: true, fechado: false, linhasExtras: [{ hora: '10:00', tipo: 'entrada', valor: 50, metodo: 'pix', descricao: 'Pix' }] }) // #2437: o Hall mostra só o dinheiro da gaveta (#2078); o Pix de 50 não entra no número
    if (path === '/api/atendimento/configuracao') return ok({})
    return ok([])
  })
  const page = await context.newPage()
  await page.clock.install()
  // #3431: PROVA_CPU_LENTA=6 roda a página com a CPU limitada. Não reproduz a falha da #3431, que pede carga na
  // máquina toda; só confere que a prova aguenta a página lenta.
  if (process.env.PROVA_CPU_LENTA) await (await context.newCDPSession(page)).send('Emulation.setCPUThrottlingRate', { rate: Number(process.env.PROVA_CPU_LENTA) })
  ultimaPagina = page
  const erros = []
  page.on('pageerror', (erro) => { erros.push(erro.message); console.error('Erro de página:', erro.message) })
  await page.goto(origem + '/#/')
  await page.getByRole('heading', { level: 1 }).waitFor() // #2859: o título é o dia da loja, não a saudação com o nome
  return { context, page, controle, erros, soltar }
}
const ordem = (page) => page.locator('[data-modulo]').evaluateAll((itens) => itens.map((item) => item.dataset.modulo))
const ordemIndicadores = (page) => page.locator('[data-indicador]').evaluateAll((itens) => itens.map((item) => item.dataset.indicador))
const anunciou = (page, texto) => page.waitForFunction((texto) => [...document.querySelectorAll('[role="status"]')].some((el) => el.textContent.includes(texto)), texto)
const pressionada = '[data-alca-modulo][aria-pressed="true"]'
// #3431: o KeyboardSensor do dnd-kit só passa a ouvir as teclas num setTimeout depois de pegar o item, e o relógio da
// prova é falso. Com a máquina carregada, a seta e o Escape chegavam antes do timer e se perdiam: o arrasto de teclado
// ficava preso ("sobre a posição 1"), o toque seguinte era ignorado e a espera da troca de ordem estourava 30 s.
async function pegarPeloTeclado(page) {
  await page.keyboard.press('Space')
  await page.waitForFunction((seletor) => document.querySelector(seletor), pressionada)
  await page.clock.runFor(1)
}
async function conferirDobra(page) {
  await page.evaluate(() => { document.querySelector('main').parentElement.scrollTop = 0 })
  const primeiraAcao = await page.locator('a[data-indicador]').first().boundingBox()
  assert.ok(primeiraAcao.y >= 0 && primeiraAcao.y + primeiraAcao.height <= page.viewportSize().height, 'A primeira ação deve caber sem rolagem')
  assert.ok(primeiraAcao.height >= 44, 'A ação deve preservar o alvo de toque')
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  assert.ok(await page.locator('[data-indicador]').evaluateAll((itens) => itens.every((el) => el.scrollWidth <= el.clientWidth)), 'Os cartões não podem ocultar conteúdo lateralmente')
}
async function foto(page, nome) {
  await page.evaluate(async () => { await document.fonts.ready; await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))) })
  await page.screenshot({ path: join(evidencias, nome + '.png'), fullPage: true })
}
try {
  const { page, context, controle, erros, soltar } = await preparar({ segura: true })
  const atendimento = page.locator('[data-indicador="atendimento"]')
  await atendimento.locator('xpath=self::*[@data-estado="carregando"]').waitFor()
  // #2762 (B10): a espera é um esqueleto do tamanho do número, com "Carregando…" para o leitor de tela; na falha, "Sem leitura" (#2792, sem traço).
  assert.equal(await atendimento.locator('strong').innerText(), 'Carregando…')
  soltar()
  await atendimento.locator('xpath=self::*[@data-estado="ok"]').waitFor()
  assert.equal(await atendimento.locator('strong').innerText(), '2')
  assert.equal(await page.locator('[data-indicador="cozinha"] strong').innerText(), '2')
  assert.equal(await page.locator('[data-indicador="entregas"] strong').innerText(), '1')
  assert.match(await page.locator('[data-indicador="financeiro"]').innerText(), /300,03/)
  assert.match(await page.locator('[data-indicador="financeiro"]').getAttribute('title'), /Pix e cartão ficam no Caixa do dia/)
  assert.deepEqual(await ordemIndicadores(page), ['atendimento', 'cozinha', 'entregas', 'financeiro']) // #2258 A2: atender, preparar, entregar
  assert.equal(await page.getByRole('progressbar').count(), 0)
  await page.setViewportSize({ width: 390, height: 844 })
  await conferirDobra(page)
  await foto(page, 'hub-cliente-celular')
  await page.setViewportSize({ width: 1440, height: 1000 })
  await foto(page, 'hub-cliente-desktop')
  const personalizar = page.getByRole('button', { name: 'Ajustar tela inicial', exact: true })
  await personalizar.click(); await page.getByRole('dialog').waitFor()
  await page.keyboard.press('Escape')
  assert.equal(await personalizar.evaluate((el) => el === document.activeElement), true)
  await personalizar.click()
  await page.getByLabel('Gestão da casa', { exact: true }).check()
  await page.getByRole('status').filter({ hasText: 'No painel: Financeiro → Atendimento → Entregas → Cozinha.' }).waitFor()
  await page.getByRole('button', { name: 'Aplicar ajustes' }).click()
  assert.deepEqual(await ordemIndicadores(page), ['financeiro', 'atendimento', 'entregas', 'cozinha'])
  await page.getByRole('button', { name: 'Desfazer', exact: true }).click()
  assert.deepEqual(await ordemIndicadores(page), ['atendimento', 'cozinha', 'entregas', 'financeiro'])
  await personalizar.click()
  await page.getByLabel('Produção e entregas', { exact: true }).check()
  await page.getByRole('status').filter({ hasText: 'No painel: Cozinha → Entregas → Atendimento → Financeiro.' }).waitFor()
  await page.getByLabel('Animações suaves').uncheck()
  await foto(page, 'hub-personalizacao')
  await page.getByRole('button', { name: 'Aplicar ajustes' }).click()
  assert.equal((await ordem(page))[0], 'producao')
  assert.deepEqual(await ordemIndicadores(page), ['cozinha', 'entregas', 'atendimento', 'financeiro'])
  // #1810: o modelo Produção não traz de volta o destaque que repetia o cartão da área.
  assert.equal(await page.locator('#destaque-hall').count(), 0)
  await page.reload(); await personalizar.waitFor()
  assert.equal((await ordem(page))[0], 'producao')
  assert.deepEqual(await ordemIndicadores(page), ['cozinha', 'entregas', 'atendimento', 'financeiro'])
  assert.equal(await page.locator('[data-modulo] details, [data-modulo] [aria-label^="Telas de"]').count(), 0)
  await personalizar.click(); await page.getByRole('button', { name: 'Organizar áreas e favoritos' }).click()
  assert.equal(await page.evaluate(() => document.activeElement?.hasAttribute('data-alca-modulo')), true, 'foco na primeira alça ao organizar')
  const antes = await ordem(page)
  const origemDrag = page.locator('[data-alca-modulo]').nth(0), destinoDrag = page.locator('[data-alca-modulo]').nth(1)
  await origemDrag.scrollIntoViewIfNeeded()
  const a = await origemDrag.boundingBox(), b = await destinoDrag.boundingBox()
  await page.mouse.move(a.x + a.width / 2, a.y + a.height / 2); await page.mouse.down()
  await page.mouse.move(b.x + b.width / 2, b.y + b.height / 2, { steps: 16 }); await page.mouse.up()
  await page.waitForFunction((primeiro) => document.querySelector('[data-modulo]')?.dataset.modulo !== primeiro, antes[0])
  // O sensor de ponteiro do dnd-kit suprime clicks por 50 ms após soltar.
  await page.clock.runFor(60)
  await page.getByRole('button', { name: 'Desfazer', exact: true }).click()
  await page.waitForFunction((esperado) => JSON.stringify([...document.querySelectorAll('[data-modulo]')].map((el) => el.dataset.modulo)) === JSON.stringify(esperado), antes)
  assert.deepEqual(await ordem(page), antes)
  await page.setViewportSize({ width: 390, height: 844 })
  const alca = page.locator('[data-alca-modulo]').first()
  await alca.scrollIntoViewIfNeeded(); await alca.focus()
  await page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))))
  await pegarPeloTeclado(page)
  await page.keyboard.press('ArrowDown')
  await anunciou(page, 'sobre a posição 2')
  await page.keyboard.press('Space')
  await page.waitForFunction((primeiro) => document.querySelector('[data-modulo]')?.dataset.modulo !== primeiro, antes[0])
  const teclado = await ordem(page)
  await page.locator('[data-alca-modulo]').first().focus(); await pegarPeloTeclado(page)
  // O Escape precisa cancelar um movimento de fato, e o toque abaixo só vale se este arrasto terminou.
  await page.keyboard.press('ArrowDown'); await anunciou(page, 'sobre a posição 2')
  await page.keyboard.press('Escape')
  await page.waitForFunction((seletor) => !document.querySelector(seletor), pressionada)
  assert.deepEqual(await ordem(page), teclado)
  const touchOrigem = page.locator('[data-alca-modulo]').nth(0), touchDestino = page.locator('[data-alca-modulo]').nth(1)
  await touchOrigem.evaluate((el) => el.scrollIntoView({ block: 'center' }))
  const toqueA = await touchOrigem.boundingBox(), toqueB = await touchDestino.boundingBox()
  assert.ok(toqueB.y + toqueB.height < 844, 'Alvo do toque deve estar visível')
  const cdp = await context.newCDPSession(page)
  const pontoA = { x: toqueA.x + toqueA.width / 2, y: toqueA.y + toqueA.height / 2 }
  const pontoB = { x: toqueB.x + toqueB.width / 2, y: toqueB.y + toqueB.height / 2 }
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [pontoA] })
  await page.waitForFunction((seletor) => document.querySelector(seletor), pressionada)
  for (let passo = 1; passo <= 12; passo++) await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: pontoA.x + (pontoB.x - pontoA.x) * passo / 12, y: pontoA.y + (pontoB.y - pontoA.y) * passo / 12 }] })
  // #3431: o dnd-kit solta sobre o `over` já renderizado; um touchEnd antes desse render soltava o cartão sobre ele mesmo.
  await anunciou(page, 'sobre a posição 2')
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] })
  await page.waitForFunction((primeiro) => document.querySelector('[data-modulo]')?.dataset.modulo !== primeiro, teclado[0])
  await page.clock.runFor(60)
  await cdp.detach()
  await page.getByRole('button', { name: 'Concluir organização' }).click()
  // #1810: o botão some ao concluir; o foco vai para "Ajustar tela inicial", não para o body.
  assert.equal(await personalizar.evaluate((el) => el === document.activeElement), true)
  await page.evaluate(() => document.querySelector('main').scrollIntoView())
  await foto(page, 'hub-celular-compacto')
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  // #2437: desde #2258 (A9) o tema mora atrás do avatar da conta.
  await page.getByRole('button', { name: /^Conta de / }).first().click()
  await page.getByRole('radio', { name: 'Escuro', exact: true }).click()
  await page.keyboard.press('Escape')
  await foto(page, 'hub-celular-escuro')
  await conferirDobra(page)
  await page.setViewportSize({ width: 320, height: 844 })
  await conferirDobra(page)
  await page.setViewportSize({ width: 390, height: 844 })
  await personalizar.click(); await foto(page, 'hub-modal-celular')
  assert.equal(await page.getByRole('dialog').evaluate((el) => el.scrollWidth <= innerWidth), true)
  await page.getByLabel('Animações suaves').focus()
  assert.equal(await page.getByLabel('Animações suaves').evaluate((el) => el.getBoundingClientRect().bottom < innerHeight), true)
  await foto(page, 'hub-modal-celular-rolado')
  await page.keyboard.press('Escape')
  await personalizar.click()
  // Reaplicar inclusive o modelo já selecionado depois do arraste.
  await page.getByLabel('Produção e entregas', { exact: true }).click()
  await page.getByRole('button', { name: 'Aplicar ajustes' }).click()
  assert.equal((await ordem(page))[0], 'producao')
  const antesOculto = controle.chamadas.filter((item) => item.path === '/api/atendimento/conversas').length
  await page.evaluate(() => Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'hidden' }))
  await page.clock.runFor(61000)
  assert.equal(controle.chamadas.filter((item) => item.path === '/api/atendimento/conversas').length, antesOculto)
  await page.evaluate(() => { Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'visible' }); document.dispatchEvent(new Event('visibilitychange')) })
  await atendimento.locator('xpath=self::*[@data-estado="ok"]').waitFor()
  assert.ok(controle.chamadas.filter((item) => item.path === '/api/atendimento/conversas').length > antesOculto)
  controle.modo = 'erro'
  await page.clock.runFor(61000)
  await atendimento.getByText(/Desatualizado/).waitFor()
  assert.equal(await atendimento.locator('strong').innerText(), '2')
  controle.modo = 'revogado'; await page.clock.runFor(61000)
  await atendimento.getByText(/Não foi possível atualizar/).waitFor()
  assert.equal(await atendimento.locator('strong').innerText(), 'Sem leitura')
  controle.modo = 'vazio'; await page.clock.runFor(61000)
  await atendimento.locator('xpath=self::*[@data-estado="ok"]').waitFor()
  assert.equal(await atendimento.locator('strong').innerText(), '0')
  assert.equal(await page.getByRole('progressbar').count(), 0)
  const soltarReleitura = segurar(controle)
  await page.clock.runFor(61000)
  await atendimento.locator('xpath=self::*[@data-estado="carregando"]').waitFor()
  assert.equal(await atendimento.locator('strong').innerText(), '0')
  assert.equal(await page.getByRole('progressbar').count(), 0)
  soltarReleitura()
  await atendimento.locator('xpath=self::*[@data-estado="ok"]').waitFor()
  controle.modo = 'parcial'; await page.clock.runFor(61000)
  await atendimento.locator('strong', { hasText: '1000+' }).waitFor()
  assert.equal(await atendimento.locator('strong').innerText(), '1000+')
  assert.equal(await page.locator('[data-indicador="entregas"] strong').innerText(), '200+')
  assert.equal(await page.getByRole('progressbar').count(), 0)
  // Troca de pessoa e de empresa remonta a leitura e não herda a personalização.
  const soltarTroca = segurar(controle); controle.modo = 'normal'
  await page.evaluate(({ empresa, usuario }) => {
    const sessao = JSON.parse(sessionStorage.getItem('easystok.sessao'))
    sessao.empresa.id = empresa + '-outra'; sessao.usuario.id = usuario + '-outro'; sessao.usuario.nome = 'Outra pessoa'
    sessionStorage.setItem('easystok.sessao', JSON.stringify(sessao)); window.dispatchEvent(new Event('easystok:sessao-alterada'))
  }, { empresa, usuario })
  await page.waitForFunction(() => document.querySelector('[data-modulo]')?.dataset.modulo === 'atendimento') // #2859: a troca remonta o Hall sem a personalização
  assert.equal((await ordem(page))[0], 'atendimento') // #2258 A2: ordem padrão começa pelo Atendimento
  assert.equal(await atendimento.locator('strong').innerText(), 'Carregando…') // #2762 (B10): esqueleto na espera
  soltarTroca()
  await atendimento.locator('xpath=self::*[@data-estado="ok"]').waitFor()
  assert.equal(await atendimento.locator('strong').innerText(), '2')
  assert.equal(await page.evaluate((chave) => JSON.parse(localStorage.getItem(chave)).ordem[0], chave), 'producao')
  assert.equal(erros.length, 0, erros.join('\n'))
  await context.close()
  const restrito = await preparar({ permitidos: ['cozinha'] })
  await restrito.page.locator('[data-indicador="cozinha"]').locator('xpath=self::*[@data-estado="ok"]').waitFor()
  assert.deepEqual(await ordem(restrito.page), ['cozinha'])
  assert.ok(!restrito.controle.chamadas.some((item) => ['/api/atendimento/conversas', '/api/caixa/dia'].includes(item.path)))
  assert.equal(await restrito.page.locator('[data-indicador]').count(), 1)
  await restrito.context.close()
  const falha = await preparar({ permitidos: ['atendimento'], modo: 'revogado', bloqueiaStorage: true })
  await falha.page.locator('[data-indicador="atendimento"]').getByText(/Não foi possível atualizar/).waitFor()
  assert.equal(await falha.page.locator('[data-indicador="atendimento"] strong').innerText(), 'Sem leitura')
  await falha.page.getByRole('button', { name: 'Ajustar tela inicial' }).click()
  await falha.page.getByRole('button', { name: 'Organizar áreas e favoritos' }).click()
  await falha.page.getByRole('button', { name: 'Adicionar Atendimento aos favoritos' }).click()
  await falha.page.getByText(/personalização vale só nesta visita/).waitFor()
  assert.ok(!falha.controle.chamadas.some((item) => ['/api/kds/pedidos', '/api/caixa/dia'].includes(item.path)))
  await falha.context.close()
  const ampliado = await preparar({ permitidos: ['financeiro'], saldoEsperado: 123456.78 })
  await ampliado.page.locator('[data-indicador="financeiro"]').locator('xpath=self::*[@data-estado="ok"]').waitFor()
  await ampliado.page.setViewportSize({ width: 320, height: 844 })
  await conferirDobra(ampliado.page)
  await ampliado.page.evaluate(() => { document.documentElement.style.fontSize = '200%' })
  const geometria = await ampliado.page.locator('[data-indicador="financeiro"]').evaluate((el) => {
    const titulo = el.querySelector('span').getBoundingClientRect(), valor = el.querySelector('strong').getBoundingClientRect()
    return { cabe: el.scrollWidth <= el.clientWidth, separados: titulo.bottom <= valor.top || valor.bottom <= titulo.top || titulo.right <= valor.left || valor.right <= titulo.left }
  })
  assert.deepEqual(geometria, { cabe: true, separados: true }, 'Moeda longa e texto 200% devem caber sem sobreposição')
  await ampliado.page.locator('[data-indicador="financeiro"]').scrollIntoViewIfNeeded()
  await foto(ampliado.page, 'hub-financeiro-texto-200')
  await ampliado.context.close()
  // #2792 (revisão): caixa sem saldo esperado não fica "Carregando…": a leitura vira erro e diz "Sem leitura".
  const semSaldo = await preparar({ permitidos: ['financeiro'], saldoEsperado: NaN })
  await semSaldo.page.locator('[data-indicador="financeiro"]').locator('xpath=self::*[@data-estado="erro"]').waitFor()
  assert.equal(await semSaldo.page.locator('[data-indicador="financeiro"] strong').innerText(), 'Sem leitura')
  await semSaldo.context.close()
  console.log('Hub UI: números, erro/zero/parcial, modelos, persistência por pessoa/empresa, drag com mouse/toque, teclado/Esc, polling visível, celular/escuro, modal/foco e permissões aprovados. Nenhuma escrita operacional.')
} catch (erro) {
  if (ultimaPagina && !ultimaPagina.isClosed()) console.error('Diagnóstico:', await ultimaPagina.evaluate(() => ({ foco: document.activeElement?.outerHTML.slice(0, 350), anuncios: [...document.querySelectorAll('[aria-live], [role="status"]')].map((el) => el.textContent.slice(0, 180)), ordem: [...document.querySelectorAll('[data-modulo]')].map((el) => el.dataset.modulo) })))
  if (ultimaPagina && !ultimaPagina.isClosed()) await foto(ultimaPagina, 'falha')
  throw erro
} finally { await browser.close() }
