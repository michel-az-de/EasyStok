// #3459: contadores nos cartões do Início e os rostos da fila do Atendimento. Domínio em Node e Início no navegador
// com a API simulada (PLAYWRIGHT_MODULE e CONSOLE_URL vêm do rodar-provas.mjs).
//   node ferramentas/rodar-provas.mjs contadores-hall
import assert from 'node:assert/strict'
import { createRequire, registerHooks } from 'node:module'
import { mkdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

// Imports sem extensão, como o Vite resolve; JSON do console vira módulo.
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      for (const ext of ['.js', '.jsx']) { try { return proximo(spec + ext, contexto) } catch { /* próximo formato */ } }
    }
    return proximo(spec, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('.json') && !url.includes('/node_modules/')) return { format: 'module', source: 'export default ' + readFileSync(new URL(url), 'utf8'), shortCircuit: true }
    return proximo(url, contexto)
  },
})

const { pendenciaDoModulo, rostosDoAtendimento, resumoDoAtalho, ROTULO_PRECISA_DE_VOCE } = await import('../src/dominio/pulsoDoHall.js')
const { conversaDaApi } = await import('../src/infra/api/traducaoConversas.js')
const { consultaDoResumo } = await import('../src/dominio/pedidosCadastro.js')

const resumo = (id, campos) => ({ id, situacao: 'Assumida', aguardaResposta: false, assumidaPorUsuarioId: 'u1', clienteId: `c-${id}`, contatoNome: `Pessoa ${id}`, contatoIdExterno: '+5511900000000', fotoUrl: null, ...campos })
// #4068: a inbox chega como o hubApi entrega: o resumo da API mais a conversa no formato da regra da fila.
const conversa = (id, campos) => {
  const item = { ...resumo(id, campos), ultimaMensagemEm: new Date(Date.now() - 60000).toISOString() }
  if (item.aguardaResposta) item.ultimaMensagemEntradaEm = item.ultimaMensagemEm
  return { ...item, conversa: conversaDaApi(item, [], null) }
}
const inbox = (itens, extra = {}) => ({ atendimento: { estado: 'ok', dados: { itens, parcial: false, ...extra } } })

{
  // O número da linha que já existe sai à parte, para o cartão mostrar maior; o texto inteiro não muda.
  const fontes = inbox([conversa('a', { aguardaResposta: true }), conversa('b', { assumidaPorUsuarioId: null }), conversa('c')])
  assert.deepEqual(pendenciaDoModulo('atendimento', fontes), { texto: '2 conversas precisam de você', atencao: true, numero: '2' })
  assert.deepEqual(pendenciaDoModulo('atendimento', inbox([conversa('a', { aguardaResposta: true })], { parcial: true })), { texto: '1+ conversa precisa de você', atencao: true, numero: '1+' })
  assert.equal(pendenciaDoModulo('atendimento', inbox([])).numero, undefined, 'sem conversa esperando não há número')
  const kds = { pedidos: { estado: 'ok', dados: { itens: [{ id: 'p1', status: 'preparando' }, { id: 'p2', status: 'pronto' }, { id: 'p3', status: 'pronto' }] } } }
  assert.equal(pendenciaDoModulo('cozinha', kds).numero, '1')
  assert.equal(pendenciaDoModulo('entregas', kds).numero, '2')
  assert.equal(pendenciaDoModulo('producao', { producao: { estado: 'ok', dados: { vencidos: [{}, {}, {}] } } }).numero, '3')
  const cardapio = { cardapio: { estado: 'ok', dados: { itens: [{ hoje: true, pendencias: [] }, { hoje: true, pendencias: [] }, { hoje: false, arquivado: true, pendencias: [] }] } } }
  assert.equal(pendenciaDoModulo('cardapio', cardapio).numero, '2')
  assert.equal(pendenciaDoModulo('financeiro', { financeiro: { estado: 'ok', dados: { aberto: true } } }).numero, undefined, 'o caixa não ganha número')
  console.log('ok domínio: o número da linha viva sai à parte, sem mudar o texto')
}
{
  // Rostos: quem precisa de você (a mesma regra do número); leads = conversa aberta sem cadastro.
  const itens = [
    conversa('a', { aguardaResposta: true, fotoUrl: '/api/clientes/c-a/foto?v=1' }),
    conversa('b', { assumidaPorUsuarioId: null, clienteId: null, contatoNome: '' }),
    conversa('c', { aguardaResposta: true }), conversa('d', { aguardaResposta: true }), conversa('e', { aguardaResposta: true }),
    conversa('f', { clienteId: null }),
    conversa('g', { situacao: 'Encerrada', clienteId: null }),
    conversa('h'),
  ]
  const rostos = rostosDoAtendimento(inbox(itens))
  assert.equal(rostos.precisa.total, 5)
  assert.equal(rostos.precisa.rostos.length, 4, 'até 4 rostos')
  assert.deepEqual(rostos.precisa.rostos[0], { id: 'a', nome: 'Pessoa a', foto: '/api/clientes/c-a/foto?v=1' })
  assert.deepEqual(rostos.precisa.rostos[1], { id: 'b', nome: '', foto: null }, 'sem nome não vira telefone')
  assert.equal(rostos.leads, 2, 'b e f estão abertas sem cadastro; g está encerrada')
  assert.equal(rostos.rotulo, ROTULO_PRECISA_DE_VOCE)
  assert.equal(rostosDoAtendimento({ atendimento: { estado: 'erro', dados: { itens } } }), null, 'falha não mostra rosto velho')
  assert.equal(rostosDoAtendimento({}), null)
  assert.equal(rostos.precisa.resto, '+1')
  assert.equal(rostos.precisa.totalTexto, '5')
  assert.equal(rostos.leadsTexto, '2 leads sem cadastro')
  assert.equal(rostosDoAtendimento(inbox([conversa('u', { clienteId: null })])).leadsTexto, '1 lead sem cadastro')
  // Leitura parcial (mais de 1000 conversas): nenhum total dos rostos se diz exato, como a linha "N+ conversas".
  const parcial = rostosDoAtendimento(inbox(itens, { parcial: true }))
  assert.equal(parcial.precisa.resto, '1+', 'parcial: "1 ou mais" além dos rostos')
  assert.equal(parcial.precisa.totalTexto, '5+')
  assert.equal(parcial.leadsTexto, '2+ leads sem cadastro')
  // Identidade em revisão (o vínculo com o cadastro não está confirmado): o rosto não mostra a inicial do nome.
  const revisao = rostosDoAtendimento(inbox([conversa('r', { aguardaResposta: true, clienteId: null, vinculoEmRevisao: true, contatoNome: 'Nome Provável' })]))
  assert.equal(revisao.precisa.rostos[0].nome, '')
  console.log('ok domínio: rostos de quem precisa de você, leads sem cadastro')
}
{
  // Atalhos: Clientes e Pedidos com o número da tela de destino; falha ou 403 deixa o resumo de sempre.
  const clientes = (dados, estado = 'ok') => ({ clientes: { estado, dados } })
  assert.deepEqual(resumoDoAtalho('clientes', clientes({ total: 38, semPedido: 12, recompra: 2 })), { numero: '38', texto: '38 clientes', apoio: '12 sem pedido · 2 recompra' })
  assert.deepEqual(resumoDoAtalho('clientes', clientes({ total: 1, semPedido: 0, recompra: 0 })), { numero: '1', texto: '1 cliente', apoio: '0 sem pedido · 0 recompra' })
  assert.equal(resumoDoAtalho('clientes', clientes({ total: 38 }, 'erro')), null, '403 ou falha: sem número')
  assert.equal(resumoDoAtalho('clientes', {}), null)
  const vendas = (dados, estado = 'ok') => ({ vendas: { estado, dados } })
  const hoje = resumoDoAtalho('pedidos', vendas({ pedidos: 3, vendido: 336, anterior: { vendido: 168 } }))
  assert.equal(hoje.numero, '3')
  assert.equal(hoje.texto, '3 pedidos hoje')
  assert.match(hoje.apoio, /^R\$\s?336,00 vendidos · \+100% sobre ontem até esta hora/)
  assert.doesNotMatch(hoje.apoio, /\(/, 'resumo rápido: o valor de ontem fica na tela Pedidos')
  assert.deepEqual(resumoDoAtalho('pedidos', vendas({ pedidos: 0, vendido: 0, anterior: { vendido: 0 } })), { numero: '0', texto: 'Nenhum pedido hoje', apoio: 'Sem vendas também ontem até esta hora' })
  assert.equal(resumoDoAtalho('pedidos', vendas({ pedidos: 3, vendido: 336 }, 'erro')), null)
  assert.equal(resumoDoAtalho('cadastros', clientes({ total: 38 })), null)
  // O "hoje" é o da tela Pedidos (período Hoje), no dia da loja: 22h de 28/11 em SP já é 29/11 no UTC.
  assert.equal(consultaDoResumo({ periodo: 'hoje' }, Date.parse('2026-11-29T01:00:00Z')).desde, '2026-11-28')
  console.log('ok domínio: Clientes e Pedidos com o número da tela de destino e o dia da loja')
}

// --- Navegador ----------------------------------------------------------------------------------------------------
if (!process.env.CONSOLE_URL) {
  console.log('--  prova de navegador pulada: defina CONSOLE_URL (o rodar-provas.mjs sobe o Vite) e PLAYWRIGHT_MODULE')
  process.exit(0)
}
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL
const evidencias = process.env.EVIDENCIAS_UX ?? 'builds/prova-contadores-hall'
mkdirSync(evidencias, { recursive: true })
const catalogo = ['cardapio', 'producao', 'atendimento', 'cozinha', 'financeiro', 'campanhas', 'configuracoes', 'entregas', 'cadastros']
const empresa = '11111111-1111-4111-8111-111111111111'
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64')
// Seis conversas precisam de você (uma com foto, uma sem nome nem cadastro), uma aberta sem cadastro (lead).
const CONVERSAS = [
  conversa('a', { aguardaResposta: true, contatoNome: 'Ana Souza', fotoUrl: `/api/clientes/${empresa.replace('1111-4', '3333-4')}/foto?v=${'a'.repeat(32)}` }),
  conversa('b', { assumidaPorUsuarioId: null, clienteId: null, contatoNome: '' }),
  ...['c', 'd', 'e', 'f'].map((id) => conversa(id, { aguardaResposta: true })),
  conversa('ia1', { clienteId: null, contatoNome: 'Bruno Lima' }),
  conversa('h'),
]
const TOTAIS = { todos: 38, lead: 12, recompra: 2 }
const browser = await chromium.launch({ headless: true })
const erros = []
let ultimaPagina

async function abrir({ largura = 1440, altura = 900, tema = 'light', clientes = 'ok', relogio = false } = {}) {
  const context = await browser.newContext({ viewport: { width: largura, height: altura }, colorScheme: tema })
  if (relogio) await context.clock.install()
  const chamadas = []
  await context.addInitScript((empresa) => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000, empresa: { id: empresa }, usuario: { id: 'u1', nome: 'Dona da casa' } }))
  }, empresa)
  await context.route((url) => url.pathname.startsWith('/api/'), async (route) => {
    const url = new URL(route.request().url())
    chamadas.push({ path: url.pathname, busca: Object.fromEntries(url.searchParams) })
    assert.equal(route.request().method(), 'GET', `escrita no Início: ${url.pathname}`)
    const ok = (data, meta) => route.fulfill({ json: meta ? { data, meta } : { data } })
    if (url.pathname === '/api/auth/me/modulos') return ok({ modulos: catalogo.map((id) => ({ id, liberado: true })), acoes: { verPedidos: true } })
    if (url.pathname.endsWith('/foto')) return route.fulfill({ status: 200, contentType: 'image/png', body: PNG })
    if (url.pathname === '/api/clientes') {
      if (clientes === '403') return route.fulfill({ status: 403, json: { error: { code: 'FORBIDDEN', message: 'Sem acesso' } } })
      return ok([{ id: 'c-1' }], { totalCount: TOTAIS[url.searchParams.get('relacionamento') ?? 'todos'] })
    }
    if (url.pathname === '/api/pedidos/resumo') return ok({ pedidos: 3, vendido: 336, primeiraCompra: 1, recompra: 2, anterior: { pedidos: 1, vendido: 168 } })
    if (url.pathname === '/api/pedidos') return ok([], { totalCount: 0 })
    if (url.pathname === '/api/atendimento/conversas') return ok(CONVERSAS)
    if (url.pathname === '/api/caixa/dia') return ok({ saldoEsperado: 300, saldoInicial: 300, aberto: true, fechado: false, linhasExtras: [] })
    return ok([])
  })
  const page = await context.newPage()
  ultimaPagina = page
  page.on('pageerror', (erro) => { erros.push(erro.message); console.error('Erro de página:', erro.message) })
  await page.goto(origem + '/#/')
  await page.getByRole('heading', { level: 1 }).waitFor()
  return { context, page, chamadas }
}
const foto = async (page, nome) => {
  await page.evaluate(async () => { await document.fonts.ready; await Promise.all(document.getAnimations().map((a) => a.finished.catch(() => {}))) })
  await page.screenshot({ path: join(evidencias, nome + '.png'), fullPage: true })
}
const controlesNoInicio = (page) => page.evaluate(() => {
  const hall = document.querySelector('h1').closest('main').parentElement
  return [...hall.querySelectorAll('a, button, input, select, textarea, summary')]
    .filter((el) => !el.closest('nav[aria-label="Navegação"], nav[aria-label="Atalhos dos módulos"]') && el.getClientRects().length > 0).length
})

try {
  {
    const { context, page, chamadas } = await abrir()
    const atendimento = page.locator('li[data-modulo="atendimento"]')
    const clientes = page.locator('li[data-atalho="clientes"]')
    const pedidos = page.locator('li[data-atalho="pedidos"]')
    await clientes.getByText('38 clientes').waitFor()
    await pedidos.getByText('3 pedidos hoje').waitFor()
    // A linha de apoio fica colada na do número (sem herdar a margem do subtítulo do Início).
    const vao = await clientes.evaluate((li) => li.querySelector('[class*="apoioAtalho"]').getBoundingClientRect().top - li.querySelector('[class*="pendencia"]').getBoundingClientRect().bottom)
    assert.ok(vao <= 8, `vão de ${vao}px entre o número e o apoio`)
    // Valor: o número é o meta.totalCount da consulta da tela Clientes (Todas, Sem pedido, Recompra), uma linha só.
    const deClientes = chamadas.filter((c) => c.path === '/api/clientes')
    assert.deepEqual(deClientes.map((c) => c.busca.relacionamento ?? 'todos').sort(), ['lead', 'recompra', 'todos'])
    for (const c of deClientes) { assert.equal(c.busca.pageSize, '1'); assert.equal(c.busca.empresaId, empresa) }
    assert.equal(await clientes.locator('strong').innerText(), String(TOTAIS.todos))
    assert.match(await clientes.innerText(), /12 sem pedido · 2 recompra/)
    // Pedidos: o resumo do período Hoje da tela Pedidos, no dia da loja.
    const resumo = chamadas.find((c) => c.path === '/api/pedidos/resumo')
    assert.equal(resumo.busca.desde, consultaDoResumo({ periodo: 'hoje' }, Date.now()).desde)
    assert.equal(await pedidos.locator('strong').innerText(), '3')
    assert.match(await pedidos.innerText(), /R\$\s?336,00 vendidos · \+100% sobre ontem até esta hora$/m, 'o resumo rápido sem o valor de ontem')
    // Atendimento: o número maior, os rostos (foto quando há, inicial quando não) e os leads sem cadastro.
    assert.equal(await atendimento.locator('strong').innerText(), '6')
    assert.match(await atendimento.innerText(), /6 aguardando atendimento/)
    const rostos = atendimento.locator('[data-rostos]')
    await rostos.locator('img[alt="Foto de Ana Souza"]').waitFor()
    assert.doesNotMatch(await atendimento.innerText(), /Precisa de você|precisam de você/, 'um nome só para a fila (#4069)')
    assert.match(await rostos.innerText(), /\+2/)
    assert.doesNotMatch(await atendimento.innerText(), /leads? sem cadastro/, 'o cartão mostra só quem espera')
    assert.equal(await rostos.locator('img').count(), 1, 'só a conversa com foto mostra foto')
    assert.equal(await rostos.locator('[class*="inicial"]').count(), 3, 'os outros 3 rostos mostram a inicial (ou o ícone, sem nome)')
    assert.doesNotMatch(await atendimento.innerText(), /\+55|900000/, 'telefone nunca aparece no Início')
    assert.equal(await rostos.locator('a, button').count(), 0, 'rosto não é link nem botão')
    assert.equal(await page.locator('[data-rostos] [aria-hidden="true"] img').count(), 1, 'a pilha de rostos fica fora do leitor de tela')
    const noInicio = await controlesNoInicio(page)
    assert.ok(noInicio <= 20, `${noInicio} controles no Início com os contadores (teto 20)`)
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    // Ciclo: voltar à janela relê a fila na hora, mas Clientes e Pedidos só depois de 1 min (e a cada 5).
    const antes = { clientes: deClientes.length, inbox: chamadas.filter((c) => c.path === '/api/atendimento/conversas').length }
    await page.evaluate(() => window.dispatchEvent(new Event('focus')))
    await page.waitForTimeout(800)
    assert.ok(chamadas.filter((c) => c.path === '/api/atendimento/conversas').length > antes.inbox, 'a fila relê ao voltar')
    assert.equal(chamadas.filter((c) => c.path === '/api/clientes').length, antes.clientes, 'Clientes não relê antes de 1 min')
    await foto(page, '1440-claro')
    await context.close()
    console.log(`ok navegador: números da tela de destino, rostos com foto e inicial, ${noInicio} controles (teto 20)`)
  }
  for (const [largura, altura, tema] of [[1440, 900, 'dark'], [1366, 768, 'light'], [390, 844, 'light']]) {
    const { context, page } = await abrir({ largura, altura, tema })
    await page.locator('li[data-atalho="clientes"]').getByText('38 clientes').waitFor()
    await page.locator('[data-rostos] img').waitFor()
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `rolagem lateral em ${largura}`)
    // Nada do cartão vaza: rostos e linhas ficam dentro do cartão.
    const vaza = await page.evaluate(() => [...document.querySelectorAll('li[data-modulo="atendimento"] [data-rostos] *, li[data-atalho] span')]
      .some((el) => { const c = el.closest('li').getBoundingClientRect(); const r = el.getBoundingClientRect(); return r.right > c.right + 1 || r.bottom > c.bottom + 1 }))
    assert.equal(vaza, false, `conteúdo vaza do cartão em ${largura}`)
    await foto(page, `${largura}-${tema === 'dark' ? 'escuro' : 'claro'}`)
    await context.close()
  }
  console.log('ok navegador: 1440 claro e escuro, 1366 e 390 sem rolagem lateral nem vazamento')
  {
    // Ciclo com o relógio da página: o foco relê Clientes e Pedidos só depois de 1 min, o relógio de 5 min relê
    // sozinho e, com a aba oculta, nenhum dos dois ciclos lê.
    const { context, page, chamadas } = await abrir({ relogio: true })
    await page.locator('li[data-atalho="clientes"]').getByText('38 clientes').waitFor()
    const conta = (path) => chamadas.filter((c) => c.path === path).length
    const espera = async (path, n, porque) => {
      for (let i = 0; i < 50 && conta(path) < n; i += 1) await page.waitForTimeout(100)
      assert.equal(conta(path), n, porque)
    }
    const inicio = { clientes: conta('/api/clientes'), vendas: conta('/api/pedidos/resumo'), inbox: conta('/api/atendimento/conversas') }
    assert.deepEqual({ ...inicio, inbox: undefined }, { clientes: 3, vendas: 1, inbox: undefined })
    // O ciclo de 60 s (fila, cozinha, caixa) relê sozinho, sem foco; Clientes espera o seu relógio de 5 min.
    await page.clock.fastForward(61_000)
    await espera('/api/atendimento/conversas', inicio.inbox + 1, 'o relógio de 60 s relê a fila sozinho')
    assert.equal(conta('/api/clientes'), 3, 'sem foco, Clientes não relê no relógio de 60 s')
    await page.evaluate(() => window.dispatchEvent(new Event('focus')))
    await espera('/api/clientes', 6, 'passado 1 min, o foco relê Clientes')
    await espera('/api/pedidos/resumo', 2, 'e Pedidos')
    const visivel = (estado) => page.evaluate((estado) => {
      Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => estado })
      document.dispatchEvent(new Event('visibilitychange'))
    }, estado)
    await visivel('hidden')
    const inbox = conta('/api/atendimento/conversas')
    await page.clock.fastForward(300_000)
    await page.waitForTimeout(500)
    assert.equal(conta('/api/clientes'), 6, 'aba oculta: o relógio de 5 min não lê')
    assert.equal(conta('/api/atendimento/conversas'), inbox, 'aba oculta: o ciclo de 60 s também não')
    await visivel('visible')
    await espera('/api/clientes', 9, 'a aba volta a aparecer e relê')
    await page.clock.fastForward(300_000)
    await espera('/api/clientes', 12, 'o relógio de 5 min relê sozinho')
    await context.close()
    console.log('ok navegador: ciclo de 5 min, foco depois de 1 min e pausa com a aba oculta')
  }
  {
    // 403 em Clientes: o cartão volta ao resumo de sempre e o de Pedidos continua com o número.
    const { context, page } = await abrir({ clientes: '403' })
    await page.locator('li[data-atalho="pedidos"]').getByText('3 pedidos hoje').waitFor()
    await page.waitForTimeout(500)
    assert.match(await page.locator('li[data-atalho="clientes"]').innerText(), /Ficha, histórico e pedidos/)
    assert.equal(await page.locator('li[data-atalho="clientes"] strong').count(), 0)
    await context.close()
    console.log('ok navegador: 403 em Clientes some só daquele cartão')
  }
  {
    // Modo demonstração: o Vite sem VITE_FONTE_DADOS=api. Nenhuma contagem nova vai à rede.
    delete process.env.VITE_FONTE_DADOS
    const { createServer } = await import('vite')
    const demo = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), logLevel: 'silent', server: { host: '127.0.0.1', port: 0, strictPort: false } })
    await demo.listen()
    try {
      const context = await browser.newContext({ viewport: { width: 1440, height: 900 } })
      const chamadas = []
      await context.route((url) => url.pathname.startsWith('/api/'), (route) => { chamadas.push(new URL(route.request().url()).pathname); return route.fulfill({ json: { data: [] } }) })
      const page = await context.newPage()
      ultimaPagina = page
      await page.goto(demo.resolvedUrls.local[0].replace(/\/$/, '') + '/#/', { waitUntil: 'networkidle', timeout: 120_000 })
      await page.getByRole('heading', { level: 1 }).waitFor({ timeout: 60_000 })
      await page.waitForTimeout(1_500)
      assert.ok(await page.locator('li[data-modulo]').count() > 0, 'a demonstração mostra os cartões (não caiu no login)')
      assert.deepEqual(chamadas.filter((c) => c === '/api/clientes' || c === '/api/pedidos/resumo'), [], 'nenhuma contagem na demonstração')
      assert.equal(await page.locator('[data-rostos]').count(), 0)
      await context.close()
      console.log(`ok navegador: demonstração sem contagem nova (${chamadas.length} chamadas /api no total)`)
    } finally { await demo.close() }
  }
  assert.deepEqual(erros, [], 'erros no console')
  console.log('prova-contadores-hall: ok')
} catch (erro) {
  if (erros.length > 0) console.log('erros da página:', erros)
  await ultimaPagina?.screenshot({ path: join(evidencias, 'falha.png') }).catch(() => {})
  throw erro
} finally {
  await browser.close()
}
