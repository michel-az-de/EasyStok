// #3418: marcar aviso como lido no sino (um ou todos) mostra o toast "Marcado como lido · Desfazer". O Desfazer
// chama POST /api/notificacoes/nao-lidas com os ids que a leitura mudou e devolve os avisos à lista e ao contador;
// a consulta seguinte (a de 30 s) não os traz como lidos. Console real com API controlada, sem dado da loja.
// PLAYWRIGHT_MODULE aponta uma instalação existente; CONSOLE_URL aponta o Vite em modo API.
import assert from 'node:assert/strict'
import { createRequire, registerHooks } from 'node:module'
import { mkdirSync } from 'node:fs'
const require = createRequire(import.meta.url)
registerHooks({ resolve(spec, contexto, proximo) {
  if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
    try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
  }
  return proximo(spec, contexto)
} })
const { MODULOS } = await import('../src/dominio/modulos.js')

if (!process.env.CONSOLE_URL) {
  console.log('--  prova de navegador pulada: defina CONSOLE_URL (o rodar-provas.mjs sobe o Vite) e PLAYWRIGHT_MODULE')
  process.exit(0)
}
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL
const evidencias = process.env.EVIDENCIAS_UX ?? 'builds/prova-3418'
mkdirSync(evidencias, { recursive: true })

const empresaId = '11111111-1111-4111-8111-111111111111'
const AGORA = new Date().setHours(15, 0, 0, 0)
const minutosAtras = (m) => new Date(AGORA - m * 60000).toISOString()
const AVISOS = [
  { id: 'a1', tipo: 'Sistema', titulo: 'Pagamento Pix conferido', mensagem: 'O pedido 0042 teve o Pix confirmado.', severidade: 'Media', createdAt: minutosAtras(3) },
  { id: 'a2', tipo: 'Sistema', titulo: 'Novidade no site', mensagem: 'As fotos novas já aparecem.', severidade: 'Informativa', createdAt: minutosAtras(20) },
  { id: 'e1', tipo: 'EstoqueCritico', titulo: 'Estoque Crítico', mensagem: 'Lasanha da casa: abaixo do mínimo.', severidade: 'Alta', referenciaId: '33333333-3333-4333-8333-333333333333', createdAt: minutosAtras(40) },
  { id: 'a4', tipo: 'Sistema', titulo: 'Caixa conferido', mensagem: 'O fechamento bateu.', severidade: 'Informativa', createdAt: minutosAtras(90) },
]
const estado = { naoLidas: [], lidas: [], atrasoRecentesMs: 0, falharDesfazer: false }
const reiniciar = () => { estado.naoLidas = AVISOS.map((a) => ({ ...a, lida: false })); estado.lidas = []; escritas.length = 0 }
const escritas = []
const erros = []

const browser = await chromium.launch({ headless: true })
let ultimaPagina = null
const novaPagina = async ({ width = 1440, height = 900 } = {}) => {
  const context = await browser.newContext({ viewport: { width, height }, reducedMotion: 'reduce' })
  await context.grantPermissions(['local-network-access'], { origin: origem }).catch(() => {})
  await context.clock.setFixedTime(AGORA)
  await context.addInitScript(({ empresaId }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'teste-ui-controlado', expiraEm: Date.now() + 3600000, empresa: { id: empresaId, nome: 'Empresa de teste' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })), { empresaId })
  // #4069: visto antigo no aparelho, para todos os avisos da prova chegarem como novos a cada carga.
  await context.addInitScript(({ empresaId }) => localStorage.setItem(`easystok.avisos-vistos.v1:${empresaId}:22222222-2222-4222-8222-222222222222`, '2000-01-01'), { empresaId })
  await context.route('**/api/**', async (route) => {
    const request = route.request(), url = new URL(request.url()), caminho = url.pathname, metodo = request.method()
    if (!caminho.startsWith('/api/')) return route.continue()
    const ok = (data, meta = {}) => route.fulfill({ json: { data, meta } })
    const leitura = caminho.match(/^\/api\/notificacoes\/([^/]+)\/lida$/)
    if (leitura && metodo === 'PATCH') {
      escritas.push(`PATCH ${leitura[1]}`)
      const i = estado.naoLidas.findIndex((a) => a.id === leitura[1])
      if (i >= 0) estado.lidas.unshift({ ...estado.naoLidas.splice(i, 1)[0], lida: true })
      return route.fulfill({ status: 204, body: '' })
    }
    // #3400: marcar-todas devolve os ids que mudou, que são os que o Desfazer manda de volta.
    if (caminho === '/api/notificacoes/marcar-todas' && metodo === 'POST') {
      const ids = estado.naoLidas.map((a) => a.id)
      escritas.push('POST marcar-todas')
      estado.lidas.unshift(...estado.naoLidas.map((a) => ({ ...a, lida: true })))
      estado.naoLidas = []
      return ok({ ids })
    }
    if (caminho === '/api/notificacoes/nao-lidas' && metodo === 'POST') {
      const ids = request.postDataJSON()?.ids ?? []
      escritas.push(`POST nao-lidas ${ids.join(',')}`)
      if (estado.falharDesfazer) return route.fulfill({ status: 500, json: { success: false, error: { message: 'Falha simulada' } } })
      const voltam = estado.lidas.filter((a) => ids.includes(a.id))
      estado.lidas = estado.lidas.filter((a) => !ids.includes(a.id))
      estado.naoLidas = [...estado.naoLidas, ...voltam.map((a) => ({ ...a, lida: false }))].sort((a, b) => b.createdAt.localeCompare(a.createdAt))
      return route.fulfill({ status: 204, body: '' })
    }
    if (metodo !== 'GET') return ok({})
    if (caminho === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map(({ id }) => ({ id, liberado: true })), acoes: {} })
    if (caminho === '/api/atendimento/producao/estoque-do-dia') return ok({ alertas: [], pratos: [] })
    if (caminho === '/api/notificacoes/badge') return ok({ count: estado.naoLidas.length })
    if (caminho === '/api/notificacoes/recentes') {
      // A resposta se monta agora e só sai depois: é a consulta velha que chega depois do Desfazer.
      const retrato = estado.naoLidas.slice(0, 10)
      if (estado.atrasoRecentesMs) await new Promise((r) => setTimeout(r, estado.atrasoRecentesMs))
      return ok(retrato)
    }
    if (caminho === '/api/notificacoes') {
      const todas = [...estado.naoLidas, ...estado.lidas].sort((a, b) => b.createdAt.localeCompare(a.createdAt))
      return ok(todas, { total: todas.length, pages: 1, page: 1, limit: 20 })
    }
    if (caminho === '/api/atendimento/agenda') return ok({ lojaDisponivel: false, dias: [] })
    if (caminho === '/api/atendimento/configuracao') return ok({})
    return ok([])
  })
  const page = await context.newPage()
  ultimaPagina = page
  page.on('pageerror', (erro) => erros.push(erro.message))
  page.on('console', (m) => { if (m.type() === 'error' && !/Failed to load resource/.test(m.text())) erros.push(m.text()) })
  return { context, page }
}
const sinoVisivel = (page) => page.getByRole('button', { name: /^Avisos/ }).locator('visible=true').first()
const painel = (page) => page.locator('[data-painel-avisos]')
// #4069: o sino conta só os novos. Com o painel aberto, a conta está na aba Novos; fechado, vale o que a API guardou.
const esperarContador = async (page, n) => {
  if (await painel(page).count()) return painel(page).getByRole('tab', { name: n ? `Novos, ${n}` : 'Novos', exact: true }).waitFor({ timeout: 8000 })
  for (const fim = Date.now() + 8000; estado.naoLidas.length !== n; await new Promise((r) => setTimeout(r, 50))) {
    if (Date.now() > fim) assert.fail(`esperava ${n} não lidas, a API guarda ${estado.naoLidas.length}`)
  }
}
const gravou = async (escrita, prazo = 3000) => {
  for (const fim = Date.now() + prazo; !escritas.includes(escrita); await new Promise((r) => setTimeout(r, 50))) {
    if (Date.now() > fim) return false
  }
  return true
}
// A consulta de 30 s, sem esperar 30 s: o hook confere de novo quando a rede volta (`online`).
const consultarDeNovo = (page) => page.evaluate(() => window.dispatchEvent(new Event('online')))
const toast = (page) => page.locator('[data-toast]', { hasText: /Marcad[oa]s? como lid[oa]s?/ })
const desfazer = (page) => toast(page).getByRole('button', { name: 'Desfazer', exact: true })
const tentarDeNovo = (page) => page.locator('[data-toast]', { hasText: 'Não deu para desfazer' }).getByRole('button', { name: 'Tentar de novo', exact: true })
const focado = (page) => page.evaluate(() => document.activeElement?.getAttribute('aria-label') ?? document.activeElement?.textContent?.trim() ?? '')
const abrir = async () => {
  reiniciar()
  const { context, page } = await novaPagina()
  await page.goto(origem + '/#/m/atendimento/balcao')
  const sino = sinoVisivel(page)
  await sino.waitFor()
  await page.getByRole('button', { name: 'Avisos, 4 novos', exact: true }).first().waitFor()
  await sino.click()
  await painel(page).waitFor({ state: 'visible', timeout: 4000 })
  return { context, page, sino }
}

try {
  // 1. Ler um aviso mostra o toast com Desfazer; o Desfazer devolve o aviso, o contador e o foco.
  {
    const { context, page } = await abrir()
    await painel(page).getByRole('button', { name: 'Marcar como lido: Pagamento Pix conferido', exact: true }).click()
    await esperarContador(page, 3)
    await desfazer(page).waitFor({ state: 'visible', timeout: 3000 })
    assert.match(await toast(page).innerText(), /Marcado como lido/, 'o toast diz Marcado como lido')
    assert.match(await toast(page).innerText(), /Pagamento Pix conferido/, 'o toast diz qual aviso')
    assert.equal(await toast(page).evaluate((no) => no.closest('[role="status"]') !== null), true, 'o toast mora numa região viva (role=status)')
    // O painel é popover (camada de topo): o toast não pode ficar por baixo dele.
    assert.equal(await desfazer(page).evaluate((botao) => {
      const c = botao.getBoundingClientRect()
      return botao.contains(document.elementFromPoint(c.x + c.width / 2, c.y + c.height / 2))
    }), true, 'o Desfazer não fica coberto pelo painel')
    await page.screenshot({ path: `${evidencias}/toast-no-painel.png` })
    // A consulta velha (saiu antes do Desfazer, com o aviso lido) chega depois e não pode pintar a tela.
    estado.atrasoRecentesMs = 900
    await consultarDeNovo(page)
    await page.waitForTimeout(150)
    await desfazer(page).click()
    estado.atrasoRecentesMs = 0
    await esperarContador(page, 4)
    assert.ok(await gravou('POST nao-lidas a1'), `o Desfazer tem de chamar nao-lidas com [a1]: ${escritas}`)
    await painel(page).locator('[data-aviso="a1"]').waitFor({ timeout: 2000 })
    assert.equal(await toast(page).count(), 0, 'depois do Desfazer o toast some')
    assert.equal(await focado(page), 'Marcar como lido: Pagamento Pix conferido', 'o foco vai para o aviso que voltou')
    await page.waitForTimeout(1200)
    assert.equal(await painel(page).locator('[data-aviso="a1"]').count(), 1, 'a consulta velha tirou o aviso que voltou')
    // A consulta seguinte (a de 30 s) não traz o aviso como lido.
    await consultarDeNovo(page)
    await page.waitForTimeout(600)
    await esperarContador(page, 4)
    assert.equal(await painel(page).locator('[data-aviso="a1"] [data-nao-lida]').count(), 1, 'depois da consulta o aviso segue não lido')
    console.log('ok 1: ler um mostra o toast; Desfazer chama nao-lidas [a1], volta badge, lista e foco; a consulta seguinte não o traz lido')
    await context.close()
  }

  // 2. Sem Desfazer, o toast some sozinho e nada é desfeito; o X fecha sem fechar o painel.
  {
    const { context, page } = await abrir()
    await painel(page).getByRole('button', { name: 'Marcar como lido: Pagamento Pix conferido', exact: true }).click()
    await desfazer(page).waitFor({ state: 'visible', timeout: 3000 })
    await toast(page).waitFor({ state: 'detached', timeout: 9000 })
    await painel(page).getByRole('button', { name: 'Marcar como lido: Novidade no site', exact: true }).click()
    await desfazer(page).waitFor({ state: 'visible', timeout: 3000 })
    await toast(page).getByRole('button', { name: /^Fechar aviso/ }).click()
    await toast(page).waitFor({ state: 'detached', timeout: 2000 })
    assert.equal(await painel(page).count(), 1, 'fechar o toast pelo X não fecha o painel')
    assert.equal(escritas.some((e) => e.startsWith('POST nao-lidas')), false, 'sem Desfazer, nada volta a não lido')
    await esperarContador(page, 2)
    console.log('ok 2: o toast some sozinho, o X fecha só o toast e nada é desfeito')
    await context.close()
  }

  // 3. Marcar todas: o Desfazer volta só os avisos que a ação mudou (os ids da resposta).
  {
    const { context, page } = await abrir()
    // Outro aparelho já leu o a4; esta tela ainda o mostra. O marcar-todas muda só a1, a2 e e1.
    estado.lidas.unshift({ ...estado.naoLidas.pop(), lida: true })
    await painel(page).getByRole('button', { name: 'Marcar todas como lidas', exact: true }).click()
    await painel(page).getByRole('button', { name: 'Sim, marcar todas', exact: true }).click()
    await esperarContador(page, 0)
    await desfazer(page).waitFor({ state: 'visible', timeout: 3000 })
    assert.match(await toast(page).innerText(), /3 avisos/, 'o toast do Marcar todas diz quantos mudaram')
    await page.screenshot({ path: `${evidencias}/toast-marcar-todas.png` })
    await desfazer(page).click()
    assert.ok(await gravou('POST nao-lidas a1,a2,e1'), `o Desfazer manda só os ids que a ação mudou: ${escritas}`)
    await esperarContador(page, 3)
    await consultarDeNovo(page)
    await page.waitForTimeout(600)
    await esperarContador(page, 3)
    assert.equal(await painel(page).locator('[data-aviso="a4"]').count(), 0, 'o aviso que a ação não mudou não volta')
    assert.equal(await painel(page).locator('[data-nao-lida]').count(), 3, 'voltam os três que a ação mudou')
    console.log('ok 3: Marcar todas mostra o toast e o Desfazer volta só os 3 ids da resposta')

    // 4. A API recusa o Desfazer: os avisos saem de novo e o painel diz o que houve.
    estado.falharDesfazer = true
    await painel(page).getByRole('button', { name: 'Marcar como lido: Novidade no site', exact: true }).click()
    await desfazer(page).waitFor({ state: 'visible', timeout: 3000 })
    await desfazer(page).click()
    await painel(page).getByRole('alert').waitFor({ timeout: 4000 })
    assert.match(await painel(page).getByRole('alert').innerText(), /desfazer/i, 'a falha fala do Desfazer')
    await esperarContador(page, 2)
    assert.equal(await painel(page).locator('[data-aviso="a2"]').count(), 0, 'com a recusa, o aviso segue lido')
    assert.doesNotMatch(await painel(page).getByRole('alert').innerText(), /aba Todas/, 'a falha não promete ação que a aba Todas não tem')
    // A recusa deixa o caminho de volta na tela: o toast vira "Não deu para desfazer · Tentar de novo".
    await tentarDeNovo(page).waitFor({ state: 'visible', timeout: 3000 })
    estado.falharDesfazer = false
    await tentarDeNovo(page).click()
    await esperarContador(page, 3)
    await painel(page).locator('[data-aviso="a2"]').waitFor({ timeout: 3000 })
    assert.equal(await painel(page).getByRole('alert').count(), 0, 'a nova tentativa que deu certo limpa a falha')
    console.log('ok 4: recusa da API no Desfazer deixa o aviso lido e avisa')
    await context.close()
  }

  // 5. Tocar no aviso com destino lê e fecha o painel: o toast aparece fora dele e o Desfazer funciona pelo teclado.
  {
    const { context, page } = await abrir()
    await painel(page).locator('[data-aviso="e1"] a').click()
    await painel(page).waitFor({ state: 'detached', timeout: 3000 })
    await desfazer(page).waitFor({ state: 'visible', timeout: 3000 })
    await esperarContador(page, 3)
    await page.screenshot({ path: `${evidencias}/toast-painel-fechado.png` })
    await desfazer(page).focus()
    await page.keyboard.press('Enter')
    assert.ok(await gravou('POST nao-lidas e1'), `o Desfazer fora do painel chama nao-lidas com [e1]: ${escritas}`)
    await esperarContador(page, 4)
    assert.match(await focado(page), /^Avisos/, 'com o painel fechado, o foco vai para o sino')
    console.log('ok 5: com o painel fechado o toast aparece na tela, o Desfazer vale pelo teclado e o foco vai ao sino')
    await context.close()
  }

  // 6. Recusa com o painel fechado: a falha aparece na tela, não só dentro do painel.
  {
    reiniciar()
    const { context, page } = await abrir()
    await painel(page).locator('[data-aviso="e1"] a').click()
    await painel(page).waitFor({ state: 'detached', timeout: 3000 })
    estado.falharDesfazer = true
    await desfazer(page).click()
    await tentarDeNovo(page).waitFor({ state: 'visible', timeout: 4000 })
    await esperarContador(page, 3)
    await page.screenshot({ path: `${evidencias}/falha-painel-fechado.png` })
    estado.falharDesfazer = false
    await tentarDeNovo(page).click()
    await esperarContador(page, 4)
    console.log('ok 6: com o painel fechado a recusa aparece no toast e dá para tentar de novo')
    await context.close()
  }

  assert.deepEqual(erros, [], 'erros no console')
  console.log('prova-3418-desfazer-leitura-sino: ok')
} catch (erro) {
  if (erros.length > 0) console.log('erros da página:', erros)
  await ultimaPagina?.screenshot({ path: `${evidencias}/falha.png` }).catch(() => {})
  throw erro
} finally {
  await browser.close()
}
