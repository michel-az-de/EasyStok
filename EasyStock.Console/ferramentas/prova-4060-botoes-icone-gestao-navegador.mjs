/* eslint-disable no-console */
// Prova da #4060 (grupo gestão): os botões só de ícone do cardápio por link, da venda avulsa, das categorias e da
// produção do dia passam pelo BotaoIcone: nome acessível, alvo `--toque`, dica do sistema (sem `title`), desenho do
// mesmo tamanho, texto da linha inteiro e o toque no "−" da produção tira (não soma). Componentes reais com CSS
// real, em Chromium, sem servidor.
//   PLAYWRIGHT_MODULE=<pasta do playwright> node ferramentas/prova-4060-botoes-icone-gestao-navegador.mjs
// MEDIR=antes|depois grava JSON e PNG em MEDIR_PASTA (antes só mede, não afirma).
import assert from 'node:assert/strict'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
import { resolve } from 'node:path'
import { build } from 'vite'
import react from '@vitejs/plugin-react'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const raiz = fileURLToPath(new URL('..', import.meta.url)).replaceAll('\\', '/').replace(/\/$/, '')
const pasta = resolve(raiz, '.build/prova-4060-gestao')
mkdirSync(pasta, { recursive: true })
const MEDIR = process.env.MEDIR ?? ''
const destino = process.env.MEDIR_PASTA ?? resolve(pasta, 'medidas')
if (MEDIR) mkdirSync(destino, { recursive: true })

writeFileSync(resolve(pasta, 'entrada.jsx'), `
import React from 'react'
import { createRoot } from 'react-dom/client'
import { ContextoAcoes, ContextoCatalogo, ContextoEstado } from '/src/aplicacao/contextos.js'
import { ContextoAcessoModulos } from '/src/aplicacao/acessoModulos.jsx'
import { TelaCardapioLink } from '/src/features/cardapio-link/TelaCardapioLink.jsx'
import { ModalVendaAvulsa } from '/src/features/gestao/caixa/ModalVendaAvulsa.jsx'
import { LinhaCategoria } from '/src/features/gestao/cardapio/AbaCategoriasApi.jsx'
import { AbaProducaoDoDiaApi } from '/src/features/gestao/producao/AbaProducaoDoDiaApi.jsx'
import cardapioCss from '/src/features/gestao/cardapio/abaCardapio.module.css'
import { CANAIS, CARDAPIO, JANELAS_ENTREGA, LINHAS_PRODUTO, MEIOS_DE_PAGAMENTO } from '/src/infra/catalogo.js'
import '/src/estilos/base.css'

const noop = () => {}
window.chamadas = []
const cena = new URLSearchParams(location.search).get('cena')
const pratos = [
  { sku: 'i-1', nome: 'Talharim', porcao: '500 g', categoria: 'Massas', foto: '', porcoes: [] },
  { sku: 'i-2', nome: 'Nhoque de batata da horta', porcao: '600 g', categoria: 'Massas', foto: '', porcoes: [] },
]
const venda = pratos.map((p) => ({ ...p, preco: 32, estoque: 9 }))
location.hash = '#/cardapio-link/c1'
window.estadoDoLink = {
  conversas: [{ id: 'c1', nome: 'Renan Okamoto', cliente: { endereco: '' }, mensagens: [], pedido: null }],
  catalogo: {
    cardapio: CARDAPIO, linhas: LINHAS_PRODUTO, janelas: JANELAS_ENTREGA, canais: CANAIS,
    meiosDePagamento: MEIOS_DE_PAGAMENTO, prefixosCepAtendidos: [], instanteInicial: Date.now(),
  },
}
const gestao = {
  mover: (id, sentido) => { window.chamadas.push(sentido + ':' + id) }, renomear: noop, alternarVisivel: noop,
  excluir: noop, fecharAviso: noop,
}
const secoes = [
  { id: 's1', nome: 'Massas recheadas', itens: 8, visivel: true },
  { id: 's2', nome: 'Molhos da casa para acompanhar', itens: 0, visivel: true },
  { id: 's3', nome: 'Sobremesas', itens: 3, visivel: false },
]
const CENAS = {
  link: () => <TelaCardapioLink />,
  venda: () => <ModalVendaAvulsa cardapio={venda} aoFechar={noop} aoLancar={noop} />,
  categorias: () => (
    <div className={cardapioCss.aba}><ol className={cardapioCss.lista}>
      {secoes.map((s, i) => <LinhaCategoria key={s.id} secao={s} primeira={i === 0} ultima={i === 2} gestao={gestao} />)}
    </ol></div>
  ),
  producao: () => <AbaProducaoDoDiaApi />,
}
const Cena = CENAS[cena]
createRoot(document.getElementById('root')).render(
  <ContextoAcessoModulos value={{ permite: () => true, acoes: { editarCardapio: true, editarProducao: true }, aoSair: null }}>
    <ContextoEstado value={{ fonteApi: true }}><ContextoAcoes value={{}}><ContextoCatalogo value={{ cardapio: pratos }}>
      <div style={{ height: '100dvh', overflow: 'auto' }}><Cena /></div>
    </ContextoCatalogo></ContextoAcoes></ContextoEstado></ContextoAcessoModulos>,
)
`)

// A janela do cardápio por link recebe o estado do Balcão por outra janela; aqui a ponte é trocada por um estado fixo.
const espelhoFixo = {
  name: 'espelho-fixo',
  enforce: 'pre',
  load: (id) => (id.replaceAll('\\', '/').endsWith('/aplicacao/useEspelhoCardapioLink.js')
    ? 'export const useEspelhoCardapioLink = () => ({ estado: window.estadoDoLink, semBalcao: false, acoes: {} })'
    : null),
}

process.env.VITE_FONTE_DADOS = 'api'
const compilado = await build({
  root: raiz, configFile: false, logLevel: 'silent',
  define: { 'process.env.NODE_ENV': '"production"' },
  plugins: [espelhoFixo, react()],
  build: { write: false, minify: false, cssCodeSplit: false, lib: { entry: '.build/prova-4060-gestao/entrada.jsx', formats: ['iife'], name: 'Prova' } },
})
const saidas = (Array.isArray(compilado) ? compilado[0] : compilado).output
const codigo = saidas.find((a) => a.type === 'chunk').code
const estilo = String(saidas.find((a) => a.type === 'asset' && a.fileName.endsWith('.css'))?.source ?? '')
const pagina = `<!doctype html><html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><style>${estilo}</style><div id="root"></div><script>${codigo.replaceAll('</script', '<\\/script')}</script></html>`

const ORIGEM = 'https://prova.local'
const navegador = await chromium.launch({ headless: true })
const erros = []
let passou = 0
const confere = async (descricao, fn) => {
  try { await fn(); passou += 1; console.log('ok    ' + descricao) } catch (erro) {
    erros.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' ')}`)
  }
}

const botaoDe = (p, nome) => p.getByRole('button', { name: nome, exact: true })
// No computador o cardápio e a sacola aparecem juntos, com os mesmos nomes: cada local diz de qual lado mede.
const naSacola = (p) => p.getByRole('complementary', { name: 'Sua sacola' })

async function abrir(cena, width) {
  const ctx = await navegador.newContext({ viewport: { width, height: 800 }, reducedMotion: 'reduce', serviceWorkers: 'block' })
  await ctx.addInitScript(() => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa' }, usuario: { id: 'u1' } }))
  })
  await ctx.route(ORIGEM + '/**', (rota) => {
    const url = new URL(rota.request().url())
    if (!url.pathname.startsWith('/api/')) return rota.fulfill({ contentType: 'text/html', body: pagina })
    const data = url.pathname.endsWith('/producao/estoque-do-dia') ? { pratos: [], alertas: [] }
      : url.pathname.includes('/producao/sugestao') ? { ate: '2026-10-15', pratos: [] } : []
    return rota.fulfill({ json: { success: true, data } })
  })
  const p = await ctx.newPage()
  p.setDefaultTimeout(5000)
  p.on('pageerror', (e) => erros.push('pageerror: ' + e.message))
  await p.goto(`${ORIGEM}/?cena=${cena}`)
  return { ctx, p }
}

// Cada local: como chegar na tela com os botões à vista, o que medir e o tamanho do desenho medido no antes.
const LOCAIS = [
  {
    id: 'link-cartao', cena: 'link', desenho: { 390: 16, 1280: 16 },
    preparar: async (p) => { await p.getByRole('button', { name: /^Adicionar / }).first().click() },
    nomes: async (p) => {
      const prato = (await p.getByRole('button', { name: /^Mais uma unidade de / }).first().getAttribute('aria-label')).replace('Mais uma unidade de ', '')
      return [`Tirar uma unidade de ${prato}`, `Mais uma unidade de ${prato}`]
    },
  },
  {
    id: 'link-sacola', cena: 'link', escopo: naSacola, desenho: { 390: 16, 1280: 16 },
    preparar: async (p) => {
      await p.getByRole('button', { name: /^Adicionar / }).first().click()
      if (p.viewportSize().width < 1000) await p.getByRole('button', { name: /sacola/i }).last().click()
      await naSacola(p).waitFor()
    },
    nomes: async (p) => {
      const prato = (await p.getByRole('button', { name: /^Mais uma unidade de / }).first().getAttribute('aria-label')).replace('Mais uma unidade de ', '')
      return [`Tirar uma unidade de ${prato}`, `Mais uma unidade de ${prato}`]
    },
  },
  {
    id: 'venda', cena: 'venda', desenho: { 390: 20, 1280: 20 },
    preparar: async (p) => { await botaoDe(p, 'Somar um Talharim').click() },
    nomes: async () => ['Tirar um Talharim', 'Somar um Talharim'],
  },
  {
    id: 'categorias', cena: 'categorias', desenho: { 390: 20, 1280: 20 },
    preparar: async (p) => { await p.getByText('Sobremesas', { exact: true }).waitFor() },
    // Polimento: no telefone Subir e Descer moram no ⋮ da linha; ali se mede o próprio ⋮.
    nomes: async (p) => (p.viewportSize().width < 760 ? ['Mais opções de Molhos da casa para acompanhar'] : ['Subir Molhos da casa para acompanhar', 'Descer Molhos da casa para acompanhar']),
  },
  {
    id: 'producao', cena: 'producao', desenho: { 390: 20, 1280: 20 },
    preparar: async (p) => {
      const somar = botaoDe(p, 'Somar 1 porção de Talharim 500 g')
      await somar.click()
      await somar.click()
      await botaoDe(p, 'Tirar 1 porção de Talharim 500 g').waitFor()
    },
    nomes: async () => ['Tirar 1 porção de Talharim 500 g'],
  },
]

// Caixas do botão, do desenho, dos irmãos, da linha e de cada texto visível da linha.
function medirLinha(botao) {
  const caixa = (el) => { const r = el.getBoundingClientRect(); return [Math.round(r.x), Math.round(r.y), Math.round(r.width), Math.round(r.height)] }
  const linha = botao.closest('li')
  const textos = []
  const andar = document.createTreeWalker(linha, NodeFilter.SHOW_TEXT)
  for (let n = andar.nextNode(); n; n = andar.nextNode()) {
    const dono = n.parentElement
    if (!n.textContent.trim() || !dono.checkVisibility({ visibilityProperty: true, opacityProperty: true })) continue
    const d = dono.getBoundingClientRect()
    if (d.width <= 1 || d.height <= 1 || getComputedStyle(dono).clipPath !== 'none') continue
    const f = document.createRange(); f.selectNodeContents(n)
    const r = f.getBoundingClientRect()
    textos.push({ t: n.textContent.trim().slice(0, 30), r: [Math.round(r.x), Math.round(r.y), Math.round(r.width), Math.round(r.height)] })
  }
  return {
    botao: caixa(botao),
    desenho: caixa(botao.querySelector('svg'))[2],
    irmaos: [...botao.parentElement.children].map((el) => ({ tag: el.tagName, texto: el.textContent.trim().slice(0, 12), r: caixa(el) })),
    linha: caixa(linha),
    textos,
  }
}

function textosSemColisao({ linha: [lx, , lw], textos }) {
  for (const [i, a] of textos.entries()) {
    assert.ok(a.r[0] >= lx - 1 && a.r[0] + a.r[2] <= lx + lw + 1, `"${a.t}" sai da linha`)
    for (const b of textos.slice(i + 1)) {
      const w = Math.min(a.r[0] + a.r[2], b.r[0] + b.r[2]) - Math.max(a.r[0], b.r[0])
      const h = Math.min(a.r[1] + a.r[3], b.r[1] + b.r[3]) - Math.max(a.r[1], b.r[1])
      assert.ok(!(w > 2 && h > 2), `"${a.t}" sobre "${b.t}"`)
    }
  }
}

for (const width of [390, 1280]) {
  const medidas = {}
  for (const local of LOCAIS) {
    const { ctx, p } = await abrir(local.cena, width)
    await confere(`${local.id} ${width}: a tela abre com os botões`, async () => {
      await local.preparar(p)
      const nomes = await local.nomes(p)
      const doLocal = (nome) => botaoDe(local.escopo?.(p) ?? p, nome).first()
      medidas[local.id] = {}
      for (const nome of nomes) medidas[local.id][nome] = await doLocal(nome).evaluate(medirLinha)
      await p.mouse.move(0, 0)
      if (MEDIR) await doLocal(nomes[0]).locator('xpath=ancestor::li[1]').screenshot({ path: resolve(destino, `${MEDIR}-${local.id}-${width}.png`) })
      if (MEDIR === 'antes') return
      const toque = await p.evaluate(() => parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--toque')))
      for (const nome of nomes) {
        const botao = doLocal(nome)
        const m = medidas[local.id][nome]
        assert.equal(await botao.getAttribute('data-botao-icone'), 'true', `${nome}: passa pelo BotaoIcone`)
        assert.equal(await botao.getAttribute('title'), null, `${nome}: sem title`)
        assert.ok(m.botao[2] >= toque && m.botao[3] >= toque, `${nome}: caixa ${m.botao[2]}x${m.botao[3]} menor que ${toque}`)
        assert.equal(m.desenho, local.desenho[width], `${nome}: desenho do mesmo tamanho`)
        textosSemColisao(m)
        await botao.focus()
        await p.keyboard.press('Shift+Tab')
        await p.keyboard.press('Tab')
        await p.locator('[role="tooltip"]:popover-open', { hasText: nome }).waitFor()
        await p.keyboard.press('Escape')
        await p.locator('[role="tooltip"]:popover-open').waitFor({ state: 'detached' })
      }
    })
    await ctx.close()
  }
  if (MEDIR) writeFileSync(resolve(destino, `${MEDIR}-${width}.json`), JSON.stringify(medidas, null, 1))

  if (MEDIR === 'antes') continue

  await confere(`link ${width}: mais e tirar mudam a quantidade do prato`, async () => {
    const { ctx, p } = await abrir('link', width)
    await LOCAIS[0].preparar(p)
    const [tirar, mais] = await LOCAIS[0].nomes(p)
    const somar = botaoDe(p, mais).first()
    const quantidade = somar.locator('xpath=preceding-sibling::b[1]')
    await somar.click()
    assert.equal(await quantidade.textContent(), '2')
    await botaoDe(p, tirar).first().click()
    assert.equal(await quantidade.textContent(), '1')
    await ctx.close()
  })

  await confere(`venda ${width}: tirar até zero desabilita com o foco e a dica fecha sozinha`, async () => {
    const { ctx, p } = await abrir('venda', width)
    await LOCAIS[2].preparar(p)
    const tirar = botaoDe(p, 'Tirar um Talharim')
    await tirar.focus()
    await p.keyboard.press('Shift+Tab')
    await p.keyboard.press('Tab')
    await p.locator('[role="tooltip"]:popover-open').waitFor()
    await p.keyboard.press('Enter')
    assert.equal(await tirar.isDisabled(), true)
    // #4060: o botão desligado não emite blur; o Tooltip fecha a dica sozinho, sem Esc nem troca de foco.
    await p.locator('[role="tooltip"]:popover-open').waitFor({ state: 'detached', timeout: 2_000 })
    await ctx.close()
  })

  await confere(`categorias ${width}: subir e descer chamam a gestão`, async () => {
    const { ctx, p } = await abrir('categorias', width)
    if (width < 760) {
      await botaoDe(p, 'Mais opções de Molhos da casa para acompanhar').click()
      await p.getByRole('menuitem', { name: 'Subir Molhos da casa para acompanhar' }).click()
    } else await botaoDe(p, 'Subir Molhos da casa para acompanhar').click()
    if (width < 760) {
      await botaoDe(p, 'Mais opções de Molhos da casa para acompanhar').click()
      await p.getByRole('menuitem', { name: 'Descer Molhos da casa para acompanhar' }).click()
    } else await botaoDe(p, 'Descer Molhos da casa para acompanhar').click()
    assert.deepEqual(await p.evaluate(() => window.chamadas), ['subir:s2', 'descer:s2'])
    await ctx.close()
  })

  await confere(`produção ${width}: o toque de ponteiro no centro do "−" tira uma porção`, async () => {
    const { ctx, p } = await abrir('producao', width)
    await LOCAIS[4].preparar(p)
    const contagem = botaoDe(p, 'Digitar a quantidade de Talharim 500 g')
    assert.equal(await contagem.textContent(), '2')
    const menos = botaoDe(p, 'Tirar 1 porção de Talharim 500 g')
    const cara = await menos.evaluate((el) => { const s = getComputedStyle(el); return [s.borderTopStyle, s.borderTopColor === 'rgba(0, 0, 0, 0)', s.borderTopLeftRadius !== '999px'] })
    assert.deepEqual(cara, ['solid', false, true], 'o "−" mantém o contorno do "+" do cartão')
    await menos.scrollIntoViewIfNeeded()
    const r = await menos.boundingBox()
    await p.mouse.click(r.x + r.width / 2, r.y + r.height / 2)
    assert.equal(await contagem.textContent(), '1')
    await ctx.close()
  })
}

await navegador.close()
console.log(`\n${passou} ok, ${erros.length} falha(s)${erros.length ? '\n' + erros.join('\n') : ''}`)
process.exit(erros.length ? 1 : 0)
