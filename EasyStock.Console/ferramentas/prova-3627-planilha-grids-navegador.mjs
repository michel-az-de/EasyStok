// #3627: o botão Excel de Pedidos e de Clientes baixa o filtro inteiro, não só a página da tela.
// Console real com HTTP controlado e paginado no servidor. Arquivos em .build/3627.
import assert from 'node:assert/strict'
import { mkdirSync, readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
import { lerZip, xmlBemFormado } from './apoio-3627-ler-xlsx.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5791'
const pasta = resolve(process.env.EVIDENCIAS_3627 ?? join(import.meta.dirname, '../.build/3627'))
mkdirSync(pasta, { recursive: true })

const PEDIDOS = Array.from({ length: 230 }, (_, i) => ({ id: `p${i + 1}`, numeroDoDia: i + 1, dataNumero: '2026-12-03', criadoEm: '2026-12-03T15:00:00Z',
  status: 'Entregue', total: 50 + i, clienteNome: `Cliente ${i + 1}`, canal: 'WhatsApp' }))
const CLIENTES = Array.from({ length: 45 }, (_, i) => ({ id: `c${i + 1}`, revisao: 1, nome: `Cliente ${String(i + 1).padStart(2, '0')}`, telefone: '', ativo: true,
  orderCount: 2, estagio: 'recorrente', emRisco: false, compras: 2, gastoTotal: 100, ticketMedio: 50, criadoEm: '2026-05-10T12:00:00Z', tags: [] }))

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []

async function abrir(hash, rotulo) {
  const contexto = await browser.newContext({ viewport: { width: 1440, height: 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', acceptDownloads: true })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: 'empresa', nome: 'Loja de teste' }, usuario: { id: 'dona', nome: 'Dona de teste' } })))
  const tamanhos = []
  const acoes = Object.fromEntries(['verPedidos', 'verCadastrosClientes', 'editarCadastrosClientes'].map((n) => [n, true]))
  // Responde fatiando pela página pedida, como a API.
  const pagina = (url, todos) => {
    const p = Number(url.searchParams.get('page') ?? 1), t = Number(url.searchParams.get('pageSize') ?? 20)
    tamanhos.push(t)
    return { data: todos.slice((p - 1) * t, p * t), meta: { total: todos.length, totalCount: todos.length, page: p, limit: t } }
  }
  await contexto.route('**/api/**', async (route) => {
    const url = new URL(route.request().url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['cadastros', 'pedidos', 'atendimento'].map((id) => ({ id, liberado: true })), acoes })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    if (path === '/api/pedidos') return route.fulfill({ json: pagina(url, PEDIDOS) })
    if (path === '/api/clientes') return route.fulfill({ json: pagina(url, CLIENTES) })
    return ok([], { meta: { totalCount: 0, total: 0, page: 1, limit: 20 } })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(12000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/${hash}`)
  const botao = page.getByRole('button', { name: rotulo })
  await botao.waitFor({ timeout: 30000 })
  await page.waitForFunction((r) => { const b = document.querySelector(`[aria-label="${r}"]`); return b && !b.disabled }, rotulo, { timeout: 30000 })
  const baixar = async (nome) => {
    const [download] = await Promise.all([page.waitForEvent('download'), botao.click()])
    const caminho = join(pasta, nome)
    await download.saveAs(caminho)
    const partes = lerZip(new Uint8Array(readFileSync(caminho)))
    for (const [parte, xml] of partes) if (parte.endsWith('.xml') || parte.endsWith('.rels')) xmlBemFormado(parte, xml)
    const textos = [...partes.get('xl/sharedStrings.xml').matchAll(/<t xml:space="preserve">([^<]*)<\/t>/g)].map((m) => m[1])
    return { sugerido: download.suggestedFilename(), textos, tabela: partes.get('xl/tables/table1.xml') }
  }
  return { page, botao, tamanhos, baixar }
}

async function caso(nome, rodar) {
  try { await rodar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0]}`) }
  for (const contexto of browser.contexts()) await contexto.close()
}

try {
  await caso('Pedidos: a planilha leva os 230 pedidos do filtro, não só os 20 da tela', async () => {
    const { page, botao, tamanhos, baixar } = await abrir('#/m/cadastros/pedidos', 'Exportar os pedidos do filtro para Excel')
    assert.equal(await botao.locator('svg').count(), 1, 'marca do Excel no botão')
    await page.screenshot({ path: join(pasta, 'botao-excel-pedidos.png'), clip: { x: 0, y: 0, width: 1440, height: 360 } })
    const { sugerido, textos, tabela } = await baixar('pedidos.xlsx')
    assert.match(sugerido, /^pedidos-\d{4}-\d{2}-\d{2}\.xlsx$/)
    assert.match(tabela, /ref="A4:L234"/)
    assert.ok(textos.includes('Cliente 1') && textos.includes('Cliente 230'), 'primeiro e último pedido do filtro')
    assert.ok(tamanhos.filter((t) => t === 200).length >= 2, `páginas de 200 na coleta: ${tamanhos}`)
  })

  await caso('Clientes: a planilha leva os 45 clientes do filtro', async () => {
    const { baixar, page } = await abrir('#/m/cadastros/clientes', 'Exportar os clientes do filtro para Excel')
    await page.screenshot({ path: join(pasta, 'botao-excel-clientes.png'), clip: { x: 0, y: 0, width: 1440, height: 360 } })
    const { sugerido, textos, tabela } = await baixar('clientes.xlsx')
    assert.match(sugerido, /^clientes-\d{4}-\d{2}-\d{2}\.xlsx$/)
    assert.match(tabela, /ref="A4:L49"/)
    assert.ok(textos.includes('Cliente 01') && textos.includes('Cliente 45'))
  })
} finally {
  await browser.close()
}

assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
if (falhas.length) { console.error(falhas.join('\n')); process.exit(1) }
console.log(`Prova #3627 dos grids no navegador: 2 casos ok. Evidências em ${pasta}`)
