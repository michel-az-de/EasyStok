// #3537 F9: achados da revisão da PR 3549. Um lançamento por vez no Pago agora, "Pagamento de X lançado" com o valor
// lançado (o saldo relido, não o total da tela), descarte de comanda parado enquanto grava ou registra e o Voltar do
// navegador na janela sem cliente. HTTP controlado, em 390 e 1440. Nada sai para API ou WhatsApp reais.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'

const TELA_ANTERIOR = '#/m/cadastros/clientes'
const TELA_DOS_PEDIDOS = '#/m/cadastros/pedidos'
const ANA = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0, ehCliente: false }
const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
const cardapio = {
  itens: [{ id: 'lasanha', nome: 'Lasanha Bolonhesa', categoria: 'Lasanhas', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' }],
  porcoes: { lasanha: [{ id: 'p600', rotulo: '600 g', preco: 48, disponivel: true, padrao: true }] },
}
const comanda = { linkId: 'k-1', nome: 'Mesa da Ana', podeEditar: true, expiraEm: new Date(Date.now() + 3600000).toISOString(),
  selecao: [{ cardapioItemId: 'lasanha', variacaoId: 'p600', qtd: 1, nome: 'Lasanha Bolonhesa', observacao: null, preco: 48 }] }
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const janelaDeEntrega = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
const FORMAS = [{ id: 'm1', codigo: 'debito', nome: 'Cartão de débito', ativo: true }]
const PEDIDO = '11111111-2222-3333-4444-555555555555'
// A tela monta R$ 56,00; o pedido relido vale 122 com 22 já pagos. O saldo a lançar é 100.
const pedidoNaApi = (totalPago) => ({ pedidoId: PEDIDO, numeroComanda: '42', status: 'aguardando_pagamento', itens: [], total: 122, totalPago, frete: 8 })

const falhas = []
const erros = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 5).join(' ').slice(0, 240)}`) } }
// Resposta presa: o pedido HTTP fica no ar até `soltar()`.
const trava = () => { let soltar; const espera = new Promise((r) => { soltar = r }); return { espera, soltar } }
const ate = async (condicao, nome) => {
  const fim = Date.now() + 8000
  while (!condicao()) {
    if (Date.now() > fim) throw new Error(`não chegou: ${nome}`)
    await new Promise((r) => setTimeout(r, 50))
  }
}
const parado = async (botao) => (await botao.count()) === 0 || !(await botao.isEnabled())

const browser = await chromium.launch({ headless: true })

async function abrir(largura, altura, { comandas = [], travas = {} } = {}) {
  const toque = largura < 500
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja da revisão' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
  const conversa = () => ({ id: 'conv-cli-0', contatoNome: ANA.nome, contatoIdExterno: ANA.telefone.slice(1), clienteId: ANA.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null })
  // `respostas`: uma por POST de pagamento. `recusa` responde 400; `lancou` diz que o dinheiro entrou mesmo assim.
  const mock = { corpos: 0, baixas: [], descartes: 0, totalPago: 22, respostas: [], travas: { ...travas } }
  let aberta = false, gerado = false
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const recusa = (status, message, code = `HTTP_${status}`) => route.fulfill({ status, json: { error: { code, message } } })
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (path.endsWith('/simulacao')) {
      const soma = (req.postDataJSON()?.itens ?? []).reduce((s, i) => s + (i.quantidade ?? i.qtd ?? 0) * 48, 0)
      return ok({ frete: 8, total: soma + 8, freteACombinar: false })
    }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
    if (metodo === 'DELETE' && path.includes('/comandas-cliente/')) {
      mock.descartes += 1
      await mock.travas.descarte?.espera
      return route.fulfill({ status: 204 })
    }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/conv-cli-0/pedido') {
      mock.corpos += 1
      await mock.travas.pedido?.espera
      gerado = true
      return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null })
    }
    if (metodo === 'POST' && path === `/api/pedidos/${PEDIDO}/pagamentos`) {
      mock.baixas.push(req.postDataJSON())
      const resposta = mock.respostas.shift() ?? {}
      await mock.travas.pagamento?.espera
      if (resposta.lancou ?? !resposta.recusa) mock.totalPago = 122
      return resposta.recusa ? recusa(400, 'Recusado nesta prova') : ok({})
    }
    if (metodo === 'POST' && path === `/api/pedidos/${PEDIDO}/recibo-cliente`) return ok({ situacao: 'enviado', pdfEnviado: true })
    if (metodo !== 'GET') return recusa(500, 'Escrita fora desta prova')
    if (path.endsWith('/comandas-cliente')) { await mock.travas.comandas?.espera; return ok(comandas) }
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
    if (path === '/api/clientes') return ok([ANA], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/clientes/buscar') return ok([ANA])
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    if (path === '/api/clientes/cli-0') return ok({ cliente: ANA, enderecos: [endereco], alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) return ok(gerado ? pedidoNaApi(mock.totalPago) : null)
    if (path.endsWith('/dossie')) return ok({ cliente: ANA, enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/cadastros/metodos-pagamento') return ok(FORMAS)
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok(cardapio)
    if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [janelaDeEntrega] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(8000)
  page.on('pageerror', (e) => erros.push(e.message))
  const tocar = (alvo) => (toque ? alvo.tap() : alvo.click())
  await page.goto(`${URL_CONSOLE}/${TELA_DOS_PEDIDOS}`, { timeout: 120000 })
  const novo = page.getByRole('button', { name: 'Novo pedido', exact: true })
  await novo.waitFor({ timeout: 90000 })
  // Uma tela antes na história: é para ela que o Voltar leva quando não há janela aberta.
  for (const hash of [TELA_ANTERIOR, TELA_DOS_PEDIDOS]) {
    await page.evaluate((h) => { window.location.hash = h }, hash)
    await page.waitForTimeout(300)
  }
  const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
  const janela = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
  const sucesso = page.getByRole('region', { name: 'Pedido registrado', exact: true })
  const abrirJanela = async () => { await tocar(novo); await escolha.waitFor(); await page.waitForTimeout(300) }
  const escolherCliente = async () => {
    await escolha.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
    const opcao = escolha.getByRole('option', { name: /Ana Paula/ })
    await opcao.waitFor()
    await tocar(opcao)
    await janela.waitFor()
    await page.waitForTimeout(300)
  }
  // Uma lasanha e a janela de amanhã: R$ 56,00 na tela.
  const montar = async () => {
    const menu = janela.getByRole('region', { name: 'Cardápio do dia', exact: true })
    await menu.getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor({ timeout: 30000 })
    await tocar(menu.getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first())
    await janela.getByText(/1 item · /).first().waitFor()
    const entrega = janela.getByRole('region', { name: 'Entrega e pagamento', exact: true })
    await entrega.getByRole('combobox', { name: 'Dia e horário' }).selectOption({ index: 1 })
    await janela.getByText(/1 item · R\$\s56,00/).first().waitFor()
    return entrega
  }
  const registrarPagoAgora = async () => {
    const entrega = await montar()
    await entrega.getByRole('checkbox', { name: /Pago agora/ }).check()
    await entrega.getByLabel('Como recebeu').selectOption('debito')
    const receber = janela.getByRole('button', { name: 'Registrar e receber' })
    await receber.and(page.locator(':not([aria-disabled="true"])')).waitFor()
    await tocar(receber)
    await sucesso.waitFor()
  }
  const voltar = async () => { await page.evaluate(() => window.history.back()); await page.waitForTimeout(600) }
  const hash = () => page.evaluate(() => window.location.hash)
  return { contexto, page, mock, tocar, escolha, janela, sucesso, abrirJanela, escolherCliente, montar, registrarPagoAgora, voltar, hash }
}

for (const [largura, altura] of [[390, 844], [1440, 900]]) {
  const onde = (nome) => `${largura} ${nome}`
  const comCliente = async (opcoes) => {
    const tela = await abrir(largura, altura, opcoes)
    await tela.abrirJanela()
    await tela.escolherCliente()
    return tela
  }
  const VALOR_LANCADO = /^Pagamento de R\$\s100,00 lançado no caixa\.$/
  const repetirEm = (tela) => tela.sucesso.getByRole('button', { name: 'Tentar receber de novo' })

  // 1 e 3: o primeiro lançamento fica no ar.
  const a = await comCliente()
  a.mock.travas.pagamento = trava()
  await a.registrarPagoAgora()
  await ate(() => a.mock.baixas.length === 1, 'o primeiro POST de pagamento')
  await conferir(onde('item 1: lançando, não há como receber de novo'), async () => assert.ok(await parado(repetirEm(a)), 'o botão segue clicável'))
  if (!(await parado(repetirEm(a)))) { await a.tocar(repetirEm(a)); await a.page.waitForTimeout(700) }
  await conferir(onde('item 1: um único POST com o lançamento no ar'), async () => assert.equal(a.mock.baixas.length, 1))
  a.mock.travas.pagamento.soltar()
  await conferir(onde('item 3: diz o valor lançado, não o total da tela'), async () => {
    const lancado = a.sucesso.getByText(/lançado no caixa/)
    await lancado.waitFor()
    assert.match(await lancado.innerText(), VALOR_LANCADO)
    assert.equal(a.mock.baixas[0].valor, 100)
  })
  await a.contexto.close()

  // 1: recusado e repetido com dois cliques no mesmo instante.
  const b = await comCliente()
  b.mock.respostas = [{ recusa: true }]
  await b.registrarPagoAgora()
  await repetirEm(b).waitFor()
  b.mock.travas.pagamento = trava()
  await repetirEm(b).evaluate((e) => { e.click(); e.click() })
  await ate(() => b.mock.baixas.length >= 2, 'o POST da repetição')
  await b.page.waitForTimeout(700)
  await conferir(onde('item 1: clique duplo em receber de novo manda um POST'), async () => assert.equal(b.mock.baixas.length, 2))
  await conferir(onde('item 1: repetindo, não há como clicar outra vez'), async () => assert.ok(await parado(repetirEm(b)), 'o botão segue clicável'))
  b.mock.travas.pagamento.soltar()
  await conferir(onde('item 3: a repetição lança e diz o saldo'), async () => {
    const lancado = b.sucesso.getByText(/lançado no caixa/)
    await lancado.waitFor()
    assert.match(await lancado.innerText(), VALOR_LANCADO)
  })
  await b.contexto.close()

  // 3: a resposta se perdeu e a releitura já traz o pedido pago; nada é lançado agora e nenhum valor é inventado.
  const c = await comCliente()
  c.mock.respostas = [{ recusa: true, lancou: true }]
  await c.registrarPagoAgora()
  await c.tocar(repetirEm(c))
  await conferir(onde('item 3: já pago na releitura não inventa valor lançado'), async () => {
    await c.sucesso.getByText('O pedido já consta como pago. Nada foi lançado agora.', { exact: true }).waitFor({ timeout: 5000 })
    assert.equal(c.mock.baixas.length, 1)
  })
  await c.contexto.close()

  // 2: o descarte fica no ar.
  const d = await comCliente({ comandas: [comanda] })
  const caixaD = d.janela.getByRole('region', { name: 'Comanda aberta do cliente' })
  const confirmarD = caixaD.getByRole('button', { name: 'Confirmar descarte da comanda' })
  await d.tocar(caixaD.getByRole('button', { name: 'Descartar comanda' }))
  if (largura >= 500) await conferir(onde('item 2: o foco fica no botão que vira Confirmar'), async () => assert.ok(await confirmarD.evaluate((e) => document.activeElement === e)))
  d.mock.travas.descarte = trava()
  await d.tocar(confirmarD)
  await ate(() => d.mock.descartes === 1, 'o DELETE da comanda')
  await conferir(onde('item 2: descartando, o Confirmar para'), async () => assert.equal(await confirmarD.isDisabled(), true))
  if (!(await parado(confirmarD))) { await d.tocar(confirmarD); await d.page.waitForTimeout(500) }
  await conferir(onde('item 2: um DELETE só'), async () => assert.equal(d.mock.descartes, 1))
  d.mock.travas.descarte.soltar()
  await conferir(onde('item 2: a comanda sai da tela'), () => caixaD.waitFor({ state: 'detached', timeout: 5000 }))
  await d.contexto.close()

  // 2: a comanda chega com o Registrar no ar.
  const comandasPresas = trava()
  const e = await comCliente({ comandas: [comanda], travas: { comandas: comandasPresas } })
  const entregaE = await e.montar()
  await e.tocar(entregaE.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Maquininha/i }).first())
  e.mock.travas.pedido = trava()
  const registrar = e.janela.getByRole('button', { name: 'Registrar pedido' })
  await registrar.and(e.page.locator(':not([aria-disabled="true"])')).waitFor()
  await e.tocar(registrar)
  await ate(() => e.mock.corpos === 1, 'o POST do pedido')
  comandasPresas.soltar()
  const caixaE = e.janela.getByRole('region', { name: 'Comanda aberta do cliente' })
  await conferir(onde('item 2: registrando, o Confirmar fica parado'), async () => {
    await e.tocar(caixaE.getByRole('button', { name: 'Descartar comanda' }))
    assert.equal(await caixaE.getByRole('button', { name: 'Confirmar descarte da comanda' }).isDisabled(), true)
  })
  e.mock.travas.pedido.soltar()
  await e.sucesso.waitFor()
  await e.contexto.close()

  // 4: o Voltar na janela sem cliente fecha só a janela.
  const f = await abrir(largura, altura)
  await f.abrirJanela()
  await f.voltar()
  await conferir(onde('item 4: o Voltar fecha a janela sem cliente'), () => f.escolha.waitFor({ state: 'detached', timeout: 3000 }))
  await conferir(onde('item 4: a tela de trás não troca'), async () => assert.equal(await f.hash(), TELA_DOS_PEDIDOS))
  await f.contexto.close()

  // 4: fechada pela tela, não sobra entrada no histórico.
  const g = await abrir(largura, altura)
  await g.abrirJanela()
  await g.tocar(g.escolha.getByRole('button', { name: /^← Voltar para / }))
  await g.escolha.waitFor({ state: 'detached' })
  await g.page.waitForTimeout(300)
  await g.voltar()
  await conferir(onde('item 4: fechada pela tela, o Voltar segue para a tela anterior'), async () => assert.equal(await g.hash(), TELA_ANTERIOR))
  // A troca sem StrictMode (build de produção): desliga uma e liga a outra no mesmo instante; um Voltar fecha a nova
  // e a tela fica onde estava.
  await conferir(onde('item 4: troca de janela no mesmo instante, um Voltar fecha a nova sem trocar a tela'), async () => {
    const troca = await g.page.evaluate(async () => {
      const { ligarVoltarDaJanela } = await import('/src/aplicacao/historicoDaJanela.js')
      const espera = () => new Promise((ok) => setTimeout(ok, 300))
      const lista = []
      const desligarPrimeira = ligarVoltarDaJanela(window, () => lista.push('sem cliente'))
      await espera()
      desligarPrimeira()
      const desligarNova = ligarVoltarDaJanela(window, () => lista.push('com cliente'))
      await espera()
      window.history.back()
      await espera()
      desligarNova()
      return { fechadas: lista, tela: window.location.hash }
    })
    assert.deepEqual(troca, { fechadas: ['com cliente'], tela: TELA_ANTERIOR })
  })
  await g.contexto.close()

  // 4: escolhida a cliente, um Voltar só fecha a janela e a tela de trás fica.
  const h = await comCliente()
  await h.voltar()
  await conferir(onde('item 4: com cliente, um Voltar fecha'), () => h.janela.waitFor({ state: 'detached', timeout: 3000 }))
  await conferir(onde('item 4: com cliente, a tela de trás não troca'), async () => assert.equal(await h.hash(), TELA_DOS_PEDIDOS))
  await h.contexto.close()
}

await browser.close()
assert.deepEqual(erros, [], 'erro de página')
assert.deepEqual(falhas, [], `\n${falhas.join('\n')}`)
console.log('ok #3537 f9: um lançamento por vez, valor lançado, descarte parado e Voltar na janela sem cliente, em 390 e 1440')
