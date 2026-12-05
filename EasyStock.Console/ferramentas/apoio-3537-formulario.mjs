// #3537: API controlada e passos do Novo pedido no navegador, usados pelas provas f12 e f16 (nada sai para API ou WhatsApp reais).
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
import { createRequire } from 'node:module'
import { escolherJanela } from './apoio-3537-janela.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
export const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
export const CLIENTES = '#/m/cadastros/clientes'
export const PEDIDOS = '#/m/cadastros/pedidos'
export const CLIENTE = { 'cli-0': { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0, ehCliente: false },
  'cli-1': { id: 'cli-1', revisao: 1, nome: 'Bruno Lima', telefone: '+5511988880000', email: '', ativo: true, orderCount: 0, ehCliente: false } }
export const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
export const cardapio = {
  itens: [{ id: 'lasanha', nome: 'Lasanha Bolonhesa', categoria: 'Lasanhas', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' },
    { id: 'coxinha', nome: 'Coxinha', categoria: 'Salgados', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' }],
  porcoes: { lasanha: [{ id: 'p600', rotulo: '600 g', preco: 48, disponivel: true, padrao: true }] },
}
export const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
export const janelaDeEntrega = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
export const FORMAS = [{ id: 'm1', codigo: 'debito', nome: 'Cartão de débito', ativo: true }]
export const PEDIDO = '11111111-2222-3333-4444-555555555555'
export const ITENS_DO_PEDIDO = [{ produtoId: 'lasanha', cardapioItemId: 'lasanha', nome: 'Lasanha Bolonhesa', quantidade: 1, precoUnitario: 48, subtotal: 48 }]
export const CHAVE = 'easystok.rascunhos.pedido:empresa:tatiana'

export const PRINTS = process.env.PRINTS_DIR ?? resolve(import.meta.dirname, '../.build/3537')
mkdirSync(PRINTS, { recursive: true })
export const falhas = []
export const erros = []
export const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 4).join(' ').slice(0, 420)}`) } }
const doDia = (req) => new URL(req.url()).searchParams.get('dataInicio')
export const trava = () => { let soltar; const espera = new Promise((r) => { soltar = r }); return { espera, soltar } }
export const ate = async (condicao, nome) => {
  const fim = Date.now() + 8000
  while (!(await condicao())) {
    if (Date.now() > fim) throw new Error(`não chegou: ${nome}`)
    await new Promise((r) => setTimeout(r, 50))
  }
}
export const browser = await chromium.launch({ headless: true })

export async function abrir({ tela = PEDIDOS, travas = {}, janelas, viewport = { width: 1440, height: 900 }, lista = [] } = {}) {
  const contexto = await browser.newContext({ viewport, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => { if (!sessionStorage.getItem('easystok.sessao')) sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja da revisão' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })) })
  const abertas = new Set()
  const conversa = (cid) => ({ id: mock.mesmaConversa ? 'conv-cli-0' : `conv-${cid}`, contatoNome: CLIENTE[cid].nome, contatoIdExterno: CLIENTE[cid].telefone.slice(1), clienteId: cid, vinculoRevisao: mock.vinculo, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null, ...(mock.emAndamento ? { pedidoEmAndamentoId: PEDIDO, pedidoStatus: mock.status } : {}) })
  const mock = { cardapio, janelas, baixas: [], respostas: [], travas: { ...travas }, aberturas: 0, gerado: false, itensDoPedido: [], escritas: [], emAndamento: false, status: 'aguardando_pagamento', vinculo: 1 }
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
      if (mock.mesmaConversa) abertas.clear()
      abertas.add(cid)
      return ok(conversa(cid))
    }
    if (metodo === 'POST' && /\/api\/atendimento\/conversas\/conv-cli-\d\/pedido$/.test(path)) { if (mock.jaTemPedido) return route.fulfill({ status: 409, json: { error: { code: 'PEDIDO_EM_ANDAMENTO', message: 'Esta conversa já tem um pedido em andamento.' } } }); if (mock.falharGerar) return recusa(422, 'Pedido recusado nesta prova'); await mock.travas.gerar?.espera; mock.gerado = true; if (mock.respostaPerdida) return recusa(500, 'Resposta perdida nesta prova'); return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null }) }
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
    if (path === '/api/pedidos') return ok(lista, { meta: { total: lista.length, totalCount: lista.length } })
    const doCliente = path.match(/^\/api\/clientes\/(cli-\d)$/)
    if (doCliente) return ok({ cliente: CLIENTE[doCliente[1]], enderecos: [endereco], alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok([...abertas].map((cid) => conversa(mock.dono ?? cid)))
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) await mock.travas.lerPedido?.espera
    if (path.endsWith('/pedido') && mock.falharLerPedido) return recusa(500, 'Leitura recusada nesta prova')
    if (path.endsWith('/pedido')) return ok(mock.gerado ? { pedidoId: PEDIDO, numeroComanda: '42', status: mock.status, itens: mock.itensDoPedido, total: 56, totalPago: 0, frete: 8 } : null)
    if (path.endsWith('/dossie')) return ok({ cliente: CLIENTE[mock.mesmaConversa ? 'cli-1' : 'cli-0'], enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/cadastros/metodos-pagamento') return ok(FORMAS)
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') await mock.travas.cardapio?.espera
    if (path === '/api/atendimento/comanda/cardapio') return ok(mock.cardapio)
    if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: (mock.janelas ?? [janelaDeEntrega]).filter((j) => !mock.janelas || !doDia(req) || j.data === doDia(req)) })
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

export const guardarDe = (a, id, r) => a.page.evaluate(([k, i, v]) => { const t = JSON.parse(sessionStorage.getItem(k) ?? '{}'); t[i] = v; sessionStorage.setItem(k, JSON.stringify(t)) }, [CHAVE, id, r])
export const escolherSemItens = async (a) => {
  await a.abrirSemCliente()
  const entrega = await a.montar(a.aberto('Novo pedido'), { itens: false })
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  await entrega.getByLabel(/troco/i).fill('100')
  await a.page.waitForTimeout(300)
}
export const somarLasanha = async (regiao) => { await regiao.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().click(); await regiao.getByText(/1 item · /).first().waitFor() }
export const ANA_COXINHA = { clienteId: 'cli-0', nome: 'Ana Paula', passo: 'revisar', itens: [{ sku: 'coxinha', qtd: 2, obs: '', nome: 'Coxinha' }], janela: null, meio: null, entrega: 'entrega', endereco: null, enderecoCadastrado: null }
export const aberta = async (a) => { const f = a.aberto('Novo pedido de Ana Paula'); await f.waitFor(); return f }
export const pagoAgoraDebito = async (form, a) => {
  const entrega = await a.montar(form)
  await entrega.getByRole('checkbox', { name: /Pago agora/ }).check()
  await entrega.getByLabel('Como recebeu').selectOption('debito')
  const receber = form.getByRole('button', { name: 'Registrar e receber' })
  await receber.and(a.page.locator(':not([aria-disabled="true"])')).waitFor()
  return receber
}

export const abrirAnaPelaFicha = async (opcoes = {}) => {
  const a = await abrir({ tela: CLIENTES, ...opcoes })
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  return { a, ana: await aberta(a) }
}
export const dinheiro = async (entrega, troco) => {
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  if (troco) await entrega.getByLabel(/troco/i).fill(troco)
}
export const tirarLasanha = async (ana) => { await ana.getByRole('button', { name: /^Tirar um Lasanha Bolonhesa/ }).first().click(); await ana.getByText(/1 item · /).first().waitFor({ state: 'hidden' }) }
// Voltar a Clientes pode trazer a Ficha que já estava aberta; aí não há linha livre para clicar.
export const reabrirAna = async (a) => {
  const ficha = a.page.getByRole('dialog', { name: 'Ficha do cliente', exact: true })
  await ficha.waitFor({ timeout: 1500 }).catch(() => a.abrirFicha('Ana Paula'))
  await ficha.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).click()
  return aberta(a)
}
export const depoisDeAmanha = new Date(Date.now() + 2 * 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
// O primeiro meio que cita Pix grava `cartao-link`.
export const pix = (entrega) => entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Pix/i }).first().click()
export const entregaDe = (regiao) => regiao.getByRole('region', { name: 'Entrega e pagamento', exact: true })
export const rascunhoDaAnaComItem = async (a, regiao) => { await somarLasanha(regiao); await a.page.waitForTimeout(500); return (await a.rascunhos())['cli-0'] }
export const semClienteSo = async (a, escolher) => {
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

export async function encerrar(mensagem) {
  await browser.close()
  if (erros.length) falhas.push(`erros de página: ${erros.slice(0, 3).join(' | ').slice(0, 300)}`)
  if (falhas.length) { console.error(falhas.map((f) => `FALHA ${f}`).join('\n')); process.exit(1) }
  console.log(mensagem)
}
