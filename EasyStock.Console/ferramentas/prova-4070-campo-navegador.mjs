// #4070: o campo de escrever no console real (HTTP controlado): sugestão da Claude (Tab usa e não envia, Esc descarta, Outra,
// nada pula), perguntas prontas, áudio gravado no chat do site (#4076) e a ordem dos botões, em 1596 e 390 px.
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const pasta = resolve(process.env.EVIDENCIAS_4070 ?? join(import.meta.dirname, '../.build/4070'))
mkdirSync(pasta, { recursive: true })
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const antes = (min) => new Date(Date.now() - min * 60000).toISOString()
const conversa = (id, canal, texto, numeroComanda) => ({ id, canal, contatoNome: 'Renata', contatoIdExterno: '5511990000001', clienteId: null, temPedido: null,
  situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', naoLidas: 0, dentroDaJanela: true, origem: null, aguardaResposta: true,
  ultimaMensagemEm: antes(2), ultimaMensagemEntradaEm: antes(2), iniciadaEm: antes(5), ultimaMensagemTexto: texto, numeroComanda })
const conversas = [conversa('c-zap', 'WhatsApp', 'Vocês têm nhoque para hoje?', 61), conversa('c-site', 'ChatSite', 'Vocês entregam no domingo?', 62)]
const SUGERIDA = 'Temos sim! Para quantas pessoas vai ser, e prefere entrega ou retirada?'

const browser = await chromium.launch({ headless: true, args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream'] })
const erros = []
async function abrir(largura, { opcoes = {}, ia, relogio = false } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: 800 }, locale: 'pt-BR', reducedMotion: 'reduce', ...opcoes })
  if (relogio) await contexto.clock.install()
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const mock = { sugestoes: [], enviadas: 0, segurar: null, audios: [] }
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/atendimento/ia/resposta') {
      mock.sugestoes.push(route.request().postDataJSON())
      if (ia) return ia(route, mock.sugestoes.length)
      await mock.segurar
      return route.fulfill({ json: { data: { texto: mock.sugestoes.length > 2 ? 'Outra resposta.' : SUGERIDA } } })
    }
    if (path.endsWith('/mensagens/audio')) {
      mock.audios.push([path.split('/').at(-3), route.request().postDataBuffer().includes('Content-Type: audio/webm')])
      return ok({ id: 'audio-1', direcao: 'Saida', texto: 'Áudio', enviadaEm: antes(0), tipoConteudo: 'Audio', autor: 'Dona', status: 'Enviada' })
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true } })
    if (path === '/api/atendimento/conversas') return ok(conversas)
    const [, id] = path.match(/\/conversas\/([^/]+)\/mensagens$/) ?? []
    if (id && route.request().method() === 'POST') mock.enviadas += 1
    if (id) return ok([{ id: `${id}-m`, direcao: 'Entrada', texto: conversas.find((c) => c.id === id).ultimaMensagemTexto, enviadaEm: antes(2), tipoConteudo: 'Texto', autor: 'Cliente', status: 'Entregue' }])
    if (path.endsWith('/pedido') || path.endsWith('/rascunho-assistente')) return ok(null)
    if (path.endsWith('/dossie')) return ok({ cliente: null, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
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
  return { page, mock }
}
const campo = (page) => page.getByRole('textbox', { name: 'Mensagem para o cliente' })
const cartao = (page) => page.getByRole('region', { name: 'Sugestão da Claude' })
const abrirConversa = (page, id) => page.locator(`button[data-conversa-id="${id}"]`).click()
const caixaDe = async (l) => l.boundingBox()

try {
  const { page, mock } = await abrir(1596)
  // A resposta só sai quando a prova soltar: com tempo fixo, máquina lenta perdia o "Pensando".
  let soltar
  mock.segurar = new Promise((r) => { soltar = r })
  await abrirConversa(page, 'c-zap')
  await campo(page).waitFor()
  await page.getByText('Pensando numa resposta').waitFor()
  const antesDeChegar = await caixaDe(campo(page))
  soltar()
  await cartao(page).getByText(SUGERIDA).waitFor()
  assert.equal((await caixaDe(campo(page))).y, antesDeChegar.y, 'o campo não pula quando a sugestão chega')
  assert.deepEqual(mock.sugestoes[0], { conversaId: 'c-zap', para: 'resposta' })
  await page.screenshot({ path: join(pasta, 'sugestao-1596.png') })

  await abrirConversa(page, 'c-site')
  await cartao(page).getByText(SUGERIDA).waitFor()
  await abrirConversa(page, 'c-zap')
  await cartao(page).waitFor()
  assert.equal(mock.sugestoes.length, 2, 'voltar à conversa não pede de novo')

  // Ordem dos botões, sem a frase solta, microfone e Enviar sempre à vista.
  const nomes = ['Emoji', 'Anexar ou programar', 'Mensagens', 'Nota interna', 'Gravar áudio', 'Enviar mensagem']
  const xs = []
  for (const n of nomes) xs.push((await caixaDe(page.getByRole('button', { name: n, exact: true }))).x)
  assert.deepEqual(xs, [...xs].sort((a, b) => a - b), `ordem ${xs}`)
  assert.ok(await page.getByRole('button', { name: 'Enviar mensagem' }).isDisabled())
  assert.equal(await page.getByText('Só texto neste canal').count(), 0)

  await campo(page).focus()
  await page.keyboard.press('Tab')
  await page.waitForFunction((t) => document.querySelector('textarea').value === t, SUGERIDA)
  await page.waitForFunction((n) => document.querySelector('textarea').selectionStart === n, SUGERIDA.length)
  assert.equal(mock.enviadas, 0, 'Tab nunca envia')
  assert.equal(await cartao(page).count(), 0)
  await page.keyboard.press('Tab')
  assert.ok(!(await campo(page).evaluate((el) => el === document.activeElement)), 'com texto, Tab navega')

  await abrirConversa(page, 'c-site')
  await cartao(page).getByRole('button', { name: 'Outra' }).click()
  await cartao(page).getByText('Outra resposta.').waitFor()
  await campo(page).focus()
  await page.keyboard.press('Escape')
  await cartao(page).waitFor({ state: 'detached' })
  assert.equal(await campo(page).inputValue(), '')

  // #4076: o chat do site recebe o áudio da loja, pela mesma rota do WhatsApp.
  const mic = page.getByRole('button', { name: 'Gravar áudio' })
  assert.ok(await mic.isEnabled(), 'o microfone grava no chat do site')
  await mic.click()
  await page.getByText(/0:01/).first().waitFor()
  await page.getByRole('button', { name: 'Enviar áudio' }).click()
  await page.locator('audio[aria-label="Mensagem de áudio"], audio[aria-label="Áudio"]').first().waitFor({ state: 'attached' })
  assert.deepEqual(mock.audios, [['c-site', true]])

  // "+" com as quatro primeiras perguntas; escreve no campo e não envia.
  await page.getByRole('button', { name: 'Anexar ou programar' }).click()
  for (const n of ['Endereço', 'Casa ou prédio', 'Data e horário', 'Quantas pessoas']) await page.getByRole('menuitem', { name: n }).waitFor()
  assert.equal(await page.getByRole('menuitem', { name: 'Alergia ou restrição' }).count(), 0)
  await page.screenshot({ path: join(pasta, 'mais-1596.png') })
  await page.getByRole('menuitem', { name: 'Endereço' }).click()
  await page.waitForFunction(() => document.querySelector('textarea').value.startsWith('Qual é o endereço'))

  await campo(page).fill('')
  await page.getByRole('button', { name: 'Mensagens', exact: true }).click()
  await page.getByRole('combobox', { name: 'Buscar mensagem' }).waitFor()
  const grupos = await page.getByRole('option').allInnerTexts()
  assert.equal(grupos[0], 'Endereço')
  await page.screenshot({ path: join(pasta, 'mensagens-1596.png') })
  await page.getByRole('option', { name: 'Pagamento' }).click()
  assert.match(await campo(page).inputValue(), /Pix ou link/)
  assert.equal(mock.enviadas, 0)
  await page.context().close()

  // Com texto no campo não há pedido nem cartão; o X devolve o foco ao campo, sem a letra virar atalho.
  const outra = await abrir(1596)
  await abrirConversa(outra.page, 'c-zap')
  await campo(outra.page).fill('já escrevi')
  await outra.page.waitForTimeout(1300)
  assert.equal(outra.mock.sugestoes.length, 0, 'com o campo escrito não pede')
  assert.equal(await cartao(outra.page).count(), 0)
  await campo(outra.page).fill('')
  await cartao(outra.page).getByText(SUGERIDA).waitFor()
  await campo(outra.page).fill('oi')
  await cartao(outra.page).waitFor({ state: 'detached' })
  await campo(outra.page).fill('')
  await cartao(outra.page).getByRole('button', { name: 'Descartar sugestão' }).click()
  await cartao(outra.page).waitFor({ state: 'detached' })
  assert.ok(await campo(outra.page).evaluate((el) => el === document.activeElement), 'descartar leva o foco ao campo')
  await outra.page.context().close()

  // Aberta durante a pausa do 503, a conversa ganha a sugestão quando a IA volta; a fala que levou o 503 não é pedida de novo.
  const pausa = await abrir(1596, { relogio: true, ia: (route, n) => (n === 1 ? route.fulfill({ status: 503, json: {} }) : route.fulfill({ json: { data: { texto: SUGERIDA } } })) })
  await abrirConversa(pausa.page, 'c-zap')
  while (!pausa.mock.sugestoes.length) await pausa.page.waitForTimeout(50)
  await abrirConversa(pausa.page, 'c-site')
  await pausa.page.waitForTimeout(1300)
  assert.equal(pausa.mock.sugestoes.length, 1, '503 pausa os pedidos')
  await pausa.page.clock.fastForward('05:01')
  await cartao(pausa.page).getByText(SUGERIDA).waitFor()
  await abrirConversa(pausa.page, 'c-zap')
  await pausa.page.waitForTimeout(1300)
  assert.deepEqual(pausa.mock.sugestoes.map((s) => s.conversaId), ['c-zap', 'c-site'], 'a fala do 503 não é pedida de novo')
  await pausa.page.context().close()

  const cel = await abrir(390, { opcoes: { hasTouch: true, isMobile: true } })
  await abrirConversa(cel.page, 'c-zap')
  await cartao(cel.page).getByText(SUGERIDA).waitFor()
  assert.ok(await cel.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), 'sem rolagem lateral')
  for (const n of ['Emoji', 'Anexar ou programar', 'Mensagens', 'Nota interna', 'Gravar áudio', 'Enviar mensagem']) {
    const b = await caixaDe(cel.page.getByRole('button', { name: n, exact: true }))
    assert.ok(b.x >= 0 && b.x + b.width <= 390 && b.width >= 44 && b.height >= 44, `${n} ${JSON.stringify(b)}`)
  }
  await cel.page.screenshot({ path: join(pasta, 'celular-390.png') })
  // No toque o X não foca o campo: o teclado abriria sem ela pedir.
  await cartao(cel.page).getByRole('button', { name: 'Descartar sugestão' }).tap()
  await cartao(cel.page).waitFor({ state: 'detached' })
  assert.ok(!(await campo(cel.page).evaluate((el) => el === document.activeElement)), 'no toque, descartar não abre o teclado')
  assert.deepEqual(erros, [])
  console.log('ok prova-4070-campo-navegador')
} finally { await browser.close() }
