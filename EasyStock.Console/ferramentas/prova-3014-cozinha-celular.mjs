// #3014: Cozinha no celular. A 390x844 o quadro é um carrossel de uma coluna por tela (decisão da #2258) e as contagens
// das outras três ficavam fora da vista. A faixa fixa mostra nome e contagem das quatro colunas, tocar leva o
// carrossel até a coluna, e a 1440x900 a faixa some e as quatro colunas seguem lado a lado.
// Modo API (CONSOLE_URL, o que o rodar-provas sobe) com a API interceptada. Com CONSOLE_DEMO_URL aponta um Vite em
// modo demonstração e a mesma prova roda nele também. PLAYWRIGHT_MODULE aponta uma instalação de Playwright.
//
//   node ferramentas/prova-3014-cozinha-celular.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origemApi = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const origemDemo = process.env.CONSOLE_DEMO_URL ?? null
const capturas = process.env.EVIDENCIAS_UX ?? null
if (capturas) mkdirSync(capturas, { recursive: true })

const pedido = (n, status) => ({
  id: `00000000-0000-4000-8000-00000000000${n}`, numeroCurto: `A${n}B${n}C${n}D${n}`, numeroComanda: n, numeroDoDia: n,
  clienteNome: `Cliente ${n}`, status, statusRotulo: status, itens: [], atrasado: false, janela: null,
})
const pedidos = [['aguardando', 3], ['preparando', 2], ['pronto', 1], ['saiu_para_entrega', 1]]
  .flatMap(([status, qtd], i) => Array.from({ length: qtd }, (_, k) => pedido(i * 3 + k + 1, status)))

// A demonstração tem as cinco etapas da esteira (a primeira se chama Na fila no título, Pago na seção).
const COLUNAS_DEMO = ['Na fila', 'Em preparo', 'Pronto', 'Saiu para entrega', 'Entregue']
const COLUNAS_API = ['Na fila', 'Em preparo', 'Pronto', 'Saiu para entrega']

async function abrir(browser, origem, modo, largura, altura, tema) {
  const context = await browser.newContext({ viewport: { width: largura, height: altura }, reducedMotion: 'reduce', colorScheme: tema })
  if (modo === 'api') {
    await context.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada',
      expiraEm: Date.now() + 3600000, empresa: { id: '11111111-1111-4111-8111-111111111111', nome: 'Empresa de teste' },
      usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })))
    await context.route('**/api/**', (route) => {
      const caminho = new URL(route.request().url()).pathname
      if (!caminho.startsWith('/api/')) return route.continue()
      const ok = (data) => route.fulfill({ json: { data, meta: {} } })
      if (caminho === '/api/auth/me/modulos') return ok({ modulos: ['cozinha', 'atendimento'].map((id) => ({ id, liberado: true })), acoes: {} })
      if (caminho === '/api/kds/pedidos') return ok(pedidos)
      if (caminho.includes('/eventos')) return route.abort()
      return ok([])
    })
  }
  const page = await context.newPage()
  await page.goto(`${origem}/#/m/cozinha`, { waitUntil: 'domcontentloaded' })
  await page.locator('section[aria-label]').first().waitFor({ timeout: 30000 })
  await page.evaluate(() => document.fonts.ready)
  return { context, page }
}

async function provar(browser, origem, modo) {
  const nomes = modo === 'api' ? COLUNAS_API : COLUNAS_DEMO
  // 1. 390x844: as contagens das 4 colunas visíveis, sem rolagem horizontal da página.
  const { context, page } = await abrir(browser, origem, modo, 390, 844, 'light')
  try {
    const secoes = await page.locator('section[aria-label]').count()
    assert.ok(secoes >= nomes.length, `[${modo}] as ${nomes.length} colunas seguem no DOM (carrossel intacto): ${secoes}`)
    const sobra = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)
    assert.ok(sobra <= 0, `[${modo}] a página não rola na horizontal (sobra ${sobra}px)`)
    const toque = await page.evaluate(() => parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--toque')) || 44)
    const faixa = []
    for (const n of nomes) {
      const botao = page.getByRole('button', { name: new RegExp(`^\\d+ ${n}, \\d+ pedidos?$`) })
      assert.equal(await botao.count(), 1, `[${modo}] a contagem de "${n}" não está visível sem rolar: falta o botão "N ${n}, N pedidos" na faixa`)
      const caixa = await botao.boundingBox()
      assert.ok(caixa && caixa.x >= 0 && caixa.x + caixa.width <= 390 && caixa.y >= 0 && caixa.y + caixa.height <= 844,
        `[${modo}] "${n}" fora do viewport: ${JSON.stringify(caixa)}`)
      assert.ok(caixa.height >= toque - 0.5, `[${modo}] alvo de toque de "${n}" ${caixa.height}px < ${toque}px`)
      faixa.push(await botao.getAttribute('aria-label'))
    }
    if (modo === 'api') assert.deepEqual(faixa, ['3 Na fila, 3 pedidos', '2 Em preparo, 2 pedidos', '1 Pronto, 1 pedido', '1 Saiu para entrega, 1 pedido'])
    // WCAG 2.5.3: o nome acessível de cada botão começa pelo texto visível.
    const visiveis = await page.locator('nav[aria-label="Colunas do quadro"] button').evaluateAll((bs) => bs.map((b) => ({
      nome: b.getAttribute('aria-label'), texto: b.innerText.replace(/\s+/g, ' ').trim() })))
    assert.equal(visiveis.length, nomes.length, `[${modo}] um botão por coluna`)
    for (const { nome, texto } of visiveis) {
      assert.ok(nome.startsWith(texto), `[${modo}] o nome "${nome}" começa pelo texto visível "${texto}"`)
      // Unidade para o leitor de tela, singular e plural certos, com a mesma contagem do texto visível.
      const q = parseInt(texto, 10)
      assert.ok(nome.endsWith(`, ${q} ${q === 1 ? 'pedido' : 'pedidos'}`), `[${modo}] unidade/plural errados em "${nome}"`)
    }
    if (capturas) await page.screenshot({ path: join(capturas, `${modo}-390-claro.png`) })
    // 2. Tocar rola o carrossel até a coluna e a faixa marca a coluna à vista.
    const ultimo = nomes.at(-1)
    await page.getByRole('button', { name: new RegExp(`^\\d+ ${ultimo}, \\d+ pedidos?$`) }).click()
    await page.waitForFunction((i) => {
      const c = document.querySelectorAll('section[data-coluna]')[i]?.getBoundingClientRect()
      return c && c.left >= -1 && c.left < innerWidth - 40
    }, nomes.length - 1, { timeout: 5000 })
    await page.waitForFunction((re) => new RegExp(re).test(document.querySelector('nav[aria-label="Colunas do quadro"] [aria-current="true"]')
      ?.getAttribute('aria-label') ?? ''), `^\\d+ ${ultimo}, \\d+ pedidos?$`, { timeout: 5000 })
    if (capturas) await page.screenshot({ path: join(capturas, `${modo}-390-claro-ultima.png`) })
  } finally { await context.close() }
  // 2b. 320x568: nenhuma palavra do rótulo parte no meio e a página não rola na horizontal.
  const estreita = await abrir(browser, origem, modo, 320, 568, 'light')
  try {
    const sobra = await estreita.page.evaluate(() => document.documentElement.scrollWidth - innerWidth)
    assert.ok(sobra <= 0, `[${modo}] a 320 px a página não rola na horizontal (sobra ${sobra}px)`)
    const partidas = await estreita.page.locator('nav[aria-label="Colunas do quadro"] button span:last-child').evaluateAll((els) => els.flatMap((e) => {
      const r = document.createRange(); const palavras = []
      const no = e.firstChild; if (!no) return []
      const texto = no.textContent; let i = 0
      for (const palavra of texto.split(/\s+/)) {
        const ini = texto.indexOf(palavra, i); i = ini + palavra.length
        r.setStart(no, ini); r.setEnd(no, ini + palavra.length)
        if (new Set([...r.getClientRects()].map((c) => Math.round(c.top))).size > 1) palavras.push(palavra)
      }
      return palavras
    }))
    assert.deepEqual(partidas, [], `[${modo}] palavra partida no meio a 320 px: ${partidas}`)
  } finally { await estreita.context.close() }
  // 3. 1440x900: faixa oculta e as quatro colunas lado a lado.
  const larga = await abrir(browser, origem, modo, 1440, 900, 'dark')
  try {
    const faixaOculta = await larga.page.locator('nav[aria-label="Colunas do quadro"]').evaluate((e) => getComputedStyle(e).display)
    assert.equal(faixaOculta, 'none', `[${modo}] a faixa fica oculta no desktop`)
    const tops = await larga.page.locator('section[aria-label]').evaluateAll((s) => s.map((e) => Math.round(e.getBoundingClientRect().top)))
    assert.ok(tops.length >= 4 && new Set(tops.slice(0, 4)).size === 1, `[${modo}] as quatro colunas na mesma linha: ${tops}`)
    if (capturas) await larga.page.screenshot({ path: join(capturas, `${modo}-1440-escuro.png`) })
  } finally { await larga.context.close() }
  // 3b. Pegar o cartão não move o quadro: o aviso do arrasto fica no pé e o rodapé da coluna já está reservado.
  for (const [largura, altura] of modo === 'api' ? [[390, 844], [1024, 768], [1440, 900]] : []) {
    const arrasto = await abrir(browser, origem, modo, largura, altura, 'light')
    try {
      const topos = () => arrasto.page.locator('section[data-coluna]').evaluateAll((s) => s.map((e) => Math.round(e.getBoundingClientRect().top)))
      const antes = await topos()
      const alca = await arrasto.page.getByRole('button', { name: /^(Arrastar|Mover)/ }).filter({ visible: true }).first().boundingBox()
      const [x, y] = [alca.x + alca.width / 2, alca.y + alca.height / 2]
      await arrasto.page.mouse.move(x, y); await arrasto.page.mouse.down(); await arrasto.page.mouse.move(x - 30, y + 24, { steps: 6 })
      const aviso = arrasto.page.getByText(/Escolha o próximo passo destacado/).first()
      await aviso.waitFor()
      assert.deepEqual(await topos(), antes, `[${modo}] ${largura}: as colunas não andam ao pegar o cartão`)
      const caixa = await aviso.boundingBox()
      assert.ok(caixa.y > alca.y && caixa.y + caixa.height <= altura, `[${modo}] ${largura}: o aviso aparece no pé, dentro da tela`)
      await arrasto.page.keyboard.press('Escape'); await arrasto.page.mouse.up()
    } finally { await arrasto.context.close() }
  }
  console.log(`ok    [${modo}] faixa com as ${nomes.length} contagens a 390 px, toque leva à coluna, desktop sem a faixa, quadro parado no arrasto`)
}

const browser = await chromium.launch({ headless: true })
try {
  await provar(browser, origemApi, 'api')
  if (origemDemo) await provar(browser, origemDemo, 'demo')
} finally { await browser.close() }

// 4. As duas telas desenham a mesma faixa: um componente só, usado nos dois arquivos.
const fonte = (arquivo) => readFileSync(new URL(`../src/features/cozinha/${arquivo}`, import.meta.url), 'utf8')
for (const arquivo of ['ConteudoCozinha.jsx', 'TelaCozinhaApi.jsx']) {
  assert.match(fonte(arquivo), /<FaixaColunas\b/, `${arquivo} usa FaixaColunas`)
  assert.match(fonte(arquivo), /data-coluna=/, `${arquivo} marca as colunas com data-coluna`)
}
console.log('ok    ConteudoCozinha e TelaCozinhaApi usam o mesmo FaixaColunas')
