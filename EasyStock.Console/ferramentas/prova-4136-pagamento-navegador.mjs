// #4136: a pessoa vê o aviso de pagamento repetido, no Console real (modo API, HTTP controlado).
//
// O dinheiro é provado em `prova-4136-pagamento-repetido.mjs`; aqui a pergunta é onde o aviso aparece. A janela Pagamento é
// modal: a faixa da página fica atrás dela, desfocada, e um aviso só ali some para quem está registrando. A cena: a primeira
// metade entra e a resposta se perde; a pessoa fecha o formulário e, meia hora depois, registra a segunda metade, igual.
//
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner (rodar-provas.mjs). FOTOS=<pasta> guarda as telas.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222', cliente = '33333333-3333-4333-8333-333333333301'
const AVISO = 'O pagamento de R$ 50,00 (Pix) enviado antes já tinha sido registrado. Se este é outro, registre de novo.'
const DUAS_DA_TARDE = Date.parse('2026-12-30T14:00:00-03:00'), MEIA_HORA = 30 * 60000
const erros = [], falhas = []
const browser = await chromium.launch({ headless: true })

async function abrir(largura, altura) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.clock.setFixedTime(DUAS_DA_TARDE)
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 36000000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const loja = { semRede: false, pagamentos: [], chaves: [] }
  const guardadas = new Set()
  const pago = () => loja.pagamentos.reduce((soma, p) => soma + p.valor, 0)
  await contexto.route('**/api/**', async (route) => {
    const pedido = route.request(), path = new URL(pedido.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, headers = {}) => route.fulfill({ json: { data }, headers })
    if (path === '/api/pedidos/p1/pagamentos' && pedido.method() === 'POST') {
      const chave = pedido.headers()['idempotency-key'], repetida = guardadas.has(chave)
      loja.chaves.push(chave)
      if (!repetida) {
        const { valor, metodo } = pedido.postDataJSON()
        guardadas.add(chave)
        loja.pagamentos.push({ id: `pg-${loja.pagamentos.length + 1}`, valor, metodo, pagoEm: new Date(DUAS_DA_TARDE).toISOString() })
      }
      return loja.semRede ? route.abort() : ok({}, repetida ? { 'X-Idempotent-Replay': 'true' } : {})
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true } })
    if (path === '/api/atendimento/conversas') {
      return ok([{ id: 'c1', contatoNome: 'Cliente Um', contatoIdExterno: '5511990000001', clienteId: cliente, canal: 'WhatsApp', situacao: 'Assumida', assumidaPorUsuarioId: usuario,
        assumidaPorNome: 'Dona de teste', iniciadaEm: '2026-12-30T16:00:00Z', ultimaMensagemEm: '2026-12-30T16:50:00Z', naoLidas: 0, dentroDaJanela: true, temPedido: true, pedidoEmAndamentoId: 'p1', pedidoStatus: 'entregue' }])
    }
    if (path.endsWith('/mensagens')) {
      return ok([{ id: 'm1', direcao: 'Saida', texto: 'Pedido entregue.', enviadaEm: '2026-12-30T16:50:00Z', tipoConteudo: 'Texto', autor: 'Humano', status: 'Entregue', enviadaPorUsuarioId: usuario }])
    }
    if (path.endsWith('/pedido')) {
      if (loja.semRede) return route.abort()
      return ok({ pedidoId: 'p1', numeroComanda: 72, status: 'entregue', total: 100, totalPago: pago(), aReceber: 100 - pago(), frete: 0, requerAprovacao: false,
        itens: [{ cardapioItemId: 'i1', quantidade: 1, nome: 'Prato 1', precoUnitario: 100 }], pagamentos: loja.pagamentos,
        cobranca: { cobrancaId: 'cob', provedor: 'na_entrega', status: 'Pendente', valor: 100, valorPago: 0, linkPagamento: null } })
    }
    if (path === '/api/cadastros/metodos-pagamento') return ok([{ codigo: 'pix', nome: 'Pix', ativo: true }, { codigo: 'dinheiro', nome: 'Dinheiro', ativo: true }])
    if (path.endsWith('/dossie')) return ok({ cliente: { id: cliente, nome: 'Cliente Um', telefone: '+5511990000001' }, enderecos: [], totalPedidos: 1, notas: [], tags: [] })
    if (path.endsWith('/estornos-manuais')) return ok({ pagamentos: [], estornos: [] })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(15000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`)
  await page.locator('button[data-conversa-id]').first().click()
  return { page, loja }
}

const abrirFicha = async (page, largura) => {
  if (largura < 760) await page.getByRole('tab', { name: 'Cliente', exact: true }).click()
  else if (largura < 1180) await page.getByRole('button', { name: 'Ficha de Cliente Um', exact: true }).click()
}
const lugares = {
  janela: { abrir: async (page) => {
    await page.getByRole('button', { name: /^Pagamento\b/ }).click()
    return page.getByRole('dialog', { name: 'Pagamento · Cliente Um' })
  } },
  barra: { abrir: async (page) => page.locator('body') },
}
async function registrar(lugar) {
  await lugar.getByRole('button', { name: /^Marcar pago/ }).first().click()
  const formulario = lugar.locator('form', { has: lugar.page().getByLabel('Como recebeu', { exact: true }) })
  await formulario.getByRole('textbox').first().fill('50')
  await formulario.getByLabel('Como recebeu', { exact: true }).selectOption('pix')
  await formulario.getByRole('button', { name: 'Marcar pago', exact: true }).click()
  return formulario
}
// À vista: dentro da tela e por cima. O que está atrás da janela modal devolve a janela, e não o aviso.
const aVista = (alvo) => alvo.evaluateAll((els) => els.some((el) => {
  const r = el.getBoundingClientRect(), x = r.x + r.width / 2, y = r.y + r.height / 2
  return r.width > 1 && r.top >= 0 && r.bottom <= innerHeight && el.contains(document.elementFromPoint(x, y))
}))

async function caso(onde, largura, altura) {
  const nome = `${onde} a ${largura} px`
  try {
    const { page, loja } = await abrir(largura, altura)
    const foto = async (qual) => { if (process.env.FOTOS) await page.screenshot({ path: `${process.env.FOTOS}/${onde}-${largura}-${qual}.png` }) }
    await abrirFicha(page, largura)
    const lugar = await lugares[onde].abrir(page)
    const aviso = page.getByText(AVISO)

    loja.semRede = true
    const formulario = await registrar(lugar)
    await formulario.getByText(/^Não foi possível confirmar o registro do pagamento/).waitFor()
    assert.equal(loja.chaves.length, 2, 'o envio e um reenvio')
    await formulario.getByRole('button', { name: 'Cancelar', exact: true }).click()

    loja.semRede = false
    await page.context().clock.setFixedTime(DUAS_DA_TARDE + MEIA_HORA)
    await registrar(lugar)
    await formulario.waitFor({ state: 'detached' })
    await aviso.first().waitFor()
    await foto('aviso')
    assert.deepEqual([new Set(loja.chaves).size, loja.pagamentos.length], [1, 1], 'a repetição leva a mesma chave e nada novo entra')
    assert.ok(await aVista(aviso), 'o aviso está coberto ou fora da tela')

    await registrar(lugar)
    await formulario.waitFor({ state: 'detached' })
    await aviso.first().waitFor({ state: 'detached' })
    await foto('depois')
    assert.equal(loja.pagamentos.length, 2, 'registrado de novo, o segundo pagamento entra')
    console.log(`ok    ${nome}: o aviso está à vista, e o segundo pagamento entra`)
  } catch (erro) { falhas.push(nome); console.log(`FALHA ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

try {
  await Promise.all([caso('janela', 1280, 800), caso('janela', 390, 844), caso('barra', 1280, 800), caso('barra', 1024, 768), caso('barra', 390, 844)])
} finally { await browser.close() }
if (erros.length) console.log(`FALHA erro na página: ${[...new Set(erros)].join(' | ')}`)
console.log(`\nprova-4136-pagamento-navegador: ${5 - falhas.length} ok, ${falhas.length + (erros.length ? 1 : 0)} falha(s)`)
process.exit(falhas.length || erros.length ? 1 : 0)
