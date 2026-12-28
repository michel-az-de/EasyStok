// #3510: filtro e contador "Alérgenos a informar" no Cardápio. Console real com HTTP controlado
// (sem chamada à loja). Capturas em .build/3510/prints.
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const pasta = resolve(process.env.EVIDENCIAS_3510 ?? join(import.meta.dirname, '../.build/3510/prints'))
mkdirSync(pasta, { recursive: true })
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const CARDAPIO = '/api/atendimento/comanda/cardapio'
const PRATOS = [
  { id: 'prato-a', nome: 'Nhoque ao pesto', categoria: 'Massas', alergenos: null },
  { id: 'prato-b', nome: 'Caldo de abóbora', categoria: 'Caldos', alergenos: '   ' },
  { id: 'prato-c', nome: 'Lasanha da casa', categoria: 'Massas', alergenos: 'Contém trigo, leite' },
  { id: 'prato-d', nome: 'Molho fora do site', categoria: 'Massas', alergenos: '', visivel: false },
  { id: 'prato-e', nome: 'Pudim arquivado', categoria: 'Massas', alergenos: '', arquivado: true },
]

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []

async function abrir(hash, { largura = 1280, presa = false, quebrada = null } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: largura < 700 ? 800 : 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const pratos = PRATOS.map((p) => ({ visivel: true, arquivado: false, ...p }))
  let soltar = () => {}
  const trava = presa ? new Promise((ok) => { soltar = ok }) : Promise.resolve()
  const estado = { quebrada, trava, leituras: [], listas: 0, acoes: [] }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true, editarCardapio: true } })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    const prato = pratos.find((p) => path === `${CARDAPIO}/${p.id}`)
    if (prato && req.method() === 'PUT') { prato.alergenos = req.postDataJSON().alergenos; return ok({ id: prato.id }) }
    const [, alvo, acao] = path.match(/\/cardapio\/([^/]+)\/(disponivel|arquivar|mover)$/) ?? []
    if (acao && req.method() === 'POST') {
      const corpo = req.postDataJSON(), mudado = pratos.find((p) => p.id === alvo)
      if (acao === 'disponivel') mudado.disponivel = corpo.disponivel
      if (acao === 'arquivar') mudado.arquivado = corpo.arquivado
      estado.acoes.push(acao)
      return ok({})
    }
    if (req.method() !== 'GET') return ok({})
    if (prato) {
      estado.leituras.push(prato.id)
      await estado.trava
      if (estado.quebrada === prato.id) return route.fulfill({ status: 500, json: { error: { message: 'Falha de teste.' } } })
      return ok({ ...prato, cardapioItemId: prato.id, produtoId: null, preco: 30, linha: 'ParaServir', porcao: '500 g', descricao: '', ingredientes: '', fotoUrl: null, fotos: [], secaoId: 'sec-1', porcoes: [] })
    }
    if (path === CARDAPIO) return ok({ itens: [] })
    if (path === `${CARDAPIO}/gestao`) estado.listas++
    if (path === `${CARDAPIO}/gestao`) return ok(pratos.map((p, i) => ({ cardapioItemId: p.id, nome: p.nome, preco: 30, linha: 'ParaServir', porcao: '500 g', categoria: p.categoria, fotoUrl: null, visivel: p.visivel, arquivado: p.arquivado, disponivel: p.disponivel ?? true, ordem: i + 1, pendencias: [] })))
    if (path === `${CARDAPIO}/secoes`) return ok([{ secaoId: 'sec-1', nome: 'Massas', ordem: 1, visivel: true, itens: 5 }])
    if (path === `${CARDAPIO}/secoes/migrar-categorias/previa`) return ok({ pratos: 0, categorias: [] })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(8000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/${hash}`)
  await page.getByRole('group', { name: 'Filtrar pratos' }).waitFor({ timeout: 30000 })
  const chip = page.getByRole('button', { name: /^Alérgenos a informar/ })
  const chipCom = (valor) => page.getByRole('button', { name: `Alérgenos a informar ${valor}`, exact: true }).waitFor()
  const busca = page.getByRole('searchbox', { name: 'Buscar prato, categoria ou porção' })
  const lista = () => page.locator('ol > li h3').allTextContents()
  const capturar = async (nome) => {
    await page.evaluate(() => document.fonts.ready)
    await page.screenshot({ path: join(pasta, `${nome}.png`) })
  }
  return { contexto, page, chip, chipCom, busca, lista, capturar, estado, soltar: () => soltar() }
}

const FILA = ['Nhoque ao pesto', 'Caldo de abóbora']
async function caso(nome, rodar) {
  try { await rodar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0]}`) }
  for (const contexto of browser.contexts()) await contexto.close()
}

try {
  await caso('contador próprio, fora de busca, categoria e filtro', async () => {
    const { page, chipCom, busca, estado, capturar } = await abrir('#/m/cardapio/itens')
    await chipCom(2)
    assert.deepEqual([...new Set(estado.leituras)].sort(), ['prato-a', 'prato-b', 'prato-c'], 'oculto e arquivado não são lidos')
    await capturar('1280-contador')
    await busca.fill('zzz')
    await chipCom(2)
    await busca.fill('')
    await page.getByLabel('Categoria', { exact: true }).selectOption('Caldos')
    await chipCom(2)
    await page.getByRole('button', { name: /^Fora de hoje/ }).click()
    await chipCom(2)
  })

  await caso('tocar no filtro limpa o recorte e lista o mesmo número', async () => {
    const { page, chip, chipCom, busca, lista, capturar } = await abrir('#/m/cardapio/itens')
    await chipCom(2)
    await page.getByLabel('Categoria', { exact: true }).selectOption('Massas')
    await busca.fill('lasanha')
    await chip.click()
    assert.equal(await busca.inputValue(), '')
    assert.equal(await page.getByLabel('Categoria', { exact: true }).inputValue(), '')
    assert.deepEqual(await lista(), FILA)
    assert.match(page.url(), /#\/m\/cardapio\/itens\/alergenos$/)
    await capturar('1280-fila')
  })

  await caso('o prato sai quando a pessoa escreve qualquer texto', async () => {
    const { page, chipCom, lista, capturar } = await abrir('#/m/cardapio/itens/alergenos')
    await chipCom(2)
    await page.getByRole('button', { name: 'Editar prato Nhoque ao pesto' }).click()
    const editor = page.locator('dialog').filter({ has: page.locator(':scope > h2', { hasText: /^Editar prato$/ }) })
    const salvar = editor.getByRole('button', { name: 'Salvar prato' })
    await salvar.and(page.locator(':enabled')).waitFor()
    await editor.getByRole('textbox', { name: 'Alérgenos', exact: true }).fill('A confirmar')
    await salvar.click()
    await editor.waitFor({ state: 'detached' })
    await chipCom(1)
    assert.deepEqual(await lista(), ['Caldo de abóbora'])
    await capturar('1280-depois-de-escrever')
  })

  await caso('link direto espera a leitura sem dizer que está vazio', async () => {
    const { page, chipCom, lista, soltar, capturar } = await abrir('#/m/cardapio/itens/alergenos', { presa: true })
    await page.getByText('Lendo os alérgenos dos pratos…').waitFor()
    await page.getByRole('button', { name: 'Alérgenos a informar', exact: true }).waitFor() // polimento: sem número até a leitura chegar
    assert.equal(await page.getByText('Nenhum prato encontrado').count(), 0)
    await capturar('1280-lendo')
    soltar()
    await chipCom(2)
    assert.deepEqual(await lista(), FILA)
  })

  await caso('leitura que falha não vira número parcial', async () => {
    const { page, chipCom, lista, estado, capturar } = await abrir('#/m/cardapio/itens/alergenos', { quebrada: 'prato-b' })
    await page.getByRole('alert').filter({ hasText: 'Não foi possível ler os alérgenos' }).waitFor()
    await chipCom('?')
    assert.deepEqual(await lista(), [])
    await capturar('1280-falha')
    estado.quebrada = null
    await page.getByRole('button', { name: 'Tentar de novo' }).click()
    await chipCom(2)
    assert.deepEqual(await lista(), FILA)
  })

  await caso('cada prato é lido uma vez; hoje, mover, arquivar e repor não releem; reabrir lê tudo', async () => {
    const { page, chipCom, estado } = await abrir('#/m/cardapio/itens')
    const lidas = () => estado.leituras.splice(0).sort()
    const agir = async (gesto) => {
      const antes = estado.listas
      await gesto()
      for (let i = 0; i < 80 && estado.listas === antes; i++) await page.waitForTimeout(100)
      assert.ok(estado.listas > antes, 'a lista foi recarregada')
      await page.waitForTimeout(400)
    }
    const menu = async (nome, opcao) => {
      await page.getByRole('button', { name: `Mais opções de ${nome}` }).click()
      await page.getByRole('menuitem', { name: opcao }).or(page.getByRole('button', { name: opcao })).first().click()
    }
    await chipCom(2)
    await page.waitForTimeout(400)
    assert.deepEqual(lidas(), ['prato-a', 'prato-b', 'prato-c'])
    await agir(() => page.getByRole('checkbox', { name: 'Disponível hoje: Nhoque ao pesto' }).dispatchEvent('click'))
    await agir(() => menu('Lasanha da casa', /^Descer na ordem/))
    await agir(() => menu('Caldo de abóbora', /^Arquivar/))
    await chipCom(1)
    await agir(() => menu('Caldo de abóbora', /^Repor no cardápio/))
    await chipCom(2)
    assert.deepEqual(estado.acoes, ['disponivel', 'mover', 'arquivar', 'arquivar'])
    assert.deepEqual(lidas(), [], 'nenhum detalhe relido')
    await page.evaluate(() => { location.hash = '#/m/cardapio/categorias' })
    await page.getByRole('group', { name: 'Filtrar pratos' }).waitFor({ state: 'detached' })
    await page.evaluate(() => { location.hash = '#/m/cardapio/itens' })
    await chipCom(2)
    await page.waitForTimeout(400)
    assert.deepEqual(lidas(), ['prato-a', 'prato-b', 'prato-c'], 'tela reaberta lê tudo')
  })

  await caso('alérgeno apagado: "…" até reler, e só o prato salvo é relido', async () => {
    const { page, chipCom, estado } = await abrir('#/m/cardapio/itens')
    await chipCom(2)
    await page.getByRole('button', { name: 'Editar prato Lasanha da casa' }).click()
    const editor = page.locator('dialog').filter({ has: page.locator(':scope > h2', { hasText: /^Editar prato$/ }) })
    const salvar = editor.getByRole('button', { name: 'Salvar prato' })
    await salvar.and(page.locator(':enabled')).waitFor()
    await editor.getByRole('textbox', { name: 'Alérgenos', exact: true }).fill('')
    await page.waitForTimeout(400)
    estado.leituras.splice(0)
    let liberar
    estado.trava = new Promise((ok) => { liberar = ok })
    await salvar.click()
    await page.getByRole('button', { name: 'Alérgenos a informar', exact: true, includeHidden: true }).waitFor({ state: 'attached' })
    liberar()
    await editor.waitFor({ state: 'detached' })
    await chipCom(3)
    await page.waitForTimeout(400)
    // Uma leitura é a ficha que o editor confere depois de gravar; a outra é a fila.
    assert.deepEqual(estado.leituras, ['prato-c', 'prato-c'])
  })

  await caso('360 px', async () => {
    const { page, chip, chipCom, lista, capturar } = await abrir('#/m/cardapio/itens', { largura: 360 })
    await chipCom(2)
    await capturar('360-contador')
    await chip.click()
    assert.deepEqual(await lista(), FILA)
    const medida = await chip.evaluate((el) => ({ direita: el.getBoundingClientRect().right, pagina: document.documentElement.scrollWidth }))
    assert.ok(medida.direita <= 360 && medida.pagina <= 360, JSON.stringify(medida))
    await capturar('360-fila')
  })

  assert.deepEqual(erros, [], 'sem erro de página')
  assert.ok(falhas.length === 0, `${falhas.length} casos falharam:\n${falhas.join('\n')}`)
  console.log(`ok  #3510: fila de alérgenos no Cardápio. Capturas em ${pasta}`)
} finally {
  await browser.close()
}
