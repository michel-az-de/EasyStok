/* eslint-disable no-console */
// #3386 (crítica r8): provas renderizadas do Atendimento em 1024, 1280 e 1440 px, claro e escuro.
// A: a terceira linha do cartão sai inteira, sem repetir, com o estado que pede ação (Diz que pagou, Pix vencido) antes do valor.
// D: o alerta de restrição nunca termina em reticências: ou cabe inteiro ou mostra só "Sem lactose".
// Uso: node ferramentas/prova-3386-r8.mjs [A|D ...]  (sem argumento roda A)
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
process.env.VITE_FONTE_DADOS = 'demonstracao'
const { createServer } = await import('vite')
// #3398: sem argumento roda só A; D roda em prova-3386-r8-parte3.mjs. Inteira, a prova
// levava 142 s no runner do CI com 4 em paralelo (master 3bffd79de) e estourou o teto de 180 s do rodar-provas.
const pedidos = process.argv.slice(2).map((s) => s.toUpperCase())
const itens = new Set(pedidos.length ? pedidos : ['A'])
const roda = (i) => itens.has(i)
const raiz = fileURLToPath(new URL('..', import.meta.url))
const servidor = await createServer({ root: raiz, logLevel: 'error', server: { host: '127.0.0.1', port: 5823, strictPort: false } })
await servidor.listen()
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const navegador = await chromium.launch({ headless: true })
const falhas = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok   ' : 'FALHA', msg); if (!ok) falhas.push(msg) }
const LARGURAS = [1024, 1280, 1440]
const TEMAS = ['light', 'dark']
const ALTURA = { 1024: 768, 1280: 800, 1440: 900 }

async function abrir(w, tema) {
  const p = await navegador.newPage({ viewport: { width: w, height: ALTURA[w] } })
  await p.emulateMedia({ colorScheme: tema })
  await p.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 90000 })
  await p.locator('button[data-conversa-id]').first().waitFor({ timeout: 30000 })
  await p.waitForTimeout(700)
  return p
}
async function abrirConversa(p, nome) {
  await p.locator('button[data-conversa-id]', { hasText: nome }).first().click()
  await p.waitForTimeout(700)
}

// #4068: os chips viraram uma terceira linha de texto, com as partes separadas por " · ".
const medirLinhas = (p) => p.evaluate(() => [...document.querySelectorAll('button[data-conversa-id]')].map((b) => {
  const linha = b.querySelector('[class*=contextoLinha]')
  const nome = b.querySelector('strong')?.textContent.trim()
  if (!linha) return { nome, texto: '', partes: [], cortado: false, fileiras: 0 }
  const lr = linha.getBoundingClientRect()
  const br = b.getBoundingClientRect()
  const cortado = lr.width === 0 || lr.right > br.right + 1 || lr.bottom > br.bottom + 1
    || linha.scrollWidth > linha.clientWidth + 1 || linha.scrollHeight > linha.clientHeight + 1
  const texto = linha.textContent.trim()
  return { nome, texto, partes: texto.split(' · '), cortado, fileiras: Math.round(lr.height / parseFloat(getComputedStyle(linha).lineHeight)) }
}))

try {
  if (roda('A')) {
    for (const tema of TEMAS) for (const w of LARGURAS) {
      const p = await abrir(w, tema)
      await abrirFilaInteira(p)
      await p.waitForTimeout(300)
      const linhas = await medirLinhas(p)
      const cortados = linhas.filter((l) => l.cortado).map((l) => `${l.nome}: ${l.texto}`)
      cobrar(linhas.length > 5 && cortados.length === 0, `${w} px ${tema}: nenhum aviso da fila cortado${cortados.length ? ` (${cortados.join('; ')})` : ''}`)
      const mais2 = linhas.filter((l) => l.fileiras > 2).map((l) => l.nome)
      cobrar(mais2.length === 0, `${w} px ${tema}: no máximo duas fileiras visíveis${mais2.length ? ` (${mais2.join(', ')})` : ''}`)
      for (const [nome, aviso] of [['Sandra', /(Pix|Link) vencido/], ['Eduarda', /Diz que pagou/], ['Aline', /Diz que pagou/]]) {
        const l = linhas.find((x) => x.nome?.startsWith(nome))
        cobrar(Boolean(l && aviso.test(l.texto) && !l.cortado), `${w} px ${tema}: ${nome} mostra ${aviso} inteiro (${JSON.stringify(l ?? null)})`)
      }
      const s = linhas.find((x) => x.nome?.startsWith('Sandra'))
      const iEstado = s?.partes.findIndex((c) => /(Pix|Link) vencido/.test(c)) ?? -1
      const iDinheiro = s?.partes.findIndex((c) => /R\$/.test(c)) ?? -1
      cobrar(iEstado >= 0 && (iDinheiro < 0 || iEstado < iDinheiro), `${w} px ${tema}: Sandra, estado antes do dinheiro (${iEstado} antes de ${iDinheiro})`)
      const dup = linhas.filter((l) => new Set(l.partes).size !== l.partes.length).map((l) => l.nome)
      cobrar(dup.length === 0, `${w} px ${tema}: nenhum aviso repetido na linha${dup.length ? ` (${dup.join(', ')})` : ''}`)
      await p.close()
    }
  }
  if (roda('D')) {
    for (const tema of TEMAS) for (const w of LARGURAS) {
      const p = await abrir(w, tema)
      await abrirConversa(p, 'Marcelo')
      // #4070: a restrição é o aviso em cima da conversa, que quebra linha em vez de virar reticências.
      const sem = await p.evaluate(() => [...document.querySelectorAll('[data-aviso-conversa]')]
        .filter((e) => e.getBoundingClientRect().width > 0)
        .map((e) => ({ texto: e.textContent.trim(), icone: Boolean(e.querySelector('svg')),
          cortado: e.scrollWidth > e.clientWidth + 1 || e.scrollHeight > e.clientHeight + 1 })))
      cobrar(sem.length === 1 && !sem[0].cortado && sem[0].icone && /Sem lactose/.test(sem[0].texto), `${w} px ${tema}: alerta sem corte (${JSON.stringify(sem)})`)
      await p.close()
    }
  }
} finally {
  await navegador.close()
  await servidor.close()
}
if (falhas.length) { console.log(`prova-3386-r8: ${falhas.length} falha(s)`); process.exit(1) }
console.log('prova-3386-r8: ok')
