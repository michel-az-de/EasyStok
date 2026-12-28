/* eslint-disable no-console */
// #3589: o filtro de tipo do Caixa do dia na tela de verdade (#3586 provou só as regras). Financeiro > Caixa do dia no
// modo API, com /api roteado pela massa da #3574 e o relógio da página parado. A recarga ao vivo usa o mesmo gatilho
// real da tela: o evento focus da janela (useCaixaDoDiaApi).
//
//   node ferramentas/rodar-provas.mjs prova-3589
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { massaDoCaixa } from './apoio-3574-massa-caixa.mjs'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.CONSOLE_URL || 'http://127.0.0.1:5790'
const hoje = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' }).format(new Date())
const massa = massaDoCaixa(hoje)
const acoes = Object.fromEntries(['visualizarContasPagar', 'visualizarContasReceber', 'gerenciarCaixa', 'verFechamentosLegados'].map((n) => [n, true]))
// O que a rota devolve para o dia de hoje; cada caso muda isto e dispara a recarga.
const cena = { saidasEstornadas: false, saidaNova: false, semanaZerada: false, aConfirmar: false }

function diaDeHoje(data) {
  const dia = massa.dia(data)
  let movimentos = dia.movimentos
  if (cena.saidasEstornadas) movimentos = movimentos.map((m) => (m.tipo === 'saida' && !m.estornadoEm ? { ...m, estornadoEm: `${data}T20:00:00Z`, estornadoPorNome: 'Dona de teste', motivoEstorno: 'Prova' } : m))
  if (cena.saidaNova) movimentos = [...movimentos, { id: `${data.replaceAll('-', '')}-0000-4000-8000-000000000099`, tipo: 'saida', valor: 12, categoria: 'Gelo', metodo: 'dinheiro', descricao: '', dataMovimento: `${data}T20:30:00Z`, registradoPorNome: 'Dona de teste' }]
  return { ...dia, movimentos, aberturaAConfirmar: cena.aConfirmar }
}
function diaZerado(data) {
  return { ...massa.dia(data), movimentos: [], linhasExtras: [], totalVendas: 0, totalPagamentosPedidos: 0, totalEntradasExtras: 0, totalSaidasExtras: 0, saldoEsperado: 0, saldoInicial: 0, aberto: false, fechado: false, fechamento: null }
}

const browser = await chromium.launch({ headless: true })
const contexto = await browser.newContext({ viewport: { width: 1440, height: 1200 }, reducedMotion: 'reduce', timezoneId: 'America/Sao_Paulo', locale: 'pt-BR' })
await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 't', expiraEm: Date.now() + 3 * 86400000, empresa: { id: '11111111-1111-4111-8111-111111111111', nome: 'P' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'D' } })))
await contexto.route((url) => url.pathname.startsWith('/api/'), (route) => {
  const url = new URL(route.request().url())
  const ok = (data) => route.fulfill({ json: { data, meta: {} } })
  if (url.pathname === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'financeiro', liberado: true }], acoes })
  if (url.pathname === '/api/caixa/dia') {
    const data = url.searchParams.get('data') ?? hoje
    if (cena.semanaZerada) return ok(diaZerado(data))
    return ok(data === hoje ? diaDeHoje(data) : massa.dia(data))
  }
  if (url.pathname === '/api/caixa/fechamentos') return ok(cena.semanaZerada ? [] : massa.fechamentos)
  return ok([])
})
const page = await contexto.newPage()
await page.clock.setFixedTime(new Date(massa.relogio))
const erros = []
page.on('pageerror', (e) => erros.push(e.message))
page.on('console', (m) => { if (m.type() === 'error') erros.push(m.text()) })

const tipos = page.locator('fieldset[aria-label="Tipo de lançamento"]')
const tipo = (rotulo) => tipos.getByRole('button', { name: new RegExp(`^${rotulo} \\d+$`) })
const linhasDaLista = page.locator('#lancamentos-do-caixa ~ ul').first().locator(':scope > li')
const recarregarAoVivo = () => page.evaluate(() => window.dispatchEvent(new Event('focus')))
let casos = 0
const contagem = (rotulo) => { assert.match(rotulo, /\d+/, `rótulo sem contagem: ${rotulo}`); return Number(rotulo.match(/\d+/)[0]) }
async function caso(nome, corpo) { await corpo(); casos++; console.log(`  ok ${nome}`) }

await page.goto(`${base}/#/m/financeiro/caixa`)
await tipo('Saídas').waitFor({ timeout: 30_000 })

await caso('Saídas filtra a lista', async () => {
  const quantas = contagem(await tipo('Saídas').textContent())
  assert.ok(quantas > 0, 'a massa não tem saída viva')
  await tipo('Saídas').click()
  assert.equal(await tipo('Saídas').getAttribute('aria-pressed'), 'true')
  assert.equal(await tipo('Todos').getAttribute('aria-pressed'), 'false')
  assert.equal(await linhasDaLista.count(), quantas, 'a lista não ficou só com as saídas')
})

await caso('saídas estornadas ao vivo voltam a Todos', async () => {
  cena.saidasEstornadas = true
  await recarregarAoVivo()
  await tipo('Saídas').waitFor({ state: 'detached', timeout: 10_000 })
  assert.equal(await tipo('Todos').getAttribute('aria-pressed'), 'true')
  // A lista abre com os 15 mais recentes (LANCAMENTOS_DE_INICIO em AbaCaixaApi).
  assert.equal(await linhasDaLista.count(), Math.min(contagem(await tipo('Todos').textContent()), 15), 'a lista não voltou inteira')
})

await caso('saída nova não religa Saídas sozinha', async () => {
  cena.saidaNova = true
  await recarregarAoVivo()
  await tipo('Saídas').waitFor({ timeout: 10_000 })
  assert.equal(await tipo('Saídas').getAttribute('aria-pressed'), 'false', 'o filtro órfão voltou com a saída nova')
  assert.equal(await tipo('Todos').getAttribute('aria-pressed'), 'true')
})

await caso('no celular, com a abertura a confirmar, Lançamento continua na barra', async () => {
  cena.aConfirmar = true
  await page.setViewportSize({ width: 390, height: 844 })
  await recarregarAoVivo()
  await page.getByRole('button', { name: 'Confirmar abertura' }).waitFor({ timeout: 10_000 })
  assert.ok(await page.locator('header').getByRole('button', { name: 'Lançamento', exact: true }).isVisible(), 'o "+" foi parar dentro do ⋮')
  cena.aConfirmar = false
  await page.setViewportSize({ width: 1440, height: 1200 })
})

await caso('semana zerada esconde o gráfico e mantém 7 dias', async () => {
  const semana = page.getByRole('region', { name: 'Fluxo de caixa dos últimos 7 dias' })
  await semana.locator('figure').first().waitFor({ timeout: 10_000 })
  cena.semanaZerada = true
  await page.reload()
  await semana.locator('tbody tr').nth(6).waitFor({ timeout: 30_000 })
  await semana.getByText('Carregando os dias anteriores…').waitFor({ state: 'detached', timeout: 10_000 })
  assert.equal(await semana.getByRole('alert').count(), 0, 'os dias anteriores não carregaram')
  assert.equal(await semana.locator('figure').count(), 0, 'o gráfico apareceu com a semana zerada')
  assert.equal(await semana.locator('tbody tr').count(), 7)
})

await browser.close()
assert.deepEqual(erros, [], 'erro no console da página')
console.log(`ok prova-3589-caixa-filtro-navegador: ${casos} casos`)
