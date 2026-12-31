// #4168, área Pedidos: "Para resolver agora", quem voltou em frase, contagem do que a lista mostra e resumo do celular.
// Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4168-pedidos-navegador.mjs
//   FOTOS=<pasta>/<prefixo> grava as fotos das cenas antes de conferir.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const FOTOS = process.env.FOTOS
const AGORA = new Date('2026-12-30T15:00:00Z')

const ha = (minutos) => new Date(AGORA.getTime() - minutos * 60000).toISOString()
const pedido = (n, nome, status, total, mais) => ({ id: 'p-' + n, numeroDoDia: n, dataNumero: '2026-12-30', clienteId: 'cli-' + n, clienteNome: nome, clienteTelefone: '11900000000', status, total, totalPago: 0, aReceber: total, origem: 'web', criadoEm: ha(n * 17), alteradoEm: ha(n * 9), situacaoDesde: ha(n * 9), itensCount: 1, ...mais })
const PEDIDOS = [
  pedido(8, 'Cliente Aurora', 'entregue', 96, { totalPago: 96, aReceber: 0 }),
  pedido(7, 'Cliente Benício', 'preparando', 142, { atrasado: true }),
  pedido(6, 'Cliente Cecília', 'aguardando', 78.5),
  pedido(5, 'Cliente Dário', 'pronto', 210, { atrasado: true }),
  pedido(4, 'Cliente Elisa', 'saiu_para_entrega', 64),
  pedido(3, 'Cliente Fausto', 'aguardando', 188, { atrasado: true }),
  pedido(2, 'Cliente Glória', 'entregue', 55, { totalPago: 55, aReceber: 0 }),
  pedido(1, 'Cliente Heitor', 'cancelado', 90),
]
// #4175: o atalho pede `status=atrasado` e a lista traz só eles, o mesmo número do botão.
const ATRASADOS = PEDIDOS.filter((p) => p.atrasado)
const maisVendido = (nome) => ({ nome, quantidade: 20, unidade: 'un' })
const RESUMO = {
  pedidos: 114, vendas: 104, vendido: 21237, ticketMedio: 204.2, aReceber: { valor: 8509, pedidos: 38 }, aguardandoPagamento: 0, aguardandoAprovacao: 0, emAndamento: 13, atrasados: 3,
  cancelados: { pedidos: 10, valor: 900 }, primeiraCompra: 50, recompra: 54, anterior: null,
  maisVendidos: ['Panqueca de Carne 400 g', 'Ravioli de Abóbora e Alho-Poró 500 g', 'Ravioli de Ricota e Espinafre 1 kg'].map(maisVendido),
}
const NADA = { aguardandoPagamento: 0, aguardandoAprovacao: 0, emAndamento: 0, atrasados: 0 }
const GRANDES = { vendido: 121237, aReceber: { valor: 98509, pedidos: 38 }, atrasados: 12 }
const ACOES = Object.fromEntries(['verPedidos', 'cancelarPedido', 'atenderConversas'].map((n) => [n, true]))

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrirCena(largura, { resumo = {}, falhaFiltrada = false, seguraFiltrada = null } = {}) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, deviceScaleFactor: FOTOS ? 2 : 1, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.parse('2027-01-01'), empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  await contexto.route('**/api/**', async (route) => {
    const url = new URL(route.request().url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'configuracoes'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path === '/api/pedidos/resumo') return ok({ ...RESUMO, ...resumo })
    if (path === '/api/pedidos') {
      if (!url.searchParams.get('status')) return ok(PEDIDOS, { meta: { totalCount: 114 } })
      await seguraFiltrada
      return falhaFiltrada ? route.fulfill({ status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno' } } }) : ok(ATRASADOS, { meta: { totalCount: resumo.atrasados ?? ATRASADOS.length } })
    }
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([], { meta: { total: 0, totalCount: 0 } })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(6000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.clock.setFixedTime(AGORA)
  await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 45000 })
  await page.locator('tbody tr').first().waitFor({ timeout: 45000 })
  const faixa = page.getByRole('region', { name: 'Indicadores dos pedidos' })
  await faixa.locator('h3').first().waitFor({ state: 'attached' })
  return { contexto, page, faixa, tocar: (alvo) => (toque ? alvo.tap() : alvo.click()) }
}

const limpo = async (alvo) => (await alvo.innerText()).replace(/\u00a0/g, ' ')
const contagem = (faixa) => faixa.locator('strong').filter({ hasText: /pedidos?$/ }).locator('xpath=..')
const grupo = (faixa, titulo) => faixa.locator('h3').filter({ hasText: titulo }).locator('xpath=..')
const abrirFaixa = ({ faixa, tocar }) => tocar(faixa.getByText('Ver tudo'))
const verAtrasados = async ({ page, faixa, tocar }) => {
  await tocar(faixa.getByRole('button', { name: /^\d+ atrasados$/ }))
  await page.waitForFunction((n) => document.querySelectorAll('tbody tr').length === n, ATRASADOS.length)
}
// Fechado, o resumo tem os valores numa linha e atalho, contagem e "Ver tudo" na de baixo.
async function duasLinhas({ faixa }) {
  const resumo = faixa.locator('summary')
  const valores = await resumo.locator(':scope > span').first().boundingBox()
  const pecas = [resumo.locator('button span'), resumo.locator('strong'), resumo.getByText('Ver tudo')]
  const meios = []
  for (const peca of pecas) { const c = await peca.boundingBox(); meios.push(c.y + c.height / 2) }
  assert.ok(valores.height < 24, `valores quebraram: ${valores.height}px`)
  assert.ok(Math.max(...meios) - Math.min(...meios) <= 6, `segunda linha desalinhada: ${meios.map(Math.round)}`)
  assert.ok(Math.min(...meios) > valores.y + valores.height, 'segunda linha embaixo dos valores')
  assert.ok((await resumo.boundingBox()).height <= 64, `resumo alto: ${(await resumo.boundingBox()).height}px`)
  assert.ok((await resumo.locator('button').boundingBox()).height >= 44, 'alvo do atalho com 44 px')
}
const semRolagem = async (page) => {
  const sobra = await page.evaluate(() => Math.max(document.documentElement.scrollWidth - document.documentElement.clientWidth,
    ...[...document.querySelectorAll('[aria-label="Indicadores dos pedidos"], summary')].map((e) => e.scrollWidth - e.clientWidth)))
  assert.ok(sobra <= 0, `rola de lado ${sobra}px`)
}

const emTrios = async (lista, fn) => { for (let i = 0; i < lista.length; i += 3) await Promise.all(lista.slice(i, i + 3).map(fn)) }
const anotar = (nome, e) => { falhas.push(nome); console.log(`FALHA ${nome}\n      ${e.message.split('\n').filter(Boolean).slice(0, 4).join(' | ').slice(0, 260)}`) }

const CENAS = [
  ['lista', 1440], ['lista', 768], ['lista', 390],
  ['aberta', 390, {}, abrirFaixa],
  ['atrasados', 1440, {}, verAtrasados], ['atrasados', 390, {}, verAtrasados],
  ['vazio', 1440, { resumo: NADA }],
]
if (FOTOS) await emTrios(CENAS, async ([cena, largura, opcoes, preparar]) => {
  let c
  try {
    c = await abrirCena(largura, opcoes)
    await preparar?.(c)
    if (preparar) await c.page.waitForTimeout(700) // o realce do toque some antes da foto
    await c.page.screenshot({ path: `${FOTOS}${cena}-${largura}.png` })
    console.log(`altura ${cena}-${largura}: faixa ${Math.round((await c.faixa.boundingBox()).height)} px`)
  } catch (e) { anotar(`foto ${cena}-${largura}`, e) } finally { await c?.contexto.close() }
})

const caso = (nome, largura, fn, opcoes) => async () => {
  let c
  try {
    c = await abrirCena(largura, opcoes)
    await fn(c); console.log(`ok    ${largura} ${nome}`)
  } catch (e) { anotar(`${largura} ${nome}`, e) } finally { await c?.contexto.close() }
}
const portao = (() => { let soltar; const espera = new Promise((r) => { soltar = r }); return { espera, soltar } })()

await emTrios([
  caso('P1 só o que há para resolver', 1440, async ({ faixa }) => {
    const linhas = (await grupo(faixa, 'Para resolver agora').locator('li').allInnerTexts()).map((t) => t.replace(/\s+/g, ' ').trim())
    assert.deepEqual(linhas, ['3 atrasados', '13 na cozinha ou na rua'])
  }),
  caso('P1 nada para resolver', 1440, async ({ faixa }) => {
    const g = grupo(faixa, 'Para resolver agora')
    assert.match(await limpo(g), /Nada por enquanto\./)
    assert.equal(await g.locator('li').count(), 0)
  }, { resumo: NADA }),
  caso('P1 zero com o filtro ligado continua para desligar', 1440, async ({ page, faixa }) => {
    await page.getByRole('combobox', { name: 'Situação' }).click()
    await page.getByRole('option', { name: 'Aguardando pagamento' }).click()
    const linha = grupo(faixa, 'Para resolver agora').getByRole('button', { name: '0 aguardando pagamento' })
    await linha.waitFor()
    assert.equal(await linha.getAttribute('aria-pressed'), 'true')
    await linha.click()
    await linha.waitFor({ state: 'detached' })
  }),
  caso('P2 quem voltou em frase e todos os mais pedidos', 1440, async ({ faixa }) => {
    const texto = await limpo(grupo(faixa, 'Clientes que voltaram'))
    assert.match(texto, /52%/)
    assert.match(texto, /54 das 104 compras são de quem já comprou antes/)
    assert.match(texto, /Mais pedidos: 20× Panqueca.*20× Ravioli de Abóbora.*20× Ravioli de Ricota/)
  }),
  caso('P2 no celular a mesma frase e os mesmos mais pedidos', 390, async (c) => {
    await abrirFaixa(c)
    const texto = await limpo(grupo(c.faixa, 'Clientes que voltaram'))
    assert.match(texto, /54 das 104 compras são de quem já comprou antes/)
    assert.match(texto, /Mais pedidos: 20× Panqueca.*20× Ravioli de Abóbora.*20× Ravioli de Ricota/)
  }),
  caso('P2 com venda de balcão, sem cliente, a frase diz de quais compras fala', 1440, async ({ faixa }) => {
    assert.match(await limpo(faixa), /54 das 104 compras com cliente são de quem já comprou antes/)
  }, { resumo: { ...RESUMO, vendas: 110 } }),
  caso('P2 sem jargão quando não há venda nem cliente', 1440, async ({ faixa }) => {
    const texto = await limpo(faixa)
    assert.match(texto, /Nenhuma venda nestes filtros/)
    assert.match(texto, /Nenhuma compra com cliente nestes filtros/)
  }, { resumo: { vendas: 0, vendido: 0, primeiraCompra: 0, recompra: 0, maisVendidos: [] } }),
  caso('P3 lendo a lista filtrada segue o total; lida, "3 de 114"', 1440, async ({ page, faixa }) => {
    assert.equal(await limpo(contagem(faixa)), 'Em todo o período · 114 pedidos')
    await page.evaluate(() => {
      window.vistos = []
      new MutationObserver(() => window.vistos.push(document.querySelector('[aria-label="Indicadores dos pedidos"]')?.textContent)).observe(document.body, { subtree: true, childList: true, characterData: true })
    })
    await faixa.getByRole('button', { name: '3 atrasados', exact: true }).click()
    await page.waitForTimeout(400)
    assert.equal(await limpo(contagem(faixa)), 'Em todo o período · 114 pedidos', 'enquanto carrega')
    portao.soltar()
    await faixa.getByText('3 de 114 pedidos').waitFor()
    assert.deepEqual(await page.evaluate(() => window.vistos.filter((t) => t?.includes('114 de 114'))), [], 'nunca o total da lista anterior')
  }, { seguraFiltrada: portao.espera }),
  caso('P3 lista que falhou não inventa número', 1440, async ({ page, faixa }) => {
    await faixa.getByRole('button', { name: '3 atrasados', exact: true }).click()
    await page.getByRole('alert').first().waitFor()
    assert.equal(await limpo(contagem(faixa)), 'Em todo o período · 114 pedidos')
  }, { falhaFiltrada: true }),
  caso('P3 com situação escolhida, "3 de 114"', 1440, async (c) => {
    await verAtrasados(c)
    await c.faixa.getByText('3 de 114 pedidos').waitFor()
    assert.equal(await limpo(contagem(c.faixa)), 'Em todo o período · 3 de 114 pedidos')
  }),
  caso('P4 fechado em duas linhas, sem o recorte', 390, async (c) => {
    assert.doesNotMatch(await limpo(c.faixa.locator('summary')), /Em todo o período/)
    await duasLinhas(c)
    await semRolagem(c.page)
  }),
  ...[360, 381, 390].map((largura) => caso('P4 valores grandes e filtrado, duas linhas', largura, async (c) => {
    await verAtrasados(c)
    await c.faixa.getByText('12 de 114 pedidos').waitFor()
    await duasLinhas(c)
    await semRolagem(c.page)
  }, { resumo: GRANDES })),
  caso('P4 acima de 700 px a linha segue com o recorte', 768, async ({ faixa }) => {
    assert.match((await limpo(faixa.locator('summary'))).replace(/\s+/g, ' '), /Em todo o período · 114 pedidos/)
  }),
  ...[320, 360, 390, 768, 1440].map((largura) => caso('sem rolagem lateral, valores grandes', largura, async (c) => {
    await verAtrasados(c)
    await semRolagem(c.page)
  }, { resumo: GRANDES })),
], (rodar) => rodar())

if (erros.length) { falhas.push('pageerror'); console.log('FALHA pageerror ' + [...new Set(erros)].join(' | ').slice(0, 300)) }
await browser.close()
console.log(falhas.length ? `\n${falhas.length} falha(s)` : '\nok    4168 pedidos: tela')
process.exit(falhas.length ? 1 : 0)
