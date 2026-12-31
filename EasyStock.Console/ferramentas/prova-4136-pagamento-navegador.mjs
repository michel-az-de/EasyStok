// #4136: a pessoa vê o que houve com o pagamento, no Console real (modo API, HTTP controlado).
//
// O dinheiro é provado em `prova-4136-pagamento-repetido.mjs`; aqui a pergunta é onde o aviso aparece. A janela Pagamento é
// modal: a faixa da página fica atrás dela, desfocada, e um aviso só ali some para quem está registrando. A barra da Ficha
// só tem a faixa, que divide o lugar com a falha de atualização. As cenas são as que a pessoa faz com a rede ruim: registrar de
// novo, fechar e reabrir a janela, ir ao Início e voltar.
//
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner (rodar-provas.mjs). FOTOS=<pasta> guarda as telas.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222', cliente = '33333333-3333-4333-8333-333333333301'
const JA_ESTAVA = 'Cliente Um: o pagamento de R$ 50,00 (Pix) enviado antes já tinha sido registrado. Se este é outro, registre de novo.'
const ENTROU = 'Cliente Um: o pagamento de R$ 50,00 (Pix) foi registrado. Se o saldo não mudou na tela, espere atualizar antes de registrar outro.'
const NAO_CONFIRMOU = /^Não foi possível confirmar o registro do pagamento/, AGUARDE = /^Aguarde a ação anterior terminar/
const DUAS_DA_TARDE = Date.parse('2026-12-30T14:00:00-03:00'), MEIA_HORA = 30 * 60000
const erros = [], falhas = []
const browser = await chromium.launch({ headless: true })

async function abrir(largura, altura) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.clock.setFixedTime(DUAS_DA_TARDE)
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 36000000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const loja = { semRede: false, semLeitura: false, semLista: false, segurar: false, pagamentos: [], chaves: [] }
  const guardadas = new Set(), emProcesso = new Set()
  const pago = () => loja.pagamentos.reduce((soma, p) => soma + p.valor, 0)
  await contexto.route('**/api/**', async (route) => {
    const pedido = route.request(), path = new URL(pedido.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, headers = {}) => route.fulfill({ json: { data }, headers })
    if (path === '/api/pedidos/p1/pagamentos' && pedido.method() === 'POST') {
      const chave = pedido.headers()['idempotency-key'], repetida = guardadas.has(chave)
      loja.chaves.push(chave)
      if (emProcesso.has(chave)) return route.fulfill({ status: 409, json: { error: { code: 'IDEMPOTENCY_IN_FLIGHT', message: 'Em andamento.' } } })
      if (loja.segurar) { emProcesso.add(chave); await new Promise((soltar) => { loja.soltar = soltar }); emProcesso.delete(chave) }
      if (!repetida) {
        const { valor, metodo } = pedido.postDataJSON()
        guardadas.add(chave)
        loja.pagamentos.push({ id: `pg-${loja.pagamentos.length + 1}`, valor, metodo, pagoEm: new Date(DUAS_DA_TARDE).toISOString() })
      }
      return loja.semRede ? route.abort() : ok({}, repetida ? { 'X-Idempotent-Replay': 'true' } : {})
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true } })
    if (path === '/api/atendimento/conversas') {
      if (loja.semLista) return route.fulfill({ status: 503, json: { error: { message: 'Serviço indisponível.' } } })
      return ok([{ id: 'c1', contatoNome: 'Cliente Um', contatoIdExterno: '5511990000001', clienteId: cliente, canal: 'WhatsApp', situacao: 'Assumida', assumidaPorUsuarioId: usuario,
        assumidaPorNome: 'Dona de teste', iniciadaEm: '2026-12-30T16:00:00Z', ultimaMensagemEm: '2026-12-30T16:50:00Z', naoLidas: 0, dentroDaJanela: true, temPedido: true, pedidoEmAndamentoId: 'p1', pedidoStatus: 'entregue' }])
    }
    if (path.endsWith('/mensagens')) {
      return ok([{ id: 'm1', direcao: 'Saida', texto: 'Pedido entregue.', enviadaEm: '2026-12-30T16:50:00Z', tipoConteudo: 'Texto', autor: 'Humano', status: 'Entregue', enviadaPorUsuarioId: usuario }])
    }
    if (path.endsWith('/pedido')) {
      if (loja.semRede || loja.semLeitura) return route.abort()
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
  const conversa = page.locator('button[data-conversa-id]').first()
  await tocarAte(conversa, page.locator('button[data-conversa-id][aria-current="true"]'))
  return { page, loja }
}

const abrirFicha = async (page, largura) => {
  if (largura < 760) await tocarAte(page.getByRole('tab', { name: 'Cliente', exact: true }), page.getByRole('button', { name: /^Pagamento\b/ }))
  else if (largura < 1180) await page.getByRole('button', { name: 'Ficha de Cliente Um', exact: true }).click()
}
const abrirLugar = {
  janela: async (page) => {
    await page.getByRole('button', { name: /^Pagamento\b/ }).click()
    return page.getByRole('dialog', { name: 'Pagamento · Cliente Um' })
  },
  barra: async (page) => page.locator('body'),
}
const marcarPago = (formulario) => formulario.getByRole('button', { name: 'Marcar pago', exact: true }).click()
async function enviar(formulario, valor = '50', metodo = 'pix') {
  await formulario.getByRole('textbox').first().fill(valor)
  await formulario.getByLabel('Como recebeu', { exact: true }).selectOption(metodo)
  await marcarPago(formulario)
}
async function registrar(lugar, valor, metodo) {
  await lugar.getByRole('button', { name: /^Marcar pago/ }).first().click()
  const formulario = lugar.locator('form', { has: lugar.page().getByLabel('Como recebeu', { exact: true }) })
  await enviar(formulario, valor, metodo)
  return formulario
}
// O caixa recebe antes de a tela saber: quem aperta nesse meio-tempo ouve "Aguarde" de novo, e aperta outra vez.
async function marcarPagoAteSair(formulario) {
  for (const fim = performance.now() + 15000; await formulario.count() > 0; await formulario.page().waitForTimeout(100)) {
    assert.ok(performance.now() < fim, 'o formulário não saiu')
    if (await formulario.getByText(AGUARDE).count() > 0) await marcarPago(formulario)
  }
}
async function ate(condicao, oQue) {
  for (const fim = performance.now() + 15000; !condicao(); await new Promise((seguir) => { setTimeout(seguir, 50) })) assert.ok(performance.now() < fim, oQue)
}
// Solta o envio e espera a tela mostrar o saldo novo: a resposta já chegou, com ou sem alguém na frente do formulário.
async function entrar(onde, loja) {
  const metade = onde.getByText(/R\$\s50,00/).filter({ visible: true })
  assert.equal(await metade.count(), 0, 'o saldo ainda é o cheio')
  loja.segurar = false; loja.soltar()
  await metade.first().waitFor()
}
const fecharJanela = (lugar) => lugar.getByRole('button', { name: 'Fechar janela', exact: true }).click()
// Com a máquina cheia, um toque ao abrir a tela às vezes se perde (1 em 250): toca de novo se nada respondeu, e diz que tocou.
async function tocarAte(alvo, resposta) {
  for (let vez = 1; vez <= 3; vez += 1) {
    await alvo.click()
    if (await resposta.waitFor({ state: 'attached', timeout: 5000 }).then(() => true, () => false)) return
    console.log(`AVISO toque ${vez} sem resposta em 5 s: ${alvo}`)
  }
  assert.fail(`a tela não respondeu a três toques: ${alvo}`)
}
// À vista: dentro da tela e por cima. O que está atrás da janela modal devolve a janela, e não o aviso.
const aVista = (alvo) => alvo.evaluateAll((els) => els.some((el) => {
  const r = el.getBoundingClientRect(), x = r.x + r.width / 2, y = r.y + r.height / 2
  return r.width > 1 && r.top >= 0 && r.bottom <= innerHeight && el.contains(document.elementFromPoint(x, y))
}))

// Um lugar por processo, para cada arquivo caber no teto de tempo do CI: a barra sai pela prova-4136-pagamento-barra-navegador.mjs.
const PARTE = process.env.PARTE_4136 ?? 'janela'
assert.ok(abrirLugar[PARTE], `parte desconhecida: ${PARTE}`)
const cenas = []
const cena = (nome, onde, largura, altura, fn) => onde === PARTE && cenas.push(async () => {
  try {
    const { page, loja } = await abrir(largura, altura)
    const foto = async (qual) => { if (process.env.FOTOS) await page.screenshot({ path: `${process.env.FOTOS}/${nome.replace(/[^\p{L}\d]+/gu, '-')}-${qual}.png` }) }
    await abrirFicha(page, largura)
    const lugar = await abrirLugar[onde](page)
    const diz = async (texto) => {
      await page.getByText(texto).first().waitFor()
      assert.ok(await aVista(page.getByText(texto)), `coberto ou fora da tela: ${texto}`)
    }
    // O formulário fecha, o aviso está à vista e o caixa tem o que deveria.
    const fechou = async (formulario, texto, quantos) => {
      await formulario.waitFor({ state: 'detached' })
      if (texto) await diz(texto)
      else for (const aviso of [JA_ESTAVA, ENTROU]) await page.getByText(aviso).first().waitFor({ state: 'detached' })
      await foto(`${quantos}-${texto ? 'aviso' : 'sem-aviso'}`)
      assert.equal(loja.pagamentos.length, quantos, 'pagamentos no caixa')
    }
    await fn({ page, loja, lugar, diz, fechou, foto })
    console.log(`ok    ${nome}`)
  } catch (erro) { falhas.push(nome); console.log(`FALHA ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
})

// Metade e metade, com a rede boa: é o de todo dia, e nada pode pedir um toque a mais.
for (const [onde, largura, altura] of [['janela', 1280, 800], ['janela', 390, 844], ['barra', 1280, 800], ['barra', 390, 844]]) {
  cena(`${onde} a ${largura} px, dois iguais sem falha: entram os dois, sem aviso`, onde, largura, altura, async ({ page, lugar, fechou }) => {
    if (onde === 'barra') await fecharJanela(await abrirLugar.janela(page)) // quem olhou a janela antes volta a registrar pela barra
    await fechou(await registrar(lugar), null, 1)
    await fechou(await registrar(lugar), null, 2)
  })
}

// A primeira metade entra e a resposta se perde; a pessoa fecha o formulário e, meia hora depois, registra a segunda metade, igual.
for (const [onde, largura, altura] of [['janela', 1280, 800], ['janela', 390, 844], ['barra', 1280, 800], ['barra', 1024, 768], ['barra', 390, 844]]) {
  cena(`${onde} a ${largura} px: o aviso está à vista, e o segundo pagamento entra`, onde, largura, altura, async ({ page, loja, lugar, fechou }) => {
    loja.semRede = true
    const formulario = await registrar(lugar)
    await formulario.getByText(NAO_CONFIRMOU).waitFor()
    assert.equal(loja.chaves.length, 2, 'o envio e um reenvio')
    await formulario.getByRole('button', { name: 'Cancelar', exact: true }).click()

    loja.semRede = false
    await page.context().clock.setFixedTime(DUAS_DA_TARDE + MEIA_HORA)
    await fechou(await registrar(lugar), JA_ESTAVA, 1)
    assert.equal(new Set(loja.chaves).size, 1, 'a repetição leva a mesma chave')
    await fechou(await registrar(lugar), null, 2)
  })
}

// O pagamento entra e a leitura do pedido cai: o saldo antigo na tela não pode fazer a pessoa cobrar de novo.
cena('janela a 1280 px, pedido sem leitura: diz que entrou, e repetir não cobra em dobro', 'janela', 1280, 800, async ({ loja, lugar, fechou }) => {
  loja.semLeitura = true
  await fechou(await registrar(lugar), ENTROU, 1)
  loja.semLeitura = false
  await fechou(await registrar(lugar), JA_ESTAVA, 1)
  await fechou(await registrar(lugar), null, 2)
})
for (const [largura, altura] of [[1280, 800], [1024, 768], [390, 844]]) {
  cena(`barra a ${largura} px, lista e pedido sem leitura: a faixa mostra a falha e o que houve com o pagamento`, 'barra', largura, altura, async ({ loja, lugar, diz, fechou }) => {
    loja.semLista = loja.semLeitura = true
    await diz(/^Conversas sem atualização/)
    await fechou(await registrar(lugar), ENTROU, 1)
    await diz(/^Conversas sem atualização/)
  })
}

cena('janela fechada e reaberta com o primeiro no ar: o igual espera no formulário, e nada some', 'janela', 1280, 800, async ({ page, loja, lugar, fechou }) => {
  loja.segurar = true
  await registrar(lugar)
  await ate(() => loja.soltar, 'o primeiro saiu')
  await fecharJanela(lugar)
  await abrirLugar.janela(page)
  const formulario = await registrar(lugar)
  await formulario.getByText(AGUARDE).waitFor()
  assert.equal(loja.chaves.length, 1, 'o igual não sai enquanto o primeiro está no ar')
  loja.segurar = false; loja.soltar()
  await marcarPagoAteSair(formulario)
  await fechou(formulario, JA_ESTAVA, 1)
  await fechou(await registrar(lugar), null, 2)
})

cena('janela fechada com o envio no ar, e ele entra antes de ela reabrir: o igual avisa antes de entrar outro', 'janela', 1280, 800, async ({ page, loja, lugar, fechou }) => {
  loja.segurar = true
  await registrar(lugar)
  await ate(() => loja.soltar, 'o envio saiu')
  await fecharJanela(lugar)
  await entrar(page, loja)
  await abrirLugar.janela(page)
  await fechou(await registrar(lugar), JA_ESTAVA, 1)
  await fechou(await registrar(lugar), null, 2)
})

cena('janela fechada para corrigir a forma, e o envio entra: a forma certa ouve antes que ele foi registrado', 'janela', 390, 844, async ({ page, loja, lugar }) => {
  loja.segurar = true
  await registrar(lugar)
  await ate(() => loja.soltar, 'o envio saiu')
  await fecharJanela(lugar)
  await entrar(page, loja)
  await abrirLugar.janela(page)
  const formulario = await registrar(lugar, '50', 'dinheiro')
  await formulario.getByText(/^Este ainda não foi registrado\. Cliente Um: o pagamento de R\$\s50,00 \(Pix\) foi registrado\. Se este é outro, registre de novo\.$/).waitFor()
  assert.equal(loja.pagamentos.length, 1, 'a forma certa ainda não saiu')
  await marcarPago(formulario)
  await formulario.waitFor({ state: 'detached' })
  assert.equal(loja.pagamentos.length, 2)
})

// O formulário some com o envio no ar, mas a barra continua na tela: quem enviou não viu o resultado.
cena('barra, com o formulário trocado pelo cancelamento durante o envio: o igual avisa antes de entrar outro', 'barra', 1280, 800, async ({ page, loja, lugar, fechou }) => {
  loja.segurar = true
  await registrar(lugar)
  await ate(() => loja.soltar, 'o envio saiu')
  await page.getByRole('button', { name: 'Ações da ficha', exact: true }).click()
  await page.getByRole('menuitem', { name: /^Cancelar pedido/ }).click()
  await entrar(page, loja)
  await page.getByRole('button', { name: 'Manter pedido', exact: true }).click()
  await fechou(await registrar(lugar), JA_ESTAVA, 1)
  await fechou(await registrar(lugar), null, 2)
})

// No celular a Ficha segue montada atrás da aba aberta: quem enviou e voltou às conversas não viu o resultado.
cena('barra a 390 px, com outra aba aberta quando ele entra: o igual avisa antes de entrar outro', 'barra', 390, 844, async ({ page, loja, lugar, fechou }) => {
  loja.segurar = true
  const formulario = await registrar(lugar)
  await ate(() => loja.soltar, 'o envio saiu')
  await page.getByRole('tab', { name: /^Conversas/ }).click()
  loja.segurar = false; loja.soltar()
  await formulario.waitFor({ state: 'detached' })
  await abrirFicha(page, 390)
  await fechou(await registrar(lugar), JA_ESTAVA, 1)
  await fechou(await registrar(lugar), null, 2)
})

cena('a janela Pagamento abre e fecha por cima da barra com o envio no ar: quem enviou vê que entrou, e o próximo igual vai direto', 'barra', 1280, 800, async ({ page, loja, lugar, fechou }) => {
  loja.segurar = true
  const formulario = await registrar(lugar)
  await ate(() => loja.soltar, 'o envio saiu')
  await fecharJanela(await abrirLugar.janela(page))
  loja.segurar = false; loja.soltar()
  await fechou(formulario, null, 1)
  await fechou(await registrar(lugar), null, 2)
})

cena('a barra envia, e a janela Pagamento abre por cima antes da resposta: o igual registrado nela avisa', 'barra', 1280, 800, async ({ page, loja, lugar, fechou }) => {
  loja.segurar = true
  await registrar(lugar)
  await ate(() => loja.soltar, 'o envio saiu')
  const janela = await abrirLugar.janela(page)
  await entrar(janela, loja)
  await fechou(await registrar(janela), JA_ESTAVA, 1)
  await fechou(await registrar(janela), null, 2)
})

for (const [largura, altura] of [[1280, 800], [390, 844]]) {
  cena(`janela a ${largura} px fechada com o envio no ar, e ele falha: a faixa diz de quem é, e o próximo registro conta antes de enviar`, 'janela', largura, altura, async ({ page, loja, lugar, diz, foto }) => {
    loja.segurar = loja.semRede = true
    await registrar(lugar)
    await ate(() => loja.soltar, 'o envio saiu')
    await fecharJanela(lugar)
    loja.segurar = false; loja.soltar()
    await diz(/^Cliente Um, R\$\s50,00 \(Pix\)\. Não foi possível confirmar o registro do pagamento/)
    await foto('faixa')
    loja.semRede = false
    await abrirLugar.janela(page)
    const formulario = await registrar(lugar, '30', 'dinheiro')
    const recado = /^Este ainda não foi registrado\. Cliente Um, R\$\s50,00 \(Pix\)\. Não foi possível confirmar/
    await formulario.getByText(recado).waitFor()
    assert.ok(await aVista(formulario.getByText(recado)), 'o recado está à vista')
    await foto('recado')
    assert.equal(loja.pagamentos.length, 1, 'os R$ 30 ainda não saíram')
    await marcarPago(formulario)
    await formulario.waitFor({ state: 'detached' })
    assert.equal(loja.pagamentos.length, 2)
  })
}

cena('foi ao Início com o pagamento no ar e voltou: outro e igual esperam a vez, e repetir não cobra em dobro', 'janela', 1280, 800, async ({ page, loja, lugar, fechou }) => {
  loja.segurar = true
  await registrar(lugar)
  await ate(() => loja.soltar, 'o primeiro saiu')
  await fecharJanela(lugar)
  await page.getByRole('link', { name: 'Ir para o Início' }).click()
  await page.locator('button[data-conversa-id]').first().waitFor({ state: 'detached' })
  await page.goBack()
  await abrirLugar.janela(page)
  const formulario = await registrar(lugar, '30', 'dinheiro')
  await formulario.getByText(AGUARDE).waitFor()
  await enviar(formulario)
  await formulario.getByText(AGUARDE).waitFor()
  assert.equal(loja.chaves.length, 1, 'nada saiu com o primeiro no ar')
  loja.segurar = false; loja.soltar()
  await marcarPagoAteSair(formulario)
  await fechou(formulario, JA_ESTAVA, 1)
  assert.equal(new Set(loja.chaves).size, 1, 'uma chave só')
})

const total = cenas.length
try {
  await Promise.all(Array.from({ length: 4 }, async () => { for (let proxima = cenas.shift(); proxima; proxima = cenas.shift()) await proxima() }))
} finally { await browser.close() }
if (erros.length) console.log(`FALHA erro na página: ${[...new Set(erros)].join(' | ')}`)
console.log(`\nprova-4136-pagamento-navegador (${PARTE}): ${total - falhas.length} ok, ${falhas.length + (erros.length ? 1 : 0)} falha(s)`)
process.exit(falhas.length || erros.length ? 1 : 0)
