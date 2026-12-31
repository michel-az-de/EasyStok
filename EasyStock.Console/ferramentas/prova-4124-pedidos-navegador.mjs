// #4124, área Pedidos: texto claro e saída quando dá erro na lista, no detalhe e na faixa de indicadores.
// Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4124-pedidos-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4124')
mkdirSync(pasta, { recursive: true })

const agora = new Date().toISOString()
const pedido = (id, n, nome, mais) => ({ id, numeroDoDia: n, dataNumero: '2026-12-27', clienteId: 'cli-' + n, clienteNome: nome, clienteTelefone: '11999990000', status: 'aguardando', total: 40, totalPago: 0, aReceber: 40, origem: 'whatsapp', criadoEm: agora, alteradoEm: agora, situacaoDesde: agora, itensCount: 1, ...mais })
const ANA = pedido('p-ana', 8, 'Ana Paula', { totalPago: 10, aReceber: 30 })
const BRUNO = pedido('p-bruno', 9, 'Bruno Lima', { totalPago: 40, aReceber: 0, origem: 'ifood' })
const CARLA = pedido('p-carla', 10, 'Moinho de Teste', { status: 'aguardando_pagamento' })
const PEDIDOS = [ANA, BRUNO, CARLA]
const AVISO = 'Pedido cancelado, mas a conta tem R$ 10,00 recebidos. Registre a devolução.'
const RESUMO = { pedidos: 3, vendas: 2, vendido: 80, ticketMedio: 40, aReceber: { valor: 70, pedidos: 2 }, aguardandoPagamento: 1, aguardandoAprovacao: 0, emAndamento: 0, atrasados: 2, cancelados: { valor: 0, pedidos: 0 }, primeiraCompra: 0, recompra: 0, maisVendidos: [], anterior: null }
const RECUSA = 'O pedido já saiu para entrega.'
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const RECUSADO = { status: 400, json: { error: { code: 'VALIDATION_ERROR', message: RECUSA } } }
const SEM_PERMISSAO = { status: 403, json: { error: { code: 'FORBIDDEN', message: 'Acesso negado', detail: 'Seu perfil não abre pedidos.' } } }
const SUMIU = { status: 404, json: { error: { code: 'NOT_FOUND', message: 'Recurso nao encontrado', detail: 'Pedido não encontrado.' } } }
const GENERICA = /Erro interno|Não deu certo|CorrelationId/
const ACOES = Object.fromEntries(['verPedidos', 'cancelarPedido', 'cancelarPedidoPago', 'atenderConversas'].map((n) => [n, true]))

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrir(largura) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  const mock = { falha: {}, listas: [], avisos: null }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const ou = (nome, data, extra) => (mock.falha[nome] ? route.fulfill(mock.falha[nome]) : ok(data, extra))
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path.endsWith('/cancelar') && metodo === 'POST') return ou('cancelar', { status: 'cancelado', ...(mock.avisos ? { avisos: mock.avisos } : {}) })
    if (path.endsWith('/pagamentos') && metodo === 'POST') return ou('receber', {})
    if (path === '/api/pedidos/resumo') return ou('resumo', RESUMO)
    if (path === '/api/pedidos') { mock.listas.push(Object.fromEntries(url.searchParams)); return ou('lista', PEDIDOS, { meta: { totalCount: 3 } }) }
    const um = PEDIDOS.find((p) => path === `/api/pedidos/${p.id}`)
    if (um) return ou('abrir', { pedido: um, itens: [{ id: 'i1', nome: 'Coxinha', quantidade: 1, precoUnitario: 40, subtotal: 40 }], eventos: [], pagamentos: [] })
    if (path === '/api/cadastros/metodos-pagamento') return ou('formas', [{ codigo: 'pix', nome: 'Pix', ativo: true }])
    if (path === '/api/atendimento/conversas') return ok([{ id: 'conv', contatoNome: 'Moinho de Teste', contatoIdExterno: '5511999990000', clienteId: 'cli-10', canal: 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: agora, naoLidas: 0, ultimaMensagemPreview: '', precisaDeVoce: false, pedidoEmAndamentoId: CARLA.id, pedidoStatus: CARLA.status }])
    if (path.endsWith('/pedido')) return ok({ pedidoId: CARLA.id, numeroComanda: '010', status: 'aguardando_pagamento', total: 40, totalPago: 0, itens: [], observacoes: '' })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([], { meta: { total: 0, totalCount: 0 } })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(9000)
  page.on('pageerror', (e) => erros.push(e.message))
  return { contexto, page, mock, tocar: (alvo) => (toque ? alvo.tap() : alvo.click()) }
}
// Cada parte roda num processo próprio, para caber no tempo do CI.
const PARTES = { gravar: /^P0[2-5] /, lista: /^(P0[89]|P1\d|F17) / }
const PARTE = process.env.PARTE_4124 ?? 'gravar'
// `antes` liga a falha de leitura antes de a tela abrir.
const caso = async (nome, largura, fn, antes) => {
  assert.equal(Object.values(PARTES).filter((parte) => parte.test(nome)).length, 1, `${nome}: cada caso roda em uma parte, e só uma`)
  if (!PARTES[PARTE].test(nome)) return
  const cena = await abrir(largura)
  try {
    antes?.(cena.mock)
    await cena.page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 60000 })
    await cena.page.getByRole('heading', { level: 1, name: 'Pedidos' }).waitFor({ state: 'attached', timeout: 60000 })
    if (!cena.mock.falha.lista) await cena.page.locator('tbody tr').first().waitFor({ timeout: 60000 })
    await fn(cena); console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${e.message.split('\n').filter(Boolean).slice(0, 4).join(' | ').slice(0, 380)}`)
    await cena.page.screenshot({ path: `${pasta}/falha-pedidos-${PARTE}-${largura}-${falhas.length}.png` }).catch(() => {})
  } finally { await cena.contexto.close() }
}
const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
async function alerta(onde, texto) {
  const alvo = onde.getByRole('alert').filter({ hasText: texto.slice(0, 30) }).first()
  await alvo.waitFor()
  assert.equal((await alvo.evaluate((el) => (el.querySelector('p') ?? el).textContent)).trim(), texto)
  assert.doesNotMatch(await onde.locator('body, :scope').first().innerText(), GENERICA, 'sem frase genérica na tela')
  assert.ok(await alvo.evaluate((el) => { const r = el.getBoundingClientRect(); return r.left >= 0 && r.right <= innerWidth && document.documentElement.scrollWidth <= innerWidth }), 'cabe na largura')
  return alvo
}
const toast = (page, texto) => page.locator('[data-aviso="sucesso"]').filter({ hasText: texto }).waitFor()
const abrirPedido = async ({ page, tocar }, p) => {
  await tocar(page.getByRole('button', { name: new RegExp(`^Abrir Pedido Nº 0*${p.numeroDoDia} de`) }))
  const janela = page.getByRole('dialog', { name: new RegExp(`^Pedido Nº 0*${p.numeroDoDia} de`) })
  await janela.waitFor()
  return janela
}
const abrirCancelar = async ({ page, tocar }, p) => {
  await tocar(page.getByRole('button', { name: new RegExp(`^Mais opções do Pedido Nº 0*${p.numeroDoDia} de`) }))
  await tocar(page.getByRole('menuitem', { name: /Cancelar pedido/ }))
  const janela = page.getByRole('dialog', { name: /^Cancelar Pedido/ })
  await janela.waitFor()
  return janela
}
const confirmarCancelar = async (cena, janela) => {
  await janela.getByLabel('Motivo do cancelamento').fill('Cliente desistiu')
  await cena.tocar(botao(janela, 'Cancelar pedido'))
}
const BASE = 'O pedido sai da fila e o que já saiu do estoque volta. Não dá para desfazer.'

try {
  // Em 390 px roda a prova-4124-pedidos-celular-navegador.mjs, noutro processo: o teto do rodar-provas.mjs é de 180 s por arquivo.
  for (const largura of [Number(process.env.LARGURA_4124 ?? 1440)]) {
    await caso('P02 cancelar que falha diz o que houve e guarda o motivo', largura, async (cena) => {
      cena.mock.falha.cancelar = RECUSADO
      const janela = await abrirCancelar(cena, ANA)
      await confirmarCancelar(cena, janela)
      await alerta(janela, `O pedido não foi cancelado. ${RECUSA} O que você digitou continua aqui.`)
      cena.mock.falha.cancelar = INTERNO
      const lidas = cena.mock.listas.length
      await cena.tocar(botao(janela, 'Cancelar pedido'))
      await alerta(janela, 'Não deu para saber se o pedido foi cancelado. Veja a situação dele antes de tentar de novo.')
      // "Confira na lista" só vale com a lista de agora.
      for (let i = 0; i < 40 && cena.mock.listas.length === lidas; i += 1) await cena.page.waitForTimeout(50)
      assert.ok(cena.mock.listas.length > lidas, 'releu a lista')
      assert.equal(await janela.getByLabel('Motivo do cancelamento').inputValue(), 'Cliente desistiu')
    })
    await caso('P03 a janela de cancelar diz o que acontece com estoque e dinheiro', largura, async (cena) => {
      for (const [p, texto] of [[ANA, `${BASE} Já entrou R$ 10,00. O dinheiro não volta sozinho: depois de cancelar, registre a devolução.`], [BRUNO, BASE], [CARLA, BASE]]) {
        const janela = await abrirCancelar(cena, p)
        const lido = (await janela.innerText()).replace(/\u00a0/g, ' ')
        assert.ok(lido.includes(texto), `texto de ${p.clienteNome}: ${lido}`)
        if (p !== ANA) assert.doesNotMatch(lido, /Já entrou/)
        await cena.tocar(botao(janela, 'Manter pedido'))
        await janela.waitFor({ state: 'hidden' })
      }
    })
    await caso('P04 cancelar sem aviso do servidor confirma "Pedido cancelado."', largura, async (cena) => {
      await confirmarCancelar(cena, await abrirCancelar(cena, CARLA))
      await toast(cena.page, 'Pedido cancelado.')
    })
    await caso('P04 cancelar com aviso do servidor mostra só o aviso dele', largura, async (cena) => {
      cena.mock.avisos = [AVISO]
      await confirmarCancelar(cena, await abrirCancelar(cena, ANA))
      await cena.page.getByText(AVISO).waitFor()
      assert.equal(await cena.page.getByText(AVISO).count(), 1)
      assert.equal(await cena.page.getByText('Pedido cancelado.', { exact: true }).count(), 0)
    })
    await caso('P04 e P05 formas que não carregam têm Tentar de novo; receber confirma', largura, async (cena) => {
      cena.mock.falha.formas = INTERNO
      const janela = await abrirPedido(cena, ANA)
      await cena.tocar(botao(janela, 'Registrar pagamento'))
      const aviso = await alerta(janela, 'As formas de pagamento não carregaram.')
      cena.mock.falha.formas = null
      await cena.tocar(botao(aviso, 'Tentar de novo'))
      await aviso.waitFor({ state: 'hidden' })
      await janela.getByLabel('Como recebeu').selectOption('pix')
      await cena.tocar(botao(janela, 'Confirmar pagamento'))
      await toast(cena.page, 'Pagamento registrado.')
    })
    await caso('P05 a recusa do pagamento aparece inteira na tela', largura, async (cena) => {
      const MOTIVO = 'Este pedido recebeu outro pagamento enquanto a janela estava aberta. Confira os pagamentos do pedido antes de registrar de novo.'
      cena.mock.falha.receber = { status: 400, json: { error: { code: 'VALIDATION_ERROR', message: MOTIVO } } }
      const janela = await abrirPedido(cena, ANA)
      await cena.tocar(botao(janela, 'Registrar pagamento'))
      await janela.getByLabel('Como recebeu').selectOption('pix')
      // No celular a pessoa rola só até o botão aparecer: a recusa nasce no lugar dele e a última linha era cortada.
      // Toque pela posição: o do Playwright rolaria a janela de novo.
      await botao(janela, 'Confirmar pagamento').evaluate((el) => el.scrollIntoView({ block: 'end' }))
      const { x, y, width, height } = await botao(janela, 'Confirmar pagamento').boundingBox()
      await cena.page[largura < 700 ? 'touchscreen' : 'mouse'][largura < 700 ? 'tap' : 'click'](x + width / 2, y + height / 2)
      const aviso = janela.getByRole('alert').filter({ hasText: MOTIVO })
      await aviso.waitFor()
      assert.ok(await aviso.evaluate((el) => { const r = el.getBoundingClientRect(); return el.contains(document.elementFromPoint(r.left + 16, r.top + 1)) && el.contains(document.elementFromPoint(r.left + 16, r.bottom - 1)) }), 'visível de cima a baixo')
    })
    await caso('P08 lista que não carrega diz isso e tenta de novo', largura, async (cena) => {
      const aviso = await alerta(cena.page, 'Os pedidos não carregaram.')
      cena.mock.falha.lista = null
      await cena.tocar(botao(aviso, 'Tentar de novo'))
      await cena.page.locator('tbody tr').first().waitFor()
      await aviso.waitFor({ state: 'hidden' })
    }, (mock) => { mock.falha.lista = INTERNO })
    await caso('P09 pedido que não abre tenta o mesmo de novo; sumido atualiza a lista', largura, async (cena) => {
      const abrirAna = () => cena.tocar(cena.page.getByRole('button', { name: /^Abrir Pedido Nº 0*8 de/ }))
      cena.mock.falha.abrir = INTERNO
      await abrirAna()
      const aviso = await alerta(cena.page, 'O pedido não abriu.')
      cena.mock.falha.abrir = null
      await cena.tocar(botao(aviso, 'Tentar de novo'))
      const janela = cena.page.getByRole('dialog', { name: /^Pedido Nº 0*8 de/ })
      await janela.waitFor()
      await cena.tocar(botao(janela, 'Fechar').last())
      cena.mock.falha.abrir = SUMIU
      await abrirAna()
      const sumido = cena.page.getByRole('alert').filter({ hasText: 'O pedido não abriu.' })
      await sumido.waitFor()
      const antes = cena.mock.listas.length
      await cena.tocar(botao(sumido, 'Atualizar a lista'))
      await sumido.waitFor({ state: 'hidden' })
      await cena.page.waitForTimeout(400)
      assert.ok(cena.mock.listas.length > antes, 'recarregou a lista')
    })
    await caso('P09 a lista que cai depois do pedido mostra a falha dela', largura, async (cena) => {
      cena.mock.falha.abrir = INTERNO
      await cena.tocar(cena.page.getByRole('button', { name: /^Abrir Pedido Nº 0*8 de/ }))
      await alerta(cena.page, 'O pedido não abriu.')
      cena.mock.falha.lista = INTERNO
      await cena.page.getByRole('searchbox', { name: 'Buscar pedido' }).fill('zz')
      const daLista = await alerta(cena.page, 'Os pedidos não carregaram.')
      assert.equal(await cena.page.getByText('O pedido não abriu.').count(), 0, 'um aviso só: o mais novo')
      cena.mock.falha.lista = null
      await cena.tocar(botao(daLista, 'Tentar de novo'))
      await cena.page.locator('tbody tr').first().waitFor()
      assert.equal(await cena.page.getByRole('alert').filter({ hasText: 'pedido' }).count(), 0)
    })
    await caso('P09 sem permissão para abrir, o aviso diz a quem pedir e fecha', largura, async (cena) => {
      cena.mock.falha.abrir = SEM_PERMISSAO
      await cena.tocar(cena.page.getByRole('button', { name: /^Abrir Pedido Nº 0*8 de/ }))
      const aviso = await alerta(cena.page, 'O pedido não abriu. Seu perfil não abre pedidos. Peça a quem administra a loja.')
      assert.equal(await botao(aviso, 'Tentar de novo').count(), 0)
      await cena.tocar(botao(aviso, 'Entendi'))
      await aviso.waitFor({ state: 'hidden' })
    })
    await caso('P12 o título de imprimir usa o número e o dia do pedido', largura, async (cena) => {
      const janela = await abrirPedido(cena, ANA)
      await cena.tocar(botao(janela, 'Imprimir'))
      await cena.page.getByRole('dialog', { name: 'Imprimir Pedido Nº 008 de 27/12', exact: true }).waitFor()
    })
    await caso('P13 o número de atrasados filtra só os atrasados, por urgência', largura, async (cena) => {
      if (largura < 700) {
        await cena.tocar(cena.page.getByText('Ver tudo'))
        // Enquanto o quadro abre, o atalho da linha recolhida (#4133) ainda está na tela com o mesmo nome.
        await cena.page.locator('summary').getByText('Fechar').waitFor()
      }
      const atrasados = cena.page.getByRole('button', { name: '2 atrasados' })
      assert.equal(await atrasados.getAttribute('title'), 'Mostrar só os atrasados')
      await cena.tocar(atrasados)
      await cena.page.waitForTimeout(600)
      const ultima = cena.mock.listas.at(-1)
      assert.equal(ultima.sort, 'urgencia')
      assert.equal(ultima.status, 'atrasado')
      assert.equal(await atrasados.getAttribute('aria-pressed'), 'true')
      await cena.tocar(atrasados)
      await cena.page.waitForTimeout(600)
      assert.equal(await atrasados.getAttribute('aria-pressed'), 'false')
    })
    await caso('P14 pedido esperando pagamento com conversa manda usar Abrir conversa', largura, async (cena) => {
      const janela = await abrirPedido(cena, CARLA)
      await janela.getByText('Para receber de outro jeito, use Abrir conversa.').first().waitFor({ state: 'attached' })
      assert.doesNotMatch(await janela.textContent(), /Registre pela conversa/)
    })
    await caso('P17 só os indicadores fora: diz que a lista continua valendo', largura, async (cena) => {
      const aviso = await alerta(cena.page, 'Os números dos pedidos não carregaram. A lista abaixo continua valendo.')
      cena.mock.falha.resumo = null
      await cena.tocar(botao(aviso, 'Tentar de novo'))
      await aviso.waitFor({ state: 'hidden' })
    }, (mock) => { mock.falha.resumo = INTERNO })
    await caso('P17 lista e indicadores fora: um aviso e um botão que recarrega os dois', largura, async (cena) => {
      await alerta(cena.page, 'Os pedidos não carregaram.')
      await cena.page.waitForTimeout(600)
      assert.equal(await cena.page.getByRole('alert').count(), 1)
      assert.equal(await botao(cena.page, 'Tentar de novo').count(), 1)
      cena.mock.falha = {}
      await cena.tocar(botao(cena.page, 'Tentar de novo'))
      await cena.page.locator('tbody tr').first().waitFor()
      await cena.page.locator('h3', { hasText: 'Vendido' }).waitFor({ state: 'attached' })
    }, (mock) => { mock.falha.lista = INTERNO; mock.falha.resumo = INTERNO })
    await caso('F17 a faixa diz valor médio, nunca ticket', largura, async ({ page }) => {
      const faixa = page.getByRole('region', { name: 'Indicadores dos pedidos' })
      await faixa.getByText('valor médio R$').first().waitFor({ state: 'attached' })
      const texto = await faixa.textContent()
      assert.match(texto, /valor médio R\$/)
      assert.doesNotMatch(texto, /ticket/i)
    })
  }
} finally { await browser.close() }
assert.deepEqual(erros, [], 'sem erro de página')
if (falhas.length) { console.log(`\n${falhas.length} falha(s)`); process.exit(1) }
console.log('\nTudo certo')
