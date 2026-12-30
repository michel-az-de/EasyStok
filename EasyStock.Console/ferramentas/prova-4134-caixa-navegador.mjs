// #4134, Caixa do dia e "Abrir a loja": a janela fecha só o caixa que mostrou, diz quando outra pessoa já
// fechou, confere o que houve quando a resposta se perde e nunca repete a gravação sozinha.
// Chromium, Console real, HTTP controlado: nada sai para API real.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4134-caixa-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4134')
mkdirSync(pasta, { recursive: true })

const fuso = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' })
const hoje = fuso.format(new Date())
const ontem = fuso.format(new Date(Date.parse(`${hoje}T12:00:00-03:00`) - 2 * 86400000))
const diaMes = (d) => `${d.slice(8)}/${d.slice(5, 7)}`
const agora = `${hoje}T17:40:00-03:00`
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const DA_DATA = 'A data informada não corresponde à sessão de caixa aberta.'
const acoes = { gerenciarCaixa: true, controlarLoja: true, editarAtendimento: true }

const fechadoPor = (data, valorContado) => ({ id: `f-${data}`, data, valorContado, fechadoPorNome: 'Bruno Lima', fechadoEm: `${hoje}T18:00:00-03:00`, saldoInicial: 100, saldoFinal: 100 })
// A frase de "outra pessoa fechou" traz o valor que ficou gravado, quando há um.
const gravado = (quem, valor) => `${quem} já foi fechado às 18:00 por Bruno Lima${valor == null ? '' : `, com R$ ${valor},00 na gaveta`}. A sua contagem não foi gravada.`
const outro = (valor) => gravado('Este caixa', valor)
const outroDeOntem = (valor) => gravado(`O caixa de ${diaMes(ontem)}`, valor)
const DUVIDA = 'Este caixa foi fechado. Confira o valor contado.'
const MEU = 'Caixa fechado com R$ 100,00 na gaveta.'
const MEU_DE_ONTEM = `Caixa de ${diaMes(ontem)} fechado com R$ 100,00 na gaveta.`
const amanha = fuso.format(new Date(Date.parse(`${hoje}T12:00:00-03:00`) + 86400000))

// O caixa de mentira: `sessao` é a data do caixa aberto e `fechamentos`, o que já foi fechado.
function servidor(sessao) {
  const s = { sessao, fechamentos: {}, posts: [], caiuALeitura: false, trava: null, aoFechar: null, movimentos: [], hoje, caiuAData: null }
  s.fechar = (data, valor) => { s.fechamentos[data] = fechadoPor(data, valor); if (s.sessao === data) s.sessao = null }
  s.dia = (data) => {
    const base = { data, saldoInicial: 0, saldoEsperado: 0, aberto: false, fechado: false, fechamento: null, movimentos: [], linhasExtras: [] }
    if (data === s.hoje && s.sessao) {
      const antigo = s.sessao !== s.hoje
      return { ...base, saldoInicial: 100, saldoEsperado: 100, aberto: true, aberturaPendenteCrossDay: antigo, abertoDesde: s.sessao, movimentos: s.movimentos, aberturaAConfirmar: s.aConfirmar }
    }
    const f = s.fechamentos[data]
    return f ? { ...base, saldoInicial: 100, saldoEsperado: 100, fechado: true, fechamento: f } : base
  }
  return s
}

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrir(largura, s) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3 * 86400000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { nome: 'Dona de teste', papel: 'Owner' } })))
  await contexto.route((url) => url.pathname.startsWith('/api/'), async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    const ok = (data) => route.fulfill({ json: { data, meta: {} } })
    if (req.method() !== 'GET') {
      if (path !== '/api/caixa/fechar') return ok({})
      const corpo = req.postDataJSON()
      s.posts.push(corpo)
      if (s.aoFechar) return s.aoFechar(route, corpo, ok)
      s.fechar(corpo.data ?? s.sessao, corpo.valorContado)
      return ok(s.fechamentos[corpo.data] ?? null)
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['financeiro', 'atendimento'].map((id) => ({ id, liberado: true })), acoes })
    if (path === '/api/atendimento/expediente') return ok({ horarios: [{ diaDaSemana: 1, abre: '08:00:00', fecha: '18:00:00' }], controleManual: 'ForcarFechada', mensagemLojaFechada: '' })
    if (path.startsWith('/api/caixa/') && s.caiuALeitura) return route.abort()
    if (path === '/api/caixa/dia' && s.caiuAData && url.searchParams.get('data') === s.caiuAData) return route.abort()
    if (path === '/api/caixa/dia' && s.trava) await s.trava
    if (path === '/api/caixa/dia') return ok(s.dia(url.searchParams.get('data') ?? s.hoje))
    if (path === '/api/caixa/fechamentos') return ok(Object.values(s.fechamentos))
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.clock.setFixedTime(new Date(agora))
  await page.goto(`${URL_CONSOLE}/#/m/financeiro/caixa`, { timeout: 60000 })
  return { contexto, page }
}

let feitos = 0
// O teto do rodar-provas.mjs é de 180 s por arquivo: cada parte roda num processo próprio, e as prova-4134-caixa-<parte>-navegador.mjs só escolhem qual.
const PARTES = { janela: /^(?!.*Abrir a loja)(?!(?:K[457]|C\d|E\d) )/, correcoes: /^(?!.*Abrir a loja)(?:C\d|E\d) /, resposta: /^(?!.*Abrir a loja)K[457] /, loja: /Abrir a loja/ }
const PARTE = process.env.PARTE_4134 ?? 'janela'
const caso = async (nome, fn, { sessao = hoje, largura = 1440 } = {}) => {
  assert.equal(Object.values(PARTES).filter((parte) => parte.test(nome)).length, 1, `${nome}: cada caso roda em uma parte, e só uma`)
  if (!PARTES[PARTE].test(nome)) return
  const s = servidor(sessao)
  const { contexto, page } = await abrir(largura, s)
  try {
    await fn({ page, s })
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false, 'sem rolagem lateral')
    console.log(`ok    ${nome}`); feitos++
  } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 420)
    falhas.push(nome); console.log(`FALHA ${nome}\n      ${motivo}`)
    await page.screenshot({ path: `${pasta}/falha-${falhas.length}.png` }).catch(() => {})
  } finally { await contexto.close() }
}

const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
// A leitura automática: a mesma da volta para a aba.
const releSozinha = (page) => page.evaluate(() => window.dispatchEvent(new Event('focus')))
const respiro = (page) => page.waitForTimeout(400)
async function janela(page, valor, antigo = false) {
  await botao(page, antigo ? `Fechar o caixa de ${diaMes(ontem)}` : 'Fechar o caixa').click()
  const d = page.getByRole('dialog')
  if (valor) await d.getByLabel(/contou/).pressSequentially(valor)
  return d
}
async function abrirALoja(page, valor, campo = /contou/) {
  await page.evaluate(() => { location.hash = '#/m/atendimento' })
  await page.getByRole('switch').first().click()
  const d = page.getByRole('dialog')
  await d.getByLabel(campo).pressSequentially(valor)
  return d
}
const fecharNaLoja = (d) => botao(d, `Fechar o caixa de ${diaMes(ontem)}`)
const confirmar = (d) => botao(d, 'Fechar o caixa').click()
async function desfecho(d, frase) {
  await d.getByRole('alert').filter({ hasText: frase }).waitFor()
  assert.equal((await d.getByRole('alert').innerText()).replace(/\s+/g, ' ').trim(), frase)
  assert.equal(await d.getByLabel(/contou/).count(), 0, 'o formulário sai')
  assert.equal(await botao(d, 'Fechar o caixa').count(), 0)
}
async function verOCaixa(page, d) {
  await botao(d, 'Ver o caixa').click()
  await d.waitFor({ state: 'detached' })
}
const semDialogo = (page) => page.getByRole('dialog').waitFor({ state: 'detached' })
const aviso = (page, t) => page.getByRole('status').filter({ hasText: t }).first().waitFor()
// À vista de verdade: nada (a janela, o fundo dela) por cima do meio da frase.
async function aVista(onde) {
  await onde.waitFor()
  await onde.scrollIntoViewIfNeeded()
  assert.equal(await onde.evaluate((el) => { const r = el.getBoundingClientRect(); return el.contains(document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)) }), true, 'a frase fica à vista')
}

try {
  for (const [rotulo, sessao] of [['hoje', hoje], ['ontem', ontem]]) {
    const antigo = sessao !== hoje
    const frase = antigo ? outroDeOntem(100) : outro(100)
    await caso(`K4 outro aparelho fecha o caixa de ${rotulo} antes de eu confirmar`, async ({ page, s }) => {
      const d = await janela(page, '100', antigo)
      s.fechar(sessao, 100)
      await confirmar(d)
      await desfecho(d, frase)
      await verOCaixa(page, d)
      assert.equal(s.posts.length, 0)
    }, { sessao })
  }
  await caso('K2 o caixa troca com a janela parada: o de ontem não fecha o de hoje', async ({ page, s }) => {
    const d = await janela(page, '100', true)
    s.fechar(ontem, 100); s.sessao = hoje
    await releSozinha(page)
    await desfecho(d, outroDeOntem(100))
    await page.keyboard.press('Escape')
    await semDialogo(page)
    assert.equal(s.posts.length, 0)
  }, { sessao: ontem })
  await caso('K6 fechou: o POST leva a data e a tela avisa', async ({ page, s }) => {
    await confirmar(await janela(page, '100', true))
    await semDialogo(page)
    await aviso(page, MEU_DE_ONTEM)
    assert.deepEqual(s.posts.map((p) => [p.data, p.valorContado]), [[ontem, 100]])
  }, { sessao: ontem })
  await caso('K2 o 200 traz a contagem de outra pessoa', async ({ page, s }) => {
    s.aoFechar = (route, corpo, ok) => { s.fechar(hoje, 80); return ok(s.fechamentos[hoje]) }
    const d = await janela(page, '100')
    await confirmar(d)
    await desfecho(d, outro(80))
    assert.equal(s.posts.length, 1)
  })
  await caso('K5 resposta perdida que gravou o meu valor', async ({ page, s }) => {
    s.aoFechar = (route, corpo) => { s.fechar(hoje, corpo.valorContado); return route.abort() }
    await confirmar(await janela(page, '100'))
    await semDialogo(page)
    await aviso(page, MEU)
    assert.equal(await page.getByRole('alert').filter({ hasText: 'Não deu' }).count(), 0)
    assert.equal(s.posts.length, 1)
  })
  await caso('K5 resposta perdida que gravou outro valor', async ({ page, s }) => {
    s.aoFechar = (route) => { s.fechar(hoje, 80); return route.fulfill(INTERNO) }
    const d = await janela(page, '100')
    await confirmar(d)
    await desfecho(d, outro(80))
    assert.equal(s.posts.length, 1)
  })
  await caso('K7 resposta perdida e o fechamento sem valor é de outro', async ({ page, s }) => {
    s.aoFechar = (route) => { s.fechar(hoje, null); return route.fulfill(INTERNO) }
    const d = await janela(page, '100')
    await confirmar(d)
    await desfecho(d, outro(null))
    assert.equal(s.posts.length, 1)
  })
  await caso('K7 sem o fechamento à mão fica em dúvida e diz o dia', async ({ page, s }) => {
    s.aoFechar = (route) => { s.fechar(ontem, 100); s.sessao = hoje; s.caiuAData = ontem; return route.abort() }
    const d = await janela(page, '100', true)
    await confirmar(d)
    await desfecho(d, `O caixa de ${diaMes(ontem)} foi fechado. Confira o valor contado.`)
    assert.equal(s.posts.length, 1)
  }, { sessao: ontem })
  await caso('K5 resposta perdida que não gravou mantém a frase e o valor', async ({ page, s }) => {
    s.aoFechar = (route) => route.fulfill(INTERNO)
    const d = await janela(page, '100')
    await confirmar(d)
    await d.getByRole('alert').filter({ hasText: 'Não deu para saber se o caixa foi fechado. Pode tentar de novo' }).waitFor()
    assert.match(await d.getByLabel(/contou/).inputValue(), /100,00/)
    await respiro(page)
    assert.equal(s.posts.length, 1)
  })
  await caso('K5 com a releitura caindo, o próximo desfecho sabe que houve envio', async ({ page, s }) => {
    s.aoFechar = (route, corpo) => { s.fechar(hoje, corpo.valorContado); s.caiuALeitura = true; return route.abort() }
    const d = await janela(page, '100')
    await confirmar(d)
    await d.getByRole('alert').filter({ hasText: 'Não deu para saber se o caixa foi fechado' }).waitFor()
    assert.match(await d.getByLabel(/contou/).inputValue(), /100,00/)
    s.caiuALeitura = false
    await releSozinha(page)
    await semDialogo(page)
    await aviso(page, MEU)
    assert.equal(s.posts.length, 1)
  })
  await caso('K2 o 400 da data, com o caixa trocado, vira desfecho', async ({ page, s }) => {
    s.aoFechar = (route) => { s.fechar(ontem, 80); s.sessao = hoje; return route.fulfill({ status: 400, json: { error: { code: 'VALIDATION_ERROR', message: DA_DATA } } }) }
    const d = await janela(page, '100', true)
    await confirmar(d)
    await desfecho(d, outroDeOntem(80))
    assert.equal(s.posts.length, 1)
  }, { sessao: ontem })
  await caso('K3 Abrir a loja avisa que não reabre, relê, manda a data e confirma', async ({ page, s }) => {
    const d = await abrirALoja(page, '100')
    await d.getByText(`O caixa de ${diaMes(ontem)} não reabre depois de fechado.`, { exact: false }).waitFor()
    await fecharNaLoja(d).click()
    await aVista(d.getByRole('status').filter({ hasText: MEU_DE_ONTEM }))
    await botao(d, 'Abrir caixa e loja').waitFor()
    assert.equal(await d.getByRole('alert').filter({ hasText: 'fechado' }).count(), 0)
    assert.deepEqual(s.posts.map((p) => [p.data, p.valorContado]), [[ontem, 100]])
  }, { sessao: ontem })
  await caso('K3 Abrir a loja com a releitura caindo não desmonta nem apaga o valor', async ({ page, s }) => {
    const d = await abrirALoja(page, '100')
    s.caiuALeitura = true
    await releSozinha(page); await respiro(page)
    await fecharNaLoja(d).click()
    await d.getByRole('alert').filter({ hasText: 'Não deu para conferir o caixa agora.' }).waitFor()
    assert.match(await d.getByLabel(/contou/).inputValue(), /100,00/)
    assert.equal(s.posts.length, 0)
  }, { sessao: ontem })
  await caso('K3 Abrir a loja: fechou e a leitura seguinte caiu, o formulário sai e fica o Tentar de novo', async ({ page, s }) => {
    s.aoFechar = (route, corpo, ok) => { s.fechar(ontem, corpo.valorContado); s.caiuALeitura = true; return ok(s.fechamentos[ontem]) }
    const d = await abrirALoja(page, '100')
    await fecharNaLoja(d).click()
    await aVista(d.getByRole('status').filter({ hasText: MEU_DE_ONTEM }))
    await botao(d, 'Tentar de novo').waitFor()
    assert.equal(await fecharNaLoja(d).count(), 0)
    s.caiuALeitura = false
    await botao(d, 'Tentar de novo').click()
    await botao(d, 'Abrir caixa e loja').waitFor()
    assert.equal(s.posts.length, 1)
  }, { sessao: ontem })
  await caso('K4 Abrir a loja diz acima do passo seguinte que outra pessoa fechou', async ({ page, s }) => {
    const d = await abrirALoja(page, '100')
    s.fechar(ontem, 100)
    await releSozinha(page)
    await d.getByRole('alert').filter({ hasText: `O caixa de ${diaMes(ontem)} já foi fechado` }).waitFor()
    await botao(d, 'Abrir caixa e loja').waitFor()
    assert.equal(await botao(d, 'Ver o caixa').count(), 0)
    assert.equal(s.posts.length, 0)
  }, { sessao: ontem })
  await caso('K5 Abrir a loja com resposta perdida que gravou outro valor', async ({ page, s }) => {
    s.aoFechar = (route) => { s.fechar(ontem, 80); return route.abort() }
    const d = await abrirALoja(page, '100')
    await fecharNaLoja(d).click()
    await d.getByRole('alert').filter({ hasText: outroDeOntem(80) }).waitFor()
    await botao(d, 'Abrir caixa e loja').waitFor()
    await respiro(page)
    assert.equal(s.posts.length, 1)
  }, { sessao: ontem })
  await caso('K5 Abrir a loja com resposta perdida que não gravou fala como a janela do caixa', async ({ page, s }) => {
    s.aoFechar = (route) => route.fulfill(INTERNO)
    const d = await abrirALoja(page, '100')
    await fecharNaLoja(d).click()
    await d.getByRole('alert').filter({ hasText: 'Não deu para saber se o caixa foi fechado. Pode tentar de novo: não vai duplicar.' }).waitFor()
    assert.match(await d.getByLabel(/contou/).inputValue(), /100,00/)
    assert.equal(s.posts.length, 1)
  }, { sessao: ontem })
  await caso('K9 Abrir a loja não fecha a janela com o fechamento em curso', async ({ page, s }) => {
    s.aoFechar = async (route, corpo, ok) => { await new Promise((r) => setTimeout(r, 1200)); s.fechar(ontem, corpo.valorContado); return ok(s.fechamentos[ontem]).catch(() => {}) }
    const d = await abrirALoja(page, '100')
    await fecharNaLoja(d).click()
    await respiro(page)
    assert.equal(await botao(d, 'Cancelar').isDisabled(), true, 'Cancelar desligado')
    await page.keyboard.press('Escape')
    await botao(d, 'Fechar janela').click()
    assert.equal(await page.getByRole('dialog').count(), 1, 'a janela fica')
    await d.getByRole('status').filter({ hasText: MEU_DE_ONTEM }).waitFor()
  }, { sessao: ontem })
  await caso('K1 o botão de ontem não abre o fechamento de hoje', async ({ page, s }) => {
    await botao(page, `Fechar o caixa de ${diaMes(ontem)}`).waitFor()
    s.fechar(ontem, 80); s.sessao = hoje
    await botao(page, `Fechar o caixa de ${diaMes(ontem)}`).click()
    await desfecho(page.getByRole('dialog'), outroDeOntem(80))
    assert.equal(s.posts.length, 0)
  }, { sessao: ontem })
  await caso('K2 o desfecho leva o aviso da releitura que tinha falhado', async ({ page, s }) => {
    s.aoFechar = (route, corpo) => { s.fechar(hoje, corpo.valorContado); s.caiuALeitura = true; return route.abort() }
    const d = await janela(page, '100')
    await confirmar(d)
    await d.getByRole('alert').filter({ hasText: 'Não deu para saber' }).waitFor()
    await confirmar(d)
    await d.getByRole('alert').filter({ hasText: 'Não deu para conferir o caixa agora.' }).waitFor()
    s.caiuALeitura = false
    await releSozinha(page)
    await semDialogo(page)
    await respiro(page)
    assert.equal(await page.getByText('Não deu para conferir o caixa agora.', { exact: false }).count(), 0)
  })
  await caso('K3 valor mudado depois do envio sem resposta não vira "fechado"', async ({ page, s }) => {
    s.aoFechar = (route, corpo) => { s.fechar(hoje, corpo.valorContado); s.caiuALeitura = true; return route.abort() }
    const d = await janela(page, '100')
    await confirmar(d)
    await d.getByRole('alert').filter({ hasText: 'Não deu para saber' }).waitFor()
    await d.getByLabel(/contou/).fill('')
    await d.getByLabel(/contou/).pressSequentially('104')
    s.caiuALeitura = false
    await confirmar(d)
    await desfecho(d, outro(100))
    assert.equal(s.posts.length, 1)
  })
  await caso('K6 virada do dia: o valor fica e o POST leva a data do caixa', async ({ page, s }) => {
    const d = await janela(page, '100')
    s.hoje = amanha
    await page.clock.setFixedTime(new Date(`${amanha}T00:10:00-03:00`))
    await releSozinha(page); await respiro(page)
    assert.match(await d.getByLabel(/contou/).inputValue(), /^100/)
    await d.getByText(`O caixa de ${diaMes(hoje)}`, { exact: false }).first().waitFor()
    await confirmar(d)
    await semDialogo(page)
    assert.deepEqual(s.posts.map((p) => [p.data, p.valorContado]), [[hoje, 100]])
  })
  await caso('K8 o estorno pergunta com valor e hora', async ({ page, s }) => {
    s.movimentos = [{ id: 'm1', tipo: 'entrada', valor: 50, categoria: 'Troco', metodo: 'dinheiro', descricao: '', dataMovimento: `${hoje}T09:00:00-03:00` }]
    await releSozinha(page)
    await page.getByRole('button', { name: /^Mais opções de / }).first().click()
    await page.getByRole('menuitem', { name: 'Estornar' }).click()
    await page.getByText(/^Estornar Troco, R\$\s50,00, das 09:00\?$/).waitFor()
  })
  await caso('C1 cancelar e abrir de novo não esquece o envio sem resposta', async ({ page, s }) => {
    s.aoFechar = (route, corpo) => { s.fechar(hoje, corpo.valorContado); s.caiuALeitura = true; return route.abort() }
    const d = await janela(page, '100')
    await confirmar(d)
    await d.getByRole('alert').filter({ hasText: 'Não deu para saber' }).waitFor()
    await page.keyboard.press('Escape')
    await botao(d, 'Sair').click()
    await semDialogo(page)
    s.caiuALeitura = false
    await botao(page, 'Fechar o caixa').click()
    await aviso(page, MEU)
    assert.equal(await page.getByRole('dialog').count(), 0, 'a janela não diz que a contagem se perdeu')
    assert.equal(s.posts.length, 1)
  })
  for (const status of [400, 403]) await caso(`C2 POST recusado com ${status} não conta como envio`, async ({ page, s }) => {
    s.aoFechar = (route) => route.fulfill({ status, json: { error: { code: 'VALIDATION_ERROR', message: DA_DATA } } })
    const d = await janela(page, '100')
    await confirmar(d)
    await d.getByRole('alert').filter({ hasText: status === 400 ? DA_DATA : 'O caixa não foi fechado.' }).waitFor()
    s.fechar(hoje, 100)
    await releSozinha(page)
    await desfecho(d, outro(100))
    assert.equal(s.posts.length, 1)
  })
  await caso('C3 a frase de outra pessoa traz o valor que ficou gravado', async ({ page, s }) => {
    const d = await janela(page, '100')
    s.fechar(hoje, 80)
    await confirmar(d)
    await desfecho(d, outro(80))
    assert.equal(s.posts.length, 0)
  })
  await caso('C4 Abrir a loja: o esquecido troca de dia, o campo zera e o desfecho do anterior fica dito', async ({ page, s }) => {
    const vespera = fuso.format(new Date(Date.parse(`${hoje}T12:00:00-03:00`) - 86400000))
    const d = await abrirALoja(page, '100')
    s.fechar(ontem, 80); s.sessao = vespera
    await releSozinha(page)
    await botao(d, `Fechar o caixa de ${diaMes(vespera)}`).waitFor()
    await d.getByRole('alert').filter({ hasText: outroDeOntem(80) }).waitFor()
    assert.equal(await d.getByLabel(/contou/).inputValue(), '')
    assert.equal(s.posts.length, 0)
  }, { sessao: ontem })
  await caso('C4 Abrir a loja: com o envio no ar o botão diz Fechando o caixa', async ({ page, s }) => {
    let soltar
    s.aoFechar = async (route, corpo, ok) => { await new Promise((r) => { soltar = r }); s.fechar(ontem, corpo.valorContado); return ok(s.fechamentos[ontem]) }
    const d = await abrirALoja(page, '100')
    await fecharNaLoja(d).click()
    await botao(d, 'Fechando o caixa…').waitFor()
    assert.equal(await botao(d, 'Fechando o caixa…').isDisabled(), true)
    while (!soltar) await respiro(page)
    soltar()
    await d.getByRole('status').filter({ hasText: MEU_DE_ONTEM }).waitFor()
  }, { sessao: ontem })
  await caso('E1 K9 na aba Caixa a janela não fecha com o envio no ar, nem na releitura de antes', async ({ page, s }) => {
    let soltarLeitura, soltarPost
    s.aoFechar = async (route, corpo, ok) => { await new Promise((r) => { soltarPost = r }); s.fechar(hoje, corpo.valorContado); return ok(s.fechamentos[hoje]) }
    const d = await janela(page, '100')
    const presa = async (quando) => {
      assert.equal(await botao(d, 'Cancelar').isDisabled(), true, `${quando}: Cancelar desligado`)
      await page.keyboard.press('Escape')
      await botao(d, 'Fechar janela').click()
      await respiro(page)
      assert.equal(await page.getByRole('dialog').count(), 1, `${quando}: a janela fica`)
      assert.equal(await d.getByText('Sair sem salvar?').count(), 0, `${quando}: sem pergunta de saída`)
    }
    s.trava = new Promise((r) => { soltarLeitura = r })
    await confirmar(d)
    await presa('na releitura')
    assert.equal(s.posts.length, 0)
    s.trava = null; soltarLeitura()
    while (!soltarPost) await respiro(page)
    await presa('no POST')
    soltarPost()
    await semDialogo(page)
    await aviso(page, MEU)
  })
  await caso('E2 com a pergunta aberta, a releitura traz o caixa fechado por outra pessoa', async ({ page, s }) => {
    const d = await janela(page, '150')
    await confirmar(d)
    await botao(d, 'Fechar mesmo assim').waitFor()
    s.fechar(hoje, 80)
    await releSozinha(page)
    await desfecho(d, outro(80))
    assert.equal(await botao(d, 'Fechar mesmo assim').count(), 0, 'a pergunta sai')
    assert.equal(s.posts.length, 0)
  })
  await caso('E3 Fechar mesmo assim com o esperado mudado volta ao formulário sem gravar', async ({ page, s }) => {
    const d = await janela(page, '150')
    await confirmar(d)
    await botao(d, 'Fechar mesmo assim').waitFor()
    s.movimentos = [{ id: 'm1', tipo: 'entrada', valor: 30, categoria: 'Troco', meio: 'dinheiro', metodo: 'dinheiro', descricao: '', dataMovimento: `${hoje}T17:00:00-03:00` }]
    await botao(d, 'Fechar mesmo assim').click()
    await d.getByRole('alert').filter({ hasText: 'Entrou ou saiu dinheiro enquanto você contava.' }).waitFor()
    await botao(d, 'Fechar o caixa').waitFor()
    assert.match(await d.getByLabel(/contou/).inputValue(), /150,00/)
    assert.equal(await botao(d, 'Fechar mesmo assim').count(), 0)
    assert.equal(s.posts.length, 0)
  })
  await caso('E4 Abrir a loja: Fechar mesmo assim manda a data do caixa esquecido', async ({ page, s }) => {
    const d = await abrirALoja(page, '150')
    await fecharNaLoja(d).click()
    await botao(d, 'Fechar mesmo assim').click()
    await d.getByRole('status').filter({ hasText: `Caixa de ${diaMes(ontem)} fechado com R$ 150,00 na gaveta.` }).waitFor()
    assert.deepEqual(s.posts.map((p) => [p.data, p.valorContado]), [[ontem, 150]])
  }, { sessao: ontem })
  await caso('E5 mudar o valor com a pergunta aberta tira a pergunta', async ({ page, s }) => {
    const d = await janela(page, '150')
    await confirmar(d)
    await botao(d, 'Fechar mesmo assim').waitFor()
    await d.getByLabel(/contou/).fill('')
    await d.getByLabel(/contou/).pressSequentially('160')
    await botao(d, 'Fechar o caixa').waitFor()
    assert.equal(await botao(d, 'Fechar mesmo assim').count(), 0)
    assert.equal(s.posts.length, 0)
  })
  await caso('E6 Abrir a loja: mudar o valor com a pergunta aberta tira a pergunta', async ({ page, s }) => {
    const d = await abrirALoja(page, '150')
    await fecharNaLoja(d).click()
    await botao(d, 'Fechar mesmo assim').waitFor()
    await d.getByLabel(/contou/).fill('')
    await d.getByLabel(/contou/).pressSequentially('160')
    await fecharNaLoja(d).waitFor()
    assert.equal(await botao(d, 'Fechar mesmo assim').count(), 0)
    assert.equal(s.posts.length, 0)
  }, { sessao: ontem })
  await caso('K10 no fechar segue a frase de antes', async ({ page }) => {
    const d = await janela(page, '1')
    await d.getByText('Diferença grande: conte de novo antes de fechar.', { exact: false }).waitFor()
  })
  await caso('K10 em Abrir a loja a confirmação da abertura também fala em confirmar', async ({ page, s }) => {
    s.aConfirmar = true
    const d = await abrirALoja(page, '1', /Quanto há na gaveta agora/)
    await d.getByText('Diferença grande: conte de novo antes de confirmar.', { exact: false }).waitFor()
  })
  await caso('K10 na confirmação da abertura a frase fala em confirmar', async ({ page, s }) => {
    s.aConfirmar = true
    await releSozinha(page)
    await page.getByRole('textbox').first().pressSequentially('1')
    await page.getByText('Diferença grande: conte de novo antes de confirmar.', { exact: false }).waitFor()
  })
} finally { await browser.close() }
assert.deepEqual(erros, [], 'sem erro de página')
if (falhas.length) { console.log(`${falhas.length} falha(s), ${feitos} ok`); process.exit(1) }
console.log(`${feitos} casos ok`)
