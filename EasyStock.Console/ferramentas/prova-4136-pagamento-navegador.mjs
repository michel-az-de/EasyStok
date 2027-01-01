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

async function abrir(largura, altura, preparar) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.clock.setFixedTime(DUAS_DA_TARDE)
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 36000000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const loja = { pedido: 'p1', semRede: false, semLeitura: false, semLista: false, segurar: false, statusNaLista: 'entregue', total: 100, pagamentos: [], chaves: [],
    status: 'entregue', sinal: false, cobranca: { cobrancaId: 'cob', provedor: 'na_entrega', status: 'Pendente', valor: 100, valorPago: 0, linkPagamento: null } }
  const guardadas = new Set(), emProcesso = new Set()
  const pago = () => loja.pagamentos.reduce((soma, p) => soma + p.valor, 0)
  // Outra pessoa, ou o cliente pelo link: a tela aberta ainda não sabe.
  loja.receber = (registradoPorNome, valor, metodo) => loja.pagamentos.push({
    id: `pg-${loja.pagamentos.length + 1}`, valor, metodo, registradoPorNome, pagoEm: new Date(DUAS_DA_TARDE).toISOString(),
  })
  // O link do sinal, aberto: metade do pedido, pelo Mercado Pago.
  loja.criarLink = () => Object.assign(loja, { sinal: true, status: 'aguardando_pagamento', statusNaLista: 'aguardando_pagamento',
    cobranca: { cobrancaId: 'link', provedor: 'mercadopago', status: 'Pendente', valor: 50, valorPago: null, linkPagamento: 'https://example.test/pagar' } })
  // O cliente paga pelo link: o EasyStok assina como o provedor, com a forma que ele usou, e o pedido sai da espera.
  loja.pagarPeloLink = () => {
    loja.receber('Mercado Pago', loja.cobranca.valor, 'pix')
    Object.assign(loja, { status: 'aguardando', cobranca: { ...loja.cobranca, status: 'Paga', valorPago: loja.cobranca.valor, pagaEm: new Date(DUAS_DA_TARDE).toISOString() } })
  }
  // Tudo em outro aparelho e sem a lista mudar: quem descobre é o toque, e não a atualização da tela.
  loja.linkPagoEmOutroAparelho = () => { loja.criarLink(); loja.pagarPeloLink(); loja.statusNaLista = 'entregue' }
  if (preparar) preparar(loja)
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
        const { valor, metodo, aReceberVisto } = pedido.postDataJSON(), aReceber = loja.total - pago()
        if (aReceberVisto !== undefined && aReceberVisto !== aReceber) {
          const error = { code: aReceber ? 'pendente_mudou' : 'pedido_ja_pago', message: 'Nada foi registrado agora.', details: { aReceber } }
          return loja.semRede ? route.abort() : route.fulfill({ status: 409, json: { error } })
        }
        guardadas.add(chave)
        loja.receber('Dona de teste', valor, metodo)
        loja.aoGravar?.()
      }
      return loja.semRede || loja.semResposta ? route.abort() : ok({}, repetida ? { 'X-Idempotent-Replay': 'true' } : {})
    }
    // Marcar pago com o link aberto troca antes a forma. O EasyStok confere o link no provedor: pago, grava e recusa.
    if (path === '/api/pedidos/p1/cobranca/forma') {
      loja.trocas = (loja.trocas ?? 0) + 1
      if (loja.pagoNoProvedor && loja.cobranca.status === 'Pendente') {
        loja.pagarPeloLink()
        return route.fulfill({ status: 409, json: { error: { code: 'pedido_ja_pago', message: 'Pagamento online conferido. Atualize o pedido antes de receber outro valor.' } } })
      }
      Object.assign(loja, { status: 'aguardando', cobranca: { cobrancaId: 'mao', provedor: 'na_entrega', status: 'Pendente', valor: loja.total - pago(), valorPago: null, linkPagamento: null } })
      return ok({ cobrancaId: 'mao' })
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true, verPedidos: true } })
    if (path === '/api/atendimento/conversas') {
      if (loja.semLista) return route.fulfill({ status: 503, json: { error: { message: 'Serviço indisponível.' } } })
      const um = { id: 'c1', contatoNome: 'Cliente Um', contatoIdExterno: '5511990000001', clienteId: cliente, canal: 'WhatsApp', situacao: 'Assumida', assumidaPorUsuarioId: usuario,
        assumidaPorNome: 'Dona de teste', iniciadaEm: '2026-12-30T16:00:00Z', ultimaMensagemEm: '2026-12-30T16:50:00Z', naoLidas: 0, dentroDaJanela: true, temPedido: true, pedidoEmAndamentoId: loja.pedido, pedidoStatus: loja.statusNaLista }
      const dois = { ...um, id: 'c2', contatoNome: 'Cliente Dois', contatoIdExterno: '5511990000002', clienteId: null, temPedido: false, pedidoEmAndamentoId: null, pedidoStatus: null }
      return ok(loja.duasConversas ? [um, dois] : [um])
    }
    if (path.endsWith('/mensagens')) {
      return ok([{ id: 'm1', direcao: 'Saida', texto: 'Pedido entregue.', enviadaEm: '2026-12-30T16:50:00Z', tipoConteudo: 'Texto', autor: 'Humano', status: 'Entregue', enviadaPorUsuarioId: usuario }])
    }
    if (path.endsWith('/pedido')) {
      if (loja.semRede || loja.semLeitura) return route.abort()
      if (path.includes('/c2/')) return ok(null)
      return ok({ pedidoId: loja.pedido, numeroComanda: 72, status: loja.status, sinalNaReserva: loja.sinal, total: loja.total, totalPago: pago(), aReceber: loja.total - pago(), frete: 0, requerAprovacao: false,
        itens: [{ cardapioItemId: 'i1', quantidade: 1, nome: 'Prato 1', precoUnitario: 100 }], pagamentos: loja.pagamentos,
        cobranca: loja.cobranca })
    }
    // O mesmo pedido na busca e no detalhe.
    const noDetalhe = { id: loja.pedido, numeroDoDia: 72, clienteNome: 'Cliente Um', status: loja.status, total: loja.total, totalPago: pago(), aReceber: loja.total - pago() }
    if (path === '/api/pedidos') return ok([noDetalhe])
    if (path === '/api/pedidos/p1') return ok({ pedido: noDetalhe, itens: [], eventos: [], pagamentos: loja.pagamentos.map((p) => ({ ...p, registradoPorUserId: p.registradoPorNome === 'Dona de teste' ? usuario : 'outra-pessoa' })) })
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
// Sair da conversa desmonta a barra e a janela dela; o que elas guardavam se perde, e o envio que estava no ar continua.
const sairEVoltar = async (page, largura) => {
  for (const id of ['c2', 'c1']) {
    if (largura < 760) await page.getByRole('tab', { name: 'Conversas', exact: true }).click()
    await tocarAte(page.locator(`button[data-conversa-id="${id}"]`), page.locator(`button[data-conversa-id="${id}"][aria-current="true"]`))
  }
  await abrirFicha(page, largura)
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
async function abrirFormulario(lugar) {
  const formulario = lugar.locator('form', { has: lugar.page().getByLabel('Como recebeu', { exact: true }) })
  await tocarAte(lugar.getByRole('button', { name: /^Marcar pago/ }).first(), formulario.first())
  return formulario
}
async function registrar(lugar, valor, metodo) {
  const formulario = await abrirFormulario(lugar)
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
// Com a máquina cheia, um toque ao abrir a tela às vezes se perde (1 em 250): toca mais uma vez se nada respondeu, e diz que tocou.
async function tocarAte(alvo, resposta) {
  for (let vez = 1; vez <= 2; vez += 1) {
    await alvo.click()
    if (await resposta.waitFor({ state: 'attached', timeout: 5000 }).then(() => true, () => false)) return
    console.log(`AVISO toque ${vez} sem resposta em 5 s: ${alvo}`)
  }
  assert.fail(`a tela não respondeu a dois toques: ${alvo}`)
}
// À vista: dentro da tela e por cima. O que está atrás da janela modal devolve a janela, e não o aviso.
const aVista = (alvo) => alvo.evaluateAll((els) => els.some((el) => {
  const r = el.getBoundingClientRect(), x = r.x + r.width / 2, y = r.y + r.height / 2
  return r.width > 1 && r.top >= 0 && r.bottom <= innerHeight && el.contains(document.elementFromPoint(x, y))
}))

const disse = async (formulario, texto) => {
  await formulario.getByText(texto).waitFor()
  assert.ok(await aVista(formulario.getByText(texto)), `coberto ou fora da tela: ${texto}`)
}

// Um lugar por processo, para cada arquivo caber no teto de tempo do CI: a barra sai pela prova-4136-pagamento-barra-navegador.mjs, e as
// cenas da #4169, pela prova-4169-saldo-navegador.mjs e pela prova-4169-saldo-barra-navegador.mjs. As da #4173, com a janela e a barra no
// mesmo pedido, pela prova-4173-pagamento-duas-navegador.mjs e, no celular, pela prova-4173-pagamento-duas-celular-navegador.mjs.
const PARTE = process.env.PARTE_4136 ?? 'janela'
let assunto = ''
const cenas = []
const cena = (nome, onde, largura, altura, fn, preparar) => assunto + onde === PARTE && nome.includes(process.env.CASO ?? '') && cenas.push(async () => {
  try {
    const { page, loja } = await abrir(largura, altura, preparar)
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
  } catch (erro) { falhas.push(nome); console.log(`FALHA ${nome}\n      ${String(erro.message).split('\n').slice(0, 3).join(' ')}`) }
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
    // #4169: o que estava em dúvida tinha entrado, e a tela ainda mostrava o saldo de antes.
    await disse(formulario, 'Dona de teste acabou de registrar R$ 50,00 (Pix). Nada foi registrado agora. Falta receber R$ 50,00.')
    assert.equal(loja.pagamentos.length, 1, 'os R$ 30 ainda não saíram')
    await formulario.getByRole('button', { name: 'Registrar mais R$ 30,00', exact: true }).click()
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

// #4169: o pedido recebeu dinheiro, e a tela ainda não sabe. Quem marca pago lê quem pagou, e só registra outro se confirmar.
assunto = 'saldo-'
for (const [onde, largura, altura] of [['janela', 1280, 800], ['janela', 390, 844], ['barra', 1280, 800], ['barra', 1024, 768], ['barra', 390, 844]]) {
  cena(`${onde} a ${largura} px, o cliente acabou de pagar pelo link: a tela diz antes de registrar outro`, onde, largura, altura, async ({ loja, lugar, fechou, foto }) => {
    loja.receber('Mercado Pago', 50, 'pix')
    const formulario = await registrar(lugar)
    await disse(formulario, 'O cliente acabou de pagar R$ 50,00 pelo link. Nada foi registrado agora. Falta receber R$ 50,00.')
    await foto('link')
    if (onde === 'janela') assert.equal(await lugar.getByText(/Nada foi registrado agora/).count(), 1, 'dito uma vez só na janela')
    assert.equal(loja.pagamentos.length, 1, 'nada foi registrado à mão')
    await formulario.getByRole('button', { name: 'Registrar mais R$ 50,00', exact: true }).click()
    await fechou(formulario, null, 2)
  })
}

for (const [onde, largura, altura] of [['janela', 1280, 800], ['janela', 390, 844], ['barra', 390, 844]]) {
  cena(`${onde} a ${largura} px, uma colega acabou de registrar: a tela diz o nome dela, e o valor digitado fica`, onde, largura, altura, async ({ loja, lugar, fechou, foto }) => {
    loja.receber('Ana', 30, 'dinheiro')
    const formulario = await registrar(lugar, '80')
    await disse(formulario, 'Ana acabou de registrar R$ 30,00 (Dinheiro). Nada foi registrado agora. Falta receber R$ 70,00.')
    await formulario.getByRole('button', { name: 'Marcar pago', exact: true }).waitFor() // R$ 80,00 não cabe no que falta
    await formulario.getByRole('textbox').first().fill('70')
    await foto('colega')
    await formulario.getByRole('button', { name: 'Registrar mais R$ 70,00', exact: true }).click()
    await fechou(formulario, null, 2)
  })
  cena(`${onde} a ${largura} px, o cliente pagou tudo pelo link: o formulário fecha dizendo que o pedido está pago`, onde, largura, altura, async ({ loja, lugar, fechou }) => {
    loja.receber('Mercado Pago', 100, 'pix')
    await fechou(await registrar(lugar), 'O cliente acabou de pagar R$ 100,00 pelo link. Nada foi registrado agora. O pedido está pago.', 1)
  })
}

// Ninguém pagou: entrou um item em outro aparelho. O botão não promete registrar "mais".
cena('janela a 1280 px, o total do pedido mudou: a tela diz quanto falta agora, e o botão segue "Marcar pago"', 'janela', 1280, 800, async ({ loja, lugar, fechou }) => {
  loja.total = 120
  const formulario = await registrar(lugar)
  await disse(formulario, 'O que falta receber mudou de R$ 100,00 para R$ 120,00. Nada foi registrado agora.')
  assert.equal(loja.pagamentos.length, 0, 'nada foi registrado')
  await marcarPago(formulario)
  await fechou(formulario, null, 1)
})

// A tela se atualiza com o formulário aberto: quem o abriu leu o saldo de antes, e o primeiro toque ainda só diz.
for (const onde of ['janela', 'barra']) {
  cena(`${onde} a 1280 px, a tela se atualiza com o formulário aberto: o toque diz quem pagou antes de registrar outro`, onde, 1280, 800, async ({ loja, lugar, fechou }) => {
    const formulario = await abrirFormulario(lugar)
    loja.receber('Mercado Pago', 50, 'pix')
    loja.statusNaLista = 'pronto' // a lista mudou: o Console relê o pedido
    await lugar.getByText(/R\$\s50,00/).filter({ visible: true }).first().waitFor()
    await enviar(formulario)
    await disse(formulario, 'O cliente acabou de pagar R$ 50,00 pelo link. Nada foi registrado agora. Falta receber R$ 50,00.')
    assert.equal(loja.pagamentos.length, 1, 'nada foi registrado à mão')
    await formulario.getByRole('button', { name: 'Registrar mais R$ 50,00', exact: true }).click()
    await fechou(formulario, null, 2)
  })
}

// O caso da vida real: a encomenda espera o sinal, com o link aberto. O pagamento chega antes do toque, e o EasyStok já sabe, ou só o
// Mercado Pago sabe, e ele descobre ao conferir o link.
for (const [largura, altura] of [[1280, 800], [390, 844]]) {
  for (const [quando, pagar] of [['e o EasyStok já sabe', (loja) => loja.pagarPeloLink()], ['e o EasyStok só descobre no toque', (loja) => { loja.pagoNoProvedor = true }]]) {
    cena(`barra a ${largura} px, o cliente paga o sinal pelo link com o formulário aberto, ${quando}`, 'barra', largura, altura, async ({ loja, lugar, fechou, foto }) => {
      const formulario = await abrirFormulario(lugar)
      pagar(loja)
      await enviar(formulario)
      await disse(formulario, 'O cliente acabou de pagar R$ 50,00 pelo link. Nada foi registrado agora. Falta receber R$ 50,00.')
      await foto('sinal')
      assert.equal(loja.pagamentos.length, 1, 'nada foi registrado à mão')
      await formulario.getByRole('button', { name: 'Registrar mais R$ 50,00', exact: true }).click()
      await fechou(formulario, null, 2)
      assert.equal(loja.trocas, 1, 'pago o link, não há mais o que trocar')
    }, (loja) => loja.criarLink())
  }
}

// Outro aparelho manda o link e o cliente paga, com o "Marcar pago" da janela aberto. O bloco troca de desenho e leva o formulário
// embora: quem tocou precisa ler, na janela, que nada foi registrado.
for (const [largura, altura] of [[1280, 800], [390, 844]]) {
  cena(`janela a ${largura} px, o link nasceu e foi pago em outro aparelho: a janela diz que nada foi registrado`, 'janela', largura, altura, async ({ loja, lugar, foto }) => {
    const formulario = await abrirFormulario(lugar)
    loja.linkPagoEmOutroAparelho()
    await enviar(formulario)
    await formulario.waitFor({ state: 'detached' })
    await disse(lugar, 'O cliente acabou de pagar R$ 50,00 pelo link. Nada foi registrado agora. Falta receber R$ 50,00.')
    await foto('sem-formulario')
    assert.equal(loja.pagamentos.length, 1, 'nada foi registrado à mão')
  })
  // A tela se atualiza com o envio no ar e leva o formulário antes da resposta.
  cena(`janela a ${largura} px, uma colega quita com o envio no ar: a janela diz que nada foi registrado`, 'janela', largura, altura, async ({ loja, lugar, foto }) => {
    const { statusNaLista, cobranca } = loja
    const formulario = await abrirFormulario(lugar)
    loja.segurar = true
    await enviar(formulario)
    await ate(() => loja.soltar, 'o envio saiu')
    loja.receber('Ana', 100, 'dinheiro')
    Object.assign(loja, { statusNaLista: 'pronto', cobranca: { ...loja.cobranca, status: 'Paga', valorPago: 100, pagaEm: new Date(DUAS_DA_TARDE).toISOString() } })
    await formulario.waitFor({ state: 'detached' })
    loja.segurar = false; loja.soltar()
    await disse(lugar, 'Ana acabou de registrar R$ 100,00 (Dinheiro). Nada foi registrado agora. O pedido está pago.')
    await foto('quitado-no-ar')
    assert.equal(loja.pagamentos.length, 1, 'nada foi registrado à mão')
    // Desfeito o pagamento dela, o pedido volta a dever, e "está pago" sai da janela.
    loja.pagamentos.length = 0
    Object.assign(loja, { statusNaLista, cobranca })
    await lugar.getByText(/Nada foi registrado agora/).waitFor({ state: 'detached' })
  })
}

cena('janela a 1280 px, a recusa toma o lugar do aviso do pagamento que tinha entrado antes', 'janela', 1280, 800, async ({ loja, lugar, foto }) => {
  const entrou = ENTROU.replace('50,00', '20,00')
  loja.semLeitura = true
  await registrar(lugar, '20')
  await disse(lugar, entrou)
  // Abrir e desistir não apaga o aviso: a tela ainda mostra o valor antigo.
  await (await abrirFormulario(lugar)).getByRole('button', { name: 'Cancelar', exact: true }).click()
  await disse(lugar, entrou)
  loja.semLeitura = false
  const formulario = await abrirFormulario(lugar)
  loja.linkPagoEmOutroAparelho()
  await enviar(formulario, '40')
  await formulario.waitFor({ state: 'detached' })
  await disse(lugar, 'O cliente acabou de pagar R$ 50,00 pelo link. Nada foi registrado agora. Falta receber R$ 30,00.')
  await foto('no-lugar-do-velho')
  assert.equal(await lugar.getByText(entrou).count(), 0, 'o aviso velho')
  assert.equal(loja.pagamentos.length, 2, 'o primeiro e o do link')
})

// As duas respostas se perdem, mas o pagamento entrou e quitou: a dúvida some da janela com a leitura que mostra o pedido pago.
cena('janela a 1280 px, a dúvida some quando a leitura mostra o pedido pago', 'janela', 1280, 800, async ({ loja, lugar }) => {
  const formulario = await abrirFormulario(lugar)
  loja.semResposta = true
  loja.aoGravar = () => { loja.cobranca = { ...loja.cobranca, status: 'Paga', valorPago: 100, pagaEm: new Date(DUAS_DA_TARDE).toISOString() } }
  await enviar(formulario, '100')
  await formulario.waitFor({ state: 'detached' })
  await new Promise((pronto) => setTimeout(pronto, 800)) // a frase chegaria logo depois de o formulário sair
  assert.equal(await lugar.getByText(/Não foi possível confirmar/).count(), 0, 'a dúvida continua na janela')
  assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
})

// Lida a recusa, a cobrança muda de novo. O recado velho não volta para quem desistiu, nem com a conta que ele dizia já mudada.
for (const [oQue, mudar] of [
  ['quem tocou desiste e nasce um link', async (loja, formulario) => { await formulario.getByRole('button', { name: 'Cancelar', exact: true }).click(); loja.criarLink() }],
  ['o cliente paga o resto pelo link', async (loja) => { loja.criarLink(); loja.cobranca.valor = 70; loja.pagarPeloLink() }],
]) {
  cena(`janela a 1280 px, depois da recusa ${oQue}: o recado velho não volta`, 'janela', 1280, 800, async ({ loja, lugar, foto }) => {
    const formulario = await abrirFormulario(lugar)
    loja.receber('Ana', 30, 'dinheiro')
    await enviar(formulario)
    await disse(formulario, 'Ana acabou de registrar R$ 30,00 (Dinheiro). Nada foi registrado agora. Falta receber R$ 70,00.')
    await mudar(loja, formulario)
    await lugar.getByText('link de pagamento').first().waitFor()
    await foto('sem-recado')
    assert.equal(await lugar.getByText(/Nada foi registrado agora/).count(), 0, 'o recado velho')
  })
}

// #4173: a barra fica montada atrás da janela Pagamento. O que entrou pela janela já conta com o que estava digitado na barra, e o
// formulário dela sai: aberto, ele registraria o mesmo dinheiro de novo assim que o pedido voltasse a ter saldo. Vale também para o
// formulário aberto depois de sair da conversa e voltar, com o envio ainda no ar.
const CONFIRA = 'O formulário fechou porque entrou um pagamento neste pedido. Confira o saldo antes de registrar outro.'
for (const [largura, altura, doTamanho] of [[1280, 800, 'duas-'], [390, 844, 'duas-celular-']]) {
  assunto = doTamanho
  const daBarra = (page) => page.locator('form', { has: page.getByLabel('Como recebeu', { exact: true }) })
  const pelaJanela = async (page, loja, valor, metodo, entram = 1) => {
    const janela = await abrirLugar.janela(page), antes = loja.pagamentos.length
    await (await registrar(janela, valor, metodo)).waitFor({ state: 'detached' })
    assert.equal(await daBarra(page).count(), 0, 'o da barra sai junto com o da janela, sem esperar a próxima leitura')
    await fecharJanela(janela)
    assert.equal(loja.pagamentos.length, antes + entram, 'um pagamento por toque')
  }
  // O detalhe do pedido abre pela busca, por cima da conversa, e também registra.
  const peloDetalhe = async (page) => {
    await page.keyboard.press('Control+k')
    await page.getByRole('dialog', { name: 'Buscar na Casa', exact: true }).getByRole('combobox').fill('Cliente Um')
    await page.getByRole('option').filter({ hasText: '72' }).first().click()
    const formulario = page.getByRole('form', { name: 'Registrar pagamento', exact: true })
    await tocarAte(page.getByRole('button', { name: 'Registrar pagamento', exact: true }), formulario)
    await formulario.getByRole('textbox').fill('50')
    await formulario.getByLabel('Como recebeu', { exact: true }).selectOption('pix')
    await formulario.getByRole('button', { name: /^(Confirmar|Registrar)/ }).click()
    await formulario.waitFor({ state: 'detached' })
    // O Esc fecha o detalhe, limpa o que foi digitado na busca e fecha a busca.
    for (const fim = performance.now() + 15000; await page.getByRole('dialog').count() > 0; await page.waitForTimeout(200)) {
      assert.ok(performance.now() < fim, 'o detalhe ou a busca não fechou')
      await page.keyboard.press('Escape')
    }
  }
  const itemNovo = async (page, loja, total) => {
    Object.assign(loja, { total, statusNaLista: 'pronto' })
    await page.getByText(new RegExp(`R\\$\\s${total},00`)).filter({ visible: true }).first().waitFor()
  }

  cena(`barra a ${largura} px, o pagamento falha nela e o mesmo entra pela janela: o formulário dela sai`, 'barra', largura, altura, async ({ page, loja, lugar, foto }) => {
    loja.semRede = true
    await (await registrar(lugar)).getByText(NAO_CONFIRMOU).waitFor()
    const janela = await abrirLugar.janela(page), formulario = await registrar(janela)
    await formulario.getByText(NAO_CONFIRMOU).waitFor()
    assert.equal(await daBarra(page).count(), 2, 'a janela também não registrou: ficam o formulário dela e o da barra')
    loja.semRede = false
    await marcarPago(formulario)
    await marcarPagoAteSair(formulario)
    await fecharJanela(janela)
    await daBarra(page).waitFor({ state: 'detached' })
    await disse(lugar, CONFIRA)
    await foto('sem-formulario')
    assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
  })

  // Sem falha nenhuma: a metade digitada na barra é a que entrou pela janela, e um item do mesmo valor entra em seguida.
  cena(`barra a ${largura} px, o valor digitado nela entra pela janela e o pedido ganha um item: nada fica pronto para repetir`, 'barra', largura, altura, async ({ page, loja, lugar }) => {
    const formulario = await abrirFormulario(lugar)
    await formulario.getByRole('textbox').first().fill('50')
    await formulario.getByLabel('Como recebeu', { exact: true }).selectOption('pix')
    await pelaJanela(page, loja)
    await itemNovo(page, loja, 150)
    await daBarra(page).waitFor({ state: 'detached' })
    assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
    await abrirFormulario(lugar) // aberto de novo, vale até entrar mais um
    await pelaJanela(page, loja)
    assert.equal(loja.pagamentos.length, 2)
  })

  cena(`barra a ${largura} px, a janela quita e é fechada antes da resposta: o formulário dela sai antes do item novo`, 'barra', largura, altura, async ({ page, loja, lugar, foto }) => {
    loja.semRede = true
    await (await registrar(lugar, '100')).getByText(NAO_CONFIRMOU).waitFor()
    loja.semRede = false
    const janela = await abrirLugar.janela(page)
    loja.segurar = true
    await registrar(janela, '100')
    await ate(() => loja.soltar, 'o envio saiu')
    await fecharJanela(janela)
    assert.equal(await daBarra(page).count(), 1, 'sem resposta, o formulário da barra fica')
    loja.segurar = false; loja.soltar()
    await daBarra(page).waitFor({ state: 'detached' })
    assert.equal(await lugar.getByText(CONFIRA).count(), 0, 'pago: não há outro para registrar')
    await itemNovo(page, loja, 200)
    await disse(lugar, CONFIRA)
    await foto('item-novo')
    assert.equal(await daBarra(page).count(), 0, 'o formulário voltou com o item novo')
    assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
  })

  cena(`barra a ${largura} px, sai da conversa e volta com o envio da janela no ar: o formulário aberto na volta sai quando ele entra`, 'barra', largura, altura, async ({ page, loja, lugar, foto }) => {
    const janela = await abrirLugar.janela(page)
    loja.segurar = true
    await registrar(janela, '100')
    await ate(() => loja.soltar, 'o envio saiu')
    await fecharJanela(janela)
    await sairEVoltar(page, largura)
    await (await abrirFormulario(lugar)).getByRole('textbox').first().fill('100')
    loja.segurar = false; loja.soltar()
    await daBarra(page).waitFor({ state: 'detached' })
    await itemNovo(page, loja, 200)
    await disse(lugar, CONFIRA)
    await foto('na-volta')
    assert.equal(await daBarra(page).count(), 0, 'o formulário voltou com o item novo')
    assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
    await marcarPagoAteSair(await registrar(lugar, '100'))
    assert.equal(loja.pagamentos.length, 2, 'o outro, de propósito, entra')
  }, (loja) => { loja.duasConversas = true })

  // A janela não registra nada, porque o pedido já estava pago: o que está escrito na barra também já entrou.
  cena(`barra a ${largura} px, o cliente pagou tudo pelo link e é a janela que descobre: o formulário dela sai antes do item novo`, 'barra', largura, altura, async ({ page, loja, lugar }) => {
    await (await abrirFormulario(lugar)).getByRole('textbox').first().fill('100')
    loja.receber('Mercado Pago', 100, 'pix')
    await pelaJanela(page, loja, '100', 'pix', 0)
    await itemNovo(page, loja, 200)
    await daBarra(page).waitFor({ state: 'detached' })
    await disse(lugar, CONFIRA)
    assert.equal(loja.pagamentos.length, 1, 'só o do link')
  })

  // O formulário sai com um valor que ninguém registrou: sem a frase, pareceria registrado.
  cena(`barra a ${largura} px, outro valor digitado nela enquanto a janela espera a resposta: o formulário sai e a barra diz por quê`, 'barra', largura, altura, async ({ page, loja, lugar, foto }) => {
    const janela = await abrirLugar.janela(page)
    loja.segurar = true
    await registrar(janela, '50')
    await ate(() => loja.soltar, 'o envio saiu')
    await fecharJanela(janela)
    await (await registrar(lugar, '30')).getByText(AGUARDE).waitFor()
    loja.segurar = false; loja.soltar()
    await daBarra(page).waitFor({ state: 'detached' })
    await disse(lugar, CONFIRA)
    await foto('diz-por-que')
    assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
    await lugar.getByRole('button', { name: /^Marcar pago/ }).first().click() // um toque só: o formulário que saiu não pode pedir dois
    const formulario = daBarra(page)
    await formulario.waitFor()
    assert.equal(await lugar.getByText(CONFIRA).count(), 0, 'com o formulário aberto de novo a frase já cumpriu o papel')
    await formulario.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await formulario.waitFor({ state: 'detached' })
    assert.equal(await lugar.getByText(CONFIRA).count(), 0, 'a frase voltou')
  })

  // Duas metades de verdade, uma por lugar, nas duas ordens: entram as duas, sem aviso nem toque a mais.
  cena(`barra a ${largura} px, dois iguais de propósito, pela janela e pela barra: entram os dois`, 'barra', largura, altura, async ({ page, loja, lugar, fechou }) => {
    await pelaJanela(page, loja)
    assert.equal(await lugar.getByText(CONFIRA).count(), 0, 'sem formulário aberto na barra não há o que explicar')
    await fechou(await registrar(lugar), null, 2)
  })
  cena(`barra a ${largura} px, dois iguais de propósito, pela barra e pela janela: entram os dois`, 'barra', largura, altura, async ({ page, loja, lugar, fechou }) => {
    await fechou(await registrar(lugar), null, 1)
    assert.equal(await lugar.getByText(CONFIRA).count(), 0, 'o pagamento foi dela mesma: não há o que avisar')
    await pelaJanela(page, loja)
    assert.equal(loja.pagamentos.length, 2)
  })

  for (const semResposta of [false, true]) {
    cena(`barra a ${largura} px, o mesmo pagamento entra pelo detalhe do pedido${semResposta ? ', que fica sem a resposta e confere' : ''}: o formulário dela sai`, 'barra', largura, altura, async ({ page, loja, lugar }) => {
      await abrirFormulario(lugar)
      loja.semResposta = semResposta
      await peloDetalhe(page)
      assert.equal(await daBarra(page).count(), 0, 'o da barra sai sem esperar a próxima leitura')
      await itemNovo(page, loja, 150)
      await disse(lugar, CONFIRA)
      assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
    })
  }
  if (largura < 1000) continue // daqui para baixo a largura não muda a regra, e a prova cabe no tempo do CI
  cena('barra a 1024 px, fecha a gaveta da Ficha e abre de novo com o envio da janela no ar: o formulário aberto na volta sai quando ele entra', 'barra', 1024, altura, async ({ page, loja, lugar }) => {
    const janela = await abrirLugar.janela(page)
    loja.segurar = true
    await registrar(janela)
    await ate(() => loja.soltar, 'o envio saiu')
    await fecharJanela(janela)
    await page.getByRole('button', { name: 'Fechar Ficha', exact: true }).click()
    await abrirFicha(page, 1024)
    await abrirFormulario(lugar)
    loja.segurar = false; loja.soltar()
    await daBarra(page).waitFor({ state: 'detached' })
    await disse(lugar, CONFIRA)
    assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
  })
  cena(`barra a ${largura} px, sai da conversa e volta com o envio dela mesma no ar: o formulário aberto na volta sai quando ele entra`, 'barra', largura, altura, async ({ page, loja, lugar }) => {
    loja.segurar = true
    await registrar(lugar, '100')
    await ate(() => loja.soltar, 'o envio saiu')
    await sairEVoltar(page, largura)
    await abrirFormulario(lugar)
    loja.segurar = false; loja.soltar()
    await daBarra(page).waitFor({ state: 'detached' })
    await itemNovo(page, loja, 200)
    await disse(lugar, CONFIRA)
    assert.equal(loja.pagamentos.length, 1, 'um pagamento só')
  }, (loja) => { loja.duasConversas = true })
  cena(`barra a ${largura} px, a conversa passa a outro pedido: a frase era do anterior`, 'barra', largura, altura, async ({ page, loja, lugar }) => {
    await abrirFormulario(lugar)
    await pelaJanela(page, loja)
    await disse(lugar, CONFIRA)
    Object.assign(loja, { pedido: 'p2', pagamentos: [] })
    await itemNovo(page, loja, 80)
    assert.equal(await lugar.getByText(CONFIRA).count(), 0, 'nada entrou no pedido novo')
  })
  cena(`barra a ${largura} px, a conversa passa a outro pedido com o formulário aberto: nenhum pagamento entrou no novo`, 'barra', largura, altura, async ({ page, loja, lugar }) => {
    await pelaJanela(page, loja)
    await abrirFormulario(lugar)
    Object.assign(loja, { pedido: 'p2', pagamentos: [] })
    await itemNovo(page, loja, 80)
    assert.equal(await daBarra(page).count(), 0, 'o formulário era do pedido anterior')
    assert.equal(await lugar.getByText(CONFIRA).count(), 0, 'nada entrou no pedido novo')
  })
  cena(`barra a ${largura} px, a conversa passa a outro pedido com o envio da janela no ar: o formulário do novo fica`, 'barra', largura, altura, async ({ page, loja, lugar }) => {
    const janela = await abrirLugar.janela(page)
    loja.segurar = true
    await registrar(janela, '100')
    await ate(() => loja.soltar, 'o envio saiu')
    await fecharJanela(janela)
    loja.pedido = 'p2'
    await itemNovo(page, loja, 80)
    await abrirFormulario(lugar)
    Object.assign(loja, { segurar: false, total: 100, aoGravar: () => Object.assign(loja, { total: 80, pagamentos: [] }) }) // o que entra é do anterior
    loja.soltar()
    await page.getByText(/foi registrado no pedido anterior/).first().waitFor()
    assert.equal(await daBarra(page).count(), 1, 'o pagamento era do pedido anterior')
    assert.equal(await lugar.getByText(CONFIRA).count(), 0, 'nada entrou no pedido novo')
  })
  cena(`barra a ${largura} px, a etapa avança depois do aviso: a frase sai`, 'barra', largura, altura, async ({ page, loja, lugar }) => {
    await abrirFormulario(lugar)
    await pelaJanela(page, loja, '20')
    await disse(lugar, CONFIRA)
    await lugar.getByRole('button', { name: 'Saiu para entrega', exact: true }).click()
    await lugar.getByText(CONFIRA).waitFor({ state: 'detached' })
  }, (loja) => {
    loja.receber('Dona de teste', 50, 'pix')
    Object.assign(loja, { status: 'pronto', statusNaLista: 'pronto', cobranca: { ...loja.cobranca, valor: 50 } })
  })
}

const total = cenas.length
assert.ok(total, `sem cenas na parte ${PARTE}`)
try {
  await Promise.all(Array.from({ length: 4 }, async () => { for (let proxima = cenas.shift(); proxima; proxima = cenas.shift()) await proxima() }))
} finally { await browser.close() }
if (erros.length) console.log(`FALHA erro na página: ${[...new Set(erros)].join(' | ')}`)
console.log(`\nprova-4136-pagamento-navegador (${PARTE}): ${total - falhas.length} ok, ${falhas.length + (erros.length ? 1 : 0)} falha(s)`)
process.exit(falhas.length || erros.length ? 1 : 0)
