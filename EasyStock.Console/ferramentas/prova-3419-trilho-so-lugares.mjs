/* eslint-disable no-console */
// #3419 (crítica de navegação, P1-1 e P1-2): o trilho só tem lugares, iguais em toda rota, e todo item é link que
// navega. Os comandos do Atendimento (Loja, Lembretes, Entregas de hoje, Gestão, Disposição) moram numa barra do próprio
// Atendimento, fora do trilho, e abrem o que abriam. O lugar se chama "Atendimento" (h1 e título da aba). No tablet,
// Cozinha e Respostas automáticas navegam. O Assistente aberto não cobre a barra; a conversa a 1024x768 segue alta.
// Uso: node ferramentas/prova-3419-trilho-so-lugares.mjs
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
process.env.VITE_FONTE_DADOS = 'demonstracao'
const { createServer } = await import('vite')
const raiz = fileURLToPath(new URL('..', import.meta.url))
const servidor = await createServer({ root: raiz, logLevel: 'error', ssr: { external: ['react', 'react-dom'] }, server: { host: '127.0.0.1', port: 5829, strictPort: false } })
await servidor.listen()
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const navegador = await chromium.launch({ headless: true })
const falhas = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }

const ROTAS = { 'Início': '#/', Atendimento: '#/m/atendimento/balcao', Entregas: '#/m/entregas/painel', Financeiro: '#/m/financeiro' }
const ATENDIMENTO = ROTAS.Atendimento

async function abrir(largura, altura, hash) {
  const p = await navegador.newPage({ viewport: { width: largura, height: altura } })
  await p.goto(`${origem}/${hash}`, { timeout: 90000 })
  await p.locator('main').first().waitFor({ timeout: 30000 })
  await p.waitForTimeout(900)
  return p
}

// Itens do trilho (fora de modal): rótulo e se é link com destino.
const itensDoTrilho = (p, emModal = false) => p.evaluate((modal) => {
  const nav = [...document.querySelectorAll('nav')].find((n) => Boolean(n.closest('dialog')) === modal && n.getBoundingClientRect().width > 0 && n.firstElementChild?.querySelector(':scope > a[href="#/"]'))
  if (!nav) return null
  return [...nav.firstElementChild.children].map((el) => ({
    rotulo: (el.getAttribute('title') ?? el.textContent).trim(),
    link: el.matches('a[href^="#/"]'),
  }))
}, emModal)

// Comando do Atendimento à vista, fora do trilho, pelo nome acessível ou texto.
const comando = (p, padrao) => p.evaluate((fonte) => {
  const re = new RegExp(fonte)
  const el = [...document.querySelectorAll('button')].find((b) => {
    const r = b.getBoundingClientRect()
    return r.width > 0 && !b.closest('nav') && !b.closest('dialog') && re.test((b.getAttribute('aria-label') ?? b.textContent).trim())
  })
  if (!el) return null
  el.setAttribute('data-prova-3419', '')
  const r = el.getBoundingClientRect()
  return { x: r.x + r.width / 2, y: r.y + r.height / 2 }
}, padrao.source)

// Review da #3430: a camada de cada comando, pelo nome, à vista e inteira dentro da janela (não basta o próprio botão
// virar aria-expanded). Lembretes e Disposição são menus suspensos: abrem abaixo do botão que os abriu, sem cobri-lo.
const CAMADAS = {
  Lembretes: 'section[aria-label="Lembretes"]',
  'Entregas de hoje': 'aside[aria-label="Entregas de hoje"]',
  'Gestão': 'dialog[open], [role=dialog]:not([aria-label="Disposição das conversas"])',
  'Disposição': '[role=dialog][aria-label="Disposição das conversas"]',
  Loja: 'dialog[open], [role=dialog], [role=alertdialog]',
}
const camadaAberta = (p, seletor) => p.evaluate((sel) => {
  const topo = document.querySelector('[data-prova-3419]')?.getBoundingClientRect().bottom ?? 0
  return [...document.querySelectorAll(sel)].map((el) => {
    const r = el.getBoundingClientRect()
    return { visivel: r.width > 0 && r.height > 0, dentro: r.left >= 0 && r.top >= 0 && r.right <= innerWidth + 0.5 && r.bottom <= innerHeight + 0.5, abaixoDoTopo: r.top >= topo - 0.5,
      caixa: [r.left, r.top, r.right, r.bottom].map(Math.round), topo: Math.round(topo) }
  }).find((c) => c.visivel) ?? null
}, seletor)

try {
  // 1. Desktop: o trilho é o mesmo em toda rota e todo item é link.
  for (const w of [1280, 1440]) {
    let referencia = null
    for (const [nome, hash] of Object.entries(ROTAS)) {
      const p = await abrir(w, 800, hash)
      const itens = await itensDoTrilho(p)
      cobrar(Boolean(itens?.length), `${w} px, ${nome}: trilho à vista`)
      if (itens) {
        const naoLinks = itens.filter((i) => !i.link).map((i) => i.rotulo)
        cobrar(naoLinks.length === 0, `${w} px, ${nome}: todo item do trilho é link (não são: ${naoLinks.join(', ') || 'nenhum'})`)
        const rotulos = itens.map((i) => i.rotulo).join(' | ')
        if (referencia === null) referencia = rotulos
        cobrar(rotulos === referencia, `${w} px, ${nome}: mesmos itens na mesma ordem do Início (${rotulos})`)
      }
      await p.close()
    }
  }

  // 2. Desktop, Atendimento: os comandos estão à vista fora do trilho e abrem o que abriam.
  {
    const COMANDOS = [['Loja', /^Loja (aberta|fechada)$/], ['Lembretes', /^Lembretes/], ['Entregas de hoje', /^Entregas$/], ['Gestão', /^Gestão$/], ['Disposição', /^Disposição$/]]
    for (const [nome, padrao] of COMANDOS) {
      const p = await abrir(1280, 800, ATENDIMENTO)
      const alvo = await comando(p, padrao)
      cobrar(alvo !== null, `1280 px, Atendimento: ${nome} à vista fora do trilho`)
      if (alvo) {
        const antes = await camadaAberta(p, CAMADAS[nome])
        const pressionadoAntes = await p.locator('[data-prova-3419]').getAttribute('aria-pressed')
        await p.locator('[data-prova-3419]').click()
        await p.waitForTimeout(500)
        const depois = await camadaAberta(p, CAMADAS[nome])
        const pressionadoDepois = await p.locator('[data-prova-3419]').getAttribute('aria-pressed').catch(() => pressionadoAntes)
        if (nome === 'Loja') {
          cobrar(pressionadoDepois !== pressionadoAntes || (!antes && depois), `1280 px, Atendimento: Loja alterna ou pede confirmação`)
        } else {
          const suspenso = nome === 'Lembretes' || nome === 'Disposição'
          cobrar(!antes && depois?.dentro && (!suspenso || depois.abaixoDoTopo), `1280 px, Atendimento: ${nome} abre a camada dele, inteira na janela${suspenso ? ' e abaixo do botão' : ''} (${JSON.stringify(depois)})`)
        }
      }
      await p.close()
    }
  }

  // 3. O lugar se chama Atendimento: h1 e título da aba.
  {
    const p = await abrir(1280, 800, ATENDIMENTO)
    const h1 = await p.evaluate(() => document.querySelector('h1')?.textContent.trim())
    cobrar(h1 === 'Atendimento', `Atendimento: h1 é "Atendimento" (${h1})`)
    const titulo = await p.title()
    cobrar(/(^|\) )Atendimento · /.test(titulo), `Atendimento: título da aba começa por "Atendimento" (${titulo})`)
    await p.close()
  }

  // 4. Assistente aberto a 1280x800 não cobre a barra do Atendimento.
  {
    const p = await abrir(1280, 800, ATENDIMENTO)
    await p.getByRole('button', { name: 'Abrir assistente' }).click()
    await p.waitForTimeout(600)
    for (const [nome, padrao] of [['Loja', /^Loja (aberta|fechada)$/], ['Gestão', /^Gestão$/], ['Disposição', /^Disposição$/], ['Lembretes', /^Lembretes/]]) {
      const alvo = await comando(p, padrao)
      const responde = alvo && await p.evaluate(({ x, y }) => {
        const no = document.elementFromPoint(x, y)
        return Boolean(no && no.closest('[data-prova-3419]'))
      }, alvo)
      cobrar(Boolean(responde), `1280x800, Assistente aberto: ${nome} da barra não fica coberto`)
      await p.evaluate(() => document.querySelectorAll('[data-prova-3419]').forEach((n) => n.removeAttribute('data-prova-3419')))
    }
    await p.close()
  }

  // 5. Tablet: no Menu todo item é link; Cozinha e Respostas automáticas do topo navegam.
  {
    const p = await abrir(1024, 768, ATENDIMENTO)
    const altura = await p.evaluate(() => {
      const c = document.querySelector('section[aria-label="Conversa"]')
      return c ? c.getBoundingClientRect().height / innerHeight : 0
    })
    cobrar(altura >= 0.55, `1024x768, Atendimento: a conversa tem pelo menos 55% da altura (${Math.round(altura * 100)}%)`)
    const doTopo = await p.evaluate(() => {
      const topo = document.querySelector('header')
      const achar = (re) => [...topo.querySelectorAll('a, button')].find((el) => re.test((el.getAttribute('aria-label') ?? el.textContent).trim()))
      const descrever = (el) => (el ? { tag: el.tagName.toLowerCase(), href: el.getAttribute('href') } : null)
      return { cozinha: descrever(achar(/^Cozinha$/)), respostas: descrever(achar(/^Respostas automáticas/)) }
    })
    for (const [nome, el] of Object.entries(doTopo)) {
      cobrar(el?.tag === 'a' && el.href?.startsWith('#/m/'), `1024 px, topo do Atendimento: ${nome} à vista e navega (${JSON.stringify(el)})`)
    }
    // Review da #3430: no tablet o painel de Lembretes também desce abaixo do sino, sem cobrir o topo.
    const sino = await comando(p, /^Lembretes/)
    cobrar(sino !== null, '1024 px, topo do Atendimento: Lembretes à vista')
    if (sino) {
      await p.locator('[data-prova-3419]').click()
      await p.waitForTimeout(500)
      const painel = await camadaAberta(p, CAMADAS.Lembretes)
      cobrar(painel?.dentro && painel?.abaixoDoTopo, `1024 px, Atendimento: Lembretes abre abaixo do sino, inteiro na janela (${JSON.stringify(painel)})`)
      await p.keyboard.press('Escape')
      await p.locator('[data-prova-3419]').evaluate((el) => el.removeAttribute('data-prova-3419'))
      await p.waitForTimeout(300)
    }
    await p.getByRole('button', { name: 'Menu' }).click()
    await p.waitForTimeout(400)
    const doModal = await itensDoTrilho(p, true)
    const naoLinks = (doModal ?? []).filter((i) => !i.link).map((i) => i.rotulo)
    cobrar(Boolean(doModal?.length) && naoLinks.length === 0, `1024 px, Menu do Atendimento: todo item é link (não são: ${naoLinks.join(', ') || 'nenhum'})`)
    await p.close()
  }
} finally {
  await navegador.close()
  await servidor.close()
}
if (falhas.length) { console.log(`\n${falhas.length} falha(s)`); process.exit(1) }
console.log('\nprova-3419 verde')
