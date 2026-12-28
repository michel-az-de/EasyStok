// #3537 F8c: o "Novo pedido" de ponta a ponta, com P2-4, P2-5 e P2-9 da crítica. Cliente LD, endereço do cadastro,
// janela que preenche a data, prato com porção e comanda aberta; gera uma vez só; no sucesso o valor de cada linha, o
// pagamento acima do aviso, uma ação principal por estado, recibo que falhou com cara de pendente, recibo e canhoto.
// HTTP controlado, em 390 e 1440. Nada sai para API ou WhatsApp reais.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync, readFileSync } from 'node:fs'
import { resolve, join } from 'node:path'
import { escolherJanela } from './apoio-3537-janela.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const saida = resolve(import.meta.dirname, '../.build/3537')
mkdirSync(saida, { recursive: true })

const ANA = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0, ehCliente: false }
const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
const prato = (id, nome, categoria) => ({ id, nome, categoria, precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' })
const porcao = (id, rotulo, preco, padrao = false) => ({ id, rotulo, preco, disponivel: true, padrao })
const cardapio = {
  itens: [prato('lasanha', 'Lasanha Bolonhesa', 'Lasanhas'), prato('coxinha', 'Coxinha', 'Salgados')],
  porcoes: { lasanha: [porcao('p600', '600 g', 48, true), porcao('p1000', '1 kg', 79)] },
}
const comanda = { linkId: 'k-1', nome: 'Mesa da Ana', podeEditar: true, expiraEm: new Date(Date.now() + 3600000).toISOString(),
  selecao: [{ cardapioItemId: 'coxinha', variacaoId: null, qtd: 1, nome: 'Coxinha', observacao: null, preco: 18 }] }
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const janelaDeEntrega = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
const FORMAS = [{ id: 'm1', codigo: 'debito', nome: 'Cartão de débito', ativo: true }]
const PEDIDO = '11111111-2222-3333-4444-555555555555'
const pedidoNaApi = (totalPago) => ({ pedidoId: PEDIDO, numeroComanda: '42', status: 'aguardando_pagamento', itens: [], total: 122, totalPago, frete: 8 })

const falhas = []
const erros = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 5).join(' ').slice(0, 240)}`) } }

const browser = await chromium.launch({ headless: true })

async function abrir(largura, altura, { emAndamento = false } = {}) {
  const toque = largura < 500
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja do fecho' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
  const conversa = () => ({ id: 'conv-cli-0', contatoNome: ANA.nome, contatoIdExterno: ANA.telefone.slice(1), clienteId: ANA.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null, ...(emAndamento ? { pedidoEmAndamentoId: PEDIDO, pedidoStatus: 'aguardando_pagamento' } : {}) })
  // `recibos`: o primeiro envio é recusado, o seguinte sai. `baixas`: o que foi lançado no caixa. `releitura`: só quando
  // ligada o pedido gerado volta, no formato cru da API e ainda a receber.
  const mock = { corpos: [], recibos: 0, recusarRecibo: true, releitura: false, baixas: [] }
  let aberta = false, gerado = false
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const recusa = (status, message, code = `HTTP_${status}`) => route.fulfill({ status, json: { error: { code, message } } })
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (path.endsWith('/simulacao')) {
      const soma = (req.postDataJSON()?.itens ?? []).reduce((s, i) => s + (i.quantidade ?? i.qtd ?? 0) * (i.variacaoId ? 48 : 18), 0)
      return ok({ frete: 8, total: soma + 8, freteACombinar: false })
    }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
    if (metodo === 'DELETE' && path.includes('/comandas-cliente/')) return route.fulfill({ status: 204 })
    if (metodo === 'POST' && path === '/api/atendimento/conversas/conv-cli-0/pedido') {
      mock.corpos.push(req.postDataJSON()); gerado = true
      await new Promise((r) => setTimeout(r, 250))
      return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null })
    }
    if (metodo === 'POST' && path === `/api/pedidos/${PEDIDO}/recibo-cliente`) {
      mock.recibos += 1
      return mock.recusarRecibo && mock.recibos === 1 ? recusa(503, 'O envio falhou nesta prova') : ok({ situacao: 'enviado', pdfEnviado: true })
    }
    if (metodo === 'POST' && path.includes(PEDIDO) && /pagamento/i.test(path)) { mock.baixas.push(req.postDataJSON()); return ok({}) }
    if (metodo !== 'GET') return recusa(500, 'Escrita fora desta prova')
    if (path.endsWith('/comandas-cliente')) return ok([comanda])
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
    if (path === '/api/clientes') return ok([ANA], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/clientes/buscar') return ok([ANA])
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    if (path === '/api/clientes/cli-0') return ok({ cliente: ANA, enderecos: [endereco], alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) {
      if (emAndamento) return ok(pedidoNaApi(0))
      if (!gerado) return ok(null)
      return mock.releitura ? ok(pedidoNaApi(mock.baixas.length ? 122 : 0)) : recusa(503, 'Releitura fora desta prova')
    }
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
  await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 120000 })
  const novo = page.getByRole('button', { name: 'Novo pedido', exact: true })
  await novo.waitFor({ timeout: 90000 })
  await tocar(novo)
  const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
  const combo = escolha.getByRole('combobox', { name: 'Buscar cliente' })
  await combo.fill('ana')
  const opcao = escolha.getByRole('option', { name: /Ana Paula/ })
  await opcao.waitFor()
  const textoDaOpcao = await opcao.innerText()
  await tocar(opcao)
  const janela = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
  await janela.waitFor()
  return { contexto, page, mock, tocar, janela, textoDaOpcao }
}

// Da janela aberta até o pedido montado: comanda usada, duas lasanhas da porção padrão e a janela de amanhã.
async function montar({ page, tocar, janela }) {
  const menu = janela.getByRole('region', { name: 'Cardápio do dia', exact: true })
  await menu.getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor({ timeout: 30000 })
  await tocar(janela.getByRole('button', { name: 'Usar esta comanda' }))
  await janela.getByText(/1 item · /).first().waitFor()
  const lasanha = menu.getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first()
  await tocar(lasanha)
  await janela.getByText(/2 itens · /).first().waitFor()
  await tocar(lasanha)
  await janela.getByText(/3 itens · /).first().waitFor()
  const entrega = janela.getByRole('region', { name: 'Entrega e pagamento', exact: true })
  await escolherJanela(entrega)
  await janela.getByText(/3 itens · R\$\s122,00/).first().waitFor()
  return { entrega, resumo: janela.getByRole('complementary', { name: 'Resumo do pedido' }), page }
}

const cor = (alvo, valor) => alvo.evaluate((e, valor) => {
  const amostra = document.createElement('i')
  amostra.style.color = valor
  e.appendChild(amostra)
  const vista = getComputedStyle(amostra).color
  amostra.remove()
  return vista
}, valor)
const pintura = (alvo) => alvo.evaluate((e) => ({ fundo: getComputedStyle(e).backgroundColor, borda: getComputedStyle(e).borderTopColor }))
const primarios = async (dialogo) => (await dialogo.locator('button[class*="primario"]').allInnerTexts()).map((t) => t.trim())
const semRolagemLateral = (alvo) => alvo.evaluate((e) => e.scrollWidth - e.clientWidth)
// A linha (li) de um prato dentro de uma área mostra o nome e o valor dela.
const linhaCom = async (area, nome, valor) => {
  const texto = await area.locator('li').filter({ hasText: nome }).first().innerText()
  assert.match(texto, valor, texto.replace(/\s+/g, ' '))
}

for (const [largura, altura] of [[390, 844], [1440, 900]]) {
  const onde = (nome) => `${largura} ${nome}`
  const prints = []
  const foto = async (page, nome) => {
    const arquivo = join(saida, `f8c-${largura}-${nome}.png`)
    await page.screenshot({ path: arquivo })
    prints.push([nome, arquivo])
  }

  // 1. Pagamento na entrega: LD, endereço, comanda, porção, data, um POST e o recibo que falha e depois sai.
  const a = await abrir(largura, altura)
  await conferir(onde('cliente LD'), async () => {
    assert.match(a.textoDaOpcao, /LD · Ana Paula/)
    await a.janela.getByRole('region', { name: 'Cliente do pedido' }).getByText('LD', { exact: true }).waitFor()
  })
  await conferir(onde('endereço do cadastro marcado'), async () => assert.match(await a.janela.locator('label:has(input[name="endereco-do-pedido"]:checked)').innerText(), /Rua das Flores/))

  const caixa = a.janela.getByRole('region', { name: 'Comanda aberta do cliente' })
  await caixa.waitFor()
  await caixa.scrollIntoViewIfNeeded()
  await foto(a.page, 'comanda')
  await conferir(onde('P2-4 singular'), async () => assert.match(await caixa.innerText(), /, 1 item, R\$\s18,00\./))
  await conferir(onde('P2-4 cores de alerta'), async () => assert.deepEqual(await pintura(caixa), { fundo: await cor(caixa, 'var(--alerta-pastel)'), borda: await cor(caixa, 'var(--alerta)') }))
  await conferir(onde('P2-4 respiro de 8 px com quebra'), async () => {
    const usar = caixa.getByRole('button', { name: 'Usar esta comanda' })
    const [u, d] = [await usar.boundingBox(), await caixa.getByRole('button', { name: 'Descartar comanda' }).boundingBox()]
    const respiro = Math.max(d.x - (u.x + u.width), d.y - (u.y + u.height))
    assert.ok(respiro >= 7.5, `respiro de ${respiro} px`)
    assert.equal(await usar.evaluate((b) => { let e = b; while (e.parentElement.tagName !== 'SECTION') e = e.parentElement; return getComputedStyle(e).flexWrap }), 'wrap')
    assert.ok(await semRolagemLateral(caixa) <= 0)
  })

  const { entrega, resumo } = await montar(a)
  await conferir(onde('janela preenche a data'), async () => assert.equal(await entrega.locator('input[type="date"]').inputValue(), amanha))
  const itens = a.janela.getByRole('region', { name: 'Pedido', exact: true })
  await itens.scrollIntoViewIfNeeded()
  await foto(a.page, 'itens')
  await conferir(onde('P2-9 valor da porção na linha'), () => linhaCom(itens, 'Lasanha', /96,00/))
  await conferir(onde('P2-9 valor do item na linha'), () => linhaCom(itens, 'Coxinha', /18,00/))
  if (largura < 760) {
    await resumo.scrollIntoViewIfNeeded()
    await foto(a.page, 'conferencia')
    await conferir(onde('P2-9 conferência com valores'), async () => {
      await linhaCom(resumo, '2x Lasanha', /96,00/)
      await linhaCom(resumo, '1x Coxinha', /18,00/)
    })
  }
  await conferir(onde('sem rolagem lateral na montagem'), async () => assert.ok(await semRolagemLateral(a.janela) <= 0))

  await a.tocar(entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Maquininha/i }).first())
  const registrar = a.janela.getByRole('button', { name: 'Registrar pedido' })
  await registrar.and(a.page.locator(':not([aria-disabled="true"])')).waitFor()
  await registrar.evaluate((b) => { b.click(); b.click() })
  const sucesso = a.page.getByRole('region', { name: 'Pedido registrado', exact: true })
  await sucesso.waitFor()
  const aviso = sucesso.locator('[data-aviso-cliente]')
  await sucesso.getByRole('button', { name: 'Tentar de novo' }).waitFor()
  await foto(a.page, 'sucesso-recibo-falhou')
  await conferir(onde('um POST só'), async () => assert.equal(a.mock.corpos.length, 1))
  await conferir(onde('P2-9 valores no sucesso'), async () => {
    await linhaCom(sucesso, '2x Lasanha', /96,00/)
    await linhaCom(sucesso, '1x Coxinha', /18,00/)
  })
  await conferir(onde('recibo e via da cozinha'), async () => {
    for (const nome of ['Ver recibo', 'Imprimir via']) assert.equal(await sucesso.getByRole('button', { name: nome }).count(), 1, nome)
    // #4104: o botão é curto; o nome inteiro do papel fica na dica, que o leitor de tela lê como descrição.
    const dica = await sucesso.getByRole('button', { name: 'Imprimir via' }).evaluate((b) => document.getElementById(b.getAttribute('aria-describedby'))?.textContent)
    assert.equal(dica, 'Imprimir via da cozinha')
  })
  await conferir(onde('P2-5 recibo que falhou é pendente'), async () => assert.deepEqual(await pintura(aviso), { fundo: await cor(aviso, 'var(--erro-pastel)'), borda: await cor(aviso, 'var(--erro)') }))
  await conferir(onde('P2-5 principal é repetir o recibo'), async () => assert.deepEqual(await primarios(sucesso), ['Tentar de novo']))
  await conferir(onde('P2-5 sem Pago agora não há seção de pagamento'), async () => assert.equal(await sucesso.getByRole('region', { name: 'Pagamento', exact: true }).count(), 0))
  await a.tocar(sucesso.getByRole('button', { name: 'Tentar de novo' }))
  await aviso.getByText(/Recibo enviado ao cliente/).waitFor()
  await sucesso.getByRole('button', { name: 'Concluir' }).scrollIntoViewIfNeeded()
  await foto(a.page, 'sucesso-recibo-enviado')
  await conferir(onde('P2-5 recibo enviado volta ao neutro'), async () => assert.notEqual((await pintura(aviso)).fundo, await cor(aviso, 'var(--erro-pastel)')))
  await conferir(onde('P2-5 principal é concluir'), async () => assert.deepEqual(await primarios(sucesso), ['Concluir']))
  await conferir(onde('sucesso sem rolagem lateral'), async () => assert.ok(await semRolagemLateral(sucesso) <= 0))
  await a.contexto.close()

  // 2. Pago agora: o pagamento fica pendente, aparece acima do aviso e é a ação principal; pago, a vez é do recibo.
  const b = await abrir(largura, altura)
  b.mock.recusarRecibo = false
  const montado = await montar(b)
  await montado.entrega.getByRole('checkbox', { name: /Pago agora/ }).check()
  await montado.entrega.getByLabel('Como recebeu').selectOption('debito')
  const receber = b.janela.getByRole('button', { name: 'Registrar e receber' })
  await receber.and(b.page.locator(':not([aria-disabled="true"])')).waitFor()
  await b.tocar(receber)
  const pendente = b.page.getByRole('region', { name: 'Pedido registrado', exact: true })
  const repetir = pendente.getByRole('button', { name: 'Tentar receber de novo' })
  await repetir.waitFor()
  await repetir.scrollIntoViewIfNeeded()
  await foto(b.page, 'pagamento-pendente')
  await conferir(onde('P2-5 pagamento acima do aviso'), async () => {
    const pagamento = pendente.getByRole('region', { name: 'Pagamento', exact: true })
    assert.equal(await pagamento.getByRole('button', { name: 'Tentar receber de novo' }).count(), 1)
    assert.match(await pagamento.innerText(), /Pagamento pendente/)
    const [p, v] = [await pagamento.boundingBox(), await pendente.getByRole('region', { name: 'Aviso ao cliente', exact: true }).boundingBox()]
    assert.ok(p.y + p.height <= v.y, `pagamento em ${p.y}, aviso em ${v.y}`)
  })
  await conferir(onde('P2-5 principal é receber'), async () => assert.deepEqual(await primarios(pendente), ['Tentar receber de novo']))
  b.mock.releitura = true
  await b.tocar(repetir)
  const lancado = pendente.getByText(/lançado no caixa/)
  await conferir(onde('Pago agora lança o recebimento uma vez'), async () => {
    await lancado.waitFor({ timeout: 5000 })
    assert.equal(b.mock.baixas.length, 1)
    assert.match(JSON.stringify(b.mock.baixas[0]), /122/)
  })
  await foto(b.page, 'pagamento-depois')
  if (await lancado.count()) {
    await conferir(onde('P2-5 principal é o recibo'), async () => assert.deepEqual(await primarios(pendente), ['Enviar recibo pelo WhatsApp']))
    await b.tocar(pendente.getByRole('button', { name: 'Enviar recibo pelo WhatsApp' }))
    await pendente.getByText(/Recibo enviado ao cliente/).waitFor()
    await conferir(onde('P2-5 pago e avisado: concluir'), async () => assert.deepEqual(await primarios(pendente), ['Concluir']))
    await conferir(onde('Pago agora gera uma vez e envia um recibo'), async () => assert.deepEqual([b.mock.corpos.length, b.mock.recibos, b.mock.baixas.length], [1, 1, 1]))
  }
  await b.contexto.close()

  // 3. Pedido em andamento: uma ação principal só.
  const c = await abrir(largura, altura, { emAndamento: true })
  const abrirPedido = c.janela.getByRole('button', { name: 'Abrir o pedido em andamento' })
  await conferir(onde('pedido em andamento aparece'), () => abrirPedido.waitFor({ timeout: 30000 }))
  await foto(c.page, 'em-andamento')
  await conferir(onde('P2-5 em andamento: um principal'), async () => assert.deepEqual(await primarios(c.janela), ['Abrir o pedido em andamento']))
  await conferir(onde('em andamento não gera'), async () => assert.equal(c.mock.corpos.length, 0))
  await c.contexto.close()

  const folha = await browser.newContext({ viewport: { width: 1620, height: 900 } })
  const pagina = await folha.newPage()
  const largo = largura < 500 ? 390 : 792
  await pagina.setContent(`<body style="margin:0;display:flex;flex-wrap:wrap;gap:12px;padding:12px;align-items:flex-start;background:#555;color:#fff;font:15px sans-serif">${prints.map(([nome, arquivo]) => `<figure style="margin:0;width:${largo}px"><figcaption>${largura} · ${nome}</figcaption><img style="width:100%" src="data:image/png;base64,${readFileSync(arquivo).toString('base64')}"></figure>`).join('')}</body>`)
  await pagina.screenshot({ path: join(saida, `folha-f8c-${largura}.png`), fullPage: true })
  await folha.close()
}

await browser.close()
assert.deepEqual(erros, [], 'erro de página')
assert.deepEqual(falhas, [], `\n${falhas.join('\n')}`)
console.log('ok #3537 f8c: fluxo do Novo pedido em 390 e 1440')
