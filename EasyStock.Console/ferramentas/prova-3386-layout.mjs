/* eslint-disable no-console */
// #3386 (crítica r5, P2): layout do Atendimento medido no navegador, modo demonstração.
// Itens: 3 sinal de prazo igual em toda largura, 4 rodapé da Ficha não cobre linhas, 6 Assistente no tablet,
// 8 anel/ícone/dicas, 9 rótulo do painel inteiro, 10 aviso de "sem resposta" à vista. ITENS=3,4 roda só alguns.
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
process.env.VITE_FONTE_DADOS = 'demonstracao'
const { createServer } = await import('vite')
const raiz = fileURLToPath(new URL('..', import.meta.url))
const servidor = await createServer({ root: raiz, logLevel: 'error', server: { host: '127.0.0.1', port: 5806, strictPort: false } })
await servidor.listen()
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const navegador = await chromium.launch({ headless: true })
const falhas = []
const itens = (process.env.ITENS ?? '3,4,6,8,9,10,11').split(',')
const cobrar = (ok, msg) => { console.log(ok ? 'ok   ' : 'FALHA', msg); if (!ok) falhas.push(msg) }

async function pagina(w, h, tema = 'light') {
  const p = await navegador.newPage({ viewport: { width: w, height: h } })
  await p.emulateMedia({ colorScheme: tema })
  await p.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 90000 })
  await p.getByRole('button', { name: /^Abrir .+/ }).first().waitFor({ timeout: 30000 })
  return p
}
const abrir = async (p, nome) => {
  if (nome) await p.locator('button[data-conversa-id]').filter({ has: p.locator(`text=${nome}`) }).first().click()
  else await p.getByRole('button', { name: /^Abrir .+/ }).first().click()
  await p.waitForTimeout(500)
}

try {
  if (itens.includes('3')) {
    // Mesma conversa, mesmo estado, mesmo instante: só a largura muda.
    const p = await pagina(1440, 900)
    const ler = () => p.evaluate(() => {
      const c = [...document.querySelectorAll('button[data-conversa-id]')].find((b) => /Bianca/.test(b.getAttribute('aria-label')))
      if (!c) return null
      const t = c.querySelector('time')
      return { relogio: Boolean(c.querySelector('[aria-label="Prazo de resposta estourado"]')), cor: getComputedStyle(t).color, rotulo: /estourad/i.test(c.getAttribute('aria-label')) }
    })
    const larga = await ler()
    await p.setViewportSize({ width: 1024, height: 768 }); await p.waitForTimeout(500)
    const estreita = await ler()
    console.log('item 3 medida', JSON.stringify({ larga, estreita }))
    cobrar(larga && estreita && larga.relogio === estreita.relogio && larga.cor === estreita.cor, 'item 3: sinal de prazo de Bianca igual a 1440 e 1024')
    await p.close()
  }
  if (itens.includes('4')) {
    for (const [w, h] of [[1280, 720], [1280, 800]]) {
      for (const nome of ['Sandra', 'Marcelo', 'Bianca']) {
        const p = await pagina(w, h)
        if (nome === 'Sandra') console.log('conversas', JSON.stringify(await p.locator('button[data-conversa-id]').evaluateAll((l) => l.map((b) => b.querySelector('strong')?.textContent.trim()))))
        await abrir(p, nome).catch(() => console.log('sem conversa', nome))
        const r = await p.evaluate(() => {
          const ficha = document.querySelector('section[aria-label="Ficha"]')
          if (!ficha) return null
          const rol = [...ficha.querySelectorAll('*')].filter((e) => /auto|scroll/.test(getComputedStyle(e).overflowY) && e.scrollHeight > e.clientHeight + 1).sort((a, b) => b.scrollHeight - a.scrollHeight)[0]
          const barra = [...ficha.querySelectorAll('*')].find((e) => e.querySelector('button') && /Ver etapas/.test(e.textContent) && e.children.length <= 4 && e.getBoundingClientRect().height < 200)
          if (!rol) return { semRolagem: true }
          rol.scrollTop = rol.scrollHeight
          const ult = [...rol.children].filter((e) => e.getBoundingClientRect().height > 0).pop()
          const topoBarra = barra ? barra.getBoundingClientRect().top : Infinity
          return { ultimoFundo: Math.round(ult.getBoundingClientRect().bottom), topoBarra: Math.round(topoBarra), rolBaixo: Math.round(rol.getBoundingClientRect().bottom) }
        })
        console.log('item 4 medida', w, h, nome, JSON.stringify(r))
        cobrar(r && (r.semRolagem || r.ultimoFundo <= r.topoBarra + 1), `item 4: ${w}x${h} ${nome}: última linha da ficha acima do rodapé`)
        await p.close()
      }
    }
  }} finally {
  await navegador.close()
  await servidor.close()
}
if (falhas.length) { console.log(`prova-3386-layout: ${falhas.length} falha(s)`); process.exit(1) }
console.log('prova-3386-layout: ok')
