// #3972: a fila do Atendimento no console real (HTTP controlado, sem chamada à loja): o cliente novo no topo, em dois estados
// (não visto pisca em âmbar, visto fica verde e parado), com uma linha só de estado e origem; nenhuma palavra "Lead".
// O cabeçalho da conversa e a Ficha ficam com a sessão de UX (#4003).
// A captura da fila vai para EVIDENCIAS_4071 (padrão .build/3972). PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner.
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const pasta = resolve(process.env.EVIDENCIAS_4071 ?? join(import.meta.dirname, '../.build/4071-painel'))
mkdirSync(pasta, { recursive: true })
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'


const agora = Date.now()
const em = (min) => new Date(agora - min * 60000).toISOString()
const conv = (id, c) => ({ id, situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona', naoLidas: 0, slaRespostaMinutos: 5, dentroDaJanela: true, origem: null,
  ultimaMensagemEm: em(5), iniciadaEm: em(6), ultimaMensagemTexto: 'Oi', canal: 'WhatsApp', clienteId: null, temPedido: null, numeroComanda: 59, contatoNome: null, ...c })
const CLIENTE = '33333333-3333-4333-8333-333333333301'
const conversas = [
  conv('c-vis', { canal: 'ChatSite', contatoIdExterno: 'visitante-59' }),
  conv('c-lead', { contatoNome: 'Renata Alves', contatoIdExterno: '5511990000001' }),
  conv('c-dono', { contatoNome: 'Paula Lima', contatoIdExterno: '5511990000002' }),
  conv('c-cli', { contatoNome: 'Carlos Teste', contatoIdExterno: '5511990000003', clienteId: CLIENTE, temPedido: true }),
]
const item = (preco) => [{ cardapioItemId: 'massa', quantidade: 1, nome: 'Massa de teste', precoUnitario: preco }]
const PEDIDOS = {
  'c-comprou': { pedidoId: '44444444-4444-4444-8444-444444444401', status: 'entregue', total: 50, totalPago: 50, alocado: 50, frete: 0, itens: item(50), cobranca: null },
  'c-sinal': { pedidoId: '44444444-4444-4444-8444-444444444402', status: 'aguardando_pagamento', total: 200, totalPago: 0, alocado: 0, frete: 0, itens: item(200), sinalNaReserva: true,
    cobranca: { cobrancaId: 'cb', provedor: 'MercadoPago', valor: 50, linkPagamento: 'https://example.test/sinal', status: 'Pendente', criadaEm: em(2), expiraEm: em(-60), tentativa: 1 } },
}
const extras = [
  conv('c-comprou', { pedidoEmAndamentoId: PEDIDOS['c-comprou'].pedidoId, canal: 'ChatSite', contatoIdExterno: 'visitante-60', temPedido: true }),
  conv('c-sinal', { pedidoEmAndamentoId: PEDIDOS['c-sinal'].pedidoId, contatoNome: 'Sara Teste', contatoIdExterno: '5511990000004', clienteId: CLIENTE, temPedido: true }),
]
const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []
async function abrir(id, largura, { corrigir = true } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona' } })), { empresa, usuario })
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true, corrigirVinculoClienteConversa: corrigir } })
    if (path === '/api/atendimento/conversas') return ok([...conversas, ...(PEDIDOS[id] ? extras.filter((c) => c.id === id) : [])])
    if (path.endsWith('/mensagens')) return ok([{ id: 'm', direcao: 'Entrada', texto: 'Oi', enviadaEm: em(5), tipoConteudo: 'Texto', autor: 'Cliente', status: 'Entregue' }])
    if (path.endsWith('/candidatos-cliente')) return ok(path.includes('c-dono') ? [{ id: CLIENTE, nome: 'Fulano de Tal', telefone: '+5511990000002' }] : [])
    if (path.endsWith('/pedido')) return ok(PEDIDOS[path.split('/').at(-2)] ?? null)
    if (path.endsWith('/dossie')) return ok(path.includes('c-cli')
      ? { cliente: { id: CLIENTE, nome: 'Carlos Teste', telefone: '+5511990000003' }, enderecos: [], totalPedidos: 2, notas: [], tags: [] }
      : { cliente: null, enderecos: [], totalPedidos: 0, tags: [], notas: path.includes('c-vis') ? [{ id: 'n1', clienteId: null, texto: 'Quer nhoque para 4.', autor: 'Dona', criadoEm: em(3) }] : [] })
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (route.request().method() !== 'GET') return ok({})
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(8000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 60000 })
  await page.locator(`button[data-conversa-id="${id}"]`).click({ timeout: 30000 })
  if (largura < 700) await page.locator('[role="tab"], button, a').filter({ hasText: /^Cliente$/ }).filter({ visible: true }).first().click()
  const painel = page.locator('[data-cabecalho-ficha]').locator('..')
  await painel.locator('[data-cabecalho-ficha]').waitFor()
  return { page, painel }
}
async function caso(nome, rodar) {
  if (process.env.SO && !nome.includes(process.env.SO)) return
  try { await rodar(); console.log(`ok  ${nome}`) } catch (e) { const m = `${nome}: ${e.message.replace(/\s+/g, ' ')}`; falhas.push(m); console.log(`FALHA ${m.slice(0, 700)}`) }
  for (const contexto of browser.contexts()) await contexto.close()
}
const SITUACOES = [['c-vis', 'Visitante', 'Cadastrar cliente'], ['c-lead', 'Renata Alves', 'Converter em cliente'], ['c-dono', 'Paula Lima', 'Vincular a Fulano de Tal'], ['c-cli', 'Carlos Teste', null]]
for (const largura of [1596, 390]) for (const [id, nome, botao] of SITUACOES) await caso(`${largura} ${id}`, async () => {
  const { page, painel } = await abrir(id, largura)
  assert.equal((await painel.locator('h2').innerText()).trim(), nome)
  assert.match(await painel.locator('[data-linha-do-topo]').innerText(), /Atendimento nº 59 · (WhatsApp|Chat do site)/)
  if (botao) await painel.getByRole('button', { name: botao, exact: true }).waitFor()
  assert.equal(await painel.locator('[data-botao-da-situacao]').count(), botao ? 1 : 0)
  const texto = await painel.innerText()
  assert.doesNotMatch(texto, /Já é cliente|Origem não informada|Destacar nota/)
  assert.match(texto, /Nenhum pedido ainda\./)
  await painel.getByRole('button', { name: /Adicionar itens/ }).getByText('Montar pedido').waitFor()
  if (id !== 'c-cli') assert.doesNotMatch(texto, /Histórico do cliente|Pós-venda/)
  if (id === 'c-vis') { await painel.getByText('Quer nhoque para 4.').waitFor(); await painel.getByText('Adicionar nota').waitFor() }
  const ruins = await painel.evaluate((raiz) => {
    const linhas = [...raiz.querySelectorAll('section, nav > *, details, div')].filter((e) => e.closest('[data-cabecalho-ficha]') === null && parseFloat(getComputedStyle(e).borderBottomWidth) > 0 && !e.matches('button'))
    const textos = [...raiz.querySelectorAll('h2, h3, p, button, small')].filter((e) => e.getClientRects().length && e.getBoundingClientRect().width > 1 && (e.tagName === 'SUMMARY' || !e.closest('details:not([open])')))
    const sobre = []
    for (const [i, a] of textos.entries()) for (const b of textos.slice(i + 1)) {
      if (a.contains(b) || b.contains(a)) continue
      const x = a.getBoundingClientRect(), y = b.getBoundingClientRect()
      if (Math.min(x.right, y.right) - Math.max(x.left, y.left) > 2 && Math.min(x.bottom, y.bottom) - Math.max(x.top, y.top) > 2) sobre.push(`${a.textContent.slice(0, 20)} x ${b.textContent.slice(0, 20)}`)
    }
    return { linhas: linhas.map((e) => e.className), sobre, sobra: raiz.scrollWidth - raiz.clientWidth }
  })
  await page.screenshot({ path: join(pasta, `${id}-${largura}.png`) })
  assert.deepEqual(ruins, { linhas: [], sobre: [], sobra: 0 })
})
await caso('visitante que comprou tem pós-venda', async () => {
  const { painel } = await abrir('c-comprou', 1596)
  await painel.getByRole('button', { name: /Pós-venda/ }).waitFor()
})
await caso('sinal da encomenda no resumo', async () => {
  const { painel } = await abrir('c-sinal', 1596)
  await painel.getByText('Falta R$ 200,00, nada pago. Sinal de R$ 50,00 para reservar.').waitFor()
})
await caso('sem permissão de vínculo cadastra', async () => {
  const { page, painel } = await abrir('c-dono', 1596, { corrigir: false })
  await painel.getByRole('button', { name: 'Cadastrar cliente', exact: false }).or(painel.getByRole('button', { name: 'Converter em cliente' })).waitFor()
  await page.waitForTimeout(800)
  assert.equal(await painel.getByRole('button', { name: /Vincular a/ }).count(), 0)
  await painel.getByRole('button', { name: /Mais ações|Opções da ficha|Ações/ }).first().click()
  assert.equal(await page.getByRole('menuitem', { name: 'Vincular a um cadastro' }).count(), 0)
})
await caso('recolher a nota pelo teclado devolve o foco', async () => {
  const { page, painel } = await abrir('c-vis', 1596)
  await painel.getByRole('button', { name: 'Opções da nota' }).click()
  await page.getByRole('menuitem', { name: 'Destacar nota' }).click()
  const recolher = page.locator('[data-painel-movel]').getByRole('button', { name: /^Recolher Nota/ })
  await recolher.focus()
  await page.keyboard.press('Enter')
  await painel.getByRole('button', { name: 'Opções da nota' }).waitFor()
  await page.waitForFunction(() => !document.querySelector('[data-painel-movel^="nota:"]'))
  await page.waitForTimeout(300)
  assert.equal(await page.evaluate(() => document.activeElement?.hasAttribute('data-foco-reserva') && Boolean(document.activeElement.querySelector('button'))), true,
    await page.evaluate(() => document.activeElement?.outerHTML.slice(0, 200)))
})
await caso('frase do pedido', async () => {
  const { fraseDoPedido } = await import('../src/dominio/fraseDoPedido.js')
  const pedido = { itens: [{ qtd: 1, nome: 'Molho Pomodoro' }] }
  assert.equal(fraseDoPedido({ pedido, total: 23, saldo: 23, entrega: true }).replace(/\u00a0/g, ' '), '1 Molho Pomodoro e entrega. Falta R$ 23,00, nada pago.')
  const frase = (dados) => fraseDoPedido({ pedido, ...dados }).replace(/\u00a0/g, ' ')
  assert.equal(frase({ total: 0, saldo: 0 }), '1 Molho Pomodoro.')
  assert.equal(fraseDoPedido({ pedido: { itens: [] }, emMontagem: true }), 'Sem itens. Ainda em montagem.')
  assert.equal(frase({ total: 23, saldo: 23, emMontagem: true }), '1 Molho Pomodoro. Ainda em montagem.')
})
await caso('link vencido do site e da equipe', async () => {
  const { page } = await abrir('c-cli', 1596)
  const [site, reenviaSite, reenviaEquipe, equipe] = await page.evaluate(async () => {
  const c = await import('/src/dominio/cobranca.js')
  const venceu = { tentativa: 2, expiraEm: Date.parse('2026-12-22T21:56:00Z') }
  return [c.avisoDeLinkVencidoApi({ ...venceu, tentativa: 1, doSite: true }, 'aguardando_pagamento'),
    c.esperaLinkNovoApi({ ...venceu, doSite: true }, 'aguardando_pagamento'), c.esperaLinkNovoApi(venceu, 'aguardando_pagamento'),
    c.avisoDeLinkVencidoApi(venceu, 'aguardando_pagamento')]
  })
  assert.equal(site, 'O link venceu em 22/12 às 18h56. O sistema envia mais um sozinho; se vencer de novo, cancela o pedido.')
  assert.equal(reenviaSite, false)
  assert.equal(reenviaEquipe, true)
  assert.match(equipe, /Enviar link novo/)
  assert.doesNotMatch(equipe, /guardado|cliente foi avisado/)
})
await browser.close()
assert.deepEqual(erros, [])
assert.deepEqual(falhas, [], falhas.join('\n'))
