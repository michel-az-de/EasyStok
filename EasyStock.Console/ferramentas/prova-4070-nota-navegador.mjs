// #4070: o campo de escrever no console real (HTTP controlado): sugestão da Claude (Tab usa e não envia, Esc descarta, Outra,
// nada pula), perguntas prontas, microfone apagado no chat do site e a ordem dos botões, em 1596 e 390 px.
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
// #4070: nota sem post-it, cabeçalho em duas linhas e fim da faixa amarela.
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const antes = (min) => new Date(Date.now() - min * 60000).toISOString()
const conversa = (id, canal, numeroComanda, extra = {}) => ({ id, canal, contatoNome: 'Renata Alves', contatoIdExterno: '55119900000' + numeroComanda, clienteId: null, temPedido: null,
  situacao: 'Assumida', assumidaPorUsuarioId: null, assumidaPorNome: null, naoLidas: 1, dentroDaJanela: true, origem: null, aguardaResposta: true,
  ultimaMensagemEm: antes(2), ultimaMensagemEntradaEm: antes(2), iniciadaEm: antes(5), ultimaMensagemTexto: numeroComanda === 63 ? 'Tenho alergia a camarão' : 'Oi', numeroComanda, ...extra })
const conversas = [conversa('c-zap', 'WhatsApp', 61), conversa('c-cli', 'ChatSite', 62, { clienteId: 'cli-1', contatoNome: 'Paula Lima', situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste' }),
  conversa('c-res', 'WhatsApp', 63, { contatoNome: 'Carlos Teste', motivoEscalada: 'RestricaoAlimentar', escaladaEm: antes(3) })]
const nota = (id, texto) => ({ id, texto, autor: 'Dona de teste', criadoEm: new Date().toISOString() })

const browser = await chromium.launch({ headless: true })
const erros = []
async function abrir(largura, ia = (route) => route.fulfill({ status: 503, json: {} })) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: 800 }, locale: 'pt-BR', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const mock = { conversa: [], cliente: [], assumidas: 0 }
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    const post = route.request().method() === 'POST'
    if (post && path.endsWith('/conversas/c-zap/notas')) { mock.conversa.push(nota('n1', route.request().postDataJSON().texto)); return ok(mock.conversa.at(-1)) }
    if (post && path === '/api/clientes/cli-1/notas') { mock.cliente.push(nota('n2', route.request().postDataJSON().texto)); return ok(mock.cliente.at(-1)) }
    if (path === '/api/atendimento/ia/resposta') return ia(route)
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true } })
    if (path === '/api/atendimento/conversas') return ok(conversas)
    if (post && path.endsWith('/assumir')) { mock.assumidas += 1; return ok({}) }
    const [, id] = path.match(/\/conversas\/([^/]+)\/mensagens$/) ?? []
    if (id) return ok([{ id: `${id}-m`, direcao: 'Entrada', texto: id === 'c-res' ? 'Tenho alergia a camarão' : 'Oi', enviadaEm: antes(2), tipoConteudo: 'Texto', autor: 'Cliente' }])
    if (path.endsWith('/pedido') || path.endsWith('/rascunho-assistente')) return ok(null)
    if (path.endsWith('/conversas/c-cli/dossie')) return ok({ cliente: { id: 'cli-1', nome: 'Paula Lima' }, enderecos: [], totalPedidos: 0, notas: mock.cliente, tags: [] })
    if (path.endsWith('/dossie')) return ok({ cliente: null, enderecos: [], totalPedidos: 0, notas: path.includes('c-zap') ? mock.conversa : [], tags: [] })
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (route.request().method() !== 'GET') return ok({})
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 60000 })
  await page.locator('button[data-conversa-id]').first().waitFor({ timeout: 30000 })
  await abrirFilaInteira(page)
  return { page, mock }
}
const abrirConversa = (page, id) => page.locator(`button[data-conversa-id="${id}"]`).click()

try {
  const { page, mock } = await abrir(1596)
  const cabecalho = page.locator('[data-cabecalho-conversa]')
  for (const [id, texto, clienteNota] of [['c-zap', 'Quer nhoque para 4.', 'conversa'], ['c-cli', 'Gosta de massa al dente.', 'cliente']]) {
    await abrirConversa(page, id)
    const linha = await cabecalho.locator('[data-linha-apoio]').innerText()
    assert.match(linha, id === 'c-zap' ? /Atendimento nº 61 · direto no WhatsApp/ : /Atendimento nº 62 · direto no site/)
    await page.getByRole('button', { name: /nota interna/i }).first().click()
    const camada = page.getByRole('dialog', { name: /Nota interna de/ })
    const campo = camada.getByRole('textbox')
    await campo.waitFor()
    assert.ok(await campo.evaluate((el) => el === document.activeElement), 'campo com foco')
    // Esc guarda o rascunho e fecha sem pergunta.
    await campo.fill('rascunho')
    await page.keyboard.press('Escape')
    await camada.waitFor({ state: 'hidden' })
    await page.getByRole('button', { name: /nota interna/i }).first().click()
    assert.equal(await campo.inputValue(), 'rascunho')
    await campo.fill(texto)
    await page.keyboard.press('Control+Enter')
    await camada.waitFor({ state: 'hidden' })
    assert.equal(mock[clienteNota].at(-1).texto, texto)
    await page.locator('[class*="notasDaFicha"]').getByText(texto).first().waitFor()
  }
  assert.doesNotMatch(await page.locator('body').innerText(), /Origem não informada|Cadastrar para salvar/)

  // Recolher pela Ficha: o botão some, e o foco segue para o menu da nota.
  await abrirConversa(page, 'c-cli')
  const ficha = page.locator('[class*="notasDaFicha"]')
  await ficha.getByRole('button', { name: 'Opções da nota' }).click()
  await page.getByRole('menuitem', { name: 'Destacar nota' }).click()
  // A nota solta puxa o foco para si ao abrir: a tecla só sai depois disso, senão o Enter cai na alça dela.
  await page.waitForFunction(() => document.activeElement?.closest('[data-postit-solto]'))
  await ficha.getByRole('button', { name: 'Recolher nota à ficha' }).press('Enter')
  await ficha.getByRole('button', { name: 'Opções da nota' }).waitFor()
  const focoNaFicha = () => Boolean(document.activeElement?.hasAttribute('data-foco-reserva') && document.activeElement.closest('[class*="notasDaFicha"]'))
  await page.waitForFunction(focoNaFicha, null, { timeout: 5000 }).catch(() => assert.fail('recolher pela Ficha devolve o foco a ela'))
  await page.waitForTimeout(300)
  assert.ok(await page.evaluate(focoNaFicha), 'recolher pela Ficha mantém o foco nela')

  await abrirConversa(page, 'c-zap')
  await page.locator('[data-linha-passagem]').waitFor()
  assert.match(await page.locator('[data-linha-passagem]').innerText(), /passou para você/)
  assert.equal(await page.getByRole('button', { name: 'Enviar cardápio' }).innerText(), '', 'só o ícone')
  await abrirConversa(page, 'c-res')
  assert.match(await page.locator('[data-aviso-conversa]').innerText(), /camar/i)
  await page.getByRole('button', { name: 'Assumir', exact: true }).click()
  await page.waitForTimeout(500)
  assert.equal(mock.assumidas, 1, 'assume por clique')
  await abrirConversa(page, 'c-zap')
  await page.locator('body').click({ position: { x: 5, y: 5 } })
  await page.keyboard.press('a')
  await page.waitForTimeout(500)
  assert.equal(mock.assumidas, 2, 'assume por A')
  await page.context().close()

  // Sugestão que falha: o foco está na nota, e as letras não viram atalho.
  const falha = await abrir(1596, (route) => route.fulfill({ status: route.request().postDataJSON().para === 'nota' ? 503 : 204 }))
  await abrirConversa(falha.page, 'c-zap')
  await falha.page.getByRole('button', { name: /nota interna/i }).first().click()
  const notaDaFalha = falha.page.getByRole('dialog', { name: /Nota interna de/ })
  await notaDaFalha.getByRole('button', { name: 'Sugerir' }).click()
  await notaDaFalha.getByText('Sem sugestão agora.').waitFor()
  await falha.page.keyboard.type('alergia')
  await falha.page.waitForTimeout(500)
  assert.equal(await notaDaFalha.getByRole('textbox').inputValue(), 'alergia', 'o texto vai para a nota')
  assert.equal(falha.mock.assumidas, 0, 'letra digitada não assume')
  await falha.page.context().close()

  // "Sugerir" soma ao que está no campo quando a resposta chega, descarta se a nota fechou e avisa sem resultado.
  const pedidos = []
  const nova = await abrir(1596, (route) => (route.request().postDataJSON().para === 'nota' ? pedidos.push(route) : route.fulfill({ status: 204 })))
  const soltar = async (texto) => {
    await nova.page.getByRole('button', { name: 'Pensando…' }).waitFor()
    while (!pedidos.length) await nova.page.waitForTimeout(50)
    await pedidos.shift().fulfill(texto ? { json: { data: { texto } } } : { status: 204 })
  }
  await abrirConversa(nova.page, 'c-zap')
  const abrirNota = () => nova.page.getByRole('button', { name: /nota interna/i }).first().click()
  const camada = nova.page.getByRole('dialog', { name: /Nota interna de/ })
  const campo = camada.getByRole('textbox')
  const sugerir = camada.getByRole('button', { name: 'Sugerir' })
  const semSugestao = camada.getByRole('status').filter({ hasText: 'Sem sugestão agora.' })
  await abrirNota()
  await sugerir.click()
  await soltar('Sugerida')
  await sugerir.waitFor()
  assert.equal(await campo.inputValue(), 'Sugerida', 'campo vazio recebe só a sugestão')
  await campo.fill('alérgica a camarão')
  await sugerir.click()
  await campo.press('End')
  await campo.pressSequentially(' e leite')
  await soltar('Pede massa al dente.')
  await sugerir.waitFor()
  const somada = 'alérgica a camarão e leite\n\nPede massa al dente.'
  assert.equal(await campo.inputValue(), somada, 'soma ao texto de agora')
  await sugerir.click()
  await nova.page.getByRole('button', { name: 'Pensando…' }).waitFor()
  await campo.press('Escape')
  await camada.waitFor({ state: 'hidden' })
  await abrirNota()
  // Reabre pronta para pedir de novo; a resposta velha não entra nem encerra a espera do pedido novo.
  await sugerir.waitFor()
  await sugerir.click()
  while (pedidos.length < 2) await nova.page.waitForTimeout(50)
  await pedidos.shift().fulfill({ json: { data: { texto: 'Chegou depois de fechar' } } })
  await nova.page.waitForTimeout(300)
  await soltar(null)
  await semSugestao.waitFor()
  assert.equal(await campo.inputValue(), somada, 'fechou na espera: descarta')
  await sugerir.click()
  await soltar(null)
  await semSugestao.waitFor()
  await campo.press('End')
  await campo.pressSequentially('!')
  await semSugestao.waitFor({ state: 'detached' })
  await sugerir.click()
  await soltar(null)
  await semSugestao.waitFor()
  await sugerir.click()
  await semSugestao.waitFor({ state: 'detached' })
  await soltar('Outra')
  await nova.page.context().close()

  const cel = await abrir(390)
  await abrirConversa(cel.page, 'c-zap')
  const nome = cel.page.locator('[data-cabecalho-conversa] h2 > span').first()
  await nome.waitFor()
  assert.match(await nome.innerText(), /Renata Alves/)
  assert.ok(await nome.evaluate((el) => [...el.querySelectorAll('*'), el].every((n) => n.scrollWidth <= n.clientWidth + 1 || getComputedStyle(n).display === 'inline')), 'nome inteiro')
  assert.ok(await cel.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), 'sem rolagem lateral')
  assert.deepEqual(erros, [])
  console.log('ok prova-4070-nota-navegador')
} finally {
  await browser.close()
}
