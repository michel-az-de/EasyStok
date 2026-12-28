// React real, APIs controladas. Não lê nem grava a loja.
// CONSOLE_URL=http://127.0.0.1:5771 node ferramentas/prova-1759-producao-sprint.mjs
/* eslint-disable no-console */
import { createRequire } from 'node:module'
import { mkdirSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import assert from 'node:assert/strict'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5771'
const dir = process.env.EVIDENCIAS_UX ?? new URL('../../.build/1759/depois-final/', import.meta.url).pathname.replace(/^\/([A-Z]:)/, '$1')
mkdirSync(dir, { recursive: true })
const nomes = ['Talharim', 'Lasanha de carne', 'Nhoque de batata', 'Ravioli de ricota', 'Capeletti', 'Rondelli', 'Canelone', 'Molho sugo', 'Molho branco', 'Molho bolonhesa', 'Almôndegas', 'Quiche', 'Torta de frango', 'Panqueca', 'Escondidinho', 'Frango assado']
const itens = nomes.map((nome, i) => ({ id: `i-${i+1}`, nome, pesoExibicao: '500 g', precoCentavos: 3000, categoria: i < 7 ? 'Massas' : 'Pratos', linha: 'paraServir', disponivel: true, estoqueAtual: i ? 4 : 0 }))
const registros = []
const browser = await chromium.launch({ headless: true })
// #3316: as sobras de acabamento que só o navegador mostra. Deixa o lote vazio, como achou.
async function acabamento(page, width, prato) {
  const frase = page.locator('p', { hasText: '1 prato pede produção' })
  await frase.waitFor()  // a sugestão chega em outra resposta e empurra a grade
  const niveis = await page.evaluate(() => [...document.querySelectorAll('h1, h2, h3, h4, h5, h6')].filter((t) => t.checkVisibility()).map((t) => Number(t.tagName[1])))
  assert.equal(niveis[0], 1, 'a tela começa no h1')
  assert.deepEqual(niveis.filter((n, i) => i > 0 && n > niveis[i - 1] + 1), [], `nenhum título pula nível: ${niveis}`)

  // Do lote vazio até cobrir o que falta: a frase do topo encurta e o prato fica onde estava, sob o dedo.
  const doTopoAoPrato = async () => Math.round((await prato.boundingBox()).y - (await frase.boundingBox()).y)
  const antes = await doTopoAoPrato()
  for (let i = 1; i <= 4; i += 1) { await prato.click(); assert.equal(await doTopoAoPrato(), antes, `o prato andou no toque ${i}`) }
  assert.equal(await frase.innerText(), '1 prato pede produção · tudo no lote', 'o topo desconta o lote, como as fichas')
  const foraDoMeio = await frase.evaluate((p) => {
    const texto = document.createRange()
    texto.selectNodeContents(p.querySelector('span > span'))
    const meio = (caixa) => caixa.top + caixa.height / 2
    return Math.abs(meio(p.querySelector('svg').getBoundingClientRect()) - meio(texto.getBoundingClientRect()))
  })
  assert.ok(foraDoMeio < 3, `o ícone está ${foraDoMeio}px fora do meio da frase`)

  // A mesma frase duas vezes: o leitor de tela só repete se entrar um nó novo na região viva.
  const porTudo = page.getByRole('button', { name: 'Pôr tudo no lote', exact: true })
  const dito = page.locator('section[aria-label="Falta produzir"] [aria-live="polite"]')
  await porTudo.click()
  assert.equal(await dito.innerText(), 'O lote já cobre o que falta.')
  await dito.evaluate((el) => { window.__nosNovos = 0; new MutationObserver((ms) => { window.__nosNovos += ms.reduce((n, m) => n + m.addedNodes.length, 0) }).observe(el, { childList: true, subtree: true }) })
  await porTudo.click()
  assert.equal(await dito.innerText(), 'O lote já cobre o que falta.')
  assert.equal(await page.evaluate(() => window.__nosNovos), 1, 'a frase repetida entra de novo e é anunciada')

  // Do último filtro, um Tab chega ao atalho: sem ele são três paradas por prato até o lote.
  const atalhos = page.getByRole('button', { name: 'Pular para o lote', exact: true })
  assert.equal(await atalhos.count(), 2, 'um antes de cada grupo')
  const atalho = atalhos.first()
  const cobre = () => atalho.evaluate((el) => { const c = el.getBoundingClientRect(); return document.elementFromPoint(c.x + c.width / 2, c.y + c.height / 2) === el })
  assert.equal(await cobre(), false, 'sem foco o atalho não aparece nem recebe toque')
  await page.getByRole('combobox', { name: 'Categoria', exact: true }).focus()
  await page.keyboard.press('Tab')
  assert.equal(await atalho.evaluate((el) => el === document.activeElement), true, 'o atalho vem antes dos pratos')
  assert.equal(await cobre(), true, 'com foco ele aparece por inteiro')
  await page.screenshot({ path: join(dir, `console-${width}-00-atalho.png`) })
  await page.keyboard.press('Enter')
  assert.equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-labelledby')), 'titulo-do-lote', 'o foco vai para o lote')
  await page.keyboard.press('Tab')
  assert.equal(await page.evaluate(() => document.activeElement?.textContent), 'Limpar', 'e segue pelos botões dele')

  // Celular: no fim da rolagem, a barra do lote fica abaixo da última linha de pratos, sem cobrir.
  if (width < 860) {
    const folga = await page.evaluate(() => {
      const lote = document.querySelector('[aria-labelledby="titulo-do-lote"]')
      lote.scrollIntoView({ block: 'end' })
      for (let el = lote.parentElement; el; el = el.parentElement) el.scrollTop = el.scrollHeight
      return lote.getBoundingClientRect().top - [...document.querySelectorAll('[data-prato]')].at(-1).getBoundingClientRect().bottom
    })
    assert.ok(folga >= 0, `a barra do lote cobre ${-folga}px da última linha`)
  }
  await page.getByRole('button', { name: 'Limpar', exact: true }).click()
  await page.getByRole('button', { name: 'Sim, limpar', exact: true }).click()
}
async function consoleTeste(width) {
  const context = await browser.newContext({ viewport: { width, height: 844 }, reducedMotion: 'reduce', serviceWorkers: 'block' })
  await context.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'controle-local', expiraEm: Date.now()+3600000, empresa: { id: '11111111-1111-4111-8111-111111111111', nome: 'Cozinha de teste' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })))
  let envios = [], erros = [], modo = 'ok', responder
  await context.route(url => url.pathname.startsWith('/api/'), async route => {
    const r = route.request(), path = new URL(r.url()).pathname
    const ok = data => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['producao', 'atendimento', 'cozinha', 'cardapio'].map(id => ({ id, liberado: true })), acoes: { editarProducao: true, editarCardapio: true } })
    if (path === '/api/atendimento/comanda/cardapio') return ok({ itens, porcoes: {} })
    if (path.endsWith('/estoque-do-dia')) return ok({ pratos: itens.map(p => ({ cardapioItemId: p.id, nome: p.nome, saldo: p.estoqueAtual, fisico: p.estoqueAtual, descoberto: 0, lotes: [], porcoes: [] })), alertas: [] })
    if (path.endsWith('/producao/sugestao')) return ok({ ate: '2026-10-14', pratos: [{ cardapioItemId: 'i-1', produtoId: 'p-1', nome: 'Talharim', minimo: 2, saldo: 0, agendados: 2, descoberto: 0, sugestao: 4 }] })
    if (path === '/api/atendimento/producao' && r.method() === 'POST') {
      envios.push({ body: r.postDataJSON(), key: r.headers()['idempotency-key'] })
      if (modo === 'sem-resposta') return route.abort('failed')
      if (modo === 'pendente') await new Promise(resolve => { responder = resolve })
      return ok({ loteId: 'l-1', codigoLote: 'LOT-TESTE-001', totalEtiquetas: 2, pratos: [{ cardapioItemId: 'i-1', nome: 'Talharim', porcoes: 2, sobraG: null }], avisos: [] })
    }
    if (path.endsWith('/etiquetas/render')) return ok({ etiquetas: [1, 2].map(n => ({ id: `et-${n}`, sequencial: n, produto: { nome: 'Talharim', pesoG: 500, fichaAlergenos: [] }, loteCodigo: 'LOT-TESTE-001', loteCriadoEm: '2026-10-13T12:00:00Z', loteValidadeEm: '2026-10-18T12:00:00Z', codigo: `ET-${n}` })) })
    if (r.method() !== 'GET') return route.fulfill({ status: 400, json: { error: { message: 'Escrita inesperada' } } })
    if (/nao-lidas|count/.test(path)) return ok({ total: 0 })
    if (path.endsWith('/configuracao')) return ok({})
    return ok([])
  })
  const page = await context.newPage()
  page.on('pageerror', err => erros.push(err.message))
  await page.goto(origem + '/#/m/producao/producao')
  const prato = page.getByRole('button', { name: 'Somar 1 porção de Talharim 500 g', exact: true })
  await prato.waitFor()
  await page.screenshot({ path: join(dir, `console-${width}-01-inicial.png`) })
  await acabamento(page, width, prato)
  await prato.click(); await prato.click()
  await page.screenshot({ path: join(dir, `console-${width}-02-selecao.png`) })
  const medidas = await page.evaluate(() => { const form = document.querySelector('#lote-da-producao'); return { loteTop: form?.getBoundingClientRect().top ?? null, altura: innerHeight, larguraPagina: document.documentElement.scrollWidth, largura: innerWidth } })
  const conferir = page.getByRole('button', { name: 'Conferir produção', exact: true })
  const revisao = page.getByRole('dialog', { name:'Conferir produção', exact:true })
  await conferir.click()
  assert.equal(envios.length, 0, 'abrir revisão não grava')
  const posicaoRevisao = await revisao.boundingBox()
  assert.ok(posicaoRevisao.y >= 0 && posicaoRevisao.y < 844)
  await page.screenshot({ path: join(dir, `console-${width}-03-revisao.png`) })
  const form = page.locator('#lote-da-producao')
  await form.locator('summary').first().click()
  await form.getByLabel('Validade em dias de Talharim 500 g', { exact: true }).fill('7')
  await page.screenshot({ path: join(dir, `console-${width}-04-ajuste.png`) })
  const botao = page.getByRole('button', { name: 'Confirmar produção', exact: true }).filter({ visible: true })
  await botao.click()
  // #2081: a prévia das etiquetas do lote novo abre sozinha; o botão de imprimir mora nela (#2410).
  const previa = page.getByRole('dialog', { name: 'Etiquetas do lote LOT-TESTE-001', exact: true })
  const imprimir = previa.getByRole('button', { name: 'Imprimir 2 etiquetas', exact: true })
  await imprimir.waitFor()
  await page.screenshot({ path: join(dir, `console-${width}-05-confirmado.png`) })
  assert.equal(envios.length, 1); assert.equal(envios[0].body.pratos[0].validadeDias, 7)
  assert.equal(envios[0].body.pratos[0].porcoes, 2); assert.equal(envios[0].body.pratos[0].pesoPorPorcaoG, 500)
  await page.evaluate(() => { window.__impressoes = 0; window.print = () => { window.__impressoes += 1 } })
  await imprimir.click()
  await page.waitForFunction(() => window.__impressoes === 1)
  await previa.getByRole('button', { name: 'Fechar', exact: true }).click()
  await previa.waitFor({ state: 'hidden' })
  await prato.click(); await prato.click(); await conferir.click()
  await page.keyboard.press('Escape')
  await revisao.waitFor({ state:'hidden' })
  assert.equal(await conferir.evaluate(el => el === document.activeElement), true, 'Esc devolve foco à revisão')
  await conferir.click()
  await form.locator('summary').first().click()
  const validade = form.getByLabel('Validade em dias de Talharim 500 g', { exact:true })
  await validade.fill('0')
  await revisao.getByRole('button', { name:'Confirmar produção', exact:true }).click()
  await revisao.getByRole('alert').waitFor()
  assert.equal(await validade.evaluate(el => el === document.activeElement), true)
  assert.equal(await validade.getAttribute('aria-invalid'), 'true')
  assert.equal(envios.length, 1)
  // Mesmo erro repetido não perde nem confirma o lote.
  await revisao.getByRole('button', { name:'Confirmar produção', exact:true }).click()
  assert.equal(await validade.inputValue(), '0')
  assert.equal(await validade.evaluate(el => el === document.activeElement), true, 'erro repetido volta ao campo inválido')
  await page.screenshot({ path: join(dir, `console-${width}-06-invalido.png`) })
  await validade.fill('7')
  await revisao.getByRole('button', { name:'Voltar aos pratos', exact:true }).click()
  await conferir.click(); await form.locator('summary').first().click()
  assert.equal(await validade.inputValue(), '7')
  assert.equal(await form.getByLabel('Porções de Talharim 500 g', { exact:true }).inputValue(), '2')
  modo = 'sem-resposta'
  await revisao.getByRole('button', { name:'Confirmar produção', exact:true }).click()
  await revisao.getByRole('alert').filter({ hasText:'Sem conexão' }).waitFor()
  assert.equal(await validade.inputValue(), '7')
  assert.equal(await form.getByLabel('Porções de Talharim 500 g', { exact:true }).inputValue(), '2')
  await page.screenshot({ path: join(dir, `console-${width}-07-sem-resposta.png`) })
  modo = 'pendente'
  await revisao.getByRole('button', { name:'Confirmar produção', exact:true }).click()
  await page.waitForFunction(() => document.querySelector('dialog[open] button[form]')?.disabled)
  assert.equal(await revisao.getByRole('button', { name:'Fechar janela', exact:true }).isDisabled(), true)
  await page.keyboard.press('Escape')
  assert.equal(await revisao.isVisible(), true)
  await page.screenshot({ path: join(dir, `console-${width}-08-enviando.png`) })
  for (let n=0; n<40 && !responder; n+=1) await page.waitForTimeout(25)
  assert.equal(typeof responder, 'function'); responder()
  await revisao.waitFor({ state:'hidden' })
  assert.equal(envios.length, 3)
  assert.ok(envios[1].key)
  assert.equal(envios[1].key, envios[2].key, 'retomada do mesmo lote mantém chave')
  assert.deepEqual(envios[1].body, envios[2].body)
  await imprimir.waitFor()
  await page.screenshot({ path: join(dir, `console-${width}-09-retomada.png`) })
  assert.deepEqual(erros, [])
  registros.push({ app: 'Console', width, medidas, posicaoRevisao, envios, erros, cenario:'seleção, revisão, ajuste, registro, impressão, Esc/foco, erro repetido, volta, perda de resposta, retomada com mesma chave e envio travado' })
  await context.close()
}
try { for (const width of [1280,390]) await consoleTeste(width) }
finally { writeFileSync(join(dir,'resultado.json'),JSON.stringify(registros,null,2)); await browser.close() }
console.log(JSON.stringify({ viewports:registros.map(r => r.width), cenarios:registros.length, prints:registros.length * 10, erros:registros.flatMap(r => r.erros), evidencias:dir }))
