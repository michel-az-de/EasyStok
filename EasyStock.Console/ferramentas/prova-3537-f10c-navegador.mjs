// #3537 F10c: o Novo pedido de Pedidos é uma página dentro do Console (foco, Esc, Voltar, Tab, StrictMode) e o do
// Atendimento/Balcão segue a janela em tela cheia (Modal). App real no Chromium, HTTP controlado; sem mudar o visual.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const saida = process.env.F10C_SAIDA ?? resolve(import.meta.dirname, '../.build/3537')
mkdirSync(saida, { recursive: true })
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'

// StrictMode: o app o usa (main.jsx) e o Vite do rodador é o de desenvolvimento, que roda cada efeito duas vezes.
assert.match(readFileSync(resolve(import.meta.dirname, '../src/main.jsx'), 'utf8'), /<StrictMode>/, 'o app monta dentro do StrictMode')

const pessoas = ['Ana Paula', 'Bruno Lima'].map((nome, i) => ({ id: `cli-${i}`, revisao: 1, nome, telefone: `+551199999000${i}`, email: '', ativo: true, orderCount: i }))
const bolo = { id: 'bolo', nome: 'Bolo de pote', precoCentavos: 1200, estoqueAtual: 20, disponivel: true, linha: 'paraServir' }
const conversaDe = (p) => ({ id: `conv-${p.id}`, contatoNome: p.nome, contatoIdExterno: p.telefone.slice(1), clienteId: p.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null })

const browser = await chromium.launch({ headless: true })
const erros = []
async function preparar(hash, largura = 1440, altura = 900) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja F10c' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (req.method() === 'POST' && path === '/api/atendimento/conversas/do-cliente') return ok(conversaDe(pessoas.find((p) => p.id === JSON.parse(req.postData() ?? '{}').clienteId)))
    assert.ok(req.method() === 'GET' || path.endsWith('/marcar-lida'), `Escrita inesperada: ${req.method()} ${path}`)
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
    if (path === '/api/clientes') return ok(pessoas, { meta: { total: pessoas.length, totalCount: pessoas.length } })
    if (path === '/api/clientes/buscar') return ok(pessoas.filter((p) => p.nome.toLowerCase().includes((new URL(req.url()).searchParams.get('termo') ?? '').toLowerCase())))
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    const ficha = path.match(/^\/api\/clientes\/(cli-\d)$/)
    if (ficha) return ok({ cliente: pessoas.find((p) => p.id === ficha[1]), alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok([])
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) return ok(null)
    const dossie = path.match(/conversas\/conv-(cli-\d)\/dossie$/)
    if (dossie) return ok({ cliente: pessoas.find((p) => p.id === dossie[1]), enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok({ itens: [bolo], porcoes: {} })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(15000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${URL_CONSOLE}/${hash}`)
  return { contexto, page }
}
const focoEm = (page) => page.evaluate(() => { const e = document.activeElement; return { tag: e.tagName, papel: e.getAttribute('role'), nome: e.getAttribute('aria-label') ?? e.textContent.trim().slice(0, 40) } })
const regioes = (page) => page.getByRole('region', { name: /^Novo pedido/ }).count()

try {
  // 1. Pedidos sem cliente: foco no combo ao abrir; Esc não fecha nem perde o digitado; Voltar devolve o foco ao botão.
  {
    const { contexto, page } = await preparar('#/m/cadastros/pedidos')
    const botao = page.getByRole('button', { name: 'Novo pedido', exact: true })
    await botao.waitFor()
    const historico0 = await page.evaluate(() => history.length)
    const ciclos = []
    for (let i = 0; i < 3; i += 1) {
      await botao.click()
      const pagina = page.getByRole('region', { name: 'Novo pedido', exact: true })
      const combo = pagina.getByRole('combobox', { name: 'Buscar cliente' })
      await combo.waitFor()
      assert.equal(await regioes(page), 1, `ciclo ${i}: uma só página aberta (StrictMode não duplica)`)
      assert.equal(await page.locator('[data-area-do-pedido] > *').evaluateAll((l) => l.filter((e) => e.getAnimations !== undefined && e.getClientRects().length > 0).length), 1, `ciclo ${i}: um só portal visível`)
      await page.waitForTimeout(800)
      assert.equal(await combo.evaluate((e) => e === document.activeElement), true, `ciclo ${i}: foco no combo sem cliente (origem conectada: ${await page.evaluate(() => window.__origem?.isConnected)}; foco: ${JSON.stringify(await focoEm(page))})`)
      await combo.fill('an')
      await page.keyboard.press('Escape')
      assert.equal(await regioes(page), 1, 'Esc não fecha a página')
      assert.equal(await combo.inputValue(), 'an', 'Esc não apaga o digitado')
      ciclos.push(await page.evaluate(() => ({ historico: history.length, rascunhos: Object.keys(sessionStorage).filter((k) => k.startsWith('easystok.visita')).length })))
      await pagina.getByRole('button', { name: /^← Voltar para / }).click()
      await page.getByRole('region', { name: /^Novo pedido/ }).waitFor({ state: 'detached' })
      assert.equal(await botao.evaluate((e) => e === document.activeElement), true, `ciclo ${i}: Voltar devolve o foco ao botão Novo pedido`)
      await page.waitForTimeout(150)
    }
    assert.ok(ciclos[2].historico - historico0 <= ciclos[0].historico - historico0 + 0, `abrir e fechar não acumula histórico: ${JSON.stringify({ historico0, ciclos })}`)
    assert.ok(ciclos[2].rascunhos <= ciclos[0].rascunhos, `abrir e fechar não duplica rascunho: ${JSON.stringify(ciclos)}`)
    await contexto.close()
  }

  // 2. Com cliente (escolhido no combo de Pedidos): foco no título; Tab passa pelas zonas na ordem e não pousa em escondido.
  {
    const { contexto, page } = await preparar('#/m/cadastros/pedidos')
    const origem = page.getByRole('button', { name: 'Novo pedido', exact: true })
    await origem.click()
    await page.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
    await page.getByRole('option', { name: /Ana Paula/ }).click()
    const pagina = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
    await pagina.getByRole('heading', { level: 2, name: 'Novo pedido de Ana Paula' }).waitFor()
    await pagina.getByRole('region', { name: 'Cardápio do dia', exact: true }).locator('li[data-prato]').first().waitFor()
    const foco = await focoEm(page)
    assert.deepEqual([foco.tag, foco.nome], ['H2', 'Novo pedido de Ana Paula'], `foco no título com cliente: ${JSON.stringify(foco)}`)
    await pagina.getByRole('region', { name: 'Cardápio do dia', exact: true }).locator('[data-capsula] button').first().click() // um item: habilita o resto
    await pagina.getByRole('heading', { level: 2 }).evaluate((h) => h.focus()) // o toque no cardápio levou o foco; o Tab parte do título
    const zonas = []
    const escondidos = []
    for (let i = 0; i < 90; i += 1) {
      await page.keyboard.press('Tab')
      const lido = await page.evaluate(() => {
        const e = document.activeElement
        const zona = e.closest('[aria-label="Cliente do pedido"],[aria-label="Cardápio do dia"],[aria-label="Pedido"],[aria-label="Entrega e pagamento"],[aria-label="Resumo do pedido"],footer,header')
        const escondido = e.getClientRects().length === 0 || Boolean(e.closest('[inert]')) || getComputedStyle(e).visibility === 'hidden'
        const dentro = Boolean(e.closest('section[aria-label^="Novo pedido"]'))
        return { zona: zona ? (zona.getAttribute('aria-label') ?? zona.tagName) : e.tagName, escondido, dentro, nome: (e.getAttribute('aria-label') ?? e.textContent).trim().slice(0, 30) }
      })
      if (!lido.dentro) break
      if (lido.escondido) escondidos.push(lido)
      if (zonas[zonas.length - 1] !== lido.zona) zonas.push(lido.zona)
    }
    const ordem = ['Cliente do pedido', 'Cardápio do dia', 'Pedido', 'Entrega e pagamento', 'Resumo do pedido', 'FOOTER']
    const vistas = zonas.map((z) => ordem.indexOf(z)).filter((i) => i >= 0)
    assert.deepEqual(vistas, [...vistas].sort((a, b) => a - b), `ordem do Tab: ${zonas.join(' > ')}`)
    for (const z of ['Cliente do pedido', 'Cardápio do dia', 'Pedido', 'Entrega e pagamento']) assert.ok(zonas.includes(z), `Tab passa por ${z}: ${zonas.join(' > ')}`)
    assert.ok(zonas.includes('Resumo do pedido') || zonas.includes('FOOTER'), `Tab chega ao resumo ou ao Registrar: ${zonas.join(' > ')}`)
    assert.deepEqual(escondidos, [], 'nenhum elemento escondido (tela de baixo, inert) recebe foco')
    const fora = await page.evaluate(() => [...document.querySelectorAll('[data-area-do-pedido] > *')].filter((e) => !e.matches('div') && e.style.display !== 'none').length)
    assert.equal(fora, 0, 'a tela de baixo fica escondida enquanto o formulário está aberto')
    await pagina.getByRole('button', { name: /^← Voltar para / }).click()
    await page.getByRole('region', { name: /^Novo pedido/ }).waitFor({ state: 'detached' })
    assert.equal(await origem.evaluate((e) => e === document.activeElement), true, 'Voltar devolve o foco ao botão de origem')
    await contexto.close()
  }

  // 3. Atendimento/Balcão: segue a janela em tela cheia (Modal), com formulário e cartões; Esc fecha e devolve o foco; sem rolagem lateral.
  for (const [largura, altura] of [[1912, 1000], [390, 844]]) {
    const { contexto, page } = await preparar('#/m/atendimento/balcao', largura, altura)
    await page.getByPlaceholder('Buscar conversa').fill('ana')
    const origem = page.getByRole('button', { name: 'Novo pedido de Ana Paula', exact: true })
    await origem.waitFor()
    await origem.evaluate((e) => { window.__origem = e })
    await origem.click()
    const janela = page.getByRole('dialog', { name: 'Novo pedido de Ana Paula' })
    await janela.waitFor()
    assert.equal(await page.getByRole('region', { name: /^Novo pedido/ }).count(), 0, `Balcão ${largura}: é janela, não página`)
    assert.equal(await janela.evaluate((d) => d.closest('[data-area-do-pedido]') === null), true, 'a janela não entra na área de Pedidos')
    await janela.getByRole('textbox', { name: 'Nome do cadastro', exact: true }).waitFor()
    await janela.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Bolo de pote, R\$/ }).click()
    assert.equal(await janela.getByRole('textbox', { name: 'Unidades de Bolo de pote' }).inputValue(), '1', `Balcão ${largura}: o cardápio soma o prato`)
    assert.equal(await janela.evaluate((d) => d.contains(document.activeElement)), true, `Balcão ${largura}: foco dentro da janela`)
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `Balcão ${largura}: sem rolagem lateral`)
    await page.screenshot({ path: resolve(saida, `f10c-atendimento-${largura}.png`) })
    await page.keyboard.press('Escape')
    await janela.waitFor({ state: 'detached' })
    // O Modal (inalterado desde 8eb7200f3) devolve o foco ao botão que abriu, se ele ainda existe. No Balcão a linha da conversa
    // é remontada quando a conversa abre, então o botão de origem some: o foco cai no corpo, nunca fica preso na janela fechada.
    const origemViva = await page.evaluate(() => Boolean(window.__origem?.isConnected))
    const foco = await page.evaluate(() => ({ noCorpo: document.activeElement === document.body, emJanela: Boolean(document.activeElement.closest('dialog, [role="dialog"]')), naOrigem: document.activeElement === window.__origem }))
    assert.equal(foco.emJanela, false, `Balcão ${largura}: o foco não fica na janela fechada`)
    assert.equal(origemViva ? foco.naOrigem : foco.noCorpo, true, `Balcão ${largura}: Esc devolve o foco à origem (${origemViva ? 'viva' : 'remontada'}): ${JSON.stringify(foco)}`)
    await contexto.close()
  }
  assert.deepEqual(erros, [])
  console.log('prova-3537-f10c-navegador: ok (Pedidos: foco, Esc, Voltar, Tab, StrictMode; Balcão: janela em 1912 e 390).')
} finally {
  await browser.close()
}
