/* eslint-disable no-console */
// Prova da #3473: imprimir pela gaveta de canhotos do Balcão só tira o pedido da fila depois do "Sim, saiu",
// e aí dá baixa no canhoto da fila da API. Console real no navegador; HTTP controlado, sem chamada à loja.
//
//   node ferramentas/rodar-provas.mjs 3473
import { createRequire } from 'node:module'
import assert from 'node:assert/strict'
import { abrirFilaInteira } from './apoio-fila.mjs'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5760'

const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const pedidos = {
  'conversa-0': { id: 'aaaaaaaa-0000-4000-8000-000000000001', status: 'aguardando_pagamento', numero: 71 },
  'conversa-1': { id: 'bbbbbbbb-0000-4000-8000-000000000002', status: 'aguardando_pagamento', numero: 72 },
}
const maria = pedidos['conversa-0'], joana = pedidos['conversa-1']
const criada = (minutos) => new Date(Date.now() - minutos * 60000).toISOString()
// A lista vem misturada de propósito: API sem o filtro devolve canhoto de outro pedido junto.
const pendentes = [
  { id: 'canhoto-alheio', pedidoId: 'cccccccc-0000-4000-8000-000000000003', status: 'pendente', criadaEm: criada(30) },
  { id: 'canhoto-antigo', pedidoId: maria.id, status: 'pendente', criadaEm: criada(20) },
  { id: 'canhoto-novo', pedidoId: maria.id, status: 'pendente', criadaEm: criada(10) },
  { id: 'canhoto-joana', pedidoId: joana.id, status: 'pendente', criadaEm: criada(5) },
]
const baixas = [], consultas = [], erros = []
let filaForaDoAr = false, repetidoFalha = false, sequencia = 0
const preparados = new Map()

const browser = await chromium.launch({ headless: true })
const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, reducedMotion: 'reduce' })
await context.addInitScript(({ empresa, usuario }) => {
  sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Empresa de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } }))
}, { empresa, usuario })
await context.route('**/api/**', async (route) => {
  const url = new URL(route.request().url()), path = url.pathname, metodo = route.request().method()
  if (!path.startsWith('/api/')) return route.continue()
  const ok = (data) => route.fulfill({ json: { data } })
  const papel = () => route.fulfill({ contentType: 'text/html; charset=utf-8', body: '<!DOCTYPE html><html><body>Papel de prova</body></html>' })
  if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true } })
  if (path === '/api/atendimento/conversas') {
    return ok(['Maria', 'Joana'].map((nome, i) => ({ id: 'conversa-' + i, contatoNome: nome, contatoIdExterno: '551198765000' + i,
      clienteId: 'cliente-' + i, canal: 'WhatsApp', situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste',
      ultimaMensagemEm: criada(i + 1), naoLidas: 0, pedidoEmAndamentoId: pedidos['conversa-' + i].id, pedidoStatus: pedidos['conversa-' + i].status })))
  }
  const daConversa = path.match(/^\/api\/atendimento\/conversas\/(conversa-\d)\/pedido$/)
  if (daConversa) {
    const p = pedidos[daConversa[1]]
    return ok({ pedidoId: p.id, numeroComanda: p.numero, status: p.status, total: 38, totalPago: 0, frete: 0, cobranca: null,
      itens: [{ cardapioItemId: 'item-1', quantidade: 1, nome: 'Lasanha', precoUnitario: 38 }] })
  }
  if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
  if (path === '/api/atendimento/comanda/cardapio') return ok({ itens: [], porcoes: {} })
  if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [] })
  if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
  if (path === '/api/impressao/pendentes') {
    consultas.push(url.searchParams.get('pedidoId'))
    if (filaForaDoAr) return route.fulfill({ status: 503, json: { error: { message: 'Fila fora do ar.' } } })
    return ok(pendentes)
  }
  if (/\/impressoes\/previa$/.test(path)) return papel()
  if (/\/impressoes\/[^/]+\/html$/.test(path)) return papel()
  if (/\/impressoes$/.test(path) && metodo === 'POST') {
    const corpo = route.request().postDataJSON()
    const registro = { id: 'doc-' + (sequencia += 1), pedidoId: path.split('/')[3], originalId: null, documento: corpo.documento, modelo: corpo.modelo, status: 'preparada', criadaEm: criada(0) }
    preparados.set(registro.id, registro)
    return ok(registro)
  }
  const confirmar = path.match(/^\/api\/impressao\/([^/]+)\/(confirmar-documento|impressa)$/)
  if (confirmar && metodo === 'POST') {
    if (repetidoFalha && confirmar[2] === 'impressa') {
      repetidoFalha = false
      return route.fulfill({ status: 503, json: { error: { message: 'Baixa fora do ar.' } } })
    }
    const canhotoId = confirmar[2] === 'impressa' ? undefined : route.request().postDataJSON().canhotoId
    baixas.push({ rota: confirmar[2], id: confirmar[1], canhotoId })
    // Como o servidor: o que foi baixado sai da lista de pendentes.
    const saiu = pendentes.findIndex((canhoto) => canhoto.id === (canhotoId ?? confirmar[1]))
    if (saiu >= 0) pendentes.splice(saiu, 1)
    return ok(preparados.get(confirmar[1]) ?? { id: confirmar[1], status: 'impressa' })
  }
  if (path.endsWith('/mensagens')) return ok([])
  if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
  return ok([])
})

const page = await context.newPage()
page.setDefaultTimeout(15000)
page.on('pageerror', (erro) => erros.push(erro.message))
const naFila = (n) => page.getByText(n === 1 ? '1 canhoto na fila' : `${n} canhotos na fila`, { exact: true })
const gaveta = page.locator('output').filter({ hasText: 'na fila' })
const janela = page.getByRole('dialog').filter({ hasText: 'Imprimir pedido' })
const pergunta = janela.getByText('Saiu certo?')
const abrirEImprimir = async (documento) => {
  await gaveta.getByRole('button', { name: 'Imprimir', exact: true }).click()
  await janela.waitFor()
  if (documento) await janela.getByLabel('Documento', { exact: true }).selectOption(documento)
  await janela.getByRole('button', { name: 'Imprimir', exact: true }).click()
  await pergunta.waitFor({ timeout: 8000 })
}

try {
  await page.goto(origem + '/#/m/atendimento/balcao')
  await abrirFilaInteira(page)
  await page.getByText('Maria', { exact: true }).first().waitFor()
  await page.waitForTimeout(1500) // a primeira leitura não enfileira: só quem muda para pago depois dela
  maria.status = 'aguardando'
  await naFila(1).waitFor()

  // 1. A pergunta fica na tela e a fila espera a resposta, mesmo trocando o arranjo da tela.
  await abrirEImprimir()
  assert.equal(await naFila(1).count(), 1, 'a fila não anda antes da resposta')
  assert.deepEqual(baixas, [], 'nada confirmado antes do "Sim, saiu"')
  await page.evaluate(() => { window.__peAnterior = document.querySelector('[data-fila-canhotos]') })
  await page.setViewportSize({ width: 390, height: 844 })
  await page.waitForTimeout(800)
  assert.equal(await page.evaluate(() => document.querySelector('[data-fila-canhotos]') !== window.__peAnterior), true, 'o lugar da gaveta mudou de fato')
  assert.equal(await pergunta.isVisible(), true, '"Saiu certo?" sobrevive à troca de arranjo')
  await page.setViewportSize({ width: 1280, height: 720 })
  await page.waitForTimeout(500)

  // 2. Fila da API fora do ar: nada é confirmado pela metade e dá para tentar de novo.
  filaForaDoAr = true
  await janela.getByRole('button', { name: 'Sim, saiu' }).click()
  await janela.getByRole('button', { name: 'Registrar novamente' }).waitFor()
  assert.deepEqual(baixas, [])
  assert.equal(await naFila(1).count(), 1)
  filaForaDoAr = false

  // 3. "Sim, saiu": o mais antigo do pedido vai junto do documento. A baixa do repetido falha no meio.
  repetidoFalha = true
  await janela.getByRole('button', { name: 'Registrar novamente' }).click()
  await janela.getByText('Baixa fora do ar.').waitFor()
  assert.deepEqual(baixas, [{ rota: 'confirmar-documento', id: 'doc-1', canhotoId: 'canhoto-antigo' }])
  assert.equal(await naFila(1).count(), 1, 'com baixa pela metade o pedido continua na gaveta')

  // 4. Repetir leva o que sobrou do pedido, sem tocar no alheio.
  await janela.getByRole('button', { name: 'Registrar novamente' }).click()
  await janela.getByText(/Saída registrada no histórico/).waitFor()
  assert.deepEqual(baixas.slice(1), [{ rota: 'confirmar-documento', id: 'doc-1', canhotoId: 'canhoto-novo' }])
  assert.deepEqual(pendentes.map((canhoto) => canhoto.id), ['canhoto-alheio', 'canhoto-joana'])
  assert.equal(consultas.at(-1), maria.id, 'a consulta pede só o pedido')
  await naFila(1).waitFor({ state: 'detached' })
  await janela.getByRole('button', { name: 'Fechar', exact: true }).last().click()
  await janela.waitFor({ state: 'detached' })

  // 5. "Não saiu" e "Fechar" mantêm o pedido na fila.
  baixas.length = 0
  joana.status = 'aguardando'
  await naFila(1).waitFor()
  await abrirEImprimir()
  await janela.getByRole('button', { name: 'Não saiu' }).click()
  await janela.getByRole('button', { name: 'Fechar', exact: true }).last().click()
  await janela.waitFor({ state: 'detached' })
  assert.equal(await naFila(1).count(), 1)
  assert.deepEqual(baixas, [])

  // 6. Imprimir o documento "Pedido" não é o canhoto: confirma sem baixar a fila.
  await abrirEImprimir('pedido')
  await janela.getByRole('button', { name: 'Sim, saiu' }).click()
  await janela.getByText(/Saída registrada no histórico/).waitFor()
  assert.deepEqual(baixas.map(({ rota, canhotoId }) => ({ rota, canhotoId })), [{ rota: 'confirmar-documento', canhotoId: null }])
  assert.equal(await naFila(1).count(), 1, 'o canhoto continua na fila')

  assert.deepEqual(erros, [])
  console.log('ok    gaveta do Balcão: fila espera o "Sim, saiu", baixa o canhoto do pedido e sobrevive à troca de arranjo')
} catch (erro) {
  console.log('FALHA gaveta do Balcão (#3473)\n      ' + String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' '))
  process.exitCode = 1
} finally {
  await browser.close()
}
