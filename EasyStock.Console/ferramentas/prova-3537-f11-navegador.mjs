// #3537 F11: achados da revisão da PR 3554, em navegador real com HTTP controlado (nada sai para API ou WhatsApp reais).
// (1) Clientes > Ficha > Novo pedido: formulário e menu respondem a clique e digitação reais; o Voltar devolve a Ficha como modal;
// (2) a montagem sem cliente só entra no cliente escolhido no combo; (3) janela, pagamento e troco sem itens permanecem;
// (5) o menu só libera quando o "Registrar e receber" termina; (6) a abertura atrasada não abre nem substitui formulário.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { escolherJanela } from './apoio-3537-janela.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const CLIENTES = '#/m/cadastros/clientes'
const PEDIDOS = '#/m/cadastros/pedidos'
const CLIENTE = { 'cli-0': { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0, ehCliente: false },
  'cli-1': { id: 'cli-1', revisao: 1, nome: 'Bruno Lima', telefone: '+5511988880000', email: '', ativo: true, orderCount: 0, ehCliente: false } }
const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
const cardapio = {
  itens: [{ id: 'lasanha', nome: 'Lasanha Bolonhesa', categoria: 'Lasanhas', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' },
    { id: 'coxinha', nome: 'Coxinha', categoria: 'Salgados', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' }],
  porcoes: { lasanha: [{ id: 'p600', rotulo: '600 g', preco: 48, disponivel: true, padrao: true }] },
}
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const janelaDeEntrega = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
const FORMAS = [{ id: 'm1', codigo: 'debito', nome: 'Cartão de débito', ativo: true }]
const PEDIDO = '11111111-2222-3333-4444-555555555555'
const ITENS_DO_PEDIDO = [{ produtoId: 'lasanha', cardapioItemId: 'lasanha', nome: 'Lasanha Bolonhesa', quantidade: 1, precoUnitario: 48, subtotal: 48 }]
const CHAVE = 'easystok.rascunhos.pedido:empresa:tatiana'

const falhas = []
const erros = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 4).join(' ').slice(0, 420)}`) } }
const trava = () => { let soltar; const espera = new Promise((r) => { soltar = r }); return { espera, soltar } }
const ate = async (condicao, nome) => {
  const fim = Date.now() + 8000
  while (!(await condicao())) {
    if (Date.now() > fim) throw new Error(`não chegou: ${nome}`)
    await new Promise((r) => setTimeout(r, 50))
  }
}
const browser = await chromium.launch({ headless: true })

async function abrir({ tela = PEDIDOS, travas = {}, viewport = { width: 1440, height: 900 } } = {}) {
  const contexto = await browser.newContext({ viewport, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => { if (!sessionStorage.getItem('easystok.sessao')) sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja da revisão' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })) })
  const abertas = new Set()
  const conversa = (cid) => ({ id: `conv-${cid}`, contatoNome: CLIENTE[cid].nome, contatoIdExterno: CLIENTE[cid].telefone.slice(1), clienteId: cid, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null, ...(mock.emAndamento ? { pedidoEmAndamentoId: PEDIDO, pedidoStatus: 'aguardando_pagamento' } : {}) })
  const mock = { baixas: [], respostas: [], travas: { ...travas }, aberturas: 0, gerado: false, itensDoPedido: [], escritas: [], emAndamento: false }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const recusa = (status, message) => route.fulfill({ status, json: { error: { code: `HTTP_${status}`, message } } })
    if (metodo !== 'GET' && !/marcar-lida|simulacao|do-cliente/.test(path)) mock.escritas.push(`${metodo} ${path}`)
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (path.endsWith('/simulacao')) {
      const soma = (req.postDataJSON()?.itens ?? []).reduce((s, i) => s + (i.quantidade ?? i.qtd ?? 0) * 48, 0)
      return ok({ frete: 8, total: soma + 8, freteACombinar: false })
    }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/do-cliente') {
      const cid = req.postDataJSON()?.clienteId ?? 'cli-0'
      mock.aberturas += 1
      await mock.travas.doCliente?.espera
      abertas.add(cid)
      return ok(conversa(cid))
    }
    if (metodo === 'POST' && /\/api\/atendimento\/conversas\/conv-cli-\d\/pedido$/.test(path)) { mock.gerado = true; return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null }) }
    if (metodo === 'POST' && path === `/api/pedidos/${PEDIDO}/pagamentos`) {
      mock.baixas.push(req.postDataJSON())
      const resposta = mock.respostas.shift() ?? {}
      await mock.travas.pagamento?.espera
      return resposta.recusa ? recusa(400, 'Recusado nesta prova') : ok({})
    }
    if (metodo === 'POST' && path === `/api/pedidos/${PEDIDO}/recibo-cliente`) return ok({ situacao: 'enviado', pdfEnviado: true })
    if (metodo !== 'GET') return recusa(500, 'Escrita fora desta prova')
    if (path.endsWith('/comandas-cliente')) return ok([])
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
    if (path === '/api/clientes') return ok(Object.values(CLIENTE), { meta: { total: 2, totalCount: 2 } })
    if (path === '/api/clientes/buscar') { const q = (new URL(req.url()).searchParams.get('q') ?? new URL(req.url()).searchParams.get('termo') ?? '').toLowerCase(); return ok(Object.values(CLIENTE).filter((c) => !q || c.nome.toLowerCase().includes(q))) }
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    const doCliente = path.match(/^\/api\/clientes\/(cli-\d)$/)
    if (doCliente) return ok({ cliente: CLIENTE[doCliente[1]], enderecos: [endereco], alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok([...abertas].map(conversa))
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) await mock.travas.lerPedido?.espera
    if (path.endsWith('/pedido')) return ok(mock.gerado ? { pedidoId: PEDIDO, numeroComanda: '42', status: 'aguardando_pagamento', itens: mock.itensDoPedido, total: 56, totalPago: 0, frete: 8 } : null)
    if (path.endsWith('/dossie')) return ok({ cliente: CLIENTE['cli-0'], enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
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
  await page.goto(`${URL_CONSOLE}/${tela}`, { timeout: 120000 })
  const irPara = async (hash) => { await page.evaluate((h) => { window.location.hash = h }, hash); await page.waitForTimeout(400) }
  const aberto = (nome) => page.getByRole('region', { name: nome, exact: true })
  const regiaoDoPedido = page.getByRole('region', { name: /^(Novo pedido|Pedido registrado)/ }).or(page.getByRole('dialog', { name: /^(Novo pedido|Pedido registrado)/ }))
  const novoDaLista = () => page.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).first()
  const abrirSemCliente = async () => { await novoDaLista().waitFor({ timeout: 90000 }); await novoDaLista().click(); await aberto('Novo pedido').waitFor(); await page.waitForTimeout(300) }
  const montar = async (regiao, { janela = true, itens = true } = {}) => {
    const menu = regiao.getByRole('region', { name: 'Cardápio do dia', exact: true })
    await menu.getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor({ timeout: 30000 })
    if (itens) { await menu.getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().click(); await regiao.getByText(/1 item · /).first().waitFor() }
    const entrega = regiao.getByRole('region', { name: 'Entrega e pagamento', exact: true })
    if (janela) await escolherJanela(entrega)
    return entrega
  }
  const escolherCliente = async (regiao, termo, nome) => {
    await regiao.getByRole('combobox', { name: 'Buscar cliente' }).fill(termo)
    await page.getByRole('option', { name: new RegExp(nome) }).click()
  }
  const rascunhos = () => page.evaluate((k) => JSON.parse(sessionStorage.getItem(k) ?? '{}'), CHAVE)
  const abrirFicha = async (nome) => {
    await page.locator('tbody tr').filter({ hasText: nome }).getByRole('button', { name: /^Abrir ficha/ }).click()
    const ficha = page.getByRole('dialog', { name: 'Ficha do cliente', exact: true })
    await ficha.waitFor()
    return ficha
  }
  const menuLink = () => page.locator('[data-conteudo-console] > aside a:not([aria-current])').first()
  return { contexto, page, mock, irPara, aberto, regiaoDoPedido, novoDaLista, abrirSemCliente, montar, escolherCliente, rascunhos, abrirFicha, menuLink }
}

// ---- (1) Ficha modal ----
await conferir('(1) Ficha > Novo pedido: formulário e menu respondem, e a Ficha não fica modal escondida', async () => {
  const a = await abrir({ tela: CLIENTES })
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  const form = a.aberto('Novo pedido de Ana Paula')
  await form.waitFor()
  await a.page.waitForTimeout(400)
  const busca = form.getByRole('searchbox', { name: 'Buscar no cardápio' })
  await busca.click({ timeout: 2500 })
  await a.page.keyboard.type('lasanha')
  assert.equal(await busca.inputValue(), 'lasanha', 'digitação não chegou no formulário')
  // #4166: a Ficha escondida atrás da página não é uma janela por cima: o clique no formulário fecha a explicação aberta no topo.
  await a.page.getByRole('button', { name: 'Como ler o estágio e o gasto' }).click({ timeout: 2500 })
  const explicacao = a.page.getByText('Estágio é quantas vezes a pessoa comprou.')
  await explicacao.waitFor()
  await busca.click({ timeout: 2500 })
  await explicacao.waitFor({ state: 'detached', timeout: 2500 })
  await form.getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().click({ timeout: 2500 })
  const link = a.menuLink()
  const destino = await link.getAttribute('href')
  await link.click({ timeout: 2500 })
  await a.page.waitForFunction((h) => location.hash === new URL(h, location.href).hash, destino, { timeout: 3000 })
  await a.page.waitForTimeout(400)
  assert.equal(await a.page.evaluate(() => document.querySelectorAll('dialog[open]').length), 0, 'sobrou dialog aberto em outra tela')
  assert.equal(await a.regiaoDoPedido.count(), 0, 'o formulário ficou aberto')
  await a.contexto.close()
})
await conferir('(1) Voltar devolve a Ficha como modal, a mesma, com o foco no botão de origem', async () => {
  const a = await abrir({ tela: CLIENTES })
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.evaluate((d) => { d.dataset.marcaF11 = 'viva' })
  const nota = ficha.locator('textarea:not(:disabled)').first()
  const temNota = (await nota.count()) > 0 && (await nota.isVisible())
  if (temNota) await nota.fill('nota digitada antes do pedido')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  await a.aberto('Novo pedido de Ana Paula').waitFor()
  await a.page.waitForTimeout(400)
  await a.page.getByRole('button', { name: /^← Voltar para/ }).click({ timeout: 2500 })
  await a.aberto('Novo pedido de Ana Paula').waitFor({ state: 'detached' })
  const depois = await a.page.evaluate(() => {
    const d = document.querySelector('dialog[open]')
    return { aberto: Boolean(d), modal: Boolean(d?.matches(':modal')), marca: d?.dataset.marcaF11 ?? null, foco: document.activeElement?.textContent?.trim() ?? null, focoHtml: document.activeElement?.outerHTML?.slice(0, 140) ?? null, naFicha: Boolean(d?.contains(document.activeElement)), nota: d?.querySelector('textarea')?.value ?? null, visivel: d ? getComputedStyle(d).display !== 'none' : false }
  })
  assert.equal(depois.aberto, true, 'a Ficha não voltou'); assert.equal(depois.modal, true, 'a Ficha voltou sem ser modal')
  assert.equal(depois.visivel, true, 'a Ficha voltou escondida'); assert.equal(depois.marca, 'viva', 'a Ficha foi recriada')
  assert.match(depois.foco ?? '', /Novo pedido/, `o foco não voltou ao botão de origem: ${depois.foco} ${depois.focoHtml}`); assert.equal(depois.naFicha, true)
  if (temNota) assert.equal(depois.nota, 'nota digitada antes do pedido')
  await ficha.getByRole('button', { name: 'Fechar', exact: true }).click({ timeout: 2500 })
  await a.contexto.close()
})

// ---- (2) e (3): a montagem sem cliente ----
await conferir('(2) Bruno pela Ficha não recebe a montagem sem cliente; Ana pelo combo recebe, também depois do menu', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.montar(a.aberto('Novo pedido'))
  await a.irPara(CLIENTES)
  const ficha = await a.abrirFicha('Bruno Lima')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  const bruno = a.aberto('Novo pedido de Bruno Lima')
  await bruno.waitFor()
  await bruno.getByRole('region', { name: 'Cardápio do dia', exact: true }).waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(800)
  assert.ok((await a.rascunhos())['sem-cliente']?.itens?.length >= 1, 'Bruno consumiu a montagem sem cliente')
  assert.equal(await bruno.getByText(/\d+ itens? · /).count(), 0, 'Bruno recebeu os itens da montagem sem cliente')
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await a.aberto('Novo pedido').getByText(/1 item · /).first().waitFor({ timeout: 4000 })
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await a.aberto('Novo pedido de Ana Paula').getByText(/1 item · /).first().waitFor({ timeout: 6000 })
  assert.equal((await a.rascunhos())['sem-cliente'], undefined, 'a montagem ficou duplicada depois de entrar na Ana')
  await a.contexto.close()
})
await conferir('(3) janela, Dinheiro e troco 100 sem itens: permanecem na Ana, também depois do menu', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  const regiao = a.aberto('Novo pedido')
  const entrega = await a.montar(regiao, { itens: false })
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  await entrega.getByLabel(/troco/i).fill('100')
  await a.page.waitForTimeout(300)
  const guardado = (await a.rascunhos())['sem-cliente']
  assert.ok(guardado?.janela && guardado?.meio && guardado?.trocoPara === 100, `escolhas não guardadas: ${JSON.stringify(guardado)}`)
  await a.irPara(CLIENTES); await a.irPara(PEDIDOS)
  assert.equal(await a.novoDaLista().textContent(), 'Novo pedido', 'a montagem sem cliente criou "Continuar pedido"')
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = a.aberto('Novo pedido de Ana Paula')
  await ana.waitFor()
  // Sem itens a tela de Ana só mostra a janela; o pagamento e o troco aparecem com o primeiro item e têm de estar lá.
  await ana.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().click()
  const e2 = ana.getByRole('region', { name: 'Entrega e pagamento', exact: true })
  await e2.getByLabel(/troco/i).waitFor({ timeout: 6000 }).catch(async () => { throw new Error(`sem campo de troco na Ana; rascunho=${JSON.stringify(await a.rascunhos())}; entrega=${(await e2.innerText()).replace(/s+/g, ' ').slice(0, 400)}`) })
  assert.match(await e2.getByLabel(/troco/i).inputValue(), /100,00/, 'troco perdido')
  assert.equal(await e2.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().isChecked(), true, 'meio perdido')
  assert.match(await e2.getByRole('combobox', { name: 'Dia e horário' }).locator('option:checked').innerText(), /10:00 às 12:00/, 'janela perdida')
  await a.contexto.close()
})

const escolherSemItens = async (a) => {
  await a.abrirSemCliente()
  const entrega = await a.montar(a.aberto('Novo pedido'), { itens: false })
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  await entrega.getByLabel(/troco/i).fill('100')
  await a.page.waitForTimeout(300)
}
await conferir('(2b) abrir Bruno pela Ficha e trocar para Ana no combo não dá a ela a montagem guardada', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.montar(a.aberto('Novo pedido'))
  await a.irPara(CLIENTES)
  const ficha = await a.abrirFicha('Bruno Lima')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  const bruno = a.aberto('Novo pedido de Bruno Lima')
  await bruno.getByRole('region', { name: 'Cardápio do dia', exact: true }).waitFor({ timeout: 30000 })
  await a.escolherCliente(bruno, 'ana', 'Ana Paula')
  const ana = a.aberto('Novo pedido de Ana Paula')
  await ana.getByRole('region', { name: 'Cardápio do dia', exact: true }).waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(800)
  assert.ok((await a.rascunhos())['sem-cliente']?.itens?.length >= 1, 'a troca no combo consumiu a montagem sem cliente')
  assert.equal(await ana.getByText(/1 item · /).count(), 0, 'Ana recebeu a montagem na troca')
  await a.contexto.close()
})
await conferir('(3b) escolhas sem itens aparecem na Ana, aceitam mudança e sobrevivem ao menu antes do primeiro item', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const e = a.aberto('Novo pedido de Ana Paula').getByRole('region', { name: 'Entrega e pagamento', exact: true })
  await e.getByRole('combobox', { name: 'Dia e horário' }).locator('option:checked', { hasText: /10:00 às 12:00/ }).waitFor({ state: 'attached', timeout: 4000 })
  assert.match(await e.getByLabel(/troco/i).inputValue({ timeout: 2000 }), /100,00/, 'o troco não aparece')
  await e.getByLabel(/troco/i).fill('150')
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES); await a.irPara(PEDIDOS)
  const guardado = (await a.rascunhos())['sem-cliente']
  // #3537 F16: a montagem passa inteira para a Ana ao ser escolhida; o 150 fica com ela e nada sobra para outra pessoa.
  const proprias = (await a.rascunhos())['escolhas:cli-0']
  assert.equal(guardado, undefined, `a montagem entregue à Ana ficou para outra pessoa: ${JSON.stringify(guardado)}`)
  assert.ok(proprias?.janela && proprias?.meio && proprias?.trocoPara === 150, `escolhas da Ana perdidas ao sair: ${JSON.stringify(proprias)}`)
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = a.aberto('Novo pedido de Ana Paula')
  await ana.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().click()
  await ana.getByText(/1 item · /).first().waitFor()
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /150,00/)
  await a.page.waitForTimeout(300)
  const depois = await a.rascunhos()
  assert.equal(depois['sem-cliente'], undefined, 'as escolhas ficaram duplicadas')
  assert.ok(depois['cli-0']?.janela && depois['cli-0']?.meio && depois['cli-0']?.trocoPara === 150, `não foram para Ana: ${JSON.stringify(depois['cli-0'])}`)
  await a.contexto.close()
})
const JA_TEM = /Ficaram de fora do pedido.*janela de entrega, forma de pagamento e troco.*Continuam guardados/
await conferir('(3c) pedido em andamento: as escolhas sem itens ficam guardadas e a tela avisa', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  a.mock.gerado = true; a.mock.emAndamento = true
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await a.page.getByText(JA_TEM).first().waitFor({ timeout: 5000 })
  // #3537 F16: a tela só sabe do pedido depois de aberta (como em 3d): as escolhas já são da Ana e continuam guardadas com ela.
  assert.equal((await a.rascunhos())['escolhas:cli-0']?.trocoPara, 100, 'as escolhas não continuaram guardadas com a Ana')
  assert.equal((await a.rascunhos())['sem-cliente'], undefined, 'a montagem entregue à Ana ficou para outra pessoa')
  await a.contexto.close()
})
await conferir('(3d) pedido em andamento que chega depois, com itens: nada é gravado nele', async () => {
  const lerPedido = trava()
  const a = await abrir({ travas: { lerPedido } })
  await escolherSemItens(a)
  a.mock.gerado = true; a.mock.emAndamento = true
  a.mock.itensDoPedido = ITENS_DO_PEDIDO
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await a.aberto('Novo pedido de Ana Paula').getByRole('region', { name: 'Cardápio do dia', exact: true }).waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(800)
  lerPedido.soltar()
  await a.page.waitForTimeout(2000)
  assert.deepEqual(a.mock.escritas, [], 'gravou no pedido que já existia')
  await a.page.getByText(JA_TEM).first().waitFor({ timeout: 5000 })
  assert.equal((await a.rascunhos())['escolhas:cli-0']?.trocoPara, 100, 'as escolhas não continuaram guardadas com a Ana')
  await a.contexto.close()
})

// ---- (7) o aviso tem a altura do texto: na página em coluna, o flex de 100% virava altura e ele cobria a tela ----
for (const [width, height] of [[1912, 914], [1440, 900], [390, 844]]) {
  const alturas = (page, texto) => page.getByText(texto).evaluateAll((l) => l.map((e) => Math.round(e.getBoundingClientRect().height)))
  const foto = async (a, nome) => { if (process.env.PRINTS_DIR) await a.page.screenshot({ path: `${process.env.PRINTS_DIR}/f11-${nome}-${width}.png` }) }
  await conferir(`(7) ${width}: avisos do pedido em andamento e o botão dele cabem na tela`, async () => {
    const a = await abrir({ viewport: { width, height } })
    await escolherSemItens(a)
    a.mock.gerado = true; a.mock.emAndamento = true
    await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
    await a.page.getByText(JA_TEM).first().waitFor({ timeout: 5000 })
    const botao = a.page.getByRole('button', { name: 'Abrir o pedido em andamento' })
    const avisos = await botao.evaluate((b) => [...b.parentElement.querySelectorAll(':scope > p[role="status"]')].map((e) => Math.round(e.getBoundingClientRect().height)))
    await foto(a, 'aviso-andamento')
    assert.equal(avisos.length, 2)
    assert.ok(avisos.every((h) => h <= 150), `aviso esticado: ${avisos} px`)
    if (width > 390) { const c = await botao.boundingBox(); assert.ok(c.y + c.height <= height, `botão fora da tela: ${JSON.stringify(c)}`) }
    await a.contexto.close()
  })
  await conferir(`(7) ${width}: aviso de soma no formulário tem a altura do texto`, async () => {
    const a = await abrir({ viewport: { width, height } })
    await a.page.evaluate(([k, r]) => sessionStorage.setItem(k, JSON.stringify({ 'cli-0': r })), [CHAVE, { clienteId: 'cli-0', nome: 'Ana Paula', passo: 'revisar', itens: [{ sku: 'coxinha', qtd: 2, obs: '', nome: 'Coxinha' }], janela: null, meio: null, entrega: 'entrega', endereco: null, enderecoCadastrado: null }])
    await a.abrirSemCliente()
    await a.montar(a.aberto('Novo pedido'), { janela: false })
    await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
    await a.page.getByText(/^Somei ao rascunho/).first().waitFor({ timeout: 5000 }).catch(async () => { throw new Error(`sem o aviso de soma: ${(await a.page.locator('[data-area-do-pedido] p[role="status"]').allInnerTexts()).join(' | ').slice(0, 200)}; rascunhos ${JSON.stringify(Object.fromEntries(Object.entries(await a.rascunhos()).map(([k, v]) => [k, v.itens])))}`) })
    const avisos = await alturas(a.page, /^Somei ao rascunho/)
    await foto(a, 'aviso-soma')
    assert.ok(avisos.every((h) => h <= 150), `aviso esticado: ${avisos} px`)
    await a.contexto.close()
  })
}

// ---- (5) menu durante o Registrar e receber ----
await conferir('(5) o menu só libera quando o recebimento termina: lento, erro e sucesso', async () => {
  const a = await abrir({ travas: {} })
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const form = a.aberto('Novo pedido de Ana Paula')
  await form.waitFor()
  const entrega = await a.montar(form)
  await entrega.getByRole('checkbox', { name: /Pago agora/ }).check()
  await entrega.getByLabel('Como recebeu').selectOption('debito')
  a.mock.travas.pagamento = trava(); a.mock.respostas.push({ recusa: true })
  const receber = form.getByRole('button', { name: 'Registrar e receber' })
  await receber.and(a.page.locator(':not([aria-disabled="true"])')).waitFor()
  await receber.click()
  const sucesso = a.aberto('Pedido registrado'); await sucesso.waitFor()
  await ate(() => a.mock.baixas.length === 1, 'o POST de pagamento')
  const inerte = () => a.page.evaluate(() => { const l = document.querySelector('[data-conteudo-console] > aside a'); return Boolean(l?.closest('[inert]')) })
  assert.equal(await inerte(), true, 'menu livre durante o lançamento lento')
  a.mock.travas.pagamento.soltar()
  const repetir = sucesso.getByRole('button', { name: 'Tentar receber de novo' })
  await repetir.waitFor({ timeout: 5000 })
  await ate(async () => !(await inerte()), 'o menu liberar depois do erro')
  assert.equal(await sucesso.getByText(/Pagamento não lançado|Pagamento pendente/).count() > 0, true, 'o erro sumiu')
  a.mock.travas.pagamento = trava()
  await repetir.click()
  await ate(() => a.mock.baixas.length === 2, 'o segundo POST')
  assert.equal(await inerte(), true, 'menu livre durante a repetição')
  a.mock.travas.pagamento.soltar()
  await sucesso.getByText(/lançado no caixa|já consta como pago/).waitFor({ timeout: 5000 })
  await ate(async () => !(await inerte()), 'o menu liberar depois do sucesso')
  assert.equal(a.mock.baixas.length, 2, 'lançou duas vezes no caixa')
  await a.contexto.close()
})

// ---- (6) abertura atrasada ----
await conferir('(6) Ficha: sair da tela antes da resposta não abre formulário nem mostra erro', async () => {
  const a = await abrir({ tela: CLIENTES, travas: { doCliente: trava() } })
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  await ate(() => a.mock.aberturas === 1, 'o POST da abertura')
  await a.irPara(PEDIDOS)
  a.mock.travas.doCliente.soltar()
  await a.page.waitForTimeout(900)
  assert.equal(await a.regiaoDoPedido.count(), 0, 'a resposta atrasada abriu o formulário')
  const alertas = (await a.page.getByRole('alert').allInnerTexts()).filter((t) => /pedido deste cliente|Não consegui abrir/i.test(t))
  assert.equal(alertas.length, 0, `erro em outra tela: ${alertas.join(' | ').slice(0, 200)}`)
  assert.equal(a.mock.aberturas, 1, 'a conversa foi pedida duas vezes')
  await a.contexto.close()
})
await conferir('(6) combo: sair pelo menu antes da resposta não reabre nem substitui o formulário', async () => {
  const a = await abrir({ travas: { doCliente: trava() } })
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await ate(() => a.mock.aberturas === 1, 'o POST da abertura')
  const link = a.menuLink(); const destino = await link.getAttribute('href')
  await link.click({ timeout: 2500 })
  await a.page.waitForFunction((h) => location.hash === new URL(h, location.href).hash, destino, { timeout: 3000 })
  a.mock.travas.doCliente.soltar()
  await a.page.waitForTimeout(900)
  assert.equal(await a.regiaoDoPedido.count(), 0, 'a resposta atrasada abriu o formulário depois da saída')
  assert.equal(a.mock.aberturas, 1)
  await a.contexto.close()
})

await browser.close()
if (erros.length) falhas.push(`erros de página: ${erros.slice(0, 3).join(' | ').slice(0, 300)}`)
if (falhas.length) { console.error(falhas.map((f) => `FALHA ${f}`).join('\n')); process.exit(1) }
console.log('ok prova-3537-f11-navegador: Ficha modal, montagem sem cliente, escolhas sem itens, menu no recebimento e abertura atrasada')
