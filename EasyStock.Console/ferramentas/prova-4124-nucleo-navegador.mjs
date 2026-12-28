// #4124: a tela de clientes com o nome novo e as falhas que várias telas dividem (abrir o pedido de um cliente,
// a planilha e a prévia do papel). Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4124-nucleo-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4124')
mkdirSync(pasta, { recursive: true })

const agora = new Date().toISOString()
const pessoa = (id, nome, mais) => ({ id, revisao: 1, nome, email: '', documento: '', tipoPessoa: 'fisica', ativo: true, ...mais })
const ANA = pessoa('ana', 'Ana Paula', { telefone: '+5511999990000', orderCount: 0, ehCliente: false })
const BRUNO = pessoa('bruno', 'Bruno Lima', { telefone: '', orderCount: 3, ehCliente: true })
const PEDIDO = { id: '11111111-2222-3333-4444-555555555555', numeroDoDia: 1, clienteId: 'ana', clienteNome: 'Ana Paula', status: 'aguardando', total: 40, totalPago: 0, aReceber: 40, origem: 'whatsapp', criadoEm: agora, alteradoEm: agora, itensCount: 1 }
const conversa = { id: 'conv-ana', contatoNome: 'Ana Paula', contatoIdExterno: '5511999990000', clienteId: 'ana', vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: agora, naoLidas: 0, ultimaMensagemPreview: '', precisaDeVoce: false }
const ACOES = Object.fromEntries(['verPedidos', 'atenderConversas', 'editarAtendimento', 'verCadastrosClientes', 'editarCadastrosClientes', 'criarPedidos'].map((nome) => [nome, true]))
const cardapio = { itens: [{ id: 'coxinha', nome: 'Coxinha', categoria: 'Salgados', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' }], porcoes: {} }
const RECUSA = 'Este número não é de celular. Corrija o telefone na Ficha.'
// Os corpos que a API manda de verdade (GlobalExceptionHandler e DataValidation).
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const RECUSADO = { status: 400, json: { error: { code: 'VALIDATION_ERROR', message: RECUSA } } }
// Frase genérica da API ou da camada de rede ao lado da nossa: é o que a #4124 tira da tela.
const GENERICA = /Erro interno|Não deu certo|CorrelationId|Confira antes de repetir/

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrir(largura, hash) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  // `falha[rota]` é a resposta de erro da vez; sem ela, a rota responde bem.
  const mock = { falha: {}, abertos: [], aberta: false }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (path.endsWith('/do-cliente')) {
      mock.abertos.push(req.postDataJSON())
      if (mock.falha.abrir) return route.fulfill(mock.falha.abrir)
      mock.aberta = true
      return ok(conversa)
    }
    if (path.endsWith('/impressoes/previa')) return mock.falha.previa ? route.fulfill(mock.falha.previa) : route.fulfill({ contentType: 'text/html', body: '<p>Papel de teste</p>' })
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (metodo !== 'GET') return route.fulfill(INTERNO)
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'cardapio', 'financeiro', 'pedidos'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path === '/api/clientes') return ok([ANA, BRUNO], { meta: { total: 2, totalCount: 2, page: 1, limit: 20 } })
    if (path === '/api/clientes/buscar') return ok([ANA, BRUNO])
    if (path === '/api/clientes/ana' || path === '/api/clientes/bruno') return ok({ cliente: path.endsWith('ana') ? ANA : BRUNO, enderecos: [], telefones: [], documentos: [], alteracoes: [] })
    if (path === `/api/pedidos/${PEDIDO.id}`) return ok({ pedido: PEDIDO, itens: [{ id: 'i1', nome: 'Coxinha', quantidade: 1, precoUnitario: 40, subtotal: 40 }], eventos: [], pagamentos: [] })
    if (path === '/api/pedidos') return mock.falha.planilha ? route.fulfill(mock.falha.planilha) : ok([PEDIDO], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/atendimento/conversas') return ok(mock.aberta ? [conversa] : [])
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok(cardapio)
    if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    if (path.endsWith('/dossie')) return ok({ cliente: ANA, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path.endsWith('/pedido')) return ok(null)
    return ok([], { meta: { total: 0, totalCount: 0 } })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(12000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${URL_CONSOLE}/${hash}`, { timeout: 60000 })
  await page.locator('tbody tr').first().waitFor({ timeout: 60000 })
  return { contexto, page, mock, tocar: (alvo) => (toque ? alvo.tap() : alvo.click()) }
}
const caso = async (nome, largura, hash, fn) => {
  const cena = await abrir(largura, hash)
  try { await fn(cena); console.log(`ok    ${largura} ${nome}`) } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 420)
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${motivo}`)
    await cena.page.screenshot({ path: `${pasta}/falha-${falhas.length}.png` }).catch(() => {})
  } finally { await cena.contexto.close() }
}
// O alerta certo, uma vez só, e nenhuma frase genérica ao lado.
async function alerta(onde, texto) {
  const alvo = onde.getByRole('alert').filter({ hasText: texto.slice(0, 30) }).first()
  await alvo.waitFor()
  const lido = (await alvo.evaluate((el) => (el.querySelector('p') ?? el).firstChild?.textContent ?? '')).trim()
  assert.equal(lido, texto)
  assert.doesNotMatch(await onde.innerText(), GENERICA, 'sem frase genérica na mesma tela')
  return alvo
}
const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
const CLIENTES = '#/m/cadastros/clientes', PEDIDOS = '#/m/cadastros/pedidos'

try {
  for (const largura of [1440, 390]) {
    await caso('a tela se chama Clientes e nenhum texto diz Lead', largura, CLIENTES, async ({ page }) => {
      await page.getByRole('heading', { level: 1, name: 'Clientes', exact: true }).waitFor({ state: 'attached' })
      assert.deepEqual(await page.getByRole('tab').allInnerTexts(), ['Todos', 'Sem pedido', 'Com pedido', 'Recompra', 'Sem cadastro'])
      assert.equal(await page.locator('table > caption').textContent(), 'Clientes')
      // O texto inteiro do documento leva junto as dicas (Tooltip) e o que é só para leitor de tela.
      const comLead = await page.evaluate(() => {
        const achados = []
        for (const el of document.querySelectorAll('body *')) {
          const textos = [...el.childNodes].filter((n) => n.nodeType === 3).map((n) => n.textContent).concat(['aria-label', 'title', 'placeholder'].map((a) => el.getAttribute(a) ?? ''))
          for (const t of textos) if (/\blead(s)?\b/i.test(t)) achados.push(t.trim())
        }
        return achados
      })
      assert.deepEqual(comLead, [])
    })
    await caso('Novo pedido: o cliente que não abre diz isso e deixa tentar de novo com a mesma pessoa', largura, PEDIDOS, async ({ page, mock, tocar }) => {
      await tocar(page.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).first())
      const janela = page.locator('section[aria-label^="Novo pedido"]')
      await janela.waitFor()
      const escolher = async () => {
        await janela.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
        const opcao = page.getByRole('option').filter({ hasText: 'Ana Paula' }).first()
        await opcao.waitFor()
        await tocar(opcao)
      }
      const cliente = janela.getByRole('region', { name: 'Cliente do pedido' })
      mock.falha.abrir = RECUSADO
      await escolher()
      const recusa = await alerta(cliente, `O pedido deste cliente não abriu. ${RECUSA}`)
      assert.equal(await botao(recusa, 'Tentar de novo').count(), 0, 'número errado não se resolve repetindo')
      mock.falha.abrir = INTERNO
      await escolher()
      const aviso = await alerta(cliente, 'O pedido deste cliente não abriu.')
      assert.ok(await aviso.evaluate((el) => { const r = el.getBoundingClientRect(); return r.left >= 0 && r.right <= innerWidth }), 'o aviso cabe na largura')
      await page.screenshot({ path: `${pasta}/novo-pedido-${largura}.png` })
      mock.falha.abrir = null
      await tocar(botao(aviso, 'Tentar de novo'))
      await page.waitForFunction(() => [...document.querySelectorAll('input')].some((i) => i.value === 'Ana Paula'))
      assert.deepEqual(mock.abertos.map((c) => c.clienteId), ['ana', 'ana', 'ana'], 'a repetição leva o mesmo cliente')
      assert.equal(await page.getByRole('alert').filter({ hasText: 'não abriu' }).count(), 0, 'o aviso sai quando abre')
    })
  }
  await caso('Novo pedido: o cliente sem telefone tenta de novo com o celular que já foi digitado', 1440, PEDIDOS, async ({ page, mock }) => {
    await page.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).first().click()
    const cliente = page.locator('section[aria-label^="Novo pedido"]').getByRole('region', { name: 'Cliente do pedido' })
    await cliente.getByRole('combobox', { name: 'Buscar cliente' }).fill('bruno')
    await page.getByRole('option').filter({ hasText: 'Bruno Lima' }).first().click()
    await cliente.getByRole('textbox', { name: /Celular com DDD/ }).fill('(11) 98888-7777')
    mock.falha.abrir = INTERNO
    await botao(cliente, 'Abrir pedido').click()
    const aviso = await alerta(cliente, 'O pedido deste cliente não abriu.')
    mock.falha.abrir = null
    await botao(aviso, 'Tentar de novo').click()
    await aviso.waitFor({ state: 'detached' })
    assert.equal(mock.abertos.length, 2)
    assert.deepEqual(mock.abertos[1], mock.abertos[0], 'a repetição leva o mesmo cliente e o mesmo celular')
    assert.match(JSON.stringify(mock.abertos[0]), /98888-?7777/, 'o celular vai no pedido')
  })
  await caso('lista de clientes: o pedido que não abre diz o que houve', 1440, CLIENTES, async ({ page, mock }) => {
    mock.falha.abrir = INTERNO
    await botao(page, 'Novo pedido de Ana Paula').click()
    await alerta(page.locator('main').last(), 'O pedido deste cliente não abriu.')
  })
  await caso('ficha do cliente: o pedido que não abre diz o que houve', 1440, CLIENTES, async ({ page, mock }) => {
    mock.falha.abrir = INTERNO
    await botao(page, 'Abrir ficha de Ana Paula').click()
    const ficha = page.getByRole('dialog')
    await ficha.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).click()
    await alerta(ficha, 'O pedido deste cliente não abriu.')
  })
  await caso('cliente sem telefone: a recusa do celular mantém o número digitado', 1440, CLIENTES, async ({ page, mock }) => {
    mock.falha.abrir = RECUSADO
    await botao(page, 'Novo pedido de Bruno Lima').click()
    const janela = page.getByRole('dialog')
    const campo = janela.getByRole('textbox', { name: /Celular com DDD/ })
    await campo.fill('(11) 98888-7777')
    await botao(janela, 'Abrir pedido').click()
    await alerta(janela, `O pedido deste cliente não abriu. ${RECUSA}`)
    assert.match(await campo.inputValue(), /98888-?7777/)
  })
  await caso('a prévia do papel diz o que não carregou e volta no Tentar de novo', 1440, PEDIDOS, async ({ page, mock }) => {
    await page.locator('tbody tr').first().click()
    const detalhe = page.getByRole('dialog').first()
    mock.falha.previa = INTERNO
    await detalhe.getByRole('button', { name: /^Imprimir/ }).click()
    const previa = page.getByRole('region', { name: 'Prévia do documento' })
    await alerta(previa, 'A prévia do papel não carregou.')
    mock.falha.previa = null
    await botao(previa, 'Tentar de novo').click()
    await previa.locator('iframe').waitFor()
    assert.equal(await previa.getByRole('alert').count(), 0)
  })
  await caso('a planilha que falha diz que não foi gerada', 1440, PEDIDOS, async ({ page, mock }) => {
    mock.falha.planilha = INTERNO
    await page.locator('[data-exportar-excel]').click()
    const aviso = page.locator('header').getByRole('alert')
    await aviso.waitFor()
    assert.equal((await aviso.evaluate((el) => el.firstChild.textContent)).trim(), 'A planilha não foi gerada.')
  })
} finally { await browser.close() }
assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
if (falhas.length) { console.error(`${falhas.length} caso(s) com falha. Capturas em ${pasta}`); process.exit(1) }
console.log('Prova #4124 (núcleo) no navegador: tudo ok')
