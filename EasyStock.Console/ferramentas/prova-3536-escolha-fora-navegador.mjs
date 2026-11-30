// #3536: a EscolhaDoCardapio montada fora do Atendimento (sem o painel e sem DndContext), com componente e CSS reais em
// Chromium. O "+" e o "−" caem na conversa do alvo (`conversaId`); sem a prop, na selecionada, como hoje; com
// `aoEscolher`, em quem montou. Sem alvo nenhum (conversa que não existe, ou só `pedido`), os controles ficam
// desligados. Foto, categorias, porções, esgotado, fora do dia e busca iguais aos do Atendimento.
//   node ferramentas/rodar-provas.mjs 3536-escolha
import assert from 'node:assert/strict'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
import { resolve } from 'node:path'
import { build } from 'vite'
import react from '@vitejs/plugin-react'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const raiz = fileURLToPath(new URL('..', import.meta.url)).replaceAll('\\', '/').replace(/\/$/, '')
const pasta = resolve(raiz, '.build/3536/fora')
mkdirSync(pasta, { recursive: true })
const FOTO = 'data:image/svg+xml;utf8,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="72" height="72"><rect width="72" height="72" fill="#8a3b12"/></svg>')

writeFileSync(resolve(pasta, 'entrada.jsx'), `
import { useState } from 'react'
import { createRoot } from 'react-dom/client'
import { ContextoAcoes, ContextoCatalogo, ContextoEstado } from '/src/aplicacao/contextos.js'
import { EscolhaDoCardapio } from '/src/features/cardapio/EscolhaDoCardapio.jsx'
import { chaveDaLinha, comItem } from '/src/dominio/pedido.js'
import { LINHAS_PRODUTO } from '/src/infra/catalogo.js'
import '/src/estilos/base.css'

const prato = (sku, nome, extra) => ({ sku, nome, porcao: '500 g', preco: 38, estoque: 9, linha: 'servir', porcoes: [], ...extra })
const CARDAPIO = [
  prato('lasanha-600', 'Lasanha 600 g', { porcao: '600 g', categoria: 'Lasanhas', foto: ${JSON.stringify(FOTO)} }),
  prato('lasanha-1200', 'Lasanha família', { porcao: '1,2 kg', categoria: 'Lasanhas' }),
  prato('nhoque', 'Nhoque', { categoria: 'Massas', porcoes: [
    { id: 'peq', rotulo: 'Pequena', preco: 24, disponivel: true },
    { id: 'gde', rotulo: 'Grande', preco: 38, disponivel: true, padrao: true },
    { id: 'fam', rotulo: 'Família', preco: 62, disponivel: false },
  ] }),
  prato('caldo', 'Caldo', { categoria: 'Caldos', estoque: 0 }),
  prato('pudim', 'Pudim', { categoria: 'Doces', disponivelHoje: false }),
  prato('pao', 'Pão de queijo', { porcao: '10 un', preco: 22 }),
]
window.chamadas = []

function Cena() {
  const cena = new URLSearchParams(location.search).get('cena')
  const criado = { pedidoId: 'pedido-1', itens: [{ sku: 'caldo', qtd: 2, obs: '' }] }
  const [conversas, setConversas] = useState([
    { id: 'selecionada', nome: 'Ana', pedido: { itens: [] } },
    { id: 'alvo', nome: 'Bia', pedido: cena === 'criado' ? criado : { itens: [] } },
  ])
  const mudar = (id, fazer) => setConversas((atual) => atual.map((c) => (c.id === id ? { ...c, pedido: fazer(c.pedido) } : c)))
  const acoes = {
    adicionarItem: (id, item) => { window.chamadas.push(['somar', id, item.sku]); mudar(id, (p) => comItem(p, item.sku)) },
    ajustarQuantidade: (id, chave, delta) => {
      window.chamadas.push(['ajustar', id, delta])
      mudar(id, (p) => ({ ...p, itens: p.itens.map((l) => (chaveDaLinha(l) === chave ? { ...l, qtd: l.qtd + delta } : l)).filter((l) => l.qtd > 0) }))
    },
  }
  const props = {
    padrao: {},
    retorno: { conversaId: 'alvo', aoEscolher: (produto) => window.chamadas.push(['retorno', produto.sku]) },
    semAlvo: { conversaId: 'nao-existe' },
    'so-pedido': { pedido: { itens: [] } },
  }[cena] ?? { conversaId: 'alvo' }
  return (
    <ContextoEstado value={{ selecionada: conversas[0], conversas, agora: Date.now(), fonteApi: true }}>
      <ContextoAcoes value={acoes}>
        <ContextoCatalogo value={{ cardapio: CARDAPIO, linhas: LINHAS_PRODUTO, adicionais: [] }}>
          <section aria-label="Fora do Atendimento" style={{ maxWidth: 640, margin: '0 auto' }}><EscolhaDoCardapio {...props} /></section>
        </ContextoCatalogo>
      </ContextoAcoes>
    </ContextoEstado>
  )
}
createRoot(document.getElementById('root')).render(<Cena />)
`)

const compilado = await build({
  root: raiz, configFile: false, logLevel: 'silent',
  define: { 'process.env.NODE_ENV': '"production"' },
  plugins: [react()],
  build: { write: false, minify: false, cssCodeSplit: false, lib: { entry: '.build/3536/fora/entrada.jsx', formats: ['iife'], name: 'Prova' } },
})
const saidas = (Array.isArray(compilado) ? compilado[0] : compilado).output
const codigo = saidas.find((a) => a.type === 'chunk').code
const estilo = String(saidas.find((a) => a.type === 'asset' && a.fileName.endsWith('.css'))?.source ?? '')
const pagina = `<!doctype html><html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><style>${estilo}</style><div id="root"></div><script>${codigo.replaceAll('</script', '<\\/script')}</script></html>`

const ORIGEM = 'http://prova.local'
const navegador = await chromium.launch({ headless: true })
const erros = []

async function abrir(cena, width = 1920, height = 1080) {
  const ctx = await navegador.newContext({ viewport: { width, height }, reducedMotion: 'reduce', serviceWorkers: 'block' })
  await ctx.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa' }, usuario: { id: 'u1' } })))
  await ctx.route(ORIGEM + '/**', (rota) => (new URL(rota.request().url()).pathname.startsWith('/api/')
    ? rota.fulfill({ json: { data: { ingredientes: 'batata e farinha' } } })
    : rota.fulfill({ contentType: 'text/html', body: pagina })))
  const p = await ctx.newPage()
  // A altura alta é para a lista inteira caber na tela (os cliques dos fundos da lista precisam dela); a largura é a declarada.
  await p.setViewportSize({ width, height: 4000 })
  p.setDefaultTimeout(12000)
  p.on('pageerror', (e) => erros.push(e.message))
  await p.goto(`${ORIGEM}/?cena=${cena}`)
  await p.getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor()
  return { ctx, p }
}
const linha = (p, nome) => p.getByRole('button', { name: new RegExp(`^${nome}`) }).first()
const chamadas = (p) => p.evaluate(() => window.chamadas)

try {
  for (const [largura, altura] of [[1920, 1080], [1440, 900]]) {
    const { ctx, p } = await abrir('alvo', largura, altura)
    assert.equal(await p.evaluate(() => window.innerWidth), largura, 'a largura medida é a declarada')
    const categorias = await p.getByRole('heading', { level: 3 }).allInnerTexts()
    assert.deepEqual(categorias.map((t) => t.replace(/\s+/g, ' ').trim()), ['Lasanhas 2', 'Massas 1', 'Caldos 1', 'Doces 1', 'Outros 1'])
    assert.equal(await linha(p, 'Lasanha 600 g').locator('img').first().getAttribute('src'), FOTO, 'foto do item')
    assert.match(await linha(p, 'Caldo').locator('img').first().getAttribute('src'), /^data:image\/svg/, 'sem foto, a carta desenhada')
    const porcoes = p.getByRole('list', { name: 'Porções de Nhoque' })
    assert.match(await porcoes.innerText(), /Pequena[\s\S]*24,00[\s\S]*Grande[\s\S]*padrão[\s\S]*38,00[\s\S]*Família[\s\S]*esgotada[\s\S]*62,00/)
    assert.equal(await porcoes.getByRole('button', { name: /^Família/ }).isDisabled(), true)
    assert.match(await linha(p, 'Caldo').innerText(), /Esgotado hoje/)
    assert.equal(await linha(p, 'Caldo').isDisabled(), false, 'esgotado continua vendendo')
    assert.equal(await linha(p, 'Pudim').isDisabled(), true, 'fora do dia não soma')
    await p.getByText(/^Fora do dia\. Ofereça: /).waitFor()
    // Sem DndContext: nada se anuncia como arrastável, e o "+" não promete arrasto.
    assert.equal(await p.locator('[aria-roledescription]').count(), 0)
    assert.equal(await p.locator('[aria-label="Somar Pão de queijo no pedido"]').count(), 1)
    assert.equal(await p.locator('[aria-label*="arrastar"]').count(), 0)
    // Envio de foto e edição só existem para quem os passa.
    assert.equal(await p.getByRole('button', { name: /^Enviar a foto/ }).count(), 0)
    await p.getByRole('button', { name: 'Ingredientes e detalhes' }).first().click()
    await p.getByText('batata e farinha').waitFor()
    assert.equal(await p.getByRole('button', { name: 'Editar prato e fotos' }).count(), 0)
    await p.getByRole('button', { name: 'Ingredientes e detalhes' }).first().click()
    await p.screenshot({ path: resolve(pasta, `${largura}-fora.png`) })

    const busca = p.getByRole('searchbox', { name: 'Buscar no cardápio' })
    await busca.fill('lasanha 600')
    assert.equal(await linha(p, 'Lasanha 600 g').count(), 1)
    assert.equal(await p.getByRole('button', { name: /^(Lasanha família|Pão de queijo)/ }).count(), 0, 'cada palavra precisa aparecer')
    await busca.fill('xyz')
    await p.getByText('Nada com “xyz” no cardápio de hoje.').waitFor()
    await busca.fill('')

    await linha(p, 'Pão de queijo').click()
    await porcoes.getByRole('button', { name: /^Grande/ }).click()
    const somadas = await chamadas(p)
    assert.deepEqual(somadas[0], ['somar', 'alvo', 'pao'], 'o "+" soma no alvo, não na selecionada')
    assert.equal(somadas[1][1], 'alvo')
    assert.match(somadas[1][2], /^nhoque.+gde$/, 'a porção entra com o sku dela')
    assert.equal(await p.getByText('1 no pedido', { exact: true }).count(), 2, 'a contagem é a do pedido do alvo')
    await p.getByRole('button', { name: 'Tirar uma unidade de Pão de queijo' }).click()
    assert.deepEqual((await chamadas(p)).at(-1), ['ajustar', 'alvo', -1])
    assert.equal(await p.getByText('1 no pedido', { exact: true }).count(), 1)
    await ctx.close()
    console.log(`ok    fora do Atendimento a ${largura}`)
  }
  {
    const { ctx, p } = await abrir('padrao')
    await linha(p, 'Pão de queijo').click()
    await p.getByRole('button', { name: 'Tirar uma unidade de Pão de queijo' }).click()
    assert.deepEqual(await chamadas(p), [['somar', 'selecionada', 'pao'], ['ajustar', 'selecionada', -1]], 'sem a prop, o alvo é a conversa selecionada')
    await ctx.close()
  }
  {
    const { ctx, p } = await abrir('retorno')
    await linha(p, 'Pão de queijo').click()
    assert.deepEqual(await chamadas(p), [['retorno', 'pao']], '`aoEscolher` substitui a soma padrão')
    await ctx.close()
  }
  {
    const { ctx, p } = await abrir('criado')
    await p.getByText('2 no pedido', { exact: true }).waitFor()
    assert.equal(await linha(p, 'Pão de queijo').isDisabled(), true, 'pedido criado no alvo trava a soma')
    assert.equal(await p.locator('[role="img"][aria-label^="Somar "]').count(), 0)
    assert.equal(await p.getByRole('button', { name: /^Tirar uma unidade/ }).count(), 0)
    await ctx.close()
  }
  {
    // conversaId que não existe: não há conversa para somar, então o "+" fica desligado e nada é chamado.
    const { ctx, p } = await abrir('semAlvo')
    await linha(p, 'Pão de queijo').waitFor()
    assert.equal(await linha(p, 'Pão de queijo').isDisabled(), true, 'sem conversa de destino, o "+" não finge somar')
    await ctx.close()
  }
  {
    // só `pedido`, sem `conversaId` nem ações: contaria no pedido dado e somaria na selecionada. Agora fica desligado.
    const { ctx, p } = await abrir('so-pedido')
    await linha(p, 'Pão de queijo').waitFor()
    assert.equal(await linha(p, 'Pão de queijo').isDisabled(), true, 'só com `pedido`, o "+" não soma na selecionada')
    assert.deepEqual(await chamadas(p), [])
    await ctx.close()
  }
  assert.deepEqual(erros, [], 'erros de página')
  console.log('prova-3536-escolha-fora: o cardápio de escolha funciona fora do Atendimento')
} finally {
  await navegador.close()
}
