/* eslint-disable no-console */
// #3546: abrir o Banco de imagens pede o acervo uma vez só. Monta o componente real (AbaAcervo), sem StrictMode
// (como no build), com respostas HTTP controladas, e conta as leituras: na abertura, em cada filtro, na busca, na
// paginação, no "Atualizar acervo" e depois de uma primeira busca que falhou.
// Uso: node ferramentas/prova-3546-acervo-uma-busca.mjs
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
const temporarios = resolve(pastaConsole, '.build/3546')
mkdirSync(temporarios, { recursive: true })

// Folga acima dos 300 ms que a aba espera antes de aplicar busca e filtros.
const ASSENTAR = 800
const LISTAS = ['imagens', 'solicitacoes', 'briefings', 'cobertura', 'usos', 'gestao']
const itens = [{ cardapioItemId: 'prato-1', nome: 'Prato de prova', porcao: '500 g', categoria: 'Massas', visivel: true, arquivado: false, porcoes: 0, fotoUrl: null }]
// 60 imagens enchem a página e liberam o "Próxima".
const imagens = Array.from({ length: 60 }, (_, i) => ({ id: `imagem-${i}`, titulo: `Imagem de prova ${i + 1}`, origem: 'Fotografia', formato: '4:5', itensJson: '[]', sha256: 'fixture-local', aprovadoEm: null }))
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=', 'base64')

writeFileSync(join(temporarios, 'acervo.html'), '<!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"></head><body><div id="root"></div><script type="module" src="/.build/3546/acervo.jsx"></script></body></html>')
writeFileSync(join(temporarios, 'acervo.jsx'), `import React from 'react'; import { createRoot } from 'react-dom/client'; import { AbaAcervo } from '/src/features/gestao/acervo/AbaAcervo.jsx'; import '/src/estilos/base.css'; createRoot(document.getElementById('root')).render(<main style={{ height: '100%', overflowY: 'auto', padding: 24 }}><AbaAcervo /></main>);`)

const falhas = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }
const erros = []
const navegador = await chromium.launch({ headless: true })

async function abrir({ falharPrimeira = false } = {}) {
  const contexto = await navegador.newContext({ viewport: { width: 1280, height: 900 }, reducedMotion: 'reduce' })
  const leituras = Object.fromEntries(LISTAS.map((nome) => [nome, []]))
  await contexto.addInitScript(() => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-local', expiraEm: Date.now() + 3600000, empresa: { id: 'prova' }, usuario: { id: 'prova' } }))
    // Quantas vezes o esqueleto dos originais entrou na tela.
    window.esqueletos = 0
    let visivel = false
    new MutationObserver(() => {
      const agora = document.documentElement.textContent.includes('Carregando acervo…')
      if (agora && !visivel) window.esqueletos++
      visivel = agora
    }).observe(document, { childList: true, subtree: true, characterData: true })
  })
  await contexto.route((url) => url.pathname.startsWith('/api/'), (rota) => {
    const url = new URL(rota.request().url())
    if (rota.request().method() !== 'GET') { erros.push(`escrita inesperada em ${url.pathname}`); return rota.abort() }
    if (url.pathname.endsWith('/miniatura')) return rota.fulfill({ contentType: 'image/png', body: PNG })
    const nome = url.pathname.split('/').pop()
    leituras[nome]?.push(url.searchParams)
    if (falharPrimeira && nome === 'imagens' && leituras.imagens.length === 1) return rota.fulfill({ status: 503, json: { error: { code: 'INDISPONIVEL', message: 'Acervo fora do ar.' } } })
    const data = nome === 'imagens' ? imagens : nome === 'gestao' ? itens : []
    return rota.fulfill({ json: { data } })
  })
  const pagina = await contexto.newPage()
  pagina.on('pageerror', (erro) => erros.push(erro.message))
  await pagina.goto(`${origem}/.build/3546/acervo.html`, { timeout: 90000 })
  return { contexto, pagina, leituras }
}

const cartao = (pagina) => pagina.getByRole('button', { name: /Imagem de prova 60/ })
const contagem = (leituras) => LISTAS.map((nome) => `${nome} ${leituras[nome].length}`).join(', ')

try {
  {
    const { contexto, pagina, leituras } = await abrir()
    await cartao(pagina).waitFor({ timeout: 60000 })
    await pagina.waitForTimeout(ASSENTAR)
    cobrar(LISTAS.every((nome) => leituras[nome].length === 1), `abertura: cada lista pedida uma vez (${contagem(leituras)})`)
    const esqueletos = await pagina.evaluate(() => window.esqueletos)
    cobrar(esqueletos === 1, `abertura: esqueleto dos originais só uma vez (${esqueletos})`)

    // Faz a ação, espera assentar e confere quantas buscas de imagens saíram e com quais parâmetros.
    const buscar = async (onde, acao, esperado) => {
      const antes = leituras.imagens.length
      await acao()
      if (esperado) for (let i = 0; i < 100 && leituras.imagens.length === antes; i++) await pagina.waitForTimeout(100)
      await pagina.waitForTimeout(ASSENTAR)
      await cartao(pagina).waitFor()
      const novas = leituras.imagens.slice(antes)
      const consulta = novas.at(-1)
      const certa = esperado ? novas.length === 1 && Object.entries(esperado).every(([k, v]) => (consulta.get(k) ?? '') === v) : novas.length === 0
      cobrar(certa, `${onde}: ${novas.length} busca(s) ${novas.map(String).join(' | ')}`)
    }
    const filtro = (titulo) => pagina.getByLabel(titulo, { exact: true }) // o rótulo passou a ser irmão do campo (barra de filtros)
    const campo = pagina.getByLabel('Buscar em todo o acervo')
    const botao = (nome) => pagina.getByRole('button', { name: nome, exact: true })
    // Digitação cronometrada dentro da página: a pausa de 40 ms vence sempre antes dos 300 ms da aba, mesmo em
    // máquina lenta (entre duas chamadas do Playwright não há essa garantia).
    const digitar = (...valores) => campo.evaluate(async (e, lista) => {
      const gravar = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set
      for (const valor of lista) {
        gravar.call(e, valor)
        e.dispatchEvent(new Event('input', { bubbles: true }))
        await new Promise((ok) => setTimeout(ok, 40))
      }
    }, valores)
    const naPagina = async (n) => cobrar(await pagina.getByText(`Página ${n}`, { exact: true }).isVisible(), `está na página ${n}`)

    for (const [titulo, parametro, valor] of [['Origem da imagem', 'origem', 'IA'], ['Natureza da imagem', 'natureza', 'Produto'], ['Formato da imagem', 'formato', '4:5'], ['Produto vinculado', 'itemId', 'prato-1'], ['Uso confirmado', 'canal', 'site']]) {
      await buscar(`filtro ${titulo}`, () => filtro(titulo).selectOption(valor), { [parametro]: valor, pagina: '0' })
      await buscar(`filtro ${titulo} em Todos`, () => filtro(titulo).selectOption(''), { [parametro]: '', pagina: '0' })
    }
    await buscar('digitar a busca', () => digitar('m', 'ma', 'mas', 'mass', 'massa'), { busca: 'massa', pagina: '0' })
    await buscar('limpar a busca', () => campo.fill(''), { busca: '', pagina: '0' })
    await buscar('digitar e apagar antes dos 300 ms', () => digitar('x', ''), null)
    await buscar('Próxima', () => botao('Próxima').click(), { pagina: '1' })
    await naPagina(2)
    await buscar('digitar e apagar na página 2', () => digitar('x', ''), null)
    await naPagina(2)
    await buscar('Anterior', () => botao('Anterior').click(), { pagina: '0' })
    await buscar('Próxima de novo', () => botao('Próxima').click(), { pagina: '1' })
    await buscar('filtrar na página 2', () => filtro('Origem da imagem').selectOption('Canva'), { origem: 'Canva', pagina: '0' })
    await naPagina(1)
    await buscar('Atualizar acervo mantém o filtro', () => botao('Atualizar acervo').click(), { origem: 'Canva', pagina: '0' })
    await contexto.close()
  }
  {
    const { contexto, pagina, leituras } = await abrir({ falharPrimeira: true })
    const repetir = pagina.getByRole('button', { name: 'Tentar de novo' })
    await repetir.waitFor({ timeout: 60000 })
    await pagina.waitForTimeout(ASSENTAR)
    cobrar(leituras.imagens.length === 1 && await repetir.isVisible() && await pagina.getByRole('alert').isVisible(), `falha na primeira busca: erro fica na tela, sem repetir sozinho (${leituras.imagens.length} busca(s))`)
    if (await repetir.isVisible()) await repetir.click()
    await cartao(pagina).waitFor()
    cobrar(leituras.imagens.length === 2 && await pagina.getByRole('alert').count() === 0, `"Tentar de novo" recupera (${leituras.imagens.length} buscas)`)
    await contexto.close()
  }
  cobrar(erros.length === 0, `sem erro de JavaScript nem escrita inesperada ${erros.join(' | ')}`)
} finally {
  await navegador.close()
  await servidorDemo?.close()
}
if (falhas.length) { console.log(`\n${falhas.length} falha(s)`); process.exit(1) }
console.log('\nprova-3546 verde')
