// #3537 F12: achados da segunda revisão da PR 3554, em navegador real com HTTP controlado (nada sai para API ou WhatsApp reais).
// (A) saídas durante o recebimento; (B) escolhas da cliente; (C) itens guardados fora do cardápio; (D) aviso de soma;
// (E) abertura atrasada durante o Registrar; (5) e (6) cobrem o recebimento e a resposta com erro. Prints em PRINTS_DIR.
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
import { createRequire } from 'node:module'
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

const PRINTS = process.env.PRINTS_DIR ?? resolve(import.meta.dirname, '../.build/3537')
mkdirSync(PRINTS, { recursive: true })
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
  const conversa = (cid) => ({ id: `conv-${cid}`, contatoNome: CLIENTE[cid].nome, contatoIdExterno: CLIENTE[cid].telefone.slice(1), clienteId: cid, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null, ...(mock.emAndamento ? { pedidoEmAndamentoId: PEDIDO, pedidoStatus: mock.status } : {}) })
  const mock = { cardapio, baixas: [], respostas: [], travas: { ...travas }, aberturas: 0, gerado: false, itensDoPedido: [], escritas: [], emAndamento: false, status: 'aguardando_pagamento' }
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
      if (mock.erroDoCliente) return recusa(500, 'Falha desta prova')
      abertas.add(cid)
      return ok(conversa(cid))
    }
    if (metodo === 'POST' && /\/api\/atendimento\/conversas\/conv-cli-\d\/pedido$/.test(path)) { if (mock.falharGerar) return recusa(422, 'Pedido recusado nesta prova'); mock.gerado = true; return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null }) }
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
    if (path.endsWith('/pedido')) return ok(mock.gerado ? { pedidoId: PEDIDO, numeroComanda: '42', status: mock.status, itens: mock.itensDoPedido, total: 56, totalPago: 0, frete: 8 } : null)
    if (path.endsWith('/dossie')) return ok({ cliente: CLIENTE['cli-0'], enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/cadastros/metodos-pagamento') return ok(FORMAS)
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') await mock.travas.cardapio?.espera
    if (path === '/api/atendimento/comanda/cardapio') return ok(mock.cardapio)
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
    if (janela) await entrega.getByText(/10:00 às 12:00/).first().click()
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

const guardarDe = (a, id, r) => a.page.evaluate(([k, i, v]) => { const t = JSON.parse(sessionStorage.getItem(k) ?? '{}'); t[i] = v; sessionStorage.setItem(k, JSON.stringify(t)) }, [CHAVE, id, r])
const escolherSemItens = async (a) => {
  await a.abrirSemCliente()
  const entrega = await a.montar(a.aberto('Novo pedido'), { itens: false })
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  await entrega.getByLabel(/troco/i).fill('100')
  await a.page.waitForTimeout(300)
}
const somarLasanha = async (regiao) => { await regiao.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().click(); await regiao.getByText(/1 item · /).first().waitFor() }
const ANA_COXINHA = { clienteId: 'cli-0', nome: 'Ana Paula', passo: 'revisar', itens: [{ sku: 'coxinha', qtd: 2, obs: '', nome: 'Coxinha' }], janela: null, meio: null, entrega: 'entrega', endereco: null, enderecoCadastrado: null }
const aberta = async (a) => { const f = a.aberto('Novo pedido de Ana Paula'); await f.waitFor(); return f }
const pagoAgoraDebito = async (form, a) => {
  const entrega = await a.montar(form)
  await entrega.getByRole('checkbox', { name: /Pago agora/ }).check()
  await entrega.getByLabel('Como recebeu').selectOption('debito')
  const receber = form.getByRole('button', { name: 'Registrar e receber' })
  await receber.and(a.page.locator(':not([aria-disabled="true"])')).waitFor()
  return receber
}

// ---- (A) e (5): saídas durante o recebimento ----
await conferir('(A)(5) com o recebimento no ar nada esconde o resultado; no erro a repetição aparece', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const form = await aberta(a)
  const receber = await pagoAgoraDebito(form, a)
  a.mock.travas.pagamento = trava(); a.mock.respostas.push({ recusa: true })
  await receber.click()
  const sucesso = a.aberto('Pedido registrado'); await sucesso.waitFor()
  await ate(() => a.mock.baixas.length === 1, 'o POST de pagamento')
  await a.page.screenshot({ path: resolve(PRINTS, 'f12-recebendo-1440.png') })
  assert.equal(await sucesso.getByRole('button', { name: 'Concluir', exact: true }).isDisabled(), true, 'Concluir livre durante o lançamento')
  assert.equal(await sucesso.getByRole('link', { name: 'Ver na cozinha' }).count(), 0, 'Ver na cozinha segue como link durante o lançamento')
  assert.equal(await sucesso.getByRole('button', { name: 'Abrir a conversa' }).isDisabled(), true, 'Abrir a conversa livre durante o lançamento')
  assert.equal(await sucesso.getByText('Registrando o pedido').count(), 0, 'a tela registrada diz que ainda registra')
  assert.equal(await sucesso.getByText('Lançando o pagamento no caixa…').count(), 2, 'o motivo aparece só no topo e no Pagamento')
  for (const nome of ['Concluir', 'Ver na cozinha', 'Abrir a conversa']) {
    const motivo = await sucesso.getByRole('button', { name: nome, exact: true }).evaluate((b) => document.getElementById(b.getAttribute('aria-describedby'))?.textContent)
    assert.equal(motivo, 'Lançando o pagamento no caixa…', `${nome} sem o motivo para o leitor de tela`)
  }
  await a.page.goBack().catch(() => {})
  await a.page.waitForTimeout(500)
  assert.equal(await a.aberto('Pedido registrado').count(), 1, 'o Voltar do navegador fechou o resultado')
  await a.page.evaluate(() => { window.location.hash = '#/m/cadastros/clientes' })
  await a.page.waitForTimeout(500)
  assert.equal(await a.aberto('Pedido registrado').count(), 1, 'a troca de hash fechou o resultado')
  a.mock.travas.pagamento.soltar()
  await sucesso.getByRole('button', { name: 'Tentar receber de novo' }).waitFor({ timeout: 5000 })
  assert.equal(await sucesso.getByRole('button', { name: 'Concluir', exact: true }).isDisabled(), false, 'Concluir não liberou depois do erro')
  assert.equal(await sucesso.getByRole('link', { name: 'Ver na cozinha' }).count(), 1, 'Ver na cozinha não voltou')
  assert.equal(a.mock.baixas.length, 1, 'lançou mais de uma vez no caixa')
  await a.contexto.close()
})

// ---- (B) escolhas feitas já com a cliente ----
await conferir('(B) o troco mudado na Ana fica da Ana: não vai à montagem sem cliente, não se perde ao sair e volta nela', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const e = (await aberta(a)).getByRole('region', { name: 'Entrega e pagamento', exact: true })
  await e.getByLabel(/troco/i).fill('150')
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES); await a.irPara(PEDIDOS)
  const r = await a.rascunhos()
  assert.equal(r['sem-cliente']?.trocoPara, 100, `o 150 foi gravado em sem-cliente: ${JSON.stringify(r['sem-cliente'])}`)
  assert.equal(r['escolhas:cli-0']?.trocoPara, 150, `o 150 se perdeu ao sair: ${JSON.stringify(r)}`)
  assert.equal(await a.novoDaLista().textContent(), 'Novo pedido', 'criou "Continuar pedido"')
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await somarLasanha(ana)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /150,00/, 'a Ana não recebeu o 150 de volta')
  await a.contexto.close()
})
await conferir('(B2) o 150 da Ana não chega ao Bruno; ele recebe o valor original da montagem sem cliente', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await (await aberta(a)).getByRole('region', { name: 'Entrega e pagamento', exact: true }).getByLabel(/troco/i).fill('150')
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES); await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'bruno', 'Bruno Lima')
  const bruno = a.aberto('Novo pedido de Bruno Lima'); await bruno.waitFor()
  await somarLasanha(bruno)
  assert.match(await bruno.getByLabel(/troco/i).inputValue(), /100,00/, 'o Bruno não recebeu o valor original')
  await a.contexto.close()
})

// ---- (C) itens guardados que saíram do cardápio ----
await conferir('(C) rascunho da Ana só com itens fora do cardápio: o item sai com aviso e as escolhas ficam', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await guardarDe(a, 'cli-0', { ...ANA_COXINHA, itens: [{ sku: 'torta-fora', qtd: 1, obs: '', nome: 'Torta de limão' }], janela: 'jan-1', meio: 'dinheiro-entrega', trocoPara: 30 })
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await ana.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(800)
  await ana.getByText(/Torta de limão saiu do cardápio e foi tirado do pedido/).first().waitFor()
  assert.equal((await a.rascunhos())['cli-0'], undefined, 'o item tirado segue guardado')
  let r = (await a.rascunhos())['escolhas:cli-0']
  assert.equal(r?.trocoPara, 30, 'o troco guardado sumiu'); assert.equal(r?.janela, 'jan-1', 'a janela guardada sumiu')
  await somarLasanha(ana)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /30,00/, 'as escolhas não voltaram à tela')
  await a.page.waitForTimeout(300)
  r = (await a.rascunhos())['cli-0']
  assert.ok(r?.itens?.length === 1 && r.itens[0].sku.startsWith('lasanha') && r.janela === 'jan-1' && r.trocoPara === 30, `rascunho errado ao somar outro: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- (D) aviso de soma ----
await conferir('(D) o aviso de soma cita itens e escolhas que entraram', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  const entrega = await a.montar(a.aberto('Novo pedido'))
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  await a.page.waitForTimeout(300)
  await guardarDe(a, 'cli-0', ANA_COXINHA)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await aberta(a)
  const aviso = a.page.getByText(/^Somei ao rascunho de Ana Paula/).first()
  await aviso.waitFor({ timeout: 5000 })
  await a.page.screenshot({ path: resolve(PRINTS, 'f12-aviso-soma-1440.png') })
  assert.match(await aviso.innerText(), /montado: 1x Lasanha Bolonhesa · 600 g, janela de entrega e forma de pagamento\.$/, `aviso: ${await aviso.innerText()}`)
  await a.contexto.close()
})
await conferir('(D2) o aviso de soma não fica vazio quando a montagem só tem escolhas', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await guardarDe(a, 'cli-0', ANA_COXINHA)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await aberta(a)
  const aviso = a.page.getByText(/^Somei ao rascunho de Ana Paula/).first()
  await aviso.waitFor({ timeout: 5000 })
  assert.match(await aviso.innerText(), /montado: janela de entrega, forma de pagamento e troco\.$/, `aviso: ${await aviso.innerText()}`)
  await a.contexto.close()
})

// ---- (E) abertura atrasada durante o Registrar ----
await conferir('(E) o Registrar cancela a abertura no ar: a resposta atrasada não troca o formulário nem o recebimento', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const form = await aberta(a)
  const receber = await pagoAgoraDebito(form, a)
  a.mock.travas.doCliente = trava(); a.mock.travas.pagamento = trava()
  await a.escolherCliente(form, 'bruno', 'Bruno Lima')
  await ate(() => a.mock.aberturas === 2, 'a abertura do Bruno')
  await receber.click()
  await a.aberto('Pedido registrado').waitFor()
  await ate(() => a.mock.baixas.length === 1, 'o POST de pagamento')
  a.mock.travas.doCliente.soltar()
  await a.page.waitForTimeout(900)
  assert.equal(await a.aberto('Novo pedido de Bruno Lima').count(), 0, 'a abertura atrasada trocou o formulário')
  assert.equal(await a.aberto('Pedido registrado').count(), 1, 'o recebimento sumiu')
  a.mock.travas.pagamento.soltar()
  await a.contexto.close()
})
await conferir('(E2) se o Registrar falha, a busca volta a funcionar', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const form = await aberta(a)
  const receber = await pagoAgoraDebito(form, a)
  a.mock.travas.doCliente = trava(); a.mock.falharGerar = true
  await a.escolherCliente(form, 'bruno', 'Bruno Lima')
  await ate(() => a.mock.aberturas === 2, 'a abertura do Bruno')
  await receber.click()
  await form.getByRole('alert').filter({ hasText: /recusado|Pedido/i }).first().waitFor({ timeout: 6000 })
  a.mock.travas.doCliente.soltar()
  await a.page.waitForTimeout(700)
  assert.equal(await a.aberto('Novo pedido de Bruno Lima').count(), 0, 'a abertura cancelada trocou o formulário')
  await a.escolherCliente(form, 'bruno', 'Bruno Lima')
  await a.aberto('Novo pedido de Bruno Lima').waitFor({ timeout: 6000 })
  await a.contexto.close()
})

// ---- (F) pedido que chega com a tela aberta e depois é entregue (a leitura sem SSE roda a cada 15 s) ----
await conferir('(F) a montagem guardada volta quando o pedido que chegou depois é entregue', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.montar(a.aberto('Novo pedido'))
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await ana.getByText(/1 item · /).first().waitFor()
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO
  await a.page.getByText(/já tem um em andamento/).first().waitFor({ timeout: 40000 })
  const durante = (await a.rascunhos())['cli-0']
  assert.ok(durante?.itens?.length === 1 && durante.janela, `a montagem não ficou guardada com o pedido aberto: ${JSON.stringify(durante)}`)
  a.mock.status = 'entregue'
  await a.page.getByText(/já tem um em andamento/).first().waitFor({ state: 'hidden', timeout: 40000 }).catch(() => {})
  await a.page.waitForTimeout(1500)
  const depois = (await a.rascunhos())['cli-0']
  assert.ok(depois?.itens?.length === 1 && depois.janela, `a montagem guardada foi apagada: ${JSON.stringify(depois)}; escritas: ${a.mock.escritas.join(', ')}; tela: ${(await a.regiaoDoPedido.first().innerText().catch(() => 'sem tela')).replace(/\s+/g, ' ').slice(0, 160)}`)
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})

// ---- (J) último pedido já entregue: a montagem entra numa comanda nova e nada é gravado no pedido antigo ----
await conferir('(J) cliente com o último pedido entregue recebe a montagem, sem escrita no pedido antigo', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.montar(a.aberto('Novo pedido'))
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.status = 'entregue'
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await a.page.waitForTimeout(3000)
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou no pedido entregue')
  await ana.getByText(/1 item · /).first().waitFor()
  const r = (await a.rascunhos())['cli-0']
  assert.ok(r?.itens?.length === 1 && r.janela, `a montagem se perdeu: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- (G) cliente aberta direto, sem itens: a escolha vale na tela e fica guardada só para ela ----
await conferir('(G) janela e pagamento escolhidos antes do primeiro item aparecem e ficam com a cliente', async () => {
  const a = await abrir({ tela: CLIENTES })
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  const ana = await aberta(a)
  const entrega = await a.montar(ana, { itens: false })
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  await entrega.getByLabel(/troco/i).fill('70')
  await somarLasanha(ana)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /70,00/, 'o troco não ficou')
  await a.page.waitForTimeout(300)
  const r = (await a.rascunhos())['cli-0']
  assert.ok(r?.janela && r?.meio && r?.trocoPara === 70, `escolhas perdidas: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- (H) a montagem sem cliente mudada depois vale mais que a escolha antiga da cliente ----
await conferir('(H) escolha antiga da Ana não substitui a montagem sem cliente mudada depois', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await (await aberta(a)).getByLabel(/troco/i).fill('150')
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES); await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await a.aberto('Novo pedido').getByLabel(/troco/i).fill('200')
  await a.page.waitForTimeout(300)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await somarLasanha(ana)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /200,00/, 'o valor antigo da Ana substituiu o novo')
  await a.contexto.close()
})

// ---- (I) descartar leva junto o item guardado que saiu do cardápio ----
await conferir('(I) Descartar não deixa voltar o item que saiu do cardápio', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await guardarDe(a, 'cli-0', { ...ANA_COXINHA, itens: [{ sku: 'torta-fora', qtd: 1, obs: '', nome: 'Torta de limão' }] })
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await somarLasanha(ana)
  await ana.getByRole('button', { name: 'Descartar rascunho' }).click()
  await ana.getByRole('button', { name: 'Confirmar descarte' }).click()
  await a.page.waitForTimeout(700)
  assert.equal((await a.rascunhos())['cli-0'], undefined, 'o rascunho descartado voltou')
  await a.contexto.close()
})

// ---- Terceira revisão (F13) ----
const abrirAnaPelaFicha = async (opcoes = {}) => {
  const a = await abrir({ tela: CLIENTES, ...opcoes })
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  return { a, ana: await aberta(a) }
}
const dinheiro = async (entrega, troco) => {
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  if (troco) await entrega.getByLabel(/troco/i).fill(troco)
}
const tirarLasanha = async (ana) => { await ana.getByRole('button', { name: /^Tirar um Lasanha Bolonhesa/ }).first().click(); await ana.getByText(/1 item · /).first().waitFor({ state: 'hidden' }) }
// Voltar a Clientes pode trazer a Ficha que já estava aberta; aí não há linha livre para clicar.
const reabrirAna = async (a) => {
  const ficha = a.page.getByRole('dialog', { name: 'Ficha do cliente', exact: true })
  await ficha.waitFor({ timeout: 1500 }).catch(() => a.abrirFicha('Ana Paula'))
  await ficha.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).click()
  return aberta(a)
}
const depoisDeAmanha = new Date(Date.now() + 2 * 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })

await conferir('(K) janela e troco desfeitos com a comanda vazia não voltam com o próximo prato', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  const entrega = await a.montar(ana)
  await dinheiro(entrega, '100')
  await a.page.waitForTimeout(300)
  assert.ok((await a.rascunhos())['cli-0']?.janela, 'a janela não entrou no começo da prova')
  await tirarLasanha(ana)
  await entrega.getByLabel('Ver janelas do dia').fill(depoisDeAmanha)
  await entrega.getByLabel(/troco/i).fill('')
  await a.page.waitForTimeout(300)
  await somarLasanha(ana)
  await a.page.waitForTimeout(500)
  const r = (await a.rascunhos())['cli-0']
  assert.equal(r?.janela ?? null, null, `a janela desfeita voltou: ${JSON.stringify(r)}`)
  assert.ok(!(r?.trocoPara > 0), `o troco apagado voltou: ${JSON.stringify(r)}`)
  assert.equal(await entrega.getByLabel(/troco/i).inputValue(), '', 'o troco apagado voltou ao campo')
  await ana.getByText('Escolha a janela', { exact: false }).first().waitFor()
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})

await conferir('(K2) janela desfeita não volta ao fechar e reabrir antes do próximo prato', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  const entrega = await a.montar(ana)
  await tirarLasanha(ana)
  await entrega.getByLabel('Ver janelas do dia').fill(depoisDeAmanha)
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS); await a.irPara(CLIENTES)
  const volta = await reabrirAna(a)
  await somarLasanha(volta)
  await a.page.waitForTimeout(500)
  assert.equal((await a.rascunhos())['cli-0']?.janela ?? null, null, 'a janela desfeita voltou ao reabrir')
  await a.contexto.close()
})

await conferir('(L) item que saiu do cardápio sai do rascunho: não volta nem dobra quando o prato retorna', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await guardarDe(a, 'cli-0', { ...ANA_COXINHA, itens: [...ANA_COXINHA.itens, { sku: 'torta-fora', qtd: 1, obs: '', nome: 'Torta de limão' }] })
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await ana.getByText(/Torta de limão saiu do cardápio e foi tirado do pedido/).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  assert.deepEqual((await a.rascunhos())['cli-0']?.itens?.map((l) => l.sku), ['coxinha'], 'o item tirado segue guardado')
  a.mock.cardapio = { ...cardapio, itens: [...cardapio.itens, { id: 'torta-fora', nome: 'Torta de limão', categoria: 'Doces', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' }] }
  await a.page.reload()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const volta = await aberta(a)
  await volta.getByRole('button', { name: /^Somar Torta de limão/ }).first().waitFor({ timeout: 30000 })
  await volta.getByText(/2 itens · /).first().waitFor()
  await a.page.waitForTimeout(500)
  assert.deepEqual((await a.rascunhos())['cli-0']?.itens?.map((l) => [l.sku, l.qtd]), [['coxinha', 2]], 'o item tirado voltou com o prato')
  await a.contexto.close()
})

await conferir('(M) Descartar apaga também as escolhas guardadas da cliente', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await somarLasanha(a.aberto('Novo pedido'))
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const outra = await aberta(a)
  await outra.getByText(/1 item · /).first().waitFor()
  await outra.getByRole('button', { name: 'Descartar rascunho' }).click()
  await outra.getByRole('button', { name: 'Confirmar descarte' }).click()
  await a.page.waitForTimeout(700)
  const r = await a.rascunhos()
  assert.ok(!r['cli-0'] && !r['escolhas:cli-0'], `sobrou rascunho: ${JSON.stringify(r)}`)
  await a.irPara(CLIENTES)
  const volta = await reabrirAna(a)
  await somarLasanha(volta)
  await a.page.waitForTimeout(500)
  const novo = (await a.rascunhos())['cli-0']
  assert.ok(!novo?.janela && !novo?.meio && !(novo?.trocoPara > 0), `as escolhas descartadas voltaram: ${JSON.stringify(novo)}`)
  await a.contexto.close()
})

await conferir('(N) escolha feita antes de o cardápio chegar vale mais que a guardada e fica salva', async () => {
  const a = await abrir({ travas: { cardapio: trava() } })
  await a.novoDaLista().waitFor({ timeout: 90000 })
  await guardarDe(a, 'sem-cliente', { ...ANA_COXINHA, clienteId: 'sem-cliente', nome: '', meio: 'pix' })
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  await dinheiro(form.getByRole('region', { name: 'Entrega e pagamento', exact: true }))
  await a.page.waitForTimeout(300)
  const antes = (await a.rascunhos())['sem-cliente']
  assert.ok(antes?.itens?.length === 1 && /dinheiro/.test(antes.meio), `a escolha nova não foi guardada: ${JSON.stringify(antes)}`)
  a.mock.travas.cardapio.soltar()
  await form.getByText(/2 itens · /).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  assert.match((await a.rascunhos())['sem-cliente']?.meio ?? '', /dinheiro/, 'a restauração trocou a escolha nova')
  await a.contexto.close()
})

await conferir('(O) pedido já entregue que chega depois não apaga as escolhas em espera', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.status = 'entregue'
  await a.page.waitForResponse((r) => /conv-cli-0\/pedido$/.test(new URL(r.url()).pathname), { timeout: 40000 })
  await a.page.waitForTimeout(2500)
  const r = (await a.rascunhos())['escolhas:cli-0']
  assert.ok(r?.janela && r.trocoPara === 70, `a cópia das escolhas foi apagada: ${JSON.stringify(r)}`)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /70,00/, 'o troco saiu da tela')
  await somarLasanha(ana)
  await a.page.waitForTimeout(500)
  const nova = (await a.rascunhos())['cli-0']
  assert.ok(nova?.itens?.length === 1 && nova.janela && /dinheiro/.test(nova.meio) && nova.trocoPara === 70, `as escolhas não entraram na comanda nova: ${JSON.stringify(nova)}`)
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})

await conferir('(N2) com a cliente, a escolha feita antes de o cardápio chegar vale e o resto do rascunho fica', async () => {
  const a = await abrir({ tela: CLIENTES, travas: { cardapio: trava() } })
  const ficha = await a.abrirFicha('Ana Paula')
  await guardarDe(a, 'cli-0', { ...ANA_COXINHA, janela: `jan-1|${amanha}`, meio: 'pix' })
  await ficha.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).click()
  const ana = await aberta(a)
  await dinheiro(ana.getByRole('region', { name: 'Entrega e pagamento', exact: true }))
  await a.page.waitForTimeout(300)
  assert.match((await a.rascunhos())['cli-0']?.meio ?? '', /dinheiro/, 'a escolha nova não foi guardada')
  a.mock.travas.cardapio.soltar()
  await ana.getByText(/2 itens · /).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  const r = (await a.rascunhos())['cli-0']
  assert.ok(r?.janela === `jan-1|${amanha}` && /dinheiro/.test(r.meio), `rascunho errado depois do cardápio: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- Quarta revisão (F14): a cópia é sempre completa e a montagem que volta vale inteira, inclusive o vazio ----
await conferir('(P) troco e janela antigos da comanda vazia não entram na montagem nova sem eles', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana), '100')
  await tirarLasanha(ana)
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  await somarLasanha(form)
  await dinheiro(form.getByRole('region', { name: 'Entrega e pagamento', exact: true }))
  await a.page.waitForTimeout(300)
  await a.escolherCliente(form, 'ana', 'Ana Paula')
  const outra = await aberta(a)
  await outra.getByText(/1 item · /).first().waitFor()
  await a.page.waitForTimeout(700)
  const r = (await a.rascunhos())['cli-0']
  assert.ok(/dinheiro/.test(r?.meio ?? '') && !(r?.trocoPara > 0) && !r?.janela, `entrou valor da comanda antiga: ${JSON.stringify(r)}`)
  assert.equal(await outra.getByLabel(/troco/i).inputValue(), '', 'o troco antigo apareceu')
  await a.contexto.close()
})

await conferir('(Q) mudar só uma escolha com a comanda vazia mantém as outras ao reabrir, mesmo depois de recarregar', async () => {
  for (const recarregar of [false, true]) {
    const { a, ana } = await abrirAnaPelaFicha()
    const entrega = await a.montar(ana)
    await dinheiro(entrega, '100')
    await tirarLasanha(ana)
    await entrega.getByLabel('Ver janelas do dia').fill(depoisDeAmanha)
    await a.page.waitForTimeout(300)
    const copia = (await a.rascunhos())['escolhas:cli-0']
    assert.ok(/dinheiro/.test(copia?.meio ?? '') && copia.trocoPara === 100 && !copia.janela, `cópia incompleta: ${JSON.stringify(copia)}`)
    await a.irPara(PEDIDOS)
    await a.irPara(CLIENTES)
    if (recarregar) { await a.page.reload(); await a.page.waitForTimeout(500) }
    const volta = await reabrirAna(a)
    await somarLasanha(volta)
    await a.page.waitForTimeout(500)
    const r = (await a.rascunhos())['cli-0']
    assert.ok(/dinheiro/.test(r?.meio ?? '') && r.trocoPara === 100 && !r.janela, `recarregar=${recarregar}: ${JSON.stringify(r)}`)
    await a.contexto.close()
  }
})

// ---- Quinta revisão (F15): a comanda vazia e a cópia da cliente são sempre o que a tela mostra ----
// O primeiro meio que cita Pix grava `cartao-link`.
const pix = (entrega) => entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Pix/i }).first().click()
const entregaDe = (regiao) => regiao.getByRole('region', { name: 'Entrega e pagamento', exact: true })
const rascunhoDaAnaComItem = async (a, regiao) => { await somarLasanha(regiao); await a.page.waitForTimeout(500); return (await a.rascunhos())['cli-0'] }
const semClienteSo = async (a, escolher) => {
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  await escolher(await a.montar(form, { itens: false, janela: false }), form)
  await a.page.waitForTimeout(300)
  await a.escolherCliente(form, 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await a.page.waitForTimeout(500)
  return ana
}

await conferir('(R) montagem só com escolhas substitui a comanda vazia antiga, também ao reabrir pela Ficha', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana), '100')
  await tirarLasanha(ana)
  await semClienteSo(a, pix)
  await a.irPara(CLIENTES)
  const r = await rascunhoDaAnaComItem(a, await reabrirAna(a))
  assert.ok(/cartao-link/.test(r?.meio ?? '') && !r.janela && !(r.trocoPara > 0), `voltou valor antigo: ${JSON.stringify(r)}`)
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})

await conferir('(R2) escolha da montagem desfeita na Ana não volta, pela Ficha nem pelo combo', async () => {
  for (const porCombo of [false, true]) {
    const { a, ana } = await abrirAnaPelaFicha()
    await dinheiro(await a.montar(ana), '100')
    await tirarLasanha(ana)
    const outra = await semClienteSo(a, (entrega) => entrega.getByText(/10:00 às 12:00/).first().click())
    await entregaDe(outra).getByLabel('Ver janelas do dia').fill(depoisDeAmanha)
    await a.page.waitForTimeout(300)
    await a.irPara(CLIENTES)
    let volta
    if (porCombo) {
      await a.irPara(PEDIDOS); await a.abrirSemCliente()
      await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
      volta = await aberta(a)
    } else volta = await reabrirAna(a)
    const r = await rascunhoDaAnaComItem(a, volta)
    assert.ok(r && !r.janela && !r.meio && !(r.trocoPara > 0), `porCombo=${porCombo}, voltou: ${JSON.stringify(r)}`)
    await a.contexto.close()
  }
})

await conferir('(S) escolhas antigas da cópia não completam a montagem nova com itens', async () => {
  for (const comMeio of [true, false]) {
    const { a, ana } = await abrirAnaPelaFicha()
    const entrega = await a.montar(ana)
    await dinheiro(entrega, '100')
    await tirarLasanha(ana)
    await entrega.getByLabel(/troco/i).fill('50')
    await a.page.waitForTimeout(300)
    assert.ok((await a.rascunhos())['escolhas:cli-0']?.janela, 'a cópia antiga não existe no começo')
    const outra = await semClienteSo(a, async (e, form) => { await somarLasanha(form); if (comMeio) await dinheiro(e) })
    await outra.getByText(/1 item · /).first().waitFor()
    await a.page.waitForTimeout(500)
    const r = (await a.rascunhos())['cli-0']
    assert.ok(r && !r.janela && !(r.trocoPara > 0) && (comMeio ? /dinheiro/.test(r.meio) : !r.meio), `comMeio=${comMeio}, entrou escolha antiga: ${JSON.stringify(r)}`)
    await a.contexto.close()
  }
})

await conferir('(T) cópia antiga trocada pela montagem só com escolhas não volta pela Ficha', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  await semClienteSo(a, pix)
  await a.irPara(CLIENTES)
  const r = await rascunhoDaAnaComItem(a, await reabrirAna(a))
  assert.ok(/cartao-link/.test(r?.meio ?? '') && !r.janela && !(r.trocoPara > 0), `a cópia antiga voltou: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// A cópia que sobra de uma abertura com "comanda de fora" (a restauração sai antes dela) é posta direto no navegador.
await conferir('(U) cópia que sobrou some quando a montagem tem itens e não volta depois do Descartar', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await a.montar(ana, { itens: false, janela: false })
  await guardarDe(a, 'escolhas:cli-0', { clienteId: 'cli-0', nome: 'Ana Paula', itens: [], janela: null, meio: 'pix', trocoPara: null, base: [null, null, 0] })
  await somarLasanha(ana)
  await a.page.waitForTimeout(500)
  assert.equal((await a.rascunhos())['escolhas:cli-0'], undefined, 'a cópia continua com itens na montagem')
  await ana.getByRole('button', { name: 'Descartar rascunho' }).click()
  await ana.getByRole('button', { name: 'Confirmar descarte' }).click()
  await a.page.waitForTimeout(700)
  const r = await rascunhoDaAnaComItem(a, await reabrirAna(a))
  assert.ok(r && !r.meio, `a escolha descartada voltou: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

await conferir('(V) mudança feita antes de o cardápio chegar não apaga o resto da cópia da cliente', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await dinheiro(await a.montar(a.aberto('Novo pedido'), { itens: false, janela: false }), '100')
  await a.page.waitForTimeout(300)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await entregaDe(await aberta(a)).getByText(/10:00 às 12:00/).first().click()
  await a.page.waitForTimeout(300)
  assert.ok((await a.rascunhos())['escolhas:cli-0']?.janela, 'a cópia não tem a janela no começo')
  a.mock.travas.cardapio = trava()
  await a.page.reload()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await pix(entregaDe(ana))
  await a.page.waitForTimeout(300)
  a.mock.travas.cardapio.soltar()
  const r = await rascunhoDaAnaComItem(a, ana)
  assert.ok(r?.janela && /cartao-link/.test(r.meio ?? ''), `perdeu a janela ou a mudança: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

await conferir('(W) só reabrir pela Ficha não faz a cópia antiga valer mais que a montagem mudada depois', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await pix(await a.montar(a.aberto('Novo pedido'), { itens: false, janela: false }))
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES)
  await reabrirAna(a)
  await a.page.waitForTimeout(500)
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const r = await rascunhoDaAnaComItem(a, await aberta(a))
  assert.ok(/cartao-link/.test(r?.meio ?? '') && !r.janela && !(r.trocoPara > 0), `a cópia antiga venceu: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- (6) resposta com erro ----
await conferir('(6) Ficha: sair da tela antes de uma resposta com erro não mostra erro em outra tela', async () => {
  const a = await abrir({ tela: CLIENTES, travas: { doCliente: trava() } })
  a.mock.erroDoCliente = true
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  await ate(() => a.mock.aberturas === 1, 'o POST da abertura')
  await a.irPara(PEDIDOS)
  a.mock.travas.doCliente.soltar()
  await a.page.waitForTimeout(900)
  assert.equal(await a.regiaoDoPedido.count(), 0, 'a resposta com erro abriu o formulário')
  const alertas = (await a.page.getByRole('alert').allInnerTexts()).filter((t) => /Falha desta prova|pedido deste cliente|Não consegui abrir|servidor/i.test(t))
  assert.equal(alertas.length, 0, `erro em outra tela: ${alertas.join(' | ').slice(0, 200)}`)
  await a.contexto.close()
})

await browser.close()
if (erros.length) falhas.push(`erros de página: ${erros.slice(0, 3).join(' | ').slice(0, 300)}`)
if (falhas.length) { console.error(falhas.map((f) => `FALHA ${f}`).join('\n')); process.exit(1) }
console.log('ok prova-3537-f12-navegador: recebimento, escolhas da cliente, itens fora do cardápio, aviso de soma e abertura atrasada')
