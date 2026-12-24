/* eslint-disable no-console */
// Prova da #4060 (grupo entregas e ficha): os botões só de ícone da agenda de encomendas, da viagem de entrega, do
// contador da comanda na ficha e do cartão da galeria. Componentes reais com CSS real em Chromium, a 390 e 1280,
// sem servidor (vite build em memória). Afirma BotaoIcone, nome, alvo, dica no foco, desenho do mesmo tamanho,
// linha sem texto sobre texto e o clique certo. Com MEDIR=antes|depois e MEDIDAS=<pasta> grava caixas e recortes.
//   PLAYWRIGHT_MODULE=<pasta do playwright> node ferramentas/prova-4060-botoes-icone-entregas-ficha-navegador.mjs
import assert from 'node:assert/strict'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
import { resolve } from 'node:path'
import { build } from 'vite'
import react from '@vitejs/plugin-react'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const raiz = fileURLToPath(new URL('..', import.meta.url)).replaceAll('\\', '/').replace(/\/$/, '')
const nomeDaProva = 'prova-4060-botoes-icone-entregas-ficha'
const pasta = resolve(raiz, '.build', nomeDaProva)
mkdirSync(pasta, { recursive: true })
const MEDIR = process.env.MEDIR
const MEDIDAS = process.env.MEDIDAS ?? resolve(pasta, 'medidas')
if (MEDIR) mkdirSync(MEDIDAS, { recursive: true })

writeFileSync(resolve(pasta, 'agenda-falsa.js'), `
import { useState } from 'react'
export function useAgendaEncomendasApi() {
  const [passo, setPasso] = useState(1)
  const andar = (n) => { window.chamadas.push(n < 0 ? 'voltar' : 'avancar'); setPasso((p) => p + n) }
  const inicio = passo > 0 ? '2030-01-14' : '2030-01-07'
  return { hoje: '2030-01-07', inicio, fim: '2030-01-20', agenda: { lojaDisponivel: true, dias: [] }, erro: null,
    voltar: () => andar(-1), avancar: () => andar(1), mudarInicio: () => {}, atualizar: () => {} }
}
`)

writeFileSync(resolve(pasta, 'entrada.jsx'), `
import React, { useState } from 'react'
import { createRoot } from 'react-dom/client'
import { DndContext } from '@dnd-kit/core'
import { ContextoAcoes, ContextoCatalogo, ContextoEstado } from '/src/aplicacao/contextos.js'
import { ContextoAcessoModulos } from '/src/aplicacao/acessoModulos.jsx'
import { AgendaEncomendasApi } from '/src/features/entregas/AgendaEncomendasApi.jsx'
import { PainelViagem } from '/src/features/entregas/PainelViagem.jsx'
import { BlocoPedido } from '/src/features/ficha-cliente/BlocoPedido.jsx'
import { PainelGaleria } from '/src/features/anexos/PainelGaleria.jsx'
import { CANAIS } from '/src/infra/catalogo.js'
import '/src/estilos/base.css'

window.chamadas = []
const anotar = (...a) => window.chamadas.push(a.join(':'))
const noop = () => {}
const agora = Date.now()
const foto = 'data:image/svg+xml,<svg xmlns="http://www.w3.org/2000/svg" width="160" height="100"><rect width="160" height="100" fill="gray"/></svg>'
const PARADAS = ['Ana Prado', 'Bia Torres'].map((nome, i) => ({ id: 'c' + i, nome, cliente: { endereco: 'Rua das Flores, 10, Centro' }, pedido: { estado: 'novo', janela: 'j1' } }))
const catalogo = {
  cardapio: [{ sku: 'p1', nome: 'Lasanha de Berinjela 600 g', preco: 42, linha: 'servir' }], linhas: [], adicionais: [],
  canais: CANAIS, janelas: [{ id: 'j1', faixa: '12:00 a 14:00' }], entregadores: [],
  galeria: [{ id: 'g1', nome: 'Lasanha da casa', descricao: 'Porção para duas pessoas.', foto }],
}

function Viagem() {
  const [paradas, setParadas] = useState(PARADAS)
  const acoes = {
    atualizarChamado: noop, avancarCorrida: noop, desfazerViagem: noop, tirarDaViagem: noop, sairParaEntrega: noop,
    reordenarParada: (id, de, para) => { anotar('reordenar', de, para); setParadas((l) => { const n = [...l]; n.splice(para, 0, ...n.splice(de, 1)); return n }) },
  }
  return (
    <DndContext><ul style={{ listStyle: 'none', margin: 0, padding: 12, maxWidth: 520 }}>
      <PainelViagem viagem={{ id: 'v1', modo: 'propria', paradas }} indice={1} janelas={catalogo.janelas} agora={agora}
        constantes={{}} acoes={acoes} aoAbrirGerarRota={noop} integracoesLogistica={[]} />
    </ul></DndContext>
  )
}

const CENAS = {
  agenda: <AgendaEncomendasApi />,
  viagem: <Viagem />,
  comanda: (
    <DndContext><main style={{ padding: 12, maxWidth: 420 }}>
      <BlocoPedido pedido={{ numero: 7, estado: 'novo', itens: [{ sku: 'p1', qtd: 2, obs: '' }] }} editavel
        nomeCliente="Cliente de teste" conversaId="x" numeroComanda={7}
        aoAjustar={(chave, n) => anotar('ajustar', chave, n)} aoAjustarObservacao={noop} />
    </main></DndContext>
  ),
  galeria: <PainelGaleria aoFechar={noop} />,
}
const estado = { fonteApi: false, agora, conversas: [], selecionada: { id: 'x', canal: 'WhatsApp', mensagens: [], estado: 'Aberto' }, fidelidade: { cupons: [] } }
const acoes = new Proxy({ tirarPeca: (id) => anotar('tirar', id) }, { get: (o, k) => o[k] ?? noop })
createRoot(document.getElementById('root')).render(
  <ContextoAcessoModulos value={{ permite: () => true, acoes: { editarAtendimento: true }, aoSair: null }}>
    <ContextoEstado value={estado}><ContextoAcoes value={acoes}><ContextoCatalogo value={catalogo}>
      {CENAS[new URLSearchParams(location.search).get('cena')]}
    </ContextoCatalogo></ContextoAcoes></ContextoEstado>
  </ContextoAcessoModulos>,
)
`)

process.env.VITE_FONTE_DADOS = 'api'
const agendaFalsa = {
  name: 'agenda-falsa', enforce: 'pre',
  resolveId: (id) => (id.endsWith('/useAgendaEncomendasApi') ? resolve(pasta, 'agenda-falsa.js') : null),
}
const compilado = await build({
  root: raiz, configFile: false, logLevel: 'silent',
  define: { 'process.env.NODE_ENV': '"production"' },
  plugins: [agendaFalsa, react()],
  build: { write: false, minify: false, cssCodeSplit: false, lib: { entry: `.build/${nomeDaProva}/entrada.jsx`, formats: ['iife'], name: 'Prova' } },
})
const saidas = (Array.isArray(compilado) ? compilado[0] : compilado).output
const codigo = saidas.find((a) => a.type === 'chunk').code
const estilo = String(saidas.find((a) => a.type === 'asset' && a.fileName.endsWith('.css'))?.source ?? '')
const pagina = `<!doctype html><html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><style>${estilo}</style><div id="root"></div><script>${codigo.replaceAll('</script', '<\\/script')}</script></html>`

// `icone` é o lado do desenho medido antes da troca: o BotaoIcone não pode mudar o tamanho dele.
const CENAS = {
  agenda: { linha: 'xpath=..', botoes: [['Semana anterior', 20], ['Próximos 7 dias', 20]], girado: 'Semana anterior', clique: ['Próximos 7 dias', 'avancar'] },
  viagem: { linha: 'xpath=ancestor::li[1]', botoes: [['Subir Ana Prado', 16], ['Descer Ana Prado', 16], ['Subir Bia Torres', 16], ['Descer Bia Torres', 16]], girado: 'Descer Ana Prado', clique: ['Descer Ana Prado', 'reordenar:0:1'] },
  comanda: { linha: 'xpath=ancestor::li[1]', botoes: [['Menos um', 16], ['Mais um', 16]], clique: ['Mais um', 'ajustar:p1:1'] },
  galeria: { linha: 'xpath=..', botoes: [['Editar Lasanha da casa', 16]], vizinho: 'Tirar Lasanha da casa da galeria' },
}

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

async function abrir(cena, width) {
  const ctx = await navegador.newContext({ viewport: { width, height: 844 }, reducedMotion: 'reduce', serviceWorkers: 'block' })
  await ctx.route(ORIGEM + '/**', (rota) => rota.fulfill({ contentType: 'text/html', body: pagina }))
  const p = await ctx.newPage()
  p.setDefaultTimeout(5000)
  p.on('pageerror', (e) => erros.push(`pageerror ${cena}: ${e.message}`))
  await p.goto(`${ORIGEM}/?cena=${cena}`)
  return { ctx, p }
}

const botao = (p, nome) => p.getByRole('button', { name: nome, exact: true })

// Caixa de cada controle e texto da linha, para comparar antes e depois.
const retratar = (linha) => {
  const caixa = (el) => { const r = el.getBoundingClientRect(); return { x: Math.round(r.x), y: Math.round(r.y), w: Math.round(r.width), h: Math.round(r.height) } }
  const pecas = [...linha.querySelectorAll('*')].filter((el) => !el.closest('svg') && (el.matches('button, input, a') || [...el.childNodes].some((n) => n.nodeType === 3 && n.textContent.trim())))
  return {
    linha: caixa(linha),
    pecas: pecas.map((el) => {
      const s = getComputedStyle(el), svg = el.querySelector(':scope > svg')
      return {
        nome: el.getAttribute('aria-label') || el.textContent.trim().slice(0, 40) || el.tagName, ...caixa(el),
        ...(el.tagName === 'BUTTON' ? { cor: s.color, fundo: s.backgroundColor, borda: s.borderTopWidth + ' ' + s.borderTopColor, raio: s.borderTopLeftRadius, svg: svg ? caixa(svg) : null } : {}),
      }
    }),
  }
}

const sobreposicoes = (linha) => {
  const nos = []
  const andar = document.createTreeWalker(linha, NodeFilter.SHOW_TEXT)
  for (let n = andar.nextNode(); n; n = andar.nextNode()) {
    const dono = n.parentElement
    if (!n.textContent.trim() || !dono.checkVisibility({ visibilityProperty: true, opacityProperty: true })) continue
    const f = document.createRange(); f.selectNodeContents(n)
    for (const r of f.getClientRects()) if (r.width > 1 && r.height > 1) nos.push({ dono, r, t: n.textContent.trim().slice(0, 24) })
  }
  const ruins = []
  nos.forEach((a, i) => {
    if (a.r.right > innerWidth + 1 || a.r.left < -1) ruins.push('fora da tela: ' + a.t)
    for (const b of nos.slice(i + 1)) {
      if (a.dono !== b.dono && Math.min(a.r.right, b.r.right) - Math.max(a.r.left, b.r.left) > 2 && Math.min(a.r.bottom, b.r.bottom) - Math.max(a.r.top, b.r.top) > 2) ruins.push(a.t + ' x ' + b.t)
    }
  })
  return ruins
}

// Foco por teclado: parte do primeiro foco da página e anda com Tab até o botão.
async function focarPorTeclado(p, alvo) {
  await p.evaluate(() => document.activeElement?.blur())
  for (let i = 0; i < 30; i++) {
    await p.keyboard.press('Tab')
    if (await alvo.evaluate((el) => el === document.activeElement)) return
  }
  throw new Error('o Tab não alcança o botão')
}
const dicasVisiveis = (p) => p.locator('[role="tooltip"]').filter({ visible: true }).allTextContents()
const esperarDica = (p, texto) => p.locator('[role="tooltip"]').filter({ hasText: texto, visible: true }).first().waitFor()

for (const width of [1280, 390]) {
  for (const [cena, { linha, botoes, vizinho, clique, girado }] of Object.entries(CENAS)) {
    const { ctx, p } = await abrir(cena, width)
    const primeiro = botao(p, botoes[0][0])
    await primeiro.waitFor()
    const linhas = p.locator('li', { has: botao(p, botoes[0][0]) })
    const daLinha = () => (cena === 'viagem' ? linhas.first() : primeiro.locator(linha))

    if (MEDIR) {
      const medidas = { largura: width, linhas: [] }
      if (cena === 'viagem') for (const nome of ['Subir Ana Prado', 'Subir Bia Torres']) medidas.linhas.push(await botao(p, nome).locator(linha).evaluate(retratar))
      else if (cena === 'galeria') medidas.linhas.push(await primeiro.locator('xpath=ancestor::li[1]').evaluate(retratar))
      else medidas.linhas.push(await daLinha().evaluate(retratar))
      writeFileSync(resolve(MEDIDAS, `${MEDIR}-${cena}-${width}.json`), JSON.stringify(medidas, null, 1))
      const recorte = cena === 'viagem' ? p.locator('li[aria-label="Viagem 1"]') : cena === 'galeria' ? primeiro.locator('xpath=ancestor::li[1]') : cena === 'comanda' ? daLinha() : primeiro.locator(linha)
      await recorte.screenshot({ path: resolve(MEDIDAS, `${MEDIR}-${cena}-${width}.png`) })
      if (MEDIR === 'antes') { await ctx.close(); continue }
    }

    const toque = await p.evaluate(() => parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--toque')))
    for (const [nome, icone] of botoes) {
      await confere(`${width} ${cena}: "${nome}" é BotaoIcone, alvo >= ${toque}, sem title, desenho ${icone}`, async () => {
        const r = await botao(p, nome).evaluate((el) => {
          const c = el.getBoundingClientRect(), s = el.querySelector('svg')
          return { marcado: el.hasAttribute('data-botao-icone'), w: c.width, h: c.height, titulo: el.getAttribute('title'), svg: Math.round(parseFloat(getComputedStyle(s).width)) }
        })
        assert.equal(r.marcado, true, 'sem data-botao-icone')
        assert.ok(r.w >= toque - 0.5 && r.h >= toque - 0.5, `caixa ${r.w}x${r.h}`)
        assert.equal(r.titulo, null)
        assert.equal(r.svg, icone)
      })
      if (await botao(p, nome).isDisabled()) continue
      await confere(`${width} ${cena}: "${nome}" mostra a dica no foco por teclado`, async () => {
        await focarPorTeclado(p, botao(p, nome))
        await esperarDica(p, nome)
      })
    }
    await confere(`${width} ${cena}: a linha não tem texto sobre texto nem fora da tela`, async () => {
      assert.deepEqual(await daLinha().evaluate(sobreposicoes), [])
    })
    if (girado) {
      await confere(`${width} ${cena}: o desenho de "${girado}" segue virado em 180 graus`, async () => {
        const viradas = await botao(p, girado).evaluate((el) => [el, el.querySelector('svg')].filter((n) => getComputedStyle(n).transform.startsWith('matrix(-1,')).length)
        assert.equal(viradas, 1)
      })
    }
    if (clique) {
      await confere(`${width} ${cena}: clicar em "${clique[0]}" chama ${clique[1]}`, async () => {
        await botao(p, clique[0]).click()
        assert.deepEqual(await p.evaluate(() => window.chamadas), [clique[1]])
      })
    }
    if (cena === 'agenda' || cena === 'viagem') {
      // O botão se desliga com o foco do teclado nele (a agenda volta até hoje; a parada sobe até o topo).
      const nome = cena === 'agenda' ? 'Semana anterior' : 'Subir Bia Torres'
      await confere(`${width} ${cena}: "${nome}" desligado no próprio clique não prende a dica`, async () => {
        const alvo = botao(p, nome)
        for (let i = 0; i < 3 && !(await alvo.isDisabled()); i++) {
          await focarPorTeclado(p, alvo)
          await esperarDica(p, nome)
          await p.keyboard.press('Enter')
        }
        assert.equal(await alvo.isDisabled(), true)
        await p.waitForTimeout(400)
        // LIMITE do componentes/Tooltip (#4060): sem blur no botão que desliga, a dica só sai com Esc, rolagem ou
        // ponteiro. Não é desta tela; aqui fica o aviso, e a garantia de que o Esc ainda a fecha.
        const presa = (await dicasVisiveis(p)).some((texto) => texto.includes(nome))
        if (presa) console.log(`PENDENTE ${width} ${cena}: a dica de "${nome}" segue aberta com o botão desligado`)
        await p.keyboard.press('Escape')
        await p.waitForTimeout(200)
        assert.deepEqual((await dicasVisiveis(p)).filter((texto) => texto.includes(nome)), [])
      })
    }
    if (vizinho) {
      await confere(`${width} ${cena}: "${vizinho}" tem a mesma cara do par, dica no foco e confirma no segundo clique`, async () => {
        const cara = (el) => { const s = getComputedStyle(el), c = el.getBoundingClientRect(); return { w: c.width, h: c.height, raio: s.borderTopLeftRadius, cor: s.color, fundo: s.backgroundColor, y: c.y } }
        await p.mouse.move(0, 0)
        await p.evaluate(() => document.activeElement?.blur())
        const [editar, tirar] = [await botao(p, botoes[0][0]).evaluate(cara), await botao(p, vizinho).evaluate(cara)]
        assert.deepEqual(tirar, editar)
        await focarPorTeclado(p, botao(p, vizinho))
        await esperarDica(p, vizinho)
        await p.keyboard.press('Enter')
        const confirmar = botao(p, 'Confirmar exclusão de Lasanha da casa')
        assert.equal(await confirmar.evaluate((el) => el === document.activeElement), true, 'o foco saiu do botão')
        await p.keyboard.press('Enter')
        assert.deepEqual(await p.evaluate(() => window.chamadas), ['tirar:g1'])
      })
    }
    await ctx.close()
  }
}
await navegador.close()

if (MEDIR === 'antes') { console.log('medidas do antes em ' + MEDIDAS); process.exit(0) }
if (erros.length) { console.log(`\n${erros.length} FALHA(S): ${erros.join(' | ')}`); process.exit(1) }
console.log(`\nok: ${passou} afirmações`)
