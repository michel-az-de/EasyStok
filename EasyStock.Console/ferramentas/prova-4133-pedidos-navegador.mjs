// #4133, área Pedidos: cancelar e receber sem resposta, atalho dos atrasados e textos.
// Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4133-pedidos-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4133')
mkdirSync(pasta, { recursive: true })

const agora = new Date().toISOString()
const pedido = (id, n, nome, mais) => ({ id, numeroDoDia: n, dataNumero: '2026-12-27', clienteId: 'cli-' + n, clienteNome: nome, clienteTelefone: '11999990000', status: 'aguardando', total: 60, totalPago: 30, aReceber: 30, origem: 'web', criadoEm: agora, alteradoEm: agora, situacaoDesde: agora, itensCount: 1, ...mais })
const ANA = pedido('p-ana', 8, 'Ana Paula', { atrasado: true })
const BRUNO = pedido('p-bruno', 9, 'Bruno Lima', { origem: 'mobile-import' })
const CARLA = pedido('p-carla', 10, 'Carla Teste', { origem: 'storefront-guest' })
const PEDIDOS = [ANA, BRUNO, CARLA]
const RESUMO = { pedidos: 13, vendas: 3, vendido: 180, ticketMedio: 60, aReceber: { valor: 90, pedidos: 3 }, aguardandoPagamento: 0, aguardandoAprovacao: 0, emAndamento: 3, atrasados: 2, cancelados: { valor: 1312, pedidos: 10 }, primeiraCompra: 0, recompra: 0, maisVendidos: [], anterior: null }
const RECUSA = 'O caixa do dia está fechado.'
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const RECUSADO = { status: 400, json: { error: { code: 'VALIDATION_ERROR', message: RECUSA } } }
const ACOES = Object.fromEntries(['verPedidos', 'cancelarPedido', 'cancelarPedidoPago', 'atenderConversas'].map((n) => [n, true]))
const CONVERSA = { id: 'conversa-ana', contatoNome: ANA.clienteNome, contatoIdExterno: '5511999990000', clienteId: ANA.clienteId, canal: 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: agora, naoLidas: 0, pedidoEmAndamentoId: ANA.id, pedidoStatus: ANA.status }
const PIX = { id: 'pg-1', valor: 30, metodo: 'pix', criadoEm: agora, pagoEm: agora }

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrirCena(largura) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  // `lido` muda o que a releitura do pedido traz; `segura*` é a promessa que prende a resposta.
  const mock = { falha: {}, listas: [], cancelamentos: 0, pagamentos: 0, envios: [], leituras: 0, lido: {}, pago: [PIX] }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const ou = (nome, data, extra) => {
      const f = mock.falha[nome]
      return f === 'rede' ? route.abort() : f ? route.fulfill(f) : ok(data, extra)
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'configuracoes'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path.endsWith('/cancelar') && metodo === 'POST') { mock.cancelamentos += 1; return ou('cancelar', { status: 'cancelado' }) }
    if (path.endsWith('/pagamentos') && metodo === 'POST') {
      mock.pagamentos += 1
      mock.envios.push({ chave: req.headers()['idempotency-key'], corpo: req.postDataJSON() })
      mock.aoPagar?.(mock)
      await mock.seguraPagamento
      return ou('receber', {})
    }
    if (path.endsWith('/impressoes/previa')) return route.fulfill({ contentType: 'text/html', body: '<h1>Pedido</h1>' })
    if (path === '/api/pedidos/resumo') return ok({ ...RESUMO, ...mock.resumo })
    if (path === '/api/pedidos') { mock.listas.push(Object.fromEntries(url.searchParams)); return ok(PEDIDOS, { meta: { totalCount: 3 } }) }
    const um = PEDIDOS.find((p) => path === `/api/pedidos/${p.id}`)
    if (um) {
      mock.leituras += 1
      mock.aoLer?.(mock)
      await mock.seguraLeitura
      return ou('abrir', { pedido: { ...um, atrasado: undefined, ...mock.lido }, itens: [{ id: 'i1', nome: 'Coxinha', quantidade: 1, precoUnitario: 60, subtotal: 60 }], eventos: [], pagamentos: mock.pago })
    }
    if (path === '/api/cadastros/metodos-pagamento') { await mock.seguraFormas; return ok([{ codigo: 'pix', nome: 'Pix', ativo: true }, { codigo: 'dinheiro', nome: 'Dinheiro', ativo: true }]) }
    if (path === '/api/atendimento/conversas') return ok(mock.conversas ?? [])
    if (path === `/api/atendimento/conversas/${CONVERSA.id}/pedido`) return ok({ pedidoId: ANA.id, numeroComanda: '008', status: ANA.status, total: 60, totalPago: 30, itens: [], observacoes: '' })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([], { meta: { total: 0, totalCount: 0 } })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  return { contexto, page, mock, tocar: (alvo) => (toque ? alvo.tap() : alvo.click()) }
}
// Cada parte roda num processo próprio; as prova-4133-pedidos-{conferencia,telas}-navegador.mjs só escolhem a sua.
const PARTES = { pagamento: /^P(2|4|8)/, conferencia: /^R\d/, telas: /^P(1|3|5|6|7|9|10) / }
const PARTE = process.env.PARTE_4133 ?? 'pagamento'
const caso = async (nome, largura, fn) => {
  assert.equal(Object.values(PARTES).filter((parte) => parte.test(nome)).length, 1, `${nome}: cada caso roda em uma parte, e só uma`)
  if (!PARTES[PARTE].test(nome)) return
  const cena = await abrirCena(largura)
  try {
    await cena.page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 45000 })
    await cena.page.locator('tbody tr').first().waitFor({ timeout: 45000 })
    await fn(cena); console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${e.message.split('\n').filter(Boolean).slice(0, 4).join(' | ').slice(0, 300)}`)
    await cena.page.screenshot({ path: `${pasta}/falha-pedidos-${PARTE}-${falhas.length}.png` }).catch(() => {})
  } finally { await cena.contexto.close() }
}
const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
const limpo = async (alvo) => (await alvo.innerText()).replace(/\u00a0/g, ' ')
const ate = async (condicao, o) => {
  for (let i = 0; i < 80; i += 1) { if (await condicao()) return; await new Promise((r) => setTimeout(r, 50)) }
  assert.fail(o)
}
const portao = () => { let soltar; const espera = new Promise((r) => { soltar = r }); return { espera, soltar } }
const janelaDo = (page, p) => page.getByRole('dialog', { name: new RegExp(`^Pedido Nº 0*${p.numeroDoDia} de`) })
const abrirPedido = async ({ page, tocar }, p) => {
  await tocar(page.getByRole('button', { name: new RegExp(`^Abrir Pedido Nº 0*${p.numeroDoDia} de`) }))
  const janela = janelaDo(page, p)
  await janela.waitFor()
  return janela
}
const cancelar = async ({ page, tocar }, p) => {
  await tocar(page.getByRole('button', { name: new RegExp(`^Mais opções do Pedido Nº 0*${p.numeroDoDia} de`) }))
  await tocar(page.getByRole('menuitem', { name: /Cancelar pedido/ }))
  const janela = page.getByRole('dialog', { name: /^Cancelar Pedido/ })
  await janela.getByLabel('Motivo do cancelamento').fill('Cliente desistiu')
  await tocar(botao(janela, 'Cancelar pedido'))
  await janela.getByRole('alert').waitFor()
  return janela
}
async function receber(cena) {
  const janela = await abrirPedido(cena, ANA)
  await cena.tocar(botao(janela, 'Registrar pagamento'))
  await janela.getByLabel('Como recebeu').selectOption('pix')
  return janela
}
const lancar = async ({ tocar }, janela) => {
  await janela.getByLabel('Valor recebido').fill('30,00')
  await tocar(botao(janela, 'Confirmar pagamento'))
}
const DUVIDA_CANCELAR = 'Não deu para saber se o pedido foi cancelado. Veja a situação dele antes de tentar de novo.'

const semRespostaAoCancelar = (nome, falha) => caso(nome, 1440, async (cena) => {
  cena.mock.falha.cancelar = falha
  const listas = cena.mock.listas.length
  const janela = await cancelar(cena, ANA)
  const lido = await limpo(janela.getByRole('alert'))
  assert.ok(lido.endsWith(DUVIDA_CANCELAR), lido)
  assert.doesNotMatch(await limpo(janela), /Erro interno|CorrelationId/)
  assert.equal(await botao(janela, 'Manter pedido').count(), 0)
  // Sem resposta, a linha por trás da janela pode estar velha: a lista é relida.
  await ate(() => cena.mock.listas.length > listas, 'a lista foi relida')
  await cena.page.waitForTimeout(600)
  assert.equal(cena.mock.cancelamentos, 1, 'um POST só')
  await cena.tocar(botao(janela, 'Ver o pedido'))
  await janelaDo(cena.page, ANA).waitFor()
  assert.equal(await janela.count(), 0, 'a janela de cancelar saiu')
  assert.equal(cena.mock.cancelamentos, 1, 'um POST só')
})

// Um final por caso; `depois` prepara o que a releitura vai trazer.
const conferencia = (nome, depois, fim, falha = 'rede') => caso(nome, 1440, async (cena) => {
  const janela = await receber(cena)
  cena.mock.falha.receber = falha
  const trava = portao()
  // Antes do POST o pedido é relido: a mudança e a trava só valem da conferência em diante.
  cena.mock.aoPagar = (m) => { m.seguraLeitura = trava.espera; depois(m) }
  await cena.tocar(botao(janela, 'Confirmar pagamento'))
  await ate(() => cena.mock.leituras === 3, 'releu antes de enviar e de novo para conferir')
  const confirmar = botao(janela, 'Confirmar pagamento')
  assert.equal(await confirmar.isDisabled(), true, 'desligado enquanto confere')
  await janela.getByLabel('Valor recebido').press('Enter')
  await cena.page.waitForTimeout(200)
  assert.equal(cena.mock.pagamentos, 1, 'Enter não repete o POST')
  trava.soltar()
  await fim(cena, janela)
  await cena.page.waitForTimeout(600)
  assert.equal(cena.mock.pagamentos, 1, 'um POST só')
})
const avisoDaFicha = async (janela, texto) => {
  const alvo = janela.getByRole('alert').filter({ hasText: texto.slice(0, 25) })
  await alvo.waitFor()
  assert.equal((await limpo(alvo)).trim(), texto)
  assert.equal(await janela.getByRole('alert').count(), 1, 'um aviso só')
  return alvo
}
const FALTA = 'O pagamento não entrou. Falta receber R$ 30,00. Pode confirmar de novo.'

const semSucesso = async (page) => assert.equal(await page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).count(), 0)
const temFoco = (alvo) => ate(() => alvo.evaluate((el) => el === document.activeElement), 'foco no quadro')
const CONFIRA = 'Confira o pedido antes de registrar outro pagamento.'
const EM_ANDAMENTO = { status: 409, json: { error: { code: 'IDEMPOTENCY_IN_FLIGHT', message: 'Requisição idêntica em andamento.' } } }
const SALDO_MUDOU = { status: 409, json: { error: { code: 'pendente_mudou', message: 'O que falta receber mudou para R$ 20,00. Nada foi registrado agora.', details: { aReceber: 20 } } } }
// Envio sem resposta e conferência que não carrega: a dúvida fica de pé, com o formulário aberto.
async function emDuvida(cena) {
  const janela = await receber(cena)
  cena.mock.falha.receber = 'rede'
  cena.mock.aoPagar = (m) => { m.falha.abrir = INTERNO }
  await cena.tocar(botao(janela, 'Confirmar pagamento'))
  const quadro = janela.getByRole('alert').filter({ hasText: 'Não deu para conferir o pedido.' })
  await quadro.waitFor()
  cena.mock.aoPagar = null
  cena.mock.falha.abrir = null
  return { janela, quadro }
}
// O pedido muda entre abrir o formulário e o toque: nada pode sair.
const semEnvio = (nome, mudar, fim) => caso(nome, 1440, async (cena) => {
  const janela = await receber(cena)
  mudar(cena.mock)
  await cena.tocar(botao(janela, 'Confirmar pagamento'))
  await fim(cena, janela)
  await cena.page.waitForTimeout(300)
  assert.equal(cena.mock.pagamentos, 0, 'nenhum POST')
  await semSucesso(cena.page)
})
// Quem sai no meio não fica sabendo se o pagamento entrou.
async function nadaFecha(cena, janela) {
  for (const nome of ['Fechar', 'Abrir conversa']) assert.equal(await botao(janela, nome).isDisabled(), true, `${nome} espera a resposta`)
  for (const sair of [() => cena.page.keyboard.press('Escape'), () => cena.page.keyboard.press('Escape'), () => cena.page.mouse.click(5, 5)]) {
    await sair()
    await cena.page.waitForTimeout(150)
    assert.equal(await janela.isVisible(), true, 'a janela fica')
  }
}
const D = [
  () => caso('R1 segundo Pix igual depois de um reconhecido na conferência sai com chave nova', 1440, async (cena) => {
    cena.mock.lido = { total: 90, totalPago: 30, aReceber: 60 }
    const janela = await receber(cena)
    const valor = janela.getByLabel('Valor recebido')
    await valor.fill('30,00')
    cena.mock.falha.receber = 'rede'
    cena.mock.aoPagar = (m) => { m.pago = [PIX, { ...PIX, id: 'pg-2', registradoPorUserId: 'dona' }]; m.lido = { total: 90, totalPago: 60, aReceber: 30 } }
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    await cena.page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).waitFor()
    cena.mock.aoPagar = null
    cena.mock.falha.receber = null
    await cena.tocar(botao(janela, 'Registrar pagamento'))
    await janela.getByLabel('Como recebeu').selectOption('pix')
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    await ate(() => cena.mock.pagamentos === 2, 'o segundo recebimento saiu')
    const [um, dois] = cena.mock.envios
    assert.deepEqual([um, dois].map(({ corpo }) => [corpo.valor, corpo.metodo, corpo.aReceberVisto]), [[30, 'pix', 60], [30, 'pix', 30]], 'mesmo valor e mesma forma, com o que faltava em cada um')
    assert.ok(um.chave && dois.chave, 'os dois levam chave')
    assert.notEqual(dois.chave, um.chave, 'chave nova')
  }),
  // A dúvida fica para trás com a janela fechada: o que diz se é outro recebimento é o pedido lido de novo.
  ...[[true, 'que entrou: outro igual sai com chave nova'], [false, 'que não entrou: repetir usa a mesma chave']].map(([entrou, fim]) =>
    () => caso(`R1 fechar a janela em dúvida sobre um Pix ${fim}`, 1440, async (cena) => {
      const { janela } = await emDuvida(cena)
      cena.mock.falha.receber = null
      if (entrou) { cena.mock.pago = [PIX, { ...PIX, id: 'pg-2' }]; cena.mock.lido = { total: 90, totalPago: 60, aReceber: 30 } }
      await cena.tocar(botao(janela, 'Fechar'))
      await janela.waitFor({ state: 'detached' })
      await cena.tocar(botao(await receber(cena), 'Confirmar pagamento'))
      await ate(() => cena.mock.pagamentos === 2, 'o segundo envio saiu')
      const [um, dois] = cena.mock.envios
      assert.deepEqual(dois.corpo, um.corpo, 'mesmo valor e mesma forma')
      assert.ok(um.chave && dois.chave, 'os dois levam chave')
      assert.equal(dois.chave !== um.chave, entrou)
    })),
  () => caso('R2 registrando o pagamento, nada fecha a janela', 1440, async (cena) => {
    cena.mock.conversas = [CONVERSA]
    await cena.page.reload()
    const janela = await receber(cena)
    await botao(janela, 'Abrir conversa').waitFor()
    const trava = portao()
    cena.mock.seguraPagamento = trava.espera
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    await botao(janela, 'Registrando…').waitFor()
    await nadaFecha(cena, janela)
    trava.soltar()
    await cena.page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).waitFor()
    assert.equal(cena.mock.pagamentos, 1, 'um POST só')
    await cena.tocar(botao(janela, 'Fechar'))
    await janela.waitFor({ state: 'detached' })
  }),
  () => caso('R2 conferindo o pagamento sem resposta, nada fecha a janela até a tela dizer se entrou', 1440, async (cena) => {
    cena.mock.conversas = [CONVERSA]
    await cena.page.reload()
    const janela = await receber(cena)
    await botao(janela, 'Abrir conversa').waitFor()
    const trava = portao()
    cena.mock.falha.receber = 'rede'
    cena.mock.aoPagar = (m) => { m.seguraLeitura = trava.espera }
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    await janela.getByRole('alert').filter({ hasText: 'Não foi possível confirmar' }).waitFor()
    await nadaFecha(cena, janela)
    trava.soltar()
    await avisoDaFicha(janela, FALTA)
    await cena.tocar(botao(janela, 'Fechar'))
    await janela.waitFor({ state: 'detached' })
  }),
  () => caso('R2 "Voltar" com dúvida mantém o quadro, desliga "Registrar pagamento" com o motivo e foca o quadro', 1440, async (cena) => {
    const { janela, quadro } = await emDuvida(cena)
    await cena.tocar(botao(janela, 'Voltar'))
    await botao(janela, 'Registrar pagamento').waitFor()
    assert.equal(await janela.getByRole('form', { name: 'Registrar pagamento' }).count(), 0)
    assert.equal(await quadro.count(), 1, 'o quadro continua')
    assert.equal(await botao(janela, 'Registrar pagamento').isDisabled(), true)
    await janela.getByText(CONFIRA, { exact: true }).waitFor()
    await temFoco(quadro)
    await cena.tocar(botao(quadro, 'Tentar de novo'))
    await avisoDaFicha(janela, FALTA)
    assert.equal(await botao(janela, 'Registrar pagamento').isDisabled(), false, 'conferido, libera')
    assert.equal(cena.mock.pagamentos, 1, 'um POST só')
  }),
  () => semEnvio('R3 o que falta mudou: nenhum POST e a frase do saldo', (m) => { m.lido = { totalPago: 40, aReceber: 20 } }, async (cena, janela) => {
    await avisoDaFicha(janela, 'Ainda falta R$ 20,00 neste pedido. Confira o valor antes de tentar de novo.')
    assert.equal(await botao(janela, 'Confirmar pagamento').isDisabled(), false, 'confirmar de novo é escolha da pessoa')
  }),
  () => semEnvio('R3 pago em outro aparelho antes do toque: nenhum POST e "já consta como pago"', (m) => { m.lido = { totalPago: 60, aReceber: 0 } }, async (cena, janela) => {
    await avisoDaFicha(janela, 'O pedido já consta como pago. Confira os pagamentos antes de registrar de novo.')
    assert.equal(await botao(janela, 'Confirmar pagamento').count(), 0)
  }),
  () => semEnvio('R3 releitura de antes falhou: nenhum POST e a frase dela', (m) => { m.falha.abrir = INTERNO }, async (cena, janela) => {
    await avisoDaFicha(janela, 'Não deu para conferir o pedido. O pagamento não foi registrado.')
    assert.equal(await botao(janela, 'Confirmar pagamento').isDisabled(), false, 'pode tentar de novo')
    assert.doesNotMatch(await limpo(janela), /Erro interno|CorrelationId/)
  }),
  () => caso('R3 pagamento igual lançado em outro aparelho antes do toque não vira "Pagamento registrado."', 1440, async (cena) => {
    const janela = await receber(cena)
    // O pedido cresceu junto com o pagamento do outro aparelho: o que falta é o mesmo.
    cena.mock.pago = [PIX, { ...PIX, id: 'pg-2' }]
    cena.mock.lido = { total: 90, totalPago: 60, aReceber: 30 }
    cena.mock.falha.receber = 'rede'
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    await avisoDaFicha(janela, FALTA)
    await semSucesso(cena.page)
    assert.equal(cena.mock.pagamentos, 1, 'um POST só')
  }),
  // #4169: o primeiro envio pode entrar depois de a tela dizer que não entrou. Quem confirma outro valor não paga duas vezes sem saber.
  () => caso('R7 o que falta mudou no caminho do envio: nada é registrado, e o próximo envio leva o novo valor', 1440, async (cena) => {
    const janela = await receber(cena)
    cena.mock.falha.receber = SALDO_MUDOU
    cena.mock.aoPagar = (m) => { m.pago = [PIX, { ...PIX, id: 'pg-2', valor: 10 }]; m.lido = { totalPago: 40, aReceber: 20 } }
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    await avisoDaFicha(janela, 'Ainda falta R$ 20,00 neste pedido. Confira o valor antes de tentar de novo.')
    cena.mock.falha.receber = cena.mock.aoPagar = null
    await janela.getByLabel('Valor recebido').fill('20,00')
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    await cena.page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).waitFor()
    const [um, dois] = cena.mock.envios
    assert.deepEqual([um, dois].map(({ corpo }) => corpo.aReceberVisto), [30, 20], 'cada envio diz o que faltava')
    assert.notEqual(dois.chave, um.chave, 'chave nova')
  }),
  () => caso('R7 o que falta mudou no caminho do envio e a releitura falha: fica a frase do EasyStok', 1440, async (cena) => {
    const janela = await receber(cena)
    cena.mock.falha.receber = SALDO_MUDOU
    cena.mock.aoPagar = (m) => { m.falha.abrir = INTERNO }
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    await avisoDaFicha(janela, 'O que falta receber mudou para R$ 20,00. Nada foi registrado agora.')
    assert.equal(await botao(janela, 'Fechar').isDisabled(), false)
  }),
  () => caso('R4 dois toques em "Tentar de novo" fazem uma leitura só', 1440, async (cena) => {
    const { janela, quadro } = await emDuvida(cena)
    const trava = portao()
    cena.mock.seguraLeitura = trava.espera
    const lidas = cena.mock.leituras
    await botao(quadro, 'Tentar de novo').evaluate((b) => { b.click(); b.click() })
    await ate(() => cena.mock.leituras > lidas, 'releu')
    await cena.page.waitForTimeout(300)
    assert.equal(cena.mock.leituras, lidas + 1, 'uma leitura')
    trava.soltar()
    await avisoDaFicha(janela, FALTA)
  }),
  () => conferencia('R5 409 de envio em andamento é conferido, e a tela não garante que não entrou', () => {}, async (cena, janela) => {
    await avisoDaFicha(janela, 'Ainda falta R$ 30,00 neste pedido. Confira o valor antes de tentar de novo.')
    assert.doesNotMatch(await limpo(janela), /Pagamento não registrado|em andamento|ainda não terminou/)
  }, EM_ANDAMENTO),
  () => caso('R6 "Confirmar pagamento" travado pela dúvida diz o motivo', 1440, async (cena) => {
    const { janela } = await emDuvida(cena)
    const confirmar = botao(janela, 'Confirmar pagamento')
    assert.equal(await confirmar.isDisabled(), true)
    await janela.getByText(CONFIRA, { exact: true }).waitFor()
    assert.ok(await confirmar.evaluate((b, frase) => document.getElementById(b.getAttribute('aria-describedby'))?.textContent === frase, CONFIRA), 'o motivo é do botão')
  }),
  () => caso('R6 conferência que falha leva o foco ao quadro com o formulário aberto', 1440, async (cena) => {
    const { janela, quadro } = await emDuvida(cena)
    assert.equal(await janela.getByRole('form', { name: 'Registrar pagamento' }).count(), 1)
    await temFoco(quadro)
  }),
  () => conferencia('R6 conferência que termina leva o foco ao quadro com o formulário aberto', () => {}, async (cena, janela) => {
    const quadro = await avisoDaFicha(janela, FALTA)
    assert.equal(await janela.getByRole('form', { name: 'Registrar pagamento' }).count(), 1)
    await temFoco(quadro)
  }),
]

const A = [
  () => semRespostaAoCancelar('P1 cancelar com a rede caída: frase, "Ver o pedido" e 1 POST', 'rede'),
  () => semRespostaAoCancelar('P1 cancelar com 500: frase, "Ver o pedido" e 1 POST', INTERNO),
  () => caso('P1 segue: recusa 400 mantém "Manter pedido"', 1440, async (cena) => {
    cena.mock.falha.cancelar = RECUSADO
    const janela = await cancelar(cena, ANA)
    await botao(janela, 'Manter pedido').waitFor()
    assert.equal(await botao(janela, 'Ver o pedido').count(), 0)
    assert.equal(cena.mock.cancelamentos, 1)
  }),
  () => conferencia('P2a lançamento novo igual: "Pagamento registrado." e 1 POST', (m) => { m.pago = [PIX, { ...PIX, id: 'pg-2', registradoPorUserId: 'dona' }]; m.lido = { totalPago: 60, aReceber: 0 } }, async (cena, janela) => {
    await cena.page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).waitFor()
    assert.equal(await janela.getByRole('form', { name: 'Registrar pagamento' }).count(), 0)
    assert.equal(await janela.getByRole('alert').count(), 0)
  }, INTERNO),
  () => conferencia('P2b não entrou (o igual de antes não conta): diz que não entrou, e 1 POST', () => {}, async (cena, janela) => {
    await avisoDaFicha(janela, FALTA)
    assert.equal(await janela.getByLabel('Como recebeu').inputValue(), 'pix', 'o digitado continua')
    assert.equal(await botao(janela, 'Confirmar pagamento').isDisabled(), false, 'repetir é escolha da pessoa')
    assert.equal(await cena.page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).count(), 0)
  }),
  () => conferencia('P2c já pago por outro: "já consta como pago" e 1 POST', (m) => { m.pago = [PIX, { ...PIX, id: 'pg-2', metodo: 'dinheiro' }]; m.lido = { totalPago: 60, aReceber: 0 } }, async (cena, janela) => {
    await avisoDaFicha(janela, 'O pedido já consta como pago. Confira os pagamentos antes de registrar de novo.')
    assert.equal(await botao(janela, 'Confirmar pagamento').count(), 0)
  }),
  // #4170: a conta de iguais fica na mesma, 1 e 1; quem diz que entrou é o lançamento que não estava lá.
  () => caso('P2e outro igual desfeito nesse meio tempo não esconde o que entrou, e o próximo sai com chave nova', 1440, async (cena) => {
    cena.mock.lido = { total: 90, totalPago: 30, aReceber: 60 }
    const janela = await receber(cena)
    cena.mock.falha.receber = 'rede'
    cena.mock.aoPagar = (m) => { m.pago = [{ ...PIX, id: 'pg-2', registradoPorUserId: 'dona' }] }
    await lancar(cena, janela)
    await cena.page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).waitFor()
    cena.mock.aoPagar = null
    cena.mock.falha.receber = null
    await cena.tocar(botao(janela, 'Registrar pagamento'))
    await janela.getByLabel('Como recebeu').selectOption('pix')
    await lancar(cena, janela)
    await ate(() => cena.mock.pagamentos === 2, 'o segundo recebimento saiu')
    const [um, dois] = cena.mock.envios
    assert.deepEqual(dois.corpo, um.corpo, 'mesmo valor e mesma forma')
    assert.ok(um.chave && dois.chave, 'os dois levam chave')
    assert.notEqual(dois.chave, um.chave, 'chave nova')
  }),
  () => caso('P2h o que entrou foi desfeito em outro aparelho: lançar o mesmo de novo sai com chave nova', 1440, async (cena) => {
    const SEM_ELE = { pago: [PIX], lido: { total: 90, totalPago: 30, aReceber: 60 } }
    Object.assign(cena.mock, SEM_ELE)
    const janela = await receber(cena)
    cena.mock.falha.receber = 'rede'
    cena.mock.aoPagar = (m) => { Object.assign(m, { pago: [PIX, { ...PIX, id: 'pg-2', registradoPorUserId: 'dona' }], lido: { total: 90, totalPago: 60, aReceber: 30 } }) }
    await lancar(cena, janela)
    await cena.page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).waitFor()
    Object.assign(cena.mock, SEM_ELE, { aoPagar: null })
    cena.mock.falha.receber = null
    await cena.tocar(botao(janela, 'Registrar pagamento'))
    await janela.getByLabel('Como recebeu').selectOption('pix')
    await lancar(cena, janela)
    await avisoDaFicha(janela, 'Ainda falta R$ 60,00 neste pedido. Confira o valor antes de tentar de novo.')
    await lancar(cena, janela)
    await ate(() => cena.mock.pagamentos === 2, 'o segundo recebimento saiu')
    const [um, dois] = cena.mock.envios
    assert.deepEqual(dois.corpo, um.corpo, 'o pedido voltou a ser o do primeiro envio')
    assert.notEqual(dois.chave, um.chave, 'chave nova')
  }),
  () => conferencia('P2f igual lançado por um colega nesse meio tempo não passa por este', (m) => { m.pago = [PIX, { ...PIX, id: 'pg-2', registradoPorUserId: 'colega' }]; m.lido = { total: 90, totalPago: 60, aReceber: 30 } }, async (cena, janela) => {
    await avisoDaFicha(janela, FALTA)
    await semSucesso(cena.page)
  }),
  () => conferencia('P2g ainda gravando na primeira leitura: a segunda acha o pagamento, e a tela diz que entrou', (m) => {
    m.aoLer = () => { if (m.leituras === 4) Object.assign(m, { pago: [PIX, { ...PIX, id: 'pg-2', registradoPorUserId: 'dona' }], lido: { totalPago: 60, aReceber: 0 } }) }
  }, async (cena, janela) => {
    await cena.page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Pagamento registrado.' }).waitFor()
    assert.equal(await janela.getByRole('alert').count(), 0, 'nenhum aviso de que não entrou')
    assert.equal(cena.mock.leituras, 4)
  }),
]
const B = [
  () => conferencia('P2d releitura falhou: "Tentar de novo" só relê, 1 POST', (m) => { m.falha.abrir = INTERNO }, async (cena, janela) => {
    const alvo = janela.getByRole('alert').filter({ hasText: 'Não deu para conferir o pedido.' })
    await alvo.waitFor()
    assert.equal(await botao(janela, 'Confirmar pagamento').isDisabled(), true)
    await janela.getByLabel('Valor recebido').press('Enter')
    cena.mock.falha.abrir = null
    const lidas = cena.mock.leituras
    await cena.tocar(botao(alvo, 'Tentar de novo'))
    await avisoDaFicha(janela, FALTA)
    assert.equal(cena.mock.leituras, lidas + 2, 'repetiu a leitura, e a confirmou antes de dizer que não entrou')
  }),
  () => conferencia('P2e cancelado por outro na conferência: "O pedido foi cancelado" e 1 POST', (m) => { m.lido = { status: 'cancelado' } }, async (cena, janela) => {
    await avisoDaFicha(janela, 'O pedido foi cancelado. Confira os pagamentos antes de registrar de novo.')
    assert.equal(await botao(janela, 'Confirmar pagamento').count(), 0)
  }),
  () => caso('P4 "Confirmar pagamento" desligado diz "Escolha como recebeu." só com as formas carregadas', 1440, async (cena) => {
    const trava = portao()
    cena.mock.seguraFormas = trava.espera
    const janela = await abrirPedido(cena, ANA)
    await cena.tocar(botao(janela, 'Registrar pagamento'))
    await janela.getByRole('option', { name: 'Carregando formas…' }).waitFor({ state: 'attached' })
    assert.equal(await janela.getByText('Escolha como recebeu.').count(), 0, 'carregando não diz nada')
    trava.soltar()
    await janela.getByText('Escolha como recebeu.').first().waitFor()
    assert.equal(await botao(janela, 'Confirmar pagamento').isDisabled(), true)
    await janela.getByLabel('Como recebeu').selectOption('pix')
    assert.equal(await janela.getByText('Escolha como recebeu.').count(), 0)
    assert.equal(cena.mock.pagamentos, 0)
  }),
  () => caso('P8 a recusa do pagamento aparece uma vez, na caixa das outras falhas', 1440, async (cena) => {
    cena.mock.falha.cancelar = RECUSADO
    const outra = await cancelar(cena, BRUNO)
    const caixa = await outra.getByRole('alert').getAttribute('class')
    await cena.tocar(botao(outra, 'Manter pedido'))
    cena.mock.falha.receber = RECUSADO
    const janela = await receber(cena)
    await cena.tocar(botao(janela, 'Confirmar pagamento'))
    const alvo = await avisoDaFicha(janela, `Pagamento não registrado: ${RECUSA}`)
    assert.equal((await limpo(janela)).split(RECUSA).length - 1, 1, 'uma vez')
    assert.equal(await alvo.getAttribute('class'), caixa, 'mesma caixa')
    assert.equal(cena.mock.pagamentos, 1)
  }),
  () => caso('P6 a ficha do pedido atrasado mostra "Atrasado"', 1440, async (cena) => {
    const janela = await abrirPedido(cena, ANA)
    await janela.locator('dl').getByText('Atrasado', { exact: true }).waitFor()
  }),
  () => caso('P7 a ajuda da tela Pedidos fala de pedidos', 1440, async (cena) => {
    await cena.tocar(botao(cena.page, 'Ajuda').first())
    const lido = await limpo(cena.page.getByRole('dialog'))
    for (const frase of ['Ache o pedido pelo número, nome ou telefone e abra para ver os itens, registrar o pagamento ou imprimir.', 'Para cancelar, toque nos três pontos da linha. Para montar um pedido, use Novo pedido.']) assert.ok(lido.includes(frase), lido.slice(0, 300))
  }),
  () => caso('P10 origem em português, sem "Painel" na linha e com ele na ficha', 1440, async (cena) => {
    const linha = async (nome) => limpo(cena.page.locator('tbody tr').filter({ hasText: nome }))
    assert.match(await linha('Bruno Lima'), /Aplicativo/)
    assert.match(await linha('Carla Teste'), /\bSite\b/)
    assert.doesNotMatch(await linha('Ana Paula'), /Painel/)
    assert.doesNotMatch(await limpo(cena.page.locator('tbody')), /mobile-import|storefront-guest/i)
    await (await abrirPedido(cena, ANA)).locator('dl').getByText('Painel', { exact: true }).waitFor()
  }),
  () => caso('P9 impressão sem jargão na janela de Pedidos e na tela Impressão', 1440, async (cena) => {
    const janela = await abrirPedido(cena, ANA)
    await cena.tocar(botao(janela, 'Imprimir'))
    const imprimir = cena.page.getByRole('dialog', { name: /^Imprimir Pedido/ })
    await imprimir.getByLabel('Tipo de impressora').waitFor()
    await imprimir.getByRole('option', { name: 'Escolher na hora de imprimir' }).first().waitFor({ state: 'attached' })
    const lido = await limpo(imprimir)
    assert.match(lido, /na janela de imprimir/i)
    assert.doesNotMatch(lido, /diálogo|Perfil de impressão/i)
    await cena.page.goto(`${URL_CONSOLE}/#/m/configuracoes/impressao`)
    await cena.page.reload()
    await cena.page.getByRole('option', { name: 'Escolher na hora de imprimir' }).first().waitFor({ state: 'attached' })
    assert.doesNotMatch(await limpo(cena.page.locator('body')), /diálogo/i)
  }),
]

// Atalho dos atrasados em 390: cada caso começa com o quadro fechado.
const atalho = (nome, acionar) => caso(nome, 390, async (cena) => {
  const quadro = cena.page.locator('details').filter({ has: cena.page.locator('summary', { hasText: 'atrasados' }) })
  const alvo = quadro.locator('summary').getByRole('button', { name: '2 atrasados' })
  await alvo.waitFor()
  assert.ok((await alvo.boundingBox()).height >= 44, 'alvo de toque')
  const antes = cena.mock.listas.length
  await acionar(cena, alvo)
  await ate(() => cena.mock.listas.length > antes && cena.mock.listas.at(-1).sort === 'urgencia', 'pediu a lista por atraso')
  assert.equal(cena.mock.listas.at(-1).status, 'atrasado', 'só os atrasados (#4175)')
  await ate(async () => (await alvo.getAttribute('aria-pressed')) === 'true', 'ligado')
  assert.equal(await quadro.evaluate((d) => d.open), false, 'quadro fechado')
  await acionar(cena, alvo)
  await ate(async () => (await alvo.getAttribute('aria-pressed')) === 'false', 'desliga no segundo acionamento')
  assert.equal(await quadro.evaluate((d) => d.open), false, 'quadro fechado')
})
const C = [
  () => atalho('P3 tocar em "2 atrasados" filtra e não abre o quadro', (cena, alvo) => alvo.tap()),
  () => atalho('P3 Enter em "2 atrasados" filtra e não abre o quadro', async (cena, alvo) => { await alvo.focus(); await cena.page.keyboard.press('Enter') }),
  () => atalho('P3 espaço em "2 atrasados" filtra e não abre o quadro', async (cena, alvo) => { await alvo.focus(); await cena.page.keyboard.press('Space') }),
  () => caso('P3 ligado, o atalho fica para desligar quando a releitura zera os atrasados', 390, async (cena) => {
    const alvo = cena.page.locator('summary').getByRole('button', { name: /^\d+ atrasados?$/ })
    await alvo.tap()
    await ate(async () => (await alvo.getAttribute('aria-pressed')) === 'true', 'ligado')
    cena.mock.resumo = { atrasados: 0 }
    await cena.page.getByRole('button', { name: 'Mais opções da tela', exact: true }).tap()
    await cena.page.getByRole('dialog', { name: 'Mais opções da tela' }).getByRole('button', { name: 'Atualizar', exact: true }).tap()
    await cena.page.locator('summary').getByRole('button', { name: '0 atrasados', exact: true }).tap()
    await ate(() => cena.mock.listas.at(-1).sort !== 'urgencia', 'desligou')
    await alvo.waitFor({ state: 'detached' })
  }),
  () => caso('P3 segue: tocar no resto da linha abre o quadro', 390, async (cena) => {
    await cena.page.locator('summary', { hasText: 'vendido' }).getByText('Ver tudo').tap()
    await ate(() => cena.page.locator('summary', { hasText: 'Fechar' }).evaluate((s) => s.parentElement.open), 'abriu')
  }),
  () => caso('P5 quadro aberto: só "Indicadores" e "Fechar"; cancelados sem reais e filtrando', 390, async (cena) => {
    await cena.page.locator('summary', { hasText: 'vendido' }).getByText('Ver tudo').tap()
    const linha = cena.page.locator('summary', { hasText: 'Fechar' })
    await linha.waitFor()
    assert.equal((await limpo(linha)).replace(/\s+/g, ' ').trim(), 'Indicadores Fechar')
    const cancelados = cena.page.getByRole('button', { name: /10 cancelados/ })
    assert.doesNotMatch(await limpo(cancelados), /R\$|1\.312/)
    await cancelados.tap()
    await ate(() => cena.mock.listas.at(-1).status === 'cancelado', 'filtrou cancelados')
  }),
]

try {
  const fila = [...D, ...A, ...B, ...C]
  await Promise.all([1, 2, 3, 4].map(async () => { while (fila.length) await fila.shift()() }))
} finally { await browser.close() }
if (erros.length) console.log(`ERROS DE PÁGINA: ${[...new Set(erros)].join(' | ').slice(0, 400)}`)
console.log(falhas.length ? `${falhas.length} falha(s)` : 'ok    4133 pedidos: navegador')
process.exit(falhas.length || erros.length ? 1 : 0)
