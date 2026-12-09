/* eslint-disable no-console */
// #3487 (densidade, moldura): o documento não ganha segunda rolagem quando há texto de leitor de tela no fim de uma tela
// longa, e o trilho lateral cabe sem rolar em notebook a 1366 x 700, usando mouse. A faixa de aviso não entra na medida.
// A demonstração tem menos lugares que a produção: o trilho é completado até o teto antes de medir.
// Uso: node ferramentas/prova-3487-moldura.mjs
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
process.env.VITE_FONTE_DADOS = 'demonstracao'
const { createServer } = await import('vite')
const raiz = fileURLToPath(new URL('..', import.meta.url))
const servidor = await createServer({ root: raiz, logLevel: 'error', ssr: { external: ['react', 'react-dom'] }, server: { host: '127.0.0.1', port: 5887, strictPort: false } })
await servidor.listen()
const { TETO_ITENS_DO_TRILHO } = await servidor.ssrLoadModule('/src/dominio/trilhoDoConsole.js')
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const navegador = await chromium.launch({ headless: true })
const falhas = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }

// O painel de Entregas com dados reais só monta no modo API: aqui vale a regra no CSS.
const entregas = readFileSync(new URL('../src/features/entregas/entregasApi.module.css', import.meta.url), 'utf8')
cobrar(/^\.conteudo \{[^}]*position: relative;/m.test(entregas), 'Entregas (modo API): a área que rola ancora o que é absoluto')

try {
  const altura = 700
  const rota = '#/m/financeiro'
  const p = await navegador.newPage({ viewport: { width: 1366, height: altura } })
  await p.goto(`${origem}/${rota}`, { timeout: 90000 })
  await p.locator('#conteudo-principal').waitFor({ timeout: 30000 })
  await p.waitForTimeout(900)
  const trilho = await p.evaluate((teto) => {
    const nav = [...document.querySelectorAll('nav')].find((n) => !n.closest('dialog') && n.getBoundingClientRect().width > 0 && n.firstElementChild?.querySelector(':scope > a[href="#/"]'))
    if (!nav) return null
    const lista = nav.firstElementChild
    for (const rotulo of ['Cardápio', 'Produção', 'Cadastros', 'Clientes', 'Pedidos', 'Respostas automáticas', 'Entregas']) {
      if (lista.children.length >= teto) break
      const copia = lista.children[1].cloneNode(true); copia.querySelector('span').textContent = rotulo; lista.append(copia)
    }
    const alvos = [...nav.querySelectorAll('a, button')].map((e) => e.getBoundingClientRect())
    return { sobra: lista.scrollHeight - lista.clientHeight, n: lista.children.length, menor: Math.min(...alvos.map((r) => r.height)) }
  }, TETO_ITENS_DO_TRILHO)
  cobrar(Boolean(trilho) && trilho.n === TETO_ITENS_DO_TRILHO && trilho.sobra <= 1, `${rota} a 1366x${altura}: trilho com ${TETO_ITENS_DO_TRILHO} lugares sem rolar (${JSON.stringify(trilho)})`)
  cobrar(Boolean(trilho) && trilho.menor >= 36, `${rota} a 1366x${altura}: todo alvo do trilho com 36 px ou mais (#3678: --toque 36 no desktop)`)
  const sobra = await p.evaluate(() => {
    const main = document.querySelector('main')
    const alto = document.createElement('div'); alto.style.height = '3000px'
    const leitor = document.createElement('span'); leitor.className = 'sr'; leitor.textContent = 'fim da tela'
    main.append(alto, leitor)
    return document.scrollingElement.scrollHeight - document.scrollingElement.clientHeight
  })
  cobrar(sobra <= 1, `${rota} a 1366x${altura}: o documento não rola com texto de leitor de tela no fim da tela (sobra ${sobra} px)`)
  await p.close()
} finally {
  await navegador.close()
  await servidor.close()
}
if (falhas.length) { console.log(`\n${falhas.length} falha(s)`); process.exit(1) }
console.log('\nprova-3487 verde')
