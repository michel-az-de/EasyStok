/* eslint-disable no-console */
// Prova da #4026 (T7): em 390, 1280 e 1920, o menu da mensagem, o modal Programar mensagem e o modal Passar conversa
// não deixam texto sobre texto nem texto para fora da própria camada. Componentes reais com CSS real, em Chromium,
// sem servidor (vite build em memória, como a prova-2185-menu-de-acoes).
//   PLAYWRIGHT_MODULE=<pasta do playwright> node ferramentas/prova-4026-sobreposicao-navegador.mjs
import assert from 'node:assert/strict'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
import { resolve } from 'node:path'
import { build } from 'vite'
import react from '@vitejs/plugin-react'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const raiz = fileURLToPath(new URL('..', import.meta.url)).replaceAll('\\', '/').replace(/\/$/, '')
const pasta = resolve(raiz, '.build/prova-4026-sobreposicao')
mkdirSync(pasta, { recursive: true })

writeFileSync(resolve(pasta, 'entrada.jsx'), `
import React, { useState } from 'react'
import { createRoot } from 'react-dom/client'
import { ContextoAcoes, ContextoCatalogo, ContextoEstado } from '/src/aplicacao/contextos.js'
import { ContextoAcessoModulos } from '/src/aplicacao/acessoModulos.jsx'
import { PainelAtendimento } from '/src/features/atendimento/PainelAtendimento.jsx'
import { CANAIS } from '/src/infra/catalogo.js'
import { PAUSA_POR_ASSUMIR, PAUSA_POR_OUTRO } from '/src/dominio/atencao.js'
import moldura from '/src/app/moldura.module.css'
import '/src/estilos/base.css'

const agora = Date.now()
const noop = () => {}
const chamadas = []
window.chamadas = chamadas
const msg = [{ id: 'm0', dir: 'in', texto: 'Oi, tem lasanha hoje?', em: new Date(agora - 600000).toISOString(), noCanal: true }, { id: 'm1', dir: 'out', texto: 'Tem sim, sai hoje as 12h.', em: new Date(agora - 300000).toISOString(), noCanal: true, pelaPonte: true }]
const FILA = { motivo: 'Restrição alimentar: alergia a camarão', em: null, assumida: false }
const CENAS = {
  livre: { conversa: { canal: 'WhatsApp' }, pausado: false },
  meu: { conversa: { canal: 'WhatsApp', clienteId: 'cl1' }, pausado: PAUSA_POR_ASSUMIR },
  outro: { conversa: { canal: 'WhatsApp', responsavel: 'Ana Lima' }, pausado: PAUSA_POR_OUTRO },
  fila: { conversa: { canal: 'WhatsApp', passagem: FILA }, pausado: true },
  site: { conversa: { canal: 'Chat do site', passagem: { ...FILA, origem: 'chat-site', motivo: 'Visitante do site aguardando atendimento da equipe.' } }, pausado: true },
  concluida: { conversa: { canal: 'WhatsApp', estado: 'Encerrado' }, pausado: false },
  bloqueada: { conversa: { canal: 'WhatsApp', clienteId: 'cl1', bloqueio: { motivo: 'Teste', em: new Date(agora).toISOString() } }, pausado: true },
}
const montar = (cena) => ({
  id: cena, nome: 'Renan Okamoto', estado: 'Aberto', conta: 'cliente', cliente: { tags: [], notas: [], pedidos: 0 },
  pedido: null, passagem: null, mensagens: msg, ultimaEm: new Date(agora - 60000).toISOString(), ...CENAS[cena].conversa,
})

function Cena() {
  const [cena, setCena] = useState(new URLSearchParams(location.search).get('cena') ?? 'livre')
  window.trocar = setCena
  const conversa = montar(cena)
  const acoes = {
    descarregarRascunho: noop, enviarMidia: noop, definirRascunho: noop, selecionar: noop, reabrir: noop,
    listarAtendentes: async () => [], reagir: noop, apagar: noop, enviar: noop, transferirConversa: async () => ({ ok: true }),
    abrirEncerramento: (id) => chamadas.push('concluir:' + id),
    assumirAtendimento: async (id) => { chamadas.push('assumir:' + id); await new Promise((r) => setTimeout(r, window.atrasoAssumir ?? 60)); return true },
  }
  const estado = {
    selecionada: conversa, visiveis: [conversa], agora, assumidas: { [conversa.id]: CENAS[cena].pausado },
    rascunho: '', escritaDeFora: 0, fonteApi: true,
  }
  const catalogo = { janelas: [], canais: CANAIS, respostasProntas: [], cardapio: [], linhas: [], adicionais: [] }
  return (
    <ContextoAcessoModulos value={{ permite: () => true, acoes: { editarRespostas: true, editarAtendimento: true }, aoSair: null }}><ContextoEstado value={estado}><ContextoAcoes value={acoes}><ContextoCatalogo value={catalogo}>
      <div style={{ display: 'flex', height: '100dvh' }}>
        <section className={moldura.coluna + ' ' + moldura.centro}>
          <PainelAtendimento aoAbrirNota={noop} aoAbrirGaleria={noop} aoAbrirBiblioteca={noop} />
        </section>
      </div>
    </ContextoCatalogo></ContextoAcoes></ContextoEstado></ContextoAcessoModulos>
  )
}
createRoot(document.getElementById('root')).render(<Cena />)
`)

process.env.VITE_FONTE_DADOS = 'api'
const compilado = await build({
  root: raiz, configFile: false, logLevel: 'silent',
  define: { 'process.env.NODE_ENV': '"production"' },
  plugins: [react()],
  build: { write: false, minify: false, cssCodeSplit: false, lib: { entry: '.build/prova-4026-sobreposicao/entrada.jsx', formats: ['iife'], name: 'Prova' } },
})
const saidas = (Array.isArray(compilado) ? compilado[0] : compilado).output
const codigo = saidas.find((a) => a.type === 'chunk').code
const estilo = String(saidas.find((a) => a.type === 'asset' && a.fileName.endsWith('.css'))?.source ?? '')
const pagina = `<!doctype html><html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><style>${estilo}</style><div id="root"></div><script>${codigo.replaceAll('</script', '<\\/script')}</script></html>`

const ORIGEM = 'http://prova.local'
const navegador = await chromium.launch({ headless: true })
const erros = []
let passou = 0
const confere = async (descricao, fn) => {
  try { await fn(); passou += 1; console.log('ok    ' + descricao) } catch (erro) {
    erros.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' ')}`)
  }
}

async function abrir(cena = 'livre', { width = 1280, height = 720, toque = false } = {}) {
  const ctx = await navegador.newContext({ viewport: { width, height }, reducedMotion: 'reduce', serviceWorkers: 'block', hasTouch: toque, isMobile: toque })
  await ctx.addInitScript(() => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa' }, usuario: { id: 'u1' } }))
  })
  await ctx.route(ORIGEM + '/**', (rota) => {
    const url = new URL(rota.request().url())
    if (!url.pathname.startsWith('/api/')) return rota.fulfill({ contentType: 'text/html', body: pagina })
    return rota.fulfill({ json: { success: true, data: [] } })
  })
  const p = await ctx.newPage()
  p.setDefaultTimeout(5000)
  p.on('pageerror', (e) => erros.push('pageerror: ' + e.message))
  await p.goto(`${ORIGEM}/?cena=${cena}`)
  // No celular o estado fica só para o leitor de tela: a região monta sem tamanho quando não há Assumir.
  await p.getByRole('region', { name: 'Quem responde esta conversa' }).waitFor({ state: 'attached' })
  return { ctx, p }
}

// Texto de uma camada: retângulos de cada nó de texto visível. Dois nós de elementos que não se contêm e que se
// cruzam em mais de 2 px nos dois eixos são texto sobre texto; texto que passa da caixa da camada vaza.
function medir(camada) {
  const c = camada.getBoundingClientRect()
  const nos = []
  const andar = document.createTreeWalker(camada, NodeFilter.SHOW_TEXT)
  for (let n = andar.nextNode(); n; n = andar.nextNode()) {
    const dono = n.parentElement
    if (!n.textContent.trim() || !dono.checkVisibility({ visibilityProperty: true, opacityProperty: true })) continue
    if (getComputedStyle(dono).clip !== 'auto') continue
    const f = document.createRange(); f.selectNodeContents(n)
    for (const r of f.getClientRects()) if (r.width > 1 && r.height > 1) nos.push({ dono, r, t: n.textContent.trim().slice(0, 24) })
  }
  const sobre = [], vaza = []
  for (let i = 0; i < nos.length; i++) {
    const a = nos[i]
    if (a.r.left < c.left - 1 || a.r.right > c.right + 1 || a.r.top < c.top - 1 || a.r.bottom > c.bottom + 1) vaza.push(a.t)
    for (let j = i + 1; j < nos.length; j++) {
      const b = nos[j]
      if (a.dono === b.dono) continue
      const w = Math.min(a.r.right, b.r.right) - Math.max(a.r.left, b.r.left)
      const h = Math.min(a.r.bottom, b.r.bottom) - Math.max(a.r.top, b.r.top)
      if (w > 2 && h > 2) sobre.push(`"${a.t}" x "${b.t}" (${Math.round(w)}x${Math.round(h)})`)
    }
  }
  return { textos: nos.length, sobre, vaza }
}

const TELAS = [[390, 844, true], [1280, 720, false], [1920, 1080, false]]
const ESTADOS = [
  ['menu da mensagem', async (p) => {
    const bolha = p.getByText('Oi, tem lasanha hoje?', { exact: true }).locator('xpath=ancestor::div[contains(@class, "balao")][1]')
    await bolha.hover()
    await bolha.getByRole('button', { name: 'Mais opções da mensagem' }).click()
    const camada = p.getByRole('menu', { name: 'Mais opções da mensagem' })
    await camada.waitFor()
    return camada
  }],
  ['Programar mensagem', async (p) => {
    await p.getByRole('button', { name: 'Anexar ou programar', exact: true }).click()
    await p.getByRole('menuitem', { name: 'Programar' }).click()
    const camada = p.getByRole('dialog', { name: 'Programar mensagem' })
    await camada.waitFor()
    return camada
  }],
  ['Passar conversa', async (p) => {
    await p.getByRole('button', { name: 'Mais opções da conversa', exact: true }).click()
    await p.getByRole('menuitem', { name: 'Passar conversa' }).click()
    const camada = p.getByRole('dialog', { name: /Passar a conversa de/ })
    await camada.waitFor()
    return camada
  }],
]
await confere('controle: a medida pega texto sobre texto e texto que vaza da camada', async () => {
  const { ctx, p } = await abrir('meu')
  try {
    await p.evaluate(() => {
      document.body.insertAdjacentHTML('beforeend', '<div id="controle" style="position:fixed;left:10px;top:10px;width:100px;height:40px"><span style="position:absolute;left:0;top:0">Primeiro texto</span><span style="position:absolute;left:5px;top:2px">Segundo texto</span><span style="position:absolute;left:90px;top:0;white-space:nowrap">Passa do limite</span><span style="position:absolute;left:0;top:38px;white-space:nowrap">Passa embaixo</span></div>')
    })
    const m = await p.locator('#controle').evaluate(medir)
    assert.ok(m.sobre.length > 0, 'não viu a sobreposição')
    assert.ok(m.vaza.includes('Passa do limite'), 'não viu o vazamento lateral')
    assert.ok(m.vaza.includes('Passa embaixo'), 'não viu o vazamento vertical')
  } finally { await ctx.close() }
})
for (const [largura, altura, toque] of TELAS) for (const [nome, abrirEstado] of ESTADOS) {
  await confere(`${largura}px: ${nome} sem texto sobreposto nem vazando`, async () => {
    const { ctx, p } = await abrir('meu', { width: largura, height: altura, toque })
    try {
      const camada = await abrirEstado(p)
      await p.waitForTimeout(80)
      const m = await camada.evaluate(medir)
      assert.ok(m.textos > 0, 'a camada não tem texto medido')
      assert.deepEqual(m.sobre, [], 'texto sobre texto')
      assert.deepEqual(m.vaza, [], 'texto fora da camada')
    } finally { await ctx.close() }
  })
}

await navegador.close()
console.log(`\n${passou} ok, ${erros.length} falha(s)`)
process.exit(erros.length ? 1 : 0)
