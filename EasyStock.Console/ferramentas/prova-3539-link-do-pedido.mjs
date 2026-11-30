// #3539 (D2): o link do aviso à equipe (`#/cozinha/pedido/{id}`) abre o pedido no Console: sobrevive ao login,
// abre a comanda quando o pedido está na fila, o detalhe com o motivo quando está fora dela, e diz com clareza
// quando o pedido não existe, o perfil não abre ou a leitura falha. A 1440x900 e a 390x844.
// Modo API (CONSOLE_URL, o que o rodar-provas sobe) com a API interceptada: nada sai da máquina.
//
//   node ferramentas/rodar-provas.mjs 3539
import assert from 'node:assert/strict'
import { createRequire, registerHooks } from 'node:module'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'

// O código de `src/` importa sem extensão (o Vite resolve, o Node puro não).
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const capturas = process.env.EVIDENCIAS_UX ?? null
if (capturas) mkdirSync(capturas, { recursive: true })

const EMPRESA = '11111111-1111-4111-8111-111111111111'
const USUARIO = { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' }
const id = (n) => `abcdef00-0000-4000-8000-00000000000${n}`
const NA_FILA = id(1), SEM_PAGAR = id(2), OUTRA_DATA = id(3), INEXISTENTE = id(4), PROIBIDO = id(5), INSTAVEL = id(6)
const link = (pedidoId) => `#/cozinha/pedido/${pedidoId}`
const daqui = (dias) => new Date(Date.now() + dias * 86400000).toISOString()

const naFila = {
  id: NA_FILA, numeroCurto: 'A1B2C3D4', numeroComanda: 1, numeroDoDia: 1, clienteNome: 'Cliente da fila',
  status: 'preparando', statusRotulo: 'Em preparo', itens: [], atrasado: false, janela: null,
}
const detalhe = (pedidoId, clienteNome, status, extra = {}) => ({
  pedido: { id: pedidoId, clienteNome, status, numeroDoDia: 7, criadoEm: daqui(0), total: 50, valorPago: 0, ...extra },
  itens: [], eventos: [], pagamentos: [],
})
const DETALHES = {
  [SEM_PAGAR]: detalhe(SEM_PAGAR, 'Cliente sem pagar', 'aguardando_pagamento'),
  [OUTRA_DATA]: detalhe(OUTRA_DATA, 'Cliente de outro dia', 'aguardando', { agendadoParaEm: daqui(3) }),
  [INSTAVEL]: detalhe(INSTAVEL, 'Cliente entregue', 'entregue'),
}

const token = () => `x.${Buffer.from(JSON.stringify({ empresaId: EMPRESA, sub: USUARIO.id,
  exp: Math.floor(Date.now() / 1000) + 3600 })).toString('base64url')}.y`

async function abrir(browser, { largura, altura }, { comSessao, hash }) {
  const context = await browser.newContext({ viewport: { width: largura, height: altura }, reducedMotion: 'reduce', serviceWorkers: 'block' })
  if (comSessao) {
    await context.addInitScript(([empresa, usuario]) => sessionStorage.setItem('easystok.sessao', JSON.stringify({
      token: 'prova-controlada', expiraEm: Date.now() + 3600000, empresa: { id: empresa, nome: 'Empresa de teste' }, usuario,
    })), [EMPRESA, USUARIO])
  }
  const leituras = new Map()
  await context.route('**/api/**', (route) => {
    const caminho = new URL(route.request().url()).pathname
    if (!caminho.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data, meta: {} } })
    const recusa = (status, message) => route.fulfill({ status, json: { error: { code: `HTTP_${status}`, message } } })
    if (caminho === '/api/auth/login') return ok({ token: token(), refreshToken: 'prova', expiresIn: 3600, usuario: USUARIO })
    if (caminho === '/api/auth/google/config') return recusa(404, 'Sem Google.')
    if (caminho === '/api/auth/me/modulos') return ok({ modulos: ['cozinha', 'atendimento'].map((m) => ({ id: m, liberado: true })), acoes: {} })
    if (caminho === '/api/kds/pedidos') return ok([naFila])
    if (caminho.includes('/eventos')) return route.abort()
    const pedidoId = caminho.match(/^\/api\/pedidos\/([^/]+)$/)?.[1]
    if (pedidoId) {
      leituras.set(pedidoId, (leituras.get(pedidoId) ?? 0) + 1)
      if (pedidoId === PROIBIDO) return recusa(403, 'Sem permissão.')
      if (pedidoId === INSTAVEL && leituras.get(pedidoId) === 1) return recusa(500, 'Falha de teste.')
      return DETALHES[pedidoId] ? ok(DETALHES[pedidoId]) : recusa(404, 'Pedido não encontrado.')
    }
    return ok([])
  })
  const page = await context.newPage()
  const quebras = []
  page.on('pageerror', (e) => quebras.push(e.message))
  await page.goto(`${origem}/${hash}`, { waitUntil: 'domcontentloaded' })
  return { context, page, quebras, leituras }
}

async function dialogo(page, texto) {
  const caixa = page.getByRole('dialog').filter({ hasText: texto })
  try { await caixa.waitFor({ timeout: 15000 }) } catch {
    assert.fail(`sem o diálogo com "${texto}". Na tela: ${(await page.locator('body').innerText()).replace(/\s+/g, ' ').slice(0, 300)}`)
  }
  return caixa
}

// Fechar tira o pedido do endereço (recarregar não reabre; o mesmo link volta a abrir) e deixa a Cozinha na tela.
async function fechar(page) {
  await page.keyboard.press('Escape')
  await page.getByRole('dialog').waitFor({ state: 'detached', timeout: 5000 })
  await page.waitForFunction(() => window.location.hash === '#/cozinha', null, { timeout: 5000 })
  await page.getByRole('heading', { level: 1, name: 'Cozinha' }).waitFor({ timeout: 5000 })
}

async function cabe(page, nome) {
  const sobra = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)
  assert.ok(sobra <= 0, `${nome}: a página rola na horizontal (sobra ${sobra}px)`)
  const caixa = await page.getByRole('dialog').boundingBox()
  assert.ok(caixa && caixa.x >= -1 && caixa.x + caixa.width <= page.viewportSize().width + 1, `${nome}: diálogo fora da tela ${JSON.stringify(caixa)}`)
  if (capturas) { await page.evaluate(() => document.fonts.ready); await page.screenshot({ path: join(capturas, `${nome}.png`) }) }
}

const browser = await chromium.launch({ headless: true })
try {
  for (const tela of [{ largura: 1440, altura: 900 }, { largura: 390, altura: 844 }]) {
    const w = tela.largura
    // 1. Sem sessão: o login aparece, o endereço fica, e depois de entrar o pedido abre na comanda.
    const fora = await abrir(browser, tela, { comSessao: false, hash: link(NA_FILA) })
    try {
      const form = fora.page.locator('form').filter({ has: fora.page.getByLabel('E-mail') })
      await form.waitFor({ timeout: 30000 })
      await form.getByLabel('E-mail').fill('dona@prova.test')
      await form.locator('input[autocomplete="current-password"]').fill('valor-de-prova')
      await form.locator('button[type="submit"]').click()
      await dialogo(fora.page, 'Cliente da fila')
      assert.equal(new URL(fora.page.url()).hash, link(NA_FILA), `${w}: o login perdeu o endereço do pedido`)
      await cabe(fora.page, `${w}-na-fila`)
      assert.equal(fora.leituras.size, 0, `${w}: pedido da fila abre pela própria fila`)
      await fechar(fora.page)
      assert.deepEqual(fora.quebras, [], `${w}: erro de JavaScript`)
    } finally { await fora.context.close() }

    // 2. Com sessão: fora da fila, inexistente, sem permissão e falha de leitura.
    const dentro = await abrir(browser, tela, { comSessao: true, hash: link(SEM_PAGAR) })
    const { page } = dentro
    const ir = (pedidoId) => page.evaluate((h) => { window.location.hash = h }, link(pedidoId))
    try {
      const semPagar = await dialogo(page, 'aguarda pagamento')
      assert.match(await semPagar.innerText(), /Cliente sem pagar/, `${w}: o detalhe é o do pedido do link`)
      await cabe(page, `${w}-aguardando-pagamento`)
      await fechar(page)
      await ir(SEM_PAGAR)
      await dialogo(page, 'aguarda pagamento')
      await fechar(page)

      await ir(OUTRA_DATA)
      const outra = await dialogo(page, 'não está na fila de hoje')
      assert.match(await outra.innerText(), /Cliente de outro dia/)
      await cabe(page, `${w}-outra-data`)
      await fechar(page)

      await ir(INEXISTENTE)
      await dialogo(page, 'Pedido não encontrado')
      await cabe(page, `${w}-inexistente`)
      await fechar(page)

      await ir(PROIBIDO)
      await dialogo(page, 'Seu perfil não abre este pedido')
      await cabe(page, `${w}-sem-permissao`)
      await fechar(page)
      assert.equal(await page.getByLabel('E-mail').count(), 0, `${w}: o 403 não derruba a sessão`)

      await ir(INSTAVEL)
      const falha = await dialogo(page, 'Não foi possível abrir o pedido')
      await falha.getByRole('button', { name: 'Tentar novamente' }).click()
      await dialogo(page, 'já foi entregue')
      await fechar(page)

      // 3. Pedido da fila com a Cozinha já aberta: a comanda abre sem recarregar a página.
      await ir(NA_FILA)
      await dialogo(page, 'Cliente da fila')
      await fechar(page)
      assert.deepEqual(dentro.quebras, [], `${w}: erro de JavaScript`)
    } finally { await dentro.context.close() }
    console.log(`ok    [${w}] login preserva o link; fila, fora da fila, inexistente, sem permissão e nova tentativa`)
  }
} finally { await browser.close() }

const { rotaDaHash } = await import('../src/dominio/rota.js')
const { motivoForaDaFila } = await import('../src/dominio/pedidoDoLink.js')
const rota = (hash) => rotaDaHash(hash, { fonteApi: true })
assert.deepEqual(rota(link(NA_FILA.toUpperCase())), { tipo: 'cozinha', pedidoId: NA_FILA }, 'o id do link vale em maiúsculas')
assert.deepEqual(rota(`${link(NA_FILA)}/`), { tipo: 'cozinha', pedidoId: NA_FILA }, 'barra no fim não derruba o link')
assert.deepEqual(rota('#/cozinha'), { tipo: 'cozinha' }, 'o apelido da Cozinha segue igual')
for (const hash of ['#/cozinha/pedido/', '#/cozinha/pedido', `${link(NA_FILA)}/outra`]) {
  assert.equal(rota(hash).tipo, 'hall', `${hash} não é link de pedido`)
}
for (const [status, trecho] of [['aguardando_pagamento', /aguarda pagamento/], ['aguardando_aprovacao_baba', /aguarda aprovação/],
  ['rascunho', /não terminou/], ['entregue', /já foi entregue/], ['cancelado', /foi cancelado/]]) {
  assert.match(motivoForaDaFila({ status }), trecho)
}
assert.match(motivoForaDaFila({ status: 'aguardando' }, { amanha: true }), /não está na fila de amanhã\. Confira a data/)
const agoraMs = Date.parse('2026-11-30T15:00:00Z')
assert.match(motivoForaDaFila({ status: 'preparando', agendadoParaEm: '2026-12-01T15:00:00Z' }, { agoraMs }),
  /não está na fila de hoje\. Entrega: Amanhã, 12:00\./)
console.log('ok    rota do link e motivos de pedido fora da fila')
