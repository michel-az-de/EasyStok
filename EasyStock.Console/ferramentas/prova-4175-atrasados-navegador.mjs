// #4175, área Pedidos: o atalho "N atrasados" mostra só os atrasados.
// Chromium, Console real, HTTP controlado (a API de mentira filtra `status` de verdade): nada sai para fora.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4175-atrasados-navegador.mjs
// Uma largura por processo (teto de tempo por arquivo no CI): aqui o computador; o celular está em `-celular`.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const AGORA = new Date('2026-12-30T15:00:00Z')

const ha = (minutos) => new Date(AGORA.getTime() - minutos * 60000).toISOString()
const pedido = (n, nome, status, mais) => ({ id: 'p-' + n, numeroDoDia: n, dataNumero: '2026-12-30', clienteId: 'cli-' + n, clienteNome: nome, clienteTelefone: '11900000000', status, total: 80, totalPago: 0, aReceber: 80, origem: 'web', criadoEm: ha(n * 17), alteradoEm: ha(n * 9), situacaoDesde: ha(n * 9), itensCount: 1, ...mais })
const PEDIDOS = [
  pedido(7, 'Cliente Gilda', 'aguardando_pagamento'),
  pedido(6, 'Cliente Aurora', 'entregue'),
  pedido(5, 'Cliente Benício', 'preparando', { atrasado: true }),
  pedido(4, 'Cliente Cecília', 'aguardando'),
  pedido(3, 'Cliente Dário', 'pronto', { atrasado: true }),
  pedido(2, 'Cliente Elisa', 'preparando'),
  pedido(1, 'Cliente Fausto', 'aguardando', { atrasado: true }),
]
const ATRASADOS = PEDIDOS.filter((p) => p.atrasado).length
const RESUMO = {
  pedidos: PEDIDOS.length, vendas: 6, vendido: 480, ticketMedio: 80, aReceber: { valor: 480, pedidos: 6 }, aguardandoPagamento: 1, aguardandoAprovacao: 0, emAndamento: 5, atrasados: ATRASADOS,
  cancelados: { pedidos: 0, valor: 0 }, primeiraCompra: 0, recompra: 0, anterior: null, maisVendidos: [],
}
const ACOES = Object.fromEntries(['verPedidos', 'cancelarPedido', 'atenderConversas'].map((n) => [n, true]))

// O recorte da API (#4175): `atrasado` junto de outras situações vale a soma das condições.
function filtrar(status) {
  const pedidas = (status ?? '').split(',').filter(Boolean)
  const situacoes = pedidas.filter((s) => s !== 'atrasado')
  return PEDIDOS.filter((p) => (pedidas.includes('atrasado') ? p.atrasado : true) && (!situacoes.length || situacoes.includes(p.status)))
}

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
// `servidor`: o que a API responde agora. `atrasados` é o número do resumo, `conhece` se a lista entende
// `status=atrasado`, `total` quantos ela diz ter e `espera` segura a resposta dela. O caso muda no meio, como a hora que passa.
async function abrirCena(largura, inicial = {}) {
  const servidor = { atrasados: ATRASADOS, conhece: true, espera: null, ...inicial }
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', acceptDownloads: true })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.parse('2027-01-01'), empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  const listas = []
  await contexto.route('**/api/**', async (route) => {
    const url = new URL(route.request().url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'configuracoes'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path === '/api/pedidos/resumo') return ok({ ...RESUMO, atrasados: servidor.atrasados })
    if (path === '/api/pedidos') {
      const consulta = Object.fromEntries(url.searchParams)
      listas.push(consulta)
      await servidor.espera
      const achados = consulta.status === 'atrasado' && (!servidor.conhece || !servidor.atrasados) ? [] : filtrar(consulta.status)
      return ok(achados, { meta: { totalCount: servidor.total ?? achados.length } })
    }
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([], { meta: { total: 0, totalCount: 0 } })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(15000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.clock.setFixedTime(AGORA)
  await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 45000 })
  await page.locator('tbody tr').first().waitFor({ timeout: 45000 })
  const faixa = page.getByRole('region', { name: 'Indicadores dos pedidos' })
  await faixa.locator('h3').first().waitFor({ state: 'attached' })
  const tocar = (alvo) => (toque ? alvo.tap() : alvo.click())
  // No celular o atalho é o da linha recolhida; no computador, o do quadro aberto.
  const atalho = faixa.getByRole('button', { name: `${ATRASADOS} atrasados`, exact: true }).filter({ visible: true })
  const escolher = async (opcao, campo = 'Situação') => {
    await tocar(page.getByRole('combobox', { name: campo }))
    await tocar(page.getByRole('option', { name: opcao, exact: true }))
  }
  return { contexto, page, faixa, tocar, atalho, escolher, listas, toque, servidor }
}

const limpo = async (alvo) => (await alvo.innerText()).replace(/\u00a0/g, ' ')
const ate = async (condicao, oQue) => {
  for (const fim = performance.now() + 15000; performance.now() < fim; await new Promise((r) => { setTimeout(r, 75) })) if (await condicao()) return
  assert.fail(`não aconteceu: ${oQue}`)
}
const linhas = (page) => page.locator('tbody tr')
const temLinhas = (page, n) => ate(async () => (await linhas(page).count()) === n, `${n} linhas na lista`)
const pressionado = (atalho, valor) => ate(async () => (await atalho.getAttribute('aria-pressed')) === String(valor), `aria-pressed ${valor}`)
const contagem = (faixa) => limpo(faixa.locator('strong').filter({ hasText: /pedidos?$/ }).filter({ visible: true }))
async function soAtrasados({ page, faixa, listas }) {
  await temLinhas(page, ATRASADOS)
  assert.equal(listas.at(-1).status, 'atrasado')
  for (const nome of ['Benício', 'Dário', 'Fausto']) assert.equal(await linhas(page).filter({ hasText: nome }).count(), 1, nome)
  await ate(async () => (await contagem(faixa)) === `${ATRASADOS} de ${PEDIDOS.length} pedidos`, 'contagem da lista filtrada')
}

const casos = []
const caso = (nome, largura, fn, opcoes) => casos.push(async () => {
  let c
  try {
    c = await abrirCena(largura, opcoes)
    await fn(c); console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    falhas.push(nome)
    console.log(`FALHA ${largura} ${nome}\n      ${e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 300)}`)
  } finally { await c?.contexto.close() }
})
const negou = (c) => c.page.getByText('Nenhum passou da hora marcada.', { exact: true }).count()

for (const largura of (process.env.LARGURAS ?? '1366').split(',').map(Number)) {
  caso('atalho mostra só os atrasados e o segundo toque volta a todos', largura, async (c) => {
    if (!c.toque) assert.equal(await c.atalho.getAttribute('title'), 'Mostrar só os atrasados')
    await pressionado(c.atalho, false)
    await c.tocar(c.atalho)
    await soAtrasados(c)
    await pressionado(c.atalho, true)
    assert.equal(c.listas.at(-1).sort, 'urgencia')
    if (!c.toque) assert.equal(await c.atalho.getAttribute('title'), 'Mostrar todas as situações')
    await c.tocar(c.atalho)
    await temLinhas(c.page, PEDIDOS.length)
    await pressionado(c.atalho, false)
    assert.equal(c.listas.at(-1).status, undefined)
    assert.equal(c.listas.at(-1).sort, 'criadoem')
  })
  caso('trocar a Situação desliga o atalho e não sobra a ordem de urgência', largura, async (c) => {
    await c.tocar(c.atalho)
    await soAtrasados(c)
    await c.escolher('Em preparo')
    await temLinhas(c.page, 2)
    await pressionado(c.atalho, false)
    assert.equal(c.listas.at(-1).status, 'preparando')
    assert.equal(c.listas.at(-1).sort, 'criadoem')
  })
  caso('escolher "Atrasados" no filtro liga o atalho e respeita a ordem', largura, async (c) => {
    await c.escolher('Atrasados')
    await soAtrasados(c)
    await pressionado(c.atalho, true)
    assert.equal(c.listas.at(-1).sort, 'criadoem')
    await c.escolher('Todas')
    await temLinhas(c.page, PEDIDOS.length)
    await pressionado(c.atalho, false)
    assert.equal(c.listas.at(-1).sort, 'criadoem')
  })
  caso('o Excel pede a mesma situação', largura, async (c) => {
    await c.tocar(c.atalho)
    await soAtrasados(c)
    const antes = c.listas.length
    const excel = c.page.getByRole('button', { name: 'Exportar os pedidos do filtro para Excel' })
    if (!(await excel.isVisible())) await c.tocar(c.page.getByRole('button', { name: 'Mais opções da tela', exact: true }))
    await c.tocar(excel)
    await ate(() => c.listas.slice(antes).some((l) => l.pageSize !== '20'), 'leitura da planilha')
    assert.equal(c.listas.slice(antes).find((l) => l.pageSize !== '20').status, 'atrasado')
  })
  for (const [por, entrar] of [['pelo atalho', (c) => c.tocar(c.faixa.getByRole('button', { name: '2 atrasados', exact: true }).filter({ visible: true }))], ['pelo filtro', (c) => c.escolher('Atrasados')]]) {
    caso(`mais um passou da hora com a tela aberta; ${por}, botão e lista dizem o mesmo número`, largura, async (c) => {
      c.servidor.atrasados = ATRASADOS
      const antes = c.listas.length
      await entrar(c)
      await soAtrasados(c)
      await pressionado(c.atalho, true)
      assert.equal(c.listas.length, antes + 1, 'a lista é lida uma vez só')
    }, { atrasados: 2 })
  }
  const proxima = (c) => c.tocar(c.page.getByRole('button', { name: 'Próxima', exact: true }))
  for (const [oQue, trocar, pede, chegar] of [
    ['a ordem', (c) => c.escolher('Cliente (A a Z)', 'Ordem'), { sort: 'cliente' }],
    ['a página', proxima, { page: '2' }],
    ['a página de volta', (c) => c.tocar(c.page.getByRole('button', { name: 'Anterior', exact: true })), { page: '1' }, proxima],
    ['só a página, ao confirmar a data já escolhida,', (c) => c.escolher('Qualquer data', 'Feito em'), { page: '1' }, proxima],
  ]) {
    caso(`mais um passou da hora com os atrasados na tela: trocar ${oQue} também relê o número do botão`, largura, async (c) => {
      // O número e a lista saem juntos, em dois pedidos, e chegam em qualquer ordem; "40 de 7 pedidos" só aparece com os dois lidos.
      const lida = (pagina) => ate(async () => c.listas.at(-1).page === pagina && (await contagem(c.faixa).catch(() => '')) === `40 de ${PEDIDOS.length} pedidos`, `página ${pagina} lida`)
      await c.escolher('Atrasados')
      await temLinhas(c.page, ATRASADOS)
      await lida('1')
      if (chegar) {
        await chegar(c)
        await lida('2')
      }
      c.servidor.atrasados = ATRASADOS
      const antes = c.listas.length
      await trocar(c)
      await c.atalho.waitFor()
      await ate(() => c.listas.length > antes, 'a lista relida')
      assert.equal(c.listas.length, antes + 1, 'a lista é lida uma vez só')
      for (const [campo, valor] of Object.entries(pede)) assert.equal(c.listas.at(-1)[campo], valor, `a lista pede ${campo}`)
    }, { atrasados: 2, total: 40 })
  }
  caso('a ordem escolhida à mão fica ao entrar e ao sair; a de urgência só existe nos atrasados', largura, async (c) => {
    await c.escolher('Cliente (A a Z)', 'Ordem')
    await c.escolher('Atrasados')
    await soAtrasados(c)
    assert.equal(c.listas.at(-1).sort, 'cliente')
    await c.tocar(c.atalho)
    await temLinhas(c.page, PEDIDOS.length)
    assert.equal(c.listas.at(-1).sort, 'cliente', 'sair pelo atalho não troca a ordem')
    await c.escolher('Atrasados')
    await soAtrasados(c)
    await c.escolher('Mais atrasados primeiro', 'Ordem')
    await ate(() => c.listas.at(-1).sort === 'urgencia', 'ordem de urgência pelo campo')
    await c.escolher('Todas')
    await temLinhas(c.page, PEDIDOS.length)
    assert.equal(c.listas.at(-1).sort, 'criadoem')
    await c.tocar(c.page.getByRole('combobox', { name: 'Ordem' }))
    await c.page.getByRole('option', { name: 'Mais recentes', exact: true }).waitFor()
    assert.equal(await c.page.getByRole('option', { name: 'Mais atrasados primeiro' }).count(), 0)
  })
  caso('outro número da faixa também sai dos atrasados e da ordem de urgência', largura, async (c) => {
    await c.tocar(c.atalho)
    await soAtrasados(c)
    if (c.toque) await c.tocar(c.faixa.getByText('Ver tudo'))
    await c.tocar(c.faixa.getByRole('button', { name: /aguardando pagamento/ }))
    await temLinhas(c.page, 1)
    assert.equal(c.listas.at(-1).status, 'aguardando_pagamento')
    assert.equal(c.listas.at(-1).sort, 'criadoem')
  })
  caso('com a lista a caminho, ou numa API que não conhece "atrasado", não nega o número do botão', largura, async (c) => {
    await c.escolher('Cancelado')
    await c.page.getByText('Nenhum pedido com estes filtros', { exact: true }).waitFor()
    let soltar
    c.servidor.espera = new Promise((r) => { soltar = r })
    await c.tocar(c.atalho)
    await pressionado(c.atalho, true)
    assert.equal(await negou(c), 0, 'lista a caminho')
    soltar()
    await ate(async () => (await contagem(c.faixa)) === `0 de ${PEDIDOS.length} pedidos`, 'lista vazia lida')
    assert.equal(await negou(c), 0, 'API que não conhece o recorte')
  }, { conhece: false })
  caso('o número já diz zero, mas só a lista lida autoriza a dizer que não há atrasado', largura, async (c) => {
    await c.escolher('Cancelado')
    await c.page.getByText('Nenhum pedido com estes filtros', { exact: true }).waitFor()
    let soltar
    c.servidor.espera = new Promise((r) => { soltar = r })
    await c.escolher('Atrasados')
    await ate(() => c.listas.at(-1).status === 'atrasado', 'lista pedida')
    assert.equal(await negou(c), 0, 'lista a caminho')
    soltar()
    await ate(async () => (await negou(c)) === 1, 'lista vazia lida')
  }, { atrasados: 0 })
  caso('sem nenhum atrasado, diz "Nenhum pedido atrasado"; com outro filtro, a frase de sempre', largura, async (c) => {
    await c.escolher('Atrasados')
    await c.page.getByText('Nenhum pedido atrasado', { exact: true }).waitFor()
    await c.page.getByText('Nenhum passou da hora marcada.', { exact: true }).waitFor()
    await c.page.getByRole('searchbox', { name: 'Buscar pedido' }).fill('zzz')
    await ate(async () => c.listas.at(-1).search === 'zzz' && (await contagem(c.faixa).catch(() => '')) === `0 de ${PEDIDOS.length} pedidos`, 'busca vazia lida')
    await c.page.getByText('Nenhum pedido com estes filtros', { exact: true }).waitFor()
    assert.equal(await negou(c), 0, 'com busca, a frase não fala do prazo')
    await c.tocar(c.page.getByRole('button', { name: 'Limpar filtros' }))
    await temLinhas(c.page, PEDIDOS.length)
  }, { atrasados: 0 })
}

await Promise.all(Array.from({ length: 3 }, async () => { for (let um = casos.shift(); um; um = casos.shift()) await um() }))
if (erros.length) { falhas.push('pageerror'); console.log('FALHA pageerror ' + [...new Set(erros)].join(' | ').slice(0, 300)) }
await browser.close()
console.log(falhas.length ? `\n${falhas.length} falha(s)` : '\nok    4175 pedidos: só os atrasados')
process.exit(falhas.length ? 1 : 0)
