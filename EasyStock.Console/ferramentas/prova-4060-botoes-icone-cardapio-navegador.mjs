/* eslint-disable no-console */
// Prova da #4060 (grupo A): os botões só de ícone do cardápio do Atendimento passam pelo BotaoIcone. Componente real
// e CSS real em Chromium, sem servidor (vite build em memória), em 390 (toque) e 1280.
//   PLAYWRIGHT_MODULE=<pasta do playwright> node ferramentas/prova-4060-botoes-icone-cardapio-navegador.mjs
// Com MEDIR=antes|depois e MEDIR_EM=<pasta> grava caixas (JSON) e recortes (PNG); em `antes` nada é afirmado.
import assert from 'node:assert/strict'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
import { resolve } from 'node:path'
import { build } from 'vite'
import react from '@vitejs/plugin-react'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const raiz = fileURLToPath(new URL('..', import.meta.url)).replaceAll('\\', '/').replace(/\/$/, '')
const pasta = resolve(raiz, '.build/prova-4060-botoes-icone-cardapio')
mkdirSync(pasta, { recursive: true })
const medirComo = process.env.MEDIR
const medirEm = process.env.MEDIR_EM
if (medirComo) mkdirSync(medirEm, { recursive: true })

writeFileSync(resolve(pasta, 'entrada.jsx'), `
import React, { useState } from 'react'
import { createRoot } from 'react-dom/client'
import { ContextoAcoes, ContextoCatalogo, ContextoEstado } from '/src/aplicacao/contextos.js'
import { ContextoAcessoModulos } from '/src/aplicacao/acessoModulos.jsx'
import { PainelCardapio } from '/src/features/cardapio/PainelCardapio.jsx'
import { CANAIS } from '/src/infra/catalogo.js'
import '/src/estilos/base.css'

const chamadas = []
window.chamadas = chamadas
const noop = () => {}
const INICIAL = [
  { sku: 'torta', nome: 'Torta de palmito', preco: 32, estoque: 6, porcao: '500 g' },
  { sku: 'caldo', nome: 'Caldo de mandioquinha com alho-poró', preco: 21, estoque: 1 },
  { sku: 'nhoque', nome: 'Nhoque ao sugo', preco: 40, estoque: 4, porcoes: [{ id: 'g', rotulo: 'Grande', preco: 40, disponivel: true, padrao: true }] },
]
const PEDIDO = { itens: [{ sku: 'torta', qtd: 2 }, { sku: 'nhoque:g', qtd: 1 }] }

function Cena() {
  const [cardapio, setCardapio] = useState(location.search === '?vazio' ? [] : INICIAL)
  const [amplo, setAmplo] = useState(false)
  const [aberto, setAberto] = useState(true)
  const skuDaPorcao = window.skuDaPorcao
  const pedido = { itens: PEDIDO.itens.map((l) => l.sku === 'nhoque:g' ? { ...l, sku: skuDaPorcao } : l) }
  const acoes = {
    alternarDisponibilidade: noop, alternarRemocaoItemCardapio: (sku) => chamadas.push('tirar:' + sku), confirmarValidacaoItem: noop, enviarMidia: noop,
    ajustarSaldo: (sku, d) => { chamadas.push('saldo:' + sku + ':' + d); setCardapio((c) => c.map((i) => i.sku === sku ? { ...i, estoque: i.estoque + d } : i)) },
  }
  const estado = { agora: Date.now(), selecionada: null, fonteApi: false }
  const catalogo = { cardapio, linhas: [], adicionais: [], canais: CANAIS }
  return (
    <ContextoAcessoModulos value={{ permite: () => true, acoes: { editarCardapio: true }, aoSair: null }}><ContextoEstado value={estado}><ContextoAcoes value={acoes}><ContextoCatalogo value={catalogo}>
      <div style={{ position: 'relative', height: '100dvh', ['--largura-trilho']: '100px' }}>
        {aberto ? <PainelCardapio pedido={pedido} aoEscolher={noop} aoAjustar={(sku, d) => chamadas.push('pedido:' + sku + ':' + d)}
          aoFechar={() => { chamadas.push('fechar'); setAberto(false) }} aoRedimensionar={noop} amplo={amplo}
          aoAlternarAmplo={() => { chamadas.push('amplo'); setAmplo((v) => !v) }} aoTrocarLado={() => chamadas.push('lado')} /> : <p>painel fechado</p>}
      </div>
    </ContextoCatalogo></ContextoAcoes></ContextoEstado></ContextoAcessoModulos>
  )
}
import { produtoDaPorcao } from '/src/dominio/cardapio.js'
window.skuDaPorcao = produtoDaPorcao(INICIAL[2], INICIAL[2].porcoes[0]).sku
createRoot(document.getElementById('root')).render(<Cena />)
`)

process.env.VITE_FONTE_DADOS = 'api'
const compilado = await build({
  root: raiz, configFile: false, logLevel: 'silent',
  define: { 'process.env.NODE_ENV': '"production"' },
  plugins: [react()],
  build: { write: false, minify: false, cssCodeSplit: false, lib: { entry: '.build/prova-4060-botoes-icone-cardapio/entrada.jsx', formats: ['iife'], name: 'Prova' } },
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
  if (medirComo === 'antes') return
  try { await fn(); passou += 1; console.log('ok    ' + descricao) } catch (erro) {
    erros.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' ')}`)
  }
}

async function abrir(largura, consulta = '') {
  const toque = largura < 760
  const ctx = await navegador.newContext({ viewport: { width: largura, height: 900 }, reducedMotion: 'reduce', hasTouch: toque, isMobile: toque })
  await ctx.route(ORIGEM + '/**', (rota) => rota.fulfill({ contentType: 'text/html', body: pagina }))
  const p = await ctx.newPage()
  p.setDefaultTimeout(5000)
  p.on('pageerror', (e) => erros.push('pageerror: ' + e.message))
  await p.goto(ORIGEM + '/' + consulta)
  await p.getByRole('complementary', { name: 'Cardápio de hoje' }).waitFor()
  return { ctx, p }
}

const CABECALHO = [
  ['Mover o cardápio para a esquerda, sobre o Balcão', 'Mover para a esquerda'],
  ['Ampliar o cardápio', 'Ampliar'],
  ['Fechar cardápio', 'Fechar cardápio'],
]
const ESCOLHER = ['Tirar uma unidade de Torta de palmito', 'Tirar uma unidade de Nhoque ao sugo Grande']
const GERIR = ['Tirar uma porção de Torta de palmito', 'Somar uma porção de Torta de palmito', 'Editar Torta de palmito', 'Tirar Torta de palmito do cardápio']

// Caixa do botão, dos irmãos, do contêiner e de cada texto da linha (o "−" do pedido mora num li; o cabeçalho, no header).
const medir = (botao) => botao.evaluate((b) => {
  const r = (e) => { const c = e.getBoundingClientRect(); return [c.x, c.y, c.width, c.height].map(Math.round) }
  const linha = b.closest('li') ?? b.closest('header')
  const textos = []
  const andar = document.createTreeWalker(linha, NodeFilter.SHOW_TEXT)
  for (let n = andar.nextNode(); n; n = andar.nextNode()) {
    const dono = n.parentElement
    if (!n.textContent.trim() || !dono.checkVisibility({ visibilityProperty: true, opacityProperty: true }) || dono.closest('.sr')) continue
    const f = document.createRange(); f.selectNodeContents(n)
    const c = f.getBoundingClientRect()
    if (c.width > 1) textos.push({ t: n.textContent.trim().slice(0, 30), caixa: [c.x, c.y, c.width, c.height].map(Math.round), cortado: dono.scrollWidth > dono.clientWidth + 1 && getComputedStyle(dono).overflow !== 'visible' })
  }
  const svg = b.querySelector('svg')
  const e = getComputedStyle(b)
  return { caixa: r(b), svg: svg ? Math.round(svg.getBoundingClientRect().width) : null, raio: e.borderRadius, fundo: e.backgroundColor, borda: e.borderTopWidth + ' ' + e.borderTopColor,
    pai: r(b.parentElement), irmaos: [...b.parentElement.children].filter((x) => x !== b).map((x) => ({ tag: x.tagName, caixa: r(x) })), linha: r(linha), textos }
})

const sobrepostos = (textos) => textos.flatMap((a, i) => textos.slice(i + 1).filter((b) => {
  const w = Math.min(a.caixa[0] + a.caixa[2], b.caixa[0] + b.caixa[2]) - Math.max(a.caixa[0], b.caixa[0])
  const h = Math.min(a.caixa[1] + a.caixa[3], b.caixa[1] + b.caixa[3]) - Math.max(a.caixa[1], b.caixa[1])
  return w > 2 && h > 2
}).map((b) => a.t + ' x ' + b.t))

const dicaAberta = (p) => p.evaluate(() => [...document.querySelectorAll('[role="tooltip"]')].filter((d) => d.matches(':popover-open')).map((d) => d.textContent))

async function confereBotao(p, largura, nome, dica = nome) {
  const botao = p.getByRole('button', { name: nome, exact: true })
  await confere(`${largura} ${nome}: BotaoIcone, alvo, sem title, texto da linha inteiro`, async () => {
    assert.equal(await botao.getAttribute('data-botao-icone'), 'true')
    assert.equal(await botao.getAttribute('aria-label'), nome)
    assert.equal(await botao.getAttribute('title'), null)
    const toque = await botao.evaluate((b) => { const s = document.createElement('i'); s.style.cssText = 'display:block;width:var(--toque)'; b.parentElement.append(s); const w = s.offsetWidth; s.remove(); return w })
    const m = await medir(botao)
    assert.ok(toque >= 36 && m.caixa[2] >= toque && m.caixa[3] >= toque, `caixa ${m.caixa[2]}x${m.caixa[3]} < ${toque}`)
    assert.deepEqual(sobrepostos(m.textos), [])
    assert.deepEqual(m.textos.filter((t) => t.cortado).map((t) => t.t), [])
    assert.equal(m.svg, 16, 'o desenho fica do tamanho de antes')
  })
  // Dica só fora do toque (o Tooltip não abre em ponteiro grosso).
  if (largura >= 760) await confere(`${largura} ${nome}: foco por teclado abre a dica "${dica}"`, async () => {
    await p.keyboard.press('Shift')
    await botao.evaluate((b) => b.blur())
    await botao.focus()
    await p.waitForTimeout(650)
    assert.deepEqual(await dicaAberta(p), [dica])
    await botao.evaluate((b) => b.blur())
  })
}

async function registrar(p, largura, grupo, nomes) {
  if (!medirComo) return
  const dados = {}
  for (const nome of nomes) dados[nome] = await medir(p.getByRole('button', { name: nome, exact: true }))
  writeFileSync(resolve(medirEm, `${medirComo}-${grupo}-${largura}.json`), JSON.stringify(dados, null, 1))
  await p.getByRole('complementary', { name: 'Cardápio de hoje' }).screenshot({ path: resolve(medirEm, `${medirComo}-${grupo}-${largura}.png`) })
}

for (const largura of [390, 1280]) {
  const { ctx, p } = await abrir(largura)
  const botao = (name) => p.getByRole('button', { name, exact: true })
  const chamadas = () => p.evaluate(() => window.chamadas.splice(0))
  const nomesCabecalho = CABECALHO.map(([n]) => n)
  await registrar(p, largura, 'escolher', [...nomesCabecalho, ...ESCOLHER])
  for (const [nome, dica] of CABECALHO) await confereBotao(p, largura, nome, dica)
  for (const nome of ESCOLHER) await confereBotao(p, largura, nome)
  await confere(`${largura} o "−" do pedido, o de porção e os do cabeçalho chamam a ação`, async () => {
    await chamadas()
    for (const nome of ESCOLHER) await botao(nome).click()
    await botao(CABECALHO[0][0]).click()
    await botao('Ampliar o cardápio').click()
    await botao('Reduzir o cardápio').click()
    const feitas = await chamadas()
    assert.equal(feitas.length, 5, feitas.join())
    assert.equal(feitas[0], 'pedido:torta:-1')
    assert.match(feitas[1], /^pedido:nhoque.+:-1$/)
    assert.deepEqual(feitas.slice(2), ['lado', 'amplo', 'amplo'])
  })

  await p.getByRole('button', { name: 'Gerir o dia', exact: true }).click()
  await registrar(p, largura, 'gerir', GERIR)
  for (const nome of GERIR) await confereBotao(p, largura, nome)
  await confere(`${largura} saldo, editar e tirar chamam a ação`, async () => {
    await chamadas()
    await botao(GERIR[1]).click()
    await botao(GERIR[0]).click()
    await botao(GERIR[3]).click()
    assert.deepEqual(await chamadas(), ['saldo:torta:1', 'saldo:torta:-1', 'tirar:torta'])
    await botao(GERIR[2]).click()
    await p.getByRole('dialog').waitFor()
    await p.keyboard.press('Escape')
    await p.getByRole('dialog').waitFor({ state: 'detached' })
  })
  if (largura >= 760) await confere(`${largura} saldo chega a zero com o foco no "−": desabilita e a dica não fica aberta`, async () => {
    // O ponteiro ficou sobre o "Editar" que abriu a janela: a dica dele abriria por direito. Aqui a prova é a do "−".
    await p.mouse.move(0, 0)
    const menos = botao('Tirar uma porção de Caldo de mandioquinha com alho-poró')
    await p.keyboard.press('Shift')
    await menos.focus()
    await p.waitForTimeout(650)
    await p.keyboard.press('Enter')
    await p.waitForTimeout(100)
    assert.equal(await menos.isDisabled(), true)
    assert.deepEqual(await dicaAberta(p), [])
  })
  await confere(`${largura} Fechar fecha o painel`, async () => {
    await chamadas()
    await botao('Fechar cardápio').click()
    await p.getByText('painel fechado').waitFor()
    assert.deepEqual(await chamadas(), ['fechar'])
  })
  await ctx.close()
}

const vazio = await abrir(1280, '?vazio')
await confere('painel sem pratos abre com o foco no Fechar (fecharRef)', async () => {
  assert.equal(await vazio.p.evaluate(() => document.activeElement?.getAttribute('aria-label')), 'Fechar cardápio')
})
await vazio.ctx.close()

await navegador.close()
console.log(`\n${passou} afirmações ok, ${erros.length} falhas`)
if (erros.length) { console.log(erros.join('\n')); process.exitCode = 1 }
