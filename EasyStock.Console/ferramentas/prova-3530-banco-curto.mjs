/* eslint-disable no-console */
// #3530: Banco de imagens curto. Monta o componente real (AbaAcervo) com respostas HTTP controladas e a massa de
// produção: 43 produtos x 4 canais, 24 fotos (um prato arquivado e um oculto) e 9 imagens no acervo.
// Cobra a altura a 390x800 e 1912x914, alvos de toque, o selo longe do ampliar e a cobertura recolhida por produto.
// Uso: node ferramentas/prova-3530-banco-curto.mjs
import { createRequire } from 'node:module'
import { mkdirSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'

const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const pastaConsole = resolve(import.meta.dirname, '..')
let servidorDemo = null
if (!process.env.CONSOLE_DEMO_URL) {
  delete process.env.VITE_FONTE_DADOS
  const { createServer } = await import('vite')
  servidorDemo = await createServer({ root: pastaConsole, logLevel: 'silent', server: { host: '127.0.0.1', port: 0, strictPort: false } })
  await servidorDemo.listen()
}
const origem = process.env.CONSOLE_DEMO_URL ?? servidorDemo.resolvedUrls.local[0].replace(/\/$/, '')
const temporarios = resolve(pastaConsole, '.build/3530')
mkdirSync(temporarios, { recursive: true })

// Altura do conteúdo medida nesta prova antes da mudança (base b52ffa16d): 11570 px a 1912x914 e 58748 px a 390x800.
const ALTURA_ANTES_1912 = 11570
// 15 telas de 800 px no telefone.
const TETO_390 = 15 * 800

const receitas = ['Lasanha Bolonhesa Clássica', 'Talharim', 'Fettuccine', 'Ravioli de Limão Siciliano e Mussarela', 'Ravioli de Ricota e Espinafre',
  'Ravioli de Abóbora e Alho-Poró', 'Ravioli Tricolore de Peito de Peru Defumado', 'Molho Pomodoro']
const prato = (n, extra) => ({ cardapioItemId: `prato-${n}`, porcao: '500 g', categoria: 'Massas', visivel: true, arquivado: false, porcoes: 0, fotoUrl: `/fotos-prova/${n}.png`, ...extra })
const itens = [
  ...receitas.flatMap((r, i) => ['250 g', '500 g'].map((porcao, j) => prato(i * 2 + j, { nome: `${r} ${porcao}`, porcao }))),
  ...Array.from({ length: 16 }, (_, i) => prato(16 + i, { nome: `Prato da casa ${i + 1} com molho de tomates assados`, arquivado: i === 0, visivel: i !== 1 })),
  ...Array.from({ length: 11 }, (_, i) => prato(32 + i, { nome: `Prato sem foto ${i + 1}`, fotoUrl: null })),
]
const pendentesPorCanal = { site: ['1:1', '3:2', '16:9'], instagram: ['4:5', '9:16'], whatsapp: ['1:1', '4:5'], impressao: ['livre'] }
// prato-3 só falta em dois canais; prato-42 não falta em nenhum e sai de "Só o que falta".
const completos = { 'prato-3': ['site', 'impressao'], 'prato-42': Object.keys(pendentesPorCanal) }
const cobertura = itens.flatMap((i) => Object.entries(pendentesPorCanal).map(([canal, pendentes]) => [canal, completos[i.cardapioItemId]?.includes(canal) ? [] : pendentes]).map(([canal, formatosPendentes]) => ({
  itemId: i.cardapioItemId, canal, nome: i.nome, adequadas: 0, candidatas: 0, fotografias: 0, geradas: 0, comunicacoes: 0, total: 0,
  fotosNoCardapio: i.fotoUrl ? 1 : 0, formatosPendentes, pendentes: 0,
})))
const imagens = Array.from({ length: 9 }, (_, i) => ({ id: `imagem-${i}`, titulo: `Imagem de prova ${i + 1}`, origem: 'Fotografia', formato: '4:5', itensJson: '[]', sha256: 'fixture-local', aprovadoEm: i ? null : '2026-11-30T12:00:00Z' }))
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=', 'base64')

// Margens do módulo na aplicação: trilho e menu lateral na mesa larga, respiro no telefone.
writeFileSync(join(temporarios, 'banco.html'), '<!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"></head><body><div id="root"></div><script type="module" src="/.build/3530/banco.jsx"></script></body></html>')
writeFileSync(join(temporarios, 'banco.jsx'), `import React from 'react'; import { createRoot } from 'react-dom/client'; import { AbaAcervo } from '/src/features/gestao/acervo/AbaAcervo.jsx'; import '/src/estilos/base.css'; const largo = innerWidth > 759; createRoot(document.getElementById('root')).render(<main style={{ position: 'absolute', top: 0, bottom: 0, left: largo ? 312 : 21, right: largo ? 20 : 21, overflowY: 'auto' }}><AbaAcervo /></main>);`)

const falhas = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }
const erros = []
const navegador = await chromium.launch({ headless: true })

async function abrir(viewport, { semCapa = false } = {}) {
  const contexto = await navegador.newContext({ viewport, reducedMotion: 'reduce', hasTouch: viewport.width <= 759 })
  const gravacoes = []
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-local', expiraEm: Date.now() + 3600000, empresa: { id: 'prova' }, usuario: { id: 'prova' } })))
  await contexto.route((url) => url.pathname.startsWith('/fotos-prova/'), (rota) => rota.fulfill({ contentType: 'image/png', body: PNG }))
  await contexto.route((url) => url.pathname.startsWith('/api/'), async (rota) => {
    // Busca sem resultado; a volta sem busca demora, como numa conexão lenta.
    const buscou = rota.request().url().includes('zzz')
    if (rota.request().url().includes('/api/acervo/imagens?') || rota.request().url().endsWith('/api/acervo/imagens')) await new Promise((ok) => setTimeout(ok, 400))
    const caminho = new URL(rota.request().url()).pathname
    if (rota.request().method() === 'POST' && caminho === '/api/acervo/briefings') { gravacoes.push(rota.request().postDataJSON()); return rota.fulfill({ json: { data: { versao: 1 } } }) }
    if (rota.request().method() !== 'GET') { erros.push(`escrita inesperada em ${caminho}`); return rota.abort() }
    if (caminho.endsWith('/miniatura')) return rota.fulfill({ contentType: 'image/png', body: PNG })
    // Na cena sem capa só um prato tem formato faltando, para ler o título no singular.
    const daCobertura = semCapa ? cobertura.map((c) => (c.itemId === 'prato-2' ? c : { ...c, formatosPendentes: [] })) : cobertura
    const daCena = semCapa ? itens.map((i) => ({ ...i, fotoUrl: null })) : itens
    const data = caminho === '/api/acervo/imagens' ? (buscou ? [] : imagens) : caminho === '/api/acervo/cobertura' ? daCobertura : caminho.endsWith('/cardapio/gestao') ? daCena : []
    return rota.fulfill({ json: { data } })
  })
  const pagina = await contexto.newPage()
  pagina.on('pageerror', (erro) => erros.push(erro.message))
  await pagina.goto(`${origem}/.build/3530/banco.html`, { timeout: 90000 })
  await pagina.getByRole('button', { name: /Imagem de prova 9/ }).waitFor({ timeout: 60000 })
  if (!semCapa) await pagina.getByRole('region', { name: 'Fotos do cardápio' }).getByRole('article').nth(23).waitFor()
  await pagina.evaluate(() => document.fonts.ready)
  // Polimento: "Fotos por canal" abre recolhida; abre aqui para medir o mesmo de antes.
  const secao = pagina.getByRole('region', { name: 'Fotos por canal e produção assistida' }).locator('details').first()
  cobrar(!await secao.evaluate((e) => e.open), `${viewport.width}: "Fotos por canal" começa recolhida`)
  await secao.locator(':scope > summary').click()
  await pagina.waitForTimeout(300)
  return { contexto, pagina, gravacoes }
}

const medir = (pagina) => pagina.evaluate(() => {
  const main = document.querySelector('main')
  const caixa = (e) => e.getBoundingClientRect()
  const todos = (s) => [...main.querySelectorAll(s)]
  const colunas = (lista) => new Set(lista.map((e) => Math.round(caixa(e).left))).size
  const fotos = // Polimento: a seção virou Secao, nomeada pelo título (aria-labelledby).
    [...main.querySelectorAll('section[aria-labelledby]')].find((s) => document.getElementById(s.getAttribute('aria-labelledby'))?.textContent.startsWith('Fotos do cardápio'))
  const producao = main.querySelector('[aria-label="Fotos por canal e produção assistida"]')
  const originais = todos('button[aria-pressed]').filter((e) => e.textContent.includes('Imagem de prova'))
  const menor = (lista) => Math.floor(Math.min(...lista.flatMap((e) => [caixa(e).width, caixa(e).height])) + 0.5)
  const cruza = (a, b) => a.left < b.right && b.left < a.right && a.top < b.bottom && b.top < a.bottom
  const selos = [...fotos.querySelectorAll('article span')].filter((e) => ['Produto arquivado', 'Oculto no cardápio'].includes(e.textContent))
  const sonda = main.appendChild(document.createElement('span')); sonda.style.fontSize = 'var(--t-micro)'
  const micro = parseFloat(getComputedStyle(sonda).fontSize); sonda.remove()
  const textos = todos('*').filter((e) => caixa(e).height > 0 && [...e.childNodes].some((n) => n.nodeType === 3 && n.textContent.trim()))
  const grupos = todos('details[data-produto]')
  const limite = caixa(main).left + main.clientWidth + 1
  return {
    altura: main.scrollHeight, alturaFotos: Math.round(caixa(fotos).height), alturaCobertura: Math.round(caixa(producao).height),
    sobra: Math.max(main.scrollWidth - main.clientWidth, document.documentElement.scrollWidth - document.documentElement.clientWidth),
    fora: todos('*').filter((e) => caixa(e).width > 1 && caixa(e).right > limite).length,
    cartoesDeFoto: fotos.querySelectorAll('article').length, colunasFotos: colunas([...fotos.querySelectorAll('article')]),
    colunasOriginais: colunas(originais), originais: originais.length,
    ampliar: menor([...fotos.querySelectorAll('a[aria-label^="Abrir foto de"]')]),
    trocar: menor([...fotos.querySelectorAll('button[aria-label^="Trocar a foto de"]')]),
    tamanhos: menor([...fotos.querySelectorAll('[role="group"] button')]),
    selos: selos.length,
    selosSobrepostos: selos.filter((s) => cruza(caixa(s), caixa(s.parentElement.querySelector('a')))).length,
    selosFora: selos.filter((s) => { const a = caixa(s), m = caixa(s.parentElement); return a.left < m.left || a.right > m.right + 0.5 || a.top < m.top || a.bottom > m.bottom + 0.5 }).length,
    grupos: grupos.length, abertos: grupos.filter((g) => g.open).length, colunasGrupos: colunas(grupos),
    resumo: grupos.length ? Math.floor(Math.min(...grupos.map((g) => caixa(g.querySelector('summary')).height)) + 0.5) : 0,
    fonte: Math.min(...textos.map((e) => parseFloat(getComputedStyle(e).fontSize))), micro,
  }
})

async function conferirTela(m, onde) {
  console.log(`MEDIDA ${onde}: altura ${m.altura} px (fotos ${m.alturaFotos}, cobertura ${m.alturaCobertura})`)
  cobrar(m.sobra <= 0 && m.fora === 0, `${onde}: sem rolagem de lado (sobra ${m.sobra} px, ${m.fora} elementos fora)`)
  cobrar(m.cartoesDeFoto === 24 && m.originais === 9, `${onde}: 24 fotos e 9 originais na tela (${m.cartoesDeFoto} e ${m.originais})`)
  cobrar(m.grupos === 42 && m.abertos === 0, `${onde}: 42 produtos recolhidos (${m.grupos} grupos, ${m.abertos} abertos)`)
  cobrar(m.selos === 2 && m.selosSobrepostos === 0 && m.selosFora === 0, `${onde}: 2 selos na foto sem cobrir o ampliar (${m.selos}, ${m.selosSobrepostos} sobrepostos, ${m.selosFora} fora)`)
  cobrar(m.fonte >= m.micro - 0.01, `${onde}: menor fonte ${m.fonte} px (mínimo ${m.micro})`)
}

try {
  for (const viewport of [{ width: 390, height: 800 }, { width: 1912, height: 914 }]) {
    const onde = `${viewport.width}x${viewport.height}`
    const estreito = viewport.width <= 759
    const { contexto, pagina, gravacoes } = await abrir(viewport)
    const m = await medir(pagina)
    await conferirTela(m, onde)
    await pagina.screenshot({ path: join(temporarios, `${viewport.width}.png`) })
    if (estreito) {
      cobrar(m.altura <= TETO_390, `${onde}: até 15 telas (${(m.altura / 800).toFixed(1)} telas, ${m.altura} px)`)
      cobrar(m.colunasFotos === 2 && m.colunasOriginais === 2, `${onde}: fotos e originais em 2 colunas (${m.colunasFotos} e ${m.colunasOriginais})`)
      cobrar(m.ampliar >= 48 && m.trocar >= 48 && m.tamanhos >= 48, `${onde}: alvos ampliar ${m.ampliar}, trocar ${m.trocar}, porção ${m.tamanhos} px (mínimo 48)`)
      cobrar(m.resumo >= 48, `${onde}: resumo do produto com ${m.resumo} px (mínimo 48)`)
    } else {
      cobrar(m.altura <= ALTURA_ANTES_1912 / 2, `${onde}: até metade da altura anterior (${m.altura} de ${ALTURA_ANTES_1912} px)`)
      cobrar(m.colunasGrupos >= 3, `${onde}: produtos em ${m.colunasGrupos} colunas (mínimo 3)`)
    }
    if (m.grupos) {
      const regiao = pagina.getByRole('region', { name: 'Fotos por canal e produção assistida' })
      const titulo = async () => (await regiao.locator('details > summary').first().innerText()).replace(/\s+/g, ' ')
      cobrar(await titulo() === 'Fotos por canal 42 pratos com formato faltando', `${onde}: título conta só quem tem formato faltando (${await titulo()})`)
      const soFalta = regiao.getByLabel('Só o que falta')
      await soFalta.uncheck()
      cobrar(await regiao.locator('details[data-produto]').count() === 43 && await titulo() === 'Fotos por canal 42 pratos com formato faltando', `${onde}: sem "Só o que falta" a contagem não vira o total (${await titulo()})`)
      await regiao.getByLabel('Canal de uso').selectOption({ label: 'WhatsApp' })
      cobrar(await titulo() === 'Fotos por canal 42 pratos com formato faltando', `${onde}: escolher um canal não muda o que o título conta (${await titulo()})`)
      await regiao.getByLabel('Canal de uso').selectOption({ label: 'Todos' })
      await soFalta.check()
      const parcial = (await regiao.locator('details[data-produto="prato-3"] > summary').innerText()).replace(/\s+/g, ' ')
      cobrar(parcial.includes('Falta: Instagram, WhatsApp'), `${onde}: com parte dos canais o texto visível diz quais (${parcial})`)
      const grupo = (n) => regiao.locator(`details[data-produto="prato-${n}"]`)
      const aberto = (n) => grupo(n).evaluate((e) => e.open)
      const assentar = () => pagina.waitForTimeout(250)
      const resumo = (await grupo(1).locator('summary').innerText()).replace(/\s+/g, ' ')
      // Polimento: com tudo pendente o texto visível diz "todos os canais".
      cobrar(['Lasanha Bolonhesa Clássica 500 g', 'Falta: todos os canais'].every((t) => resumo.includes(t)), `${onde}: resumo traz nome e canais pendentes (${resumo})`)
      await grupo(1).locator('summary').focus()
      await pagina.keyboard.press('Enter')
      await assentar()
      cobrar(await aberto(1), `${onde}: resumo abre com Enter`)
      const larguras = await grupo(1).evaluate((e) => [e.getBoundingClientRect().width, e.parentElement.getBoundingClientRect().width])
      cobrar(larguras[0] >= larguras[1] - 1, `${onde}: aberto ocupa a linha inteira (${Math.round(larguras[0])} de ${Math.round(larguras[1])} px)`)
      const cartoes = await grupo(1).evaluate((e) => {
        const caixa = e.getBoundingClientRect(), todos = [...e.querySelectorAll('article')].map((a) => a.getBoundingClientRect())
        return { usado: Math.max(...todos.map((c) => c.right)) - caixa.left, linha: caixa.width, maior: Math.max(...todos.map((c) => c.width)) }
      })
      cobrar(cartoes.usado >= cartoes.linha - 8 && cartoes.maior <= 481, `${onde}: cartões do aberto aproveitam a linha (${Math.round(cartoes.usado)} de ${Math.round(cartoes.linha)} px, maior ${Math.round(cartoes.maior)})`)
      const botoes = grupo(1).getByRole('button', { name: 'Preparar briefing' })
      const dados = await grupo(1).innerText()
      cobrar(await botoes.count() === 4 && ['0 com uso confirmado', '0 fotos reais', '1 fotos no cardápio atual', 'Falta confirmar: 4:5, 9:16', 'Prova física'].every((t) => dados.includes(t)), `${onde}: dados e 4 "Preparar briefing" no grupo aberto`)
      const alvo = Math.round((await botoes.first().boundingBox()).height)
      cobrar(alvo >= (estreito ? 48 : 36), `${onde}: "Preparar briefing" com ${alvo} px`)
      await pagina.screenshot({ path: join(temporarios, `${viewport.width}-aberto.png`) })
      const comAberto = await medir(pagina)
      cobrar(comAberto.sobra <= 0 && comAberto.fora === 0, `${onde}: grupo aberto sem rolagem de lado`)
      await botoes.nth(1).click()
      const janela = pagina.getByRole('dialog')
      await janela.getByRole('checkbox', { name: /Imagem de prova 1/ }).check()
      await janela.getByLabel('Finalidade').fill('Postagem da semana')
      await janela.getByLabel('Prompt desta versão').fill('Prato servido à mesa')
      await janela.getByRole('button', { name: 'Salvar briefing' }).click()
      await regiao.getByText('Briefing v1 salvo').waitFor()
      await assentar()
      cobrar(gravacoes.length === 1 && gravacoes[0].itemId === 'prato-1' && gravacoes[0].canal === 'instagram', `${onde}: briefing gravado do produto e canal do cartão`)
      cobrar(await aberto(1), `${onde}: grupo segue aberto depois de salvar`)
      const filtro = regiao.getByLabel('Prato', { exact: true })
      await filtro.selectOption('prato-2')
      await assentar()
      cobrar(await titulo() === 'Fotos por canal 42 pratos com formato faltando', `${onde}: escolher um prato não muda o que o título conta (${await titulo()})`)
      cobrar(await regiao.locator('details[data-produto]').count() === 1 && await aberto(2), `${onde}: filtro de produto mostra só ele, já aberto`)
      await filtro.selectOption('')
      await assentar()
      cobrar(await aberto(1) && await aberto(2), `${onde}: grupo que saiu do filtro volta aberto`)
      await grupo(1).locator('summary').focus()
      await pagina.keyboard.press('Space')
      await assentar()
      cobrar(!await aberto(1) && await aberto(2), `${onde}: fecha com Espaço e continua fechado`)
    }
    await contexto.close()
  }
  {
    // Busca sem resultado e campo limpo: a barra não pode sumir enquanto a resposta sem busca não chega.
    const { contexto, pagina } = await abrir({ width: 1912, height: 914 })
    const campo = pagina.getByRole('searchbox', { name: 'Buscar em todo o acervo' })
    await campo.fill('zzz')
    await pagina.getByText('Nenhuma imagem nos filtros selecionados.').waitFor()
    await campo.evaluate((e) => {
      window.sumiu = false
      new MutationObserver(() => { if (!e.isConnected || document.body.textContent.includes('Nenhuma imagem no banco ainda')) window.sumiu = true }).observe(document.body, { childList: true, subtree: true, characterData: true })
    })
    await campo.fill('')
    await pagina.getByRole('button', { name: /Imagem de prova 9/ }).waitFor()
    cobrar(!await pagina.evaluate(() => window.sumiu), 'limpar a busca: campo segue montado e sem o vazio do banco')
    cobrar(await pagina.evaluate(() => document.activeElement?.getAttribute('type') === 'search'), 'limpar a busca: o foco fica na busca')
    await contexto.close()
  }
  {
    const { contexto, pagina } = await abrir({ width: 390, height: 800 }, { semCapa: true })
    cobrar(await pagina.getByText('Os produtos ainda não têm foto de capa.').count() === 1, 'sem nenhuma capa, "Fotos do cardápio" diz o motivo')
    const umSo = (await pagina.getByRole('region', { name: 'Fotos por canal e produção assistida' }).locator('details > summary').first().innerText()).replace(/\s+/g, ' ')
    cobrar(umSo === 'Fotos por canal 1 prato com formato faltando', `singular na contagem (${umSo})`)
    await contexto.close()
  }
  cobrar(erros.length === 0, `sem erro de JavaScript nem escrita inesperada ${erros.join(' | ')}`)
} finally {
  await navegador.close()
  await servidorDemo?.close()
}
if (falhas.length) { console.log(`\n${falhas.length} falha(s)`); process.exit(1) }
console.log('\nprova-3530 verde')
