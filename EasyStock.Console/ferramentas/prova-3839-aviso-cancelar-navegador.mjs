// #3839: Cadastros > Pedidos no app real com HTTP controlado. Cancela o pedido A (a conta fica com valor recebido, o servidor
// devolve o aviso) e depois o pedido B (sem aviso): o aviso de A tem de aparecer depois de A e sumir ao cancelar B.
// Uso: CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-3839-aviso-cancelar-navegador.mjs
// Sem CONSOLE_URL, serve o build da pasta DIST_CONSOLE por rota do Playwright (sem subir servidor).
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { existsSync, readFileSync } from 'node:fs'
import { extname, join } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const DIST = process.env.DIST_CONSOLE
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://console.prova'
const AVISO = 'Pedido cancelado, mas a conta tem R$ 25,00 recebidos. Estorne o pagamento em Financeiro, Contas a receber, Parcelas e histórico.'
const TIPOS = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.json': 'application/json' }
const agora = new Date().toISOString()
const pedidos = [['pedido-a', 1, 'Ana Paula', 25], ['pedido-b', 2, 'Bruno Lima', 0]].map(([id, n, nome, pago]) => ({
  id, numeroDoDia: n, clienteId: 'cli-' + n, clienteNome: nome, clienteTelefone: '11999990000', status: 'aguardando', total: 40, totalPago: pago,
  aReceber: 40 - pago, origem: 'whatsapp', criadoEm: agora, alteradoEm: agora, itensCount: 1, situacaoDesde: agora,
}))
const cancelados = []

const browser = await chromium.launch({ headless: true })
try {
  const contexto = await browser.newContext({ viewport: { width: 1280, height: 900 }, locale: 'pt-BR', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Dona de teste' } })))
  await contexto.route('**/*', async (route) => {
    const url = new URL(route.request().url()), path = url.pathname
    if (!path.startsWith('/api/')) {
      if (!DIST || process.env.CONSOLE_URL) return route.continue()
      const arquivo = join(DIST, path === '/' ? 'index.html' : path)
      return existsSync(arquivo) ? route.fulfill({ body: readFileSync(arquivo), contentType: TIPOS[extname(arquivo)] ?? 'application/octet-stream' }) : route.fulfill({ status: 404, body: '' })
    }
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, cancelarPedido: true, cancelarPedidoPago: true } })
    if (path === '/api/pedidos/resumo') return ok({ pedidos: 0, vendas: 0, vendido: 0, ticketMedio: 0, aReceber: { valor: 0, pedidos: 0 }, aguardandoPagamento: 0, aguardandoAprovacao: 0, emAndamento: 0, atrasados: 0, cancelados: { valor: 0, pedidos: 0 }, primeiraCompra: 0, recompra: 0, maisVendidos: [], anterior: null })
    if (path === '/api/pedidos') return ok(pedidos.filter((p) => !cancelados.includes(p.id)), { meta: { totalCount: pedidos.length - cancelados.length } })
    const cancelar = path.match(/^\/api\/pedidos\/([^/]+)\/cancelar$/)
    if (cancelar && route.request().method() === 'POST') { cancelados.push(cancelar[1]); return ok({ status: 'cancelado', ...(cancelar[1] === 'pedido-a' ? { avisos: [AVISO] } : {}) }) }
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([], { meta: { totalCount: 0 } })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(15000)
  const erros = []
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`)
  await page.locator('tbody tr').first().waitFor()
  const painel = page.getByRole('region', { name: 'Pedidos', exact: true })
  const faixa = painel.locator('output', { hasText: AVISO })

  const cancelarPelaTela = async (nome) => {
    await painel.getByRole('button', { name: new RegExp(`^Mais opções do .*${nome}`) }).click()
    await page.getByRole('menuitem', { name: 'Cancelar pedido' }).click()
    await page.getByRole('textbox', { name: 'Motivo do cancelamento' }).fill('Cliente desistiu')
    await page.getByRole('dialog').getByRole('button', { name: 'Cancelar pedido', exact: true }).click()
    await page.getByRole('dialog').waitFor({ state: 'detached' })
  }

  await cancelarPelaTela('Ana Paula')
  await faixa.waitFor()
  console.log('ok    cancelar A (com recebido): o aviso do servidor aparece na tela')
  await cancelarPelaTela('Bruno Lima')
  await faixa.waitFor({ state: 'detached' })
  assert.deepEqual(cancelados, ['pedido-a', 'pedido-b'], 'os dois cancelamentos foram enviados')
  console.log('ok    cancelar B (sem recebido): o aviso de A sai e não aparece em B')
  assert.deepEqual(erros, [], 'sem erro de página')
} catch (e) { console.log(`FALHA ${e.message.split('\n').slice(0, 4).join(' | ')}`); process.exitCode = 1 } finally { await browser.close() }
