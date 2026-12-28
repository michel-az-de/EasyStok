// #3627: o botão Excel do Cardápio baixa uma planilha com os pratos que a lista mostra (filtro e busca).
// Console real com HTTP controlado. Capturas e arquivos em .build/3627.
import assert from 'node:assert/strict'
import { mkdirSync, readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
import { lerZip, xmlBemFormado } from './apoio-3627-ler-xlsx.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const pasta = resolve(process.env.EVIDENCIAS_3627 ?? join(import.meta.dirname, '../.build/3627'))
mkdirSync(pasta, { recursive: true })
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const CARDAPIO = '/api/atendimento/comanda/cardapio'
const PRATOS = [
  { id: 'prato-a', nome: 'Nhoque ao pesto', categoria: 'Massas', preco: 42 },
  { id: 'prato-b', nome: 'Caldo de abóbora', categoria: 'Caldos', preco: 28.5, disponivel: false },
  { id: 'prato-c', nome: 'Lasanha da casa', categoria: 'Massas', preco: 58.9 },
  { id: 'prato-d', nome: 'Pudim arquivado', categoria: 'Sobremesas', preco: 12, arquivado: true },
]

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []

async function abrir(largura = 1280) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', acceptDownloads: true })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true, editarCardapio: true } })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (req.method() !== 'GET') return ok({})
    if (path === CARDAPIO) return ok({ itens: [] })
    if (path === `${CARDAPIO}/gestao`) return ok(PRATOS.map((p, i) => ({ cardapioItemId: p.id, nome: p.nome, preco: p.preco, linha: 'ParaServir', porcao: '500 g', categoria: p.categoria,
      fotoUrl: null, visivel: true, arquivado: p.arquivado === true, disponivel: p.disponivel ?? true, ordem: i + 1, pendencias: [] })))
    if (path === `${CARDAPIO}/secoes`) return ok([{ secaoId: 'sec-1', nome: 'Massas', ordem: 1, visivel: true, itens: 4 }])
    if (path === `${CARDAPIO}/secoes/migrar-categorias/previa`) return ok({ pratos: 0, categorias: [] })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(8000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/cardapio/itens`)
  await page.getByRole('group', { name: 'Filtrar pratos' }).waitFor({ timeout: 30000 })
  const botao = page.getByRole('button', { name: 'Exportar os pratos da lista para Excel' })
  const lista = () => page.locator('ol > li h3').allTextContents()
  // Baixa pelo botão e devolve os nomes dos pratos e a tabela do arquivo.
  const baixar = async (nome) => {
    const [download] = await Promise.all([page.waitForEvent('download'), botao.click()])
    const caminho = join(pasta, nome)
    await download.saveAs(caminho)
    const partes = lerZip(new Uint8Array(readFileSync(caminho)))
    for (const [parte, xml] of partes) if (parte.endsWith('.xml') || parte.endsWith('.rels')) xmlBemFormado(parte, xml)
    const textos = [...partes.get('xl/sharedStrings.xml').matchAll(/<t xml:space="preserve">([^<]*)<\/t>/g)].map((m) => m[1])
    const folha = partes.get('xl/worksheets/sheet1.xml')
    const pratos = [...folha.matchAll(/<c r="A(\d+)" s="\d+" t="s"><v>(\d+)<\/v><\/c>/g)].filter((m) => Number(m[1]) > 4).map((m) => textos[Number(m[2])])
    return { sugerido: download.suggestedFilename(), pratos, tabela: partes.get('xl/tables/table1.xml') }
  }
  return { contexto, page, botao, lista, baixar }
}

async function caso(nome, rodar) {
  try { await rodar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0]}`) }
  for (const contexto of browser.contexts()) await contexto.close()
}

try {
  await caso('o botão com a marca do Excel baixa todos os pratos da lista', async () => {
    const { page, botao, lista, baixar } = await abrir()
    await botao.waitFor()
    assert.equal(await botao.locator('svg').count(), 1, 'marca do Excel no botão')
    await page.locator('[data-exportar-excel]').scrollIntoViewIfNeeded()
    await page.screenshot({ path: join(pasta, 'botao-excel.png'), clip: { x: 0, y: 0, width: 1280, height: 360 } })
    const naTela = await lista()
    const { sugerido, pratos, tabela } = await baixar('cardapio-todos.xlsx')
    assert.match(sugerido, /^cardapio-\d{4}-\d{2}-\d{2}\.xlsx$/)
    assert.deepEqual(pratos, naTela)
    assert.match(tabela, new RegExp(`ref="A4:J${4 + naTela.length}"`))
  })

  await caso('com busca, a planilha leva só o recorte da tela', async () => {
    const { page, lista, baixar } = await abrir()
    await page.getByRole('searchbox', { name: 'Buscar prato, categoria ou porção' }).fill('massas')
    await page.waitForFunction(() => document.querySelectorAll('ol > li h3').length === 2)
    const naTela = await lista()
    const { pratos } = await baixar('cardapio-massas.xlsx')
    assert.deepEqual(pratos, naTela)
    assert.deepEqual([...pratos].sort(), ['Lasanha da casa', 'Nhoque ao pesto'])
  })

  await caso('sem prato na lista, o botão fica parado e diz por quê', async () => {
    const { page, botao } = await abrir()
    await page.getByRole('searchbox', { name: 'Buscar prato, categoria ou porção' }).fill('nada com esse nome')
    await page.getByText('Nenhum prato encontrado').waitFor()
    assert.equal(await botao.isDisabled(), true)
    assert.notEqual(await botao.getAttribute('title'), 'Nenhum prato na lista para exportar.', 'o motivo não vira title (#4026): o title é o do BotaoExcel')
    const descrito = await botao.getAttribute('aria-describedby')
    assert.ok(descrito && !descrito.includes(' '), 'um aria-describedby só (#4026)')
    assert.equal(await page.locator(`[id="${descrito}"]`).innerText(), 'Nenhum prato na lista para exportar.', 'o motivo está à vista')
  })

  const abrirMenu = (page) => page.getByRole('button', { name: 'Mais opções da tela' }).click()
  await caso('no menu do celular o motivo fica escrito na linha', async () => {
    const { page, botao } = await abrir(390)
    await page.getByRole('searchbox', { name: 'Buscar prato, categoria ou porção' }).fill('nada com esse nome')
    await page.getByText('Nenhum prato encontrado').waitFor()
    await abrirMenu(page)
    await botao.waitFor()
    await page.getByRole('dialog').getByText('Nenhum prato na lista para exportar.').waitFor({ timeout: 3000 })
  })

  await caso('no menu do celular o erro fica no fluxo, abaixo do botão', async () => {
    const { page, botao } = await abrir(390)
    await page.route('**/planilha/baixarPlanilha.js*', (r) => r.abort())
    await abrirMenu(page)
    await botao.click()
    const erro = page.getByRole('dialog').getByRole('alert')
    await erro.waitFor()
    assert.equal(await erro.evaluate((e) => getComputedStyle(e).position), 'static')
  })

  await caso('menu já fechado não rouba o foco quando o arquivo fica pronto', async () => {
    const { page, botao } = await abrir(390)
    let soltar; const espera = new Promise((r) => { soltar = r })
    await page.route('**/planilha/baixarPlanilha.js*', async (r) => { await espera; await r.continue() })
    await abrirMenu(page)
    await botao.click()
    await page.keyboard.press('Escape')
    assert.equal(await page.getByRole('button', { name: 'Mais opções da tela' }).getAttribute('aria-busy'), 'true', 'fechado, o ⋮ avisa que o arquivo está sendo gerado')
    const busca = page.getByRole('searchbox', { name: 'Buscar prato, categoria ou porção' })
    await busca.click()
    const baixou = page.waitForEvent('download')
    soltar(); await baixou
    // O ⋮ deixa de estar ocupado quando a geração acaba: só então vale dizer que o foco não saiu da busca.
    await page.locator('button[aria-label="Mais opções da tela"]:not([aria-busy])').waitFor()
    await page.evaluate(() => new Promise((ok) => requestAnimationFrame(() => requestAnimationFrame(ok))))
    assert.equal(await busca.evaluate((e) => e === document.activeElement), true, 'o foco continua na busca')
  })

  await caso('falha com o menu já fechado aparece sob o ⋮ e some quando ele abre', async () => {
    const { page, botao } = await abrir(390)
    let soltar; const espera = new Promise((r) => { soltar = r })
    await page.route('**/planilha/baixarPlanilha.js*', async (r) => { await espera; await r.abort() })
    await abrirMenu(page)
    await botao.click()
    await page.keyboard.press('Escape')
    await page.getByRole('dialog').waitFor({ state: 'detached' })
    soltar()
    const aviso = page.locator('header').getByRole('alert')
    await aviso.waitFor({ timeout: 3000 })
    assert.equal(await page.getByRole('dialog').count(), 0, 'o menu não reabre')
    assert.ok(await aviso.evaluate((e) => { const r = e.getBoundingClientRect(), b = e.closest('header').getBoundingClientRect(); return r.left >= 0 && r.right <= innerWidth && r.top >= b.top + 40 && r.top <= b.bottom + 8 }), 'o aviso cabe na janela, logo abaixo da barra')
    assert.doesNotMatch(await aviso.innerText(), /fetch|module|http/i, 'a falha técnica não vai para a tela')
    await abrirMenu(page)
    assert.equal(await aviso.count(), 0, 'abrir o menu limpa o aviso')
  })

  await caso('na barra, a falha pode ser fechada e o foco volta ao botão', async () => {
    const { page, botao } = await abrir()
    await page.route('**/planilha/baixarPlanilha.js*', (r) => r.abort())
    await botao.click()
    const aviso = page.locator('header').getByRole('alert')
    await aviso.waitFor()
    assert.match(await aviso.innerText(), /^Não foi possível gerar a planilha\./)
    await aviso.getByRole('button', { name: 'Fechar aviso' }).click()
    assert.equal(await aviso.count(), 0)
    assert.equal(await botao.evaluate((e) => e === document.activeElement), true, 'o foco volta ao Excel')
  })
} finally {
  await browser.close()
}

assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
if (falhas.length) { console.error(falhas.join('\n')); process.exit(1) }
console.log(`Prova #3627 no navegador: 8 casos ok. Evidências em ${pasta}`)
