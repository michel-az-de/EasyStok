// #4124, Caixa do dia: cada falha diz o que não foi feito, ao lado de quem pediu, e o botão parado diz o que falta.
// Chromium, Console real, HTTP controlado: nada sai para API real.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4124-caixa-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
import { massaDoCaixa } from './apoio-3574-massa-caixa.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4124')
mkdirSync(pasta, { recursive: true })

const hoje = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' }).format(new Date())
const massa = massaDoCaixa(hoje)
const acoes = Object.fromEntries(['visualizarContasPagar', 'visualizarContasReceber', 'gerenciarCaixa', 'verFechamentosLegados'].map((n) => [n, true]))
const RECUSA = 'O caixa de hoje já foi fechado.'
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const RECUSADO = { status: 409, json: { error: { code: 'VALIDATION_ERROR', message: RECUSA } } }
const GENERICA = /Erro interno|Não deu certo|CorrelationId/
const AQUI = 'O que você digitou continua aqui.'

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrir(largura, hash, ajuste) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3 * 86400000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  const mock = { falha: {}, dia: (d) => d, ...ajuste }
  await contexto.route((url) => url.pathname.startsWith('/api/'), (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    const ok = (data) => route.fulfill({ json: { data, meta: {} } })
    const responder = (chave, data) => (mock.falha[chave] ? route.fulfill(mock.falha[chave]) : ok(data))
    if (req.method() !== 'GET') { mock.aoGravar?.(); return route.fulfill(mock.falha.escrita ?? RECUSADO) }
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'financeiro', liberado: true }], acoes })
    if (path === '/api/caixa/dia') {
      const data = url.searchParams.get('data') ?? hoje
      return data === hoje ? responder('dia', mock.dia(massa.dia(data))) : responder('anteriores', massa.dia(data))
    }
    if (path === '/api/caixa/fechamentos') return responder('dia', massa.fechamentos)
    if (/fechamentos/.test(path)) return responder('legados', [])
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(8000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.clock.setFixedTime(new Date(massa.relogio))
  await page.goto(`${URL_CONSOLE}/${hash}`, { timeout: 60000 })
  return { contexto, page, mock }
}
let feitos = 0
const caso = async (nome, largura, fn, { hash = '#/m/financeiro/caixa', ...ajuste } = {}) => {
  const cena = await abrir(largura, hash, ajuste)
  try {
    await fn(cena)
    assert.equal(await cena.page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false, 'sem rolagem lateral')
    await cena.page.screenshot({ path: `${pasta}/caixa-${largura}-${++feitos}.png` })
    console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 420)
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${motivo}`)
    await cena.page.screenshot({ path: `${pasta}/caixa-falha-${largura}-${falhas.length}.png` }).catch(() => {})
  } finally { await cena.contexto.close() }
}
// Um alerta só na tela, com a frase exata, e nenhuma frase genérica.
async function alerta(page, onde, texto) {
  const alvo = onde.getByRole('alert').filter({ hasText: texto.slice(0, 25) }).first()
  await alvo.waitFor()
  assert.equal((await alvo.evaluate((el) => (el.querySelector('p') ?? el).firstChild?.textContent ?? '')).trim(), texto)
  assert.equal(await page.getByRole('alert').filter({ hasText: texto.slice(0, 25) }).count(), 1, 'um aviso só')
  assert.doesNotMatch(await page.locator('body').innerText(), GENERICA, 'sem frase genérica na mesma tela')
}
const cena_foto = (onde, nome) => onde.screenshot({ path: `${pasta}/caixa-${nome}-${onde.page().viewportSize().width}.png` })
const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
const texto = (onde, t) => onde.getByText(t, { exact: true })
const semAbertura = (d) => ({ ...d, aberto: false, fechado: false, fechamento: null })
const abrirLancamento = async (page) => { await botao(page, 'Lançamento').click(); return page.getByRole('dialog') }
const preencher = async (dialogo) => {
  await dialogo.getByRole('button', { name: 'Despesa' }).click()
  await dialogo.getByLabel('Valor', { exact: true }).pressSequentially('1000')
  await dialogo.getByLabel('Descrição (obrigatória na saída)').fill('Gelo')
}

try {
  // Em 390 px roda a prova-4124-caixa-celular-navegador.mjs, noutro processo: o teto do rodar-provas.mjs é de 180 s por arquivo.
  for (const largura of [Number(process.env.LARGURA_4124 ?? 1440)]) {
    await caso('F07 a falha do estorno fica no quadro do estorno', largura, async ({ page, mock }) => {
      await page.getByRole('button', { name: /^Mais opções de / }).first().click()
      await page.getByRole('menuitem', { name: 'Estornar' }).click()
      const quadro = page.locator('li', { has: page.getByLabel('Motivo do estorno') })
      await quadro.getByLabel('Motivo do estorno').fill('Lançado errado')
      await botao(quadro, 'Confirmar estorno').click()
      await alerta(page, quadro, `O lançamento não foi estornado. ${RECUSA}`)
      assert.deepEqual(await quadro.getByRole('alert').evaluate((el) => {
        const regua = document.createElement('i'); regua.style.color = 'var(--erro)'; el.after(regua)
        const { color, backgroundColor } = getComputedStyle(el), erro = getComputedStyle(regua).color; regua.remove()
        return [color === erro, backgroundColor]
      }), [true, 'rgba(0, 0, 0, 0)'], 'a falha do estorno tem a cor de erro')
      mock.falha.escrita = INTERNO
      await botao(quadro, 'Confirmar estorno').click()
      await alerta(page, quadro, 'Não deu para saber se o lançamento foi estornado. Pode tentar de novo: não vai duplicar.')
      await botao(quadro, 'Manter lançamento').click()
      assert.equal(await page.getByRole('alert').filter({ hasText: 'estornado' }).count(), 0)
    })
    await caso('F08 o lançamento que falha é avisado no formulário', largura, async ({ page, mock }) => {
      const dialogo = await abrirLancamento(page)
      await preencher(dialogo)
      await botao(dialogo, 'Lançar saída').click()
      await alerta(page, dialogo, `O lançamento não foi salvo. ${RECUSA} ${AQUI}`)
      mock.falha.escrita = INTERNO
      await botao(dialogo, 'Lançar saída').click()
      // A chave do lançamento vence em 2 minutos (chaveDeEnvio.js): repetir depois pode duplicar, então a tela não promete.
      await alerta(page, dialogo, 'Não deu para saber se o lançamento foi salvo. Confira em Lançamentos antes de repetir.')
    })
    // "Confira" só vale com a lista de agora: o lançamento que entrou sem resposta aparece atrás do aviso.
    await caso('F08 sem resposta, a tela relê o caixa e mostra o que entrou', largura, async ({ page, mock }) => {
      const gelo = { id: 'mov-gelo', tipo: 'saida', valor: 10, categoria: 'Despesa', metodo: 'dinheiro', descricao: 'Gelo da prova', dataMovimento: massa.relogio, registradoPorNome: 'Dona de teste' }
      mock.falha.escrita = INTERNO
      mock.aoGravar = () => { mock.dia = (d) => ({ ...d, movimentos: [...d.movimentos, gelo] }) }
      const dialogo = await abrirLancamento(page)
      await preencher(dialogo)
      await botao(dialogo, 'Lançar saída').click()
      await alerta(page, dialogo, 'Não deu para saber se o lançamento foi salvo. Confira em Lançamentos antes de repetir.')
      await page.locator('li', { hasText: 'Gelo da prova' }).waitFor()
      assert.equal(await dialogo.getByLabel('Descrição (obrigatória na saída)').inputValue(), 'Gelo', 'o digitado continua')
    })
    await caso('F08 o caixa que não abriu é avisado no bloco de abrir', largura, async ({ page }) => {
      await botao(page, 'Abrir o caixa').click()
      // Saldo longe da sugestão pede o segundo toque (#1990).
      const confirmar = page.getByRole('button', { name: /^Confirmar/ })
      if (await confirmar.count()) await confirmar.click()
      await alerta(page, page, `O caixa não foi aberto. ${RECUSA} ${AQUI}`)
    }, { dia: semAbertura })
    // O caixa abriu sozinho no primeiro pagamento: o que falhou foi a conferência, não a abertura.
    await caso('F08 a abertura que não foi confirmada não diz que o caixa está fechado', largura, async ({ page, mock }) => {
      await page.getByPlaceholder('Digite o que contou').pressSequentially('10000')
      await botao(page, 'Confirmar abertura').click()
      await alerta(page, page, `A abertura não foi confirmada. ${RECUSA} ${AQUI}`)
      mock.falha.escrita = INTERNO
      await botao(page, 'Confirmar abertura').click()
      await alerta(page, page, 'Não deu para saber se a abertura foi confirmada. Confira antes de repetir.')
    }, { dia: (d) => ({ ...d, aberturaAConfirmar: true }) })
    await caso('F08 e F10 fechar: botão explica e a falha fica no modal', largura, async ({ page, mock }) => {
      if (largura > 640) await botao(page, 'Fechar o caixa').click()
      else {
        await botao(page, 'Mais opções da tela').click()
        await botao(page.getByRole('dialog', { name: 'Mais opções da tela' }), 'Fechar o caixa').click()
      }
      const dialogo = page.getByRole('dialog')
      // #4133: os R$ 10.000,00 contados são diferença grande, e a tela pergunta antes de gravar.
      const fecharMesmoAssim = async (d) => { await botao(d, 'Fechar o caixa').click(); await botao(d, 'Fechar mesmo assim').click() }
      await texto(dialogo, 'Conte o dinheiro e digite o valor.').waitFor()
      await cena_foto(dialogo, 'f10')
      await dialogo.getByPlaceholder('Digite o que contou').pressSequentially('10000')
      assert.equal(await texto(dialogo, 'Conte o dinheiro e digite o valor.').count(), 0)
      await fecharMesmoAssim(dialogo)
      await alerta(page, dialogo, `O caixa não foi fechado. ${RECUSA} ${AQUI}`)
      // Cada tentativa relê o caixa antes de gravar: repetir não fecha duas vezes.
      mock.falha.escrita = INTERNO
      await fecharMesmoAssim(dialogo)
      await alerta(page, dialogo, 'Não deu para saber se o caixa foi fechado. Pode tentar de novo: não vai duplicar.')
    })
    await caso('F11 o lançamento diz só o que falta', largura, async ({ page }) => {
      const dialogo = await abrirLancamento(page)
      await texto(dialogo, 'Falta: categoria, valor e descrição.').waitFor()
      await cena_foto(dialogo, 'f11')
      await dialogo.getByRole('button', { name: 'Despesa' }).click()
      await texto(dialogo, 'Falta: valor e descrição.').waitFor()
      await dialogo.getByLabel('Valor', { exact: true }).pressSequentially('1000')
      await texto(dialogo, 'Falta: descrição.').waitFor()
      await dialogo.getByLabel('Descrição (obrigatória na saída)').fill('Gelo')
      assert.equal(await dialogo.getByText(/^Falta:/).count(), 0)
    })
    await caso('F14 resultado negativo diz que saiu mais do que entrou', largura, async ({ page }) => {
      await texto(page, 'Saiu mais do que entrou').waitFor()
      assert.equal(await page.getByText('do que entrou ficou').count(), 0)
    }, { dia: (d) => ({ ...d, movimentos: [...d.movimentos, { id: '99999999-0000-4000-8000-000000000001', tipo: 'saida', valor: 99999, categoria: 'Despesa', metodo: 'dinheiro', descricao: 'Forno', dataMovimento: `${hoje}T12:00:00Z`, registradoPorNome: 'Pessoa de teste' }], totalSaidasExtras: 99999 }) })
    await caso('F16 uma linha explica sangria, despesa e suprimento', largura, async ({ page }) => {
      const dialogo = await abrirLancamento(page)
      await texto(dialogo, 'Sangria: tirar dinheiro para guardar. Despesa: pagar um gasto.').waitFor()
      await dialogo.getByRole('radio', { name: 'Entrada' }).click()
      await texto(dialogo, 'Suprimento: pôr troco.').waitFor()
      assert.equal(await dialogo.getByText('Sangria:').count(), 0)
    })
    await caso('F21 o caixa que não carregou repete a leitura', largura, async ({ page, mock }) => {
      const aviso = page.getByRole('alert').filter({ hasText: 'O caixa não carregou.' })
      await aviso.waitFor()
      assert.doesNotMatch(await page.locator('body').innerText(), GENERICA)
      mock.falha.dia = null
      await botao(aviso, 'Tentar de novo').click()
      await botao(page, 'Lançamento').waitFor()
      assert.equal(await aviso.count(), 0)
    }, { falha: { dia: INTERNO } })
    await caso('F21 os dias anteriores que não carregaram', largura, async ({ page, mock }) => {
      await alerta(page, page, 'Os dias anteriores não carregaram.')
      mock.falha.anteriores = null
      await botao(page.getByRole('alert'), 'Tentar de novo').click()
      await page.getByRole('alert').filter({ hasText: 'dias anteriores' }).waitFor({ state: 'detached' })
    }, { falha: { anteriores: INTERNO } })
    await caso('F21 os fechamentos antigos que não carregaram', largura, async ({ page, mock }) => {
      await alerta(page, page, `Os fechamentos antigos não carregaram. ${RECUSA}`)
      mock.falha.legados = null
      await botao(page.getByRole('alert'), 'Tentar de novo').click()
      await texto(page, 'Nenhum fechamento do aparelho').waitFor()
    }, { hash: '#/m/financeiro/fechamentos-legados', falha: { legados: RECUSADO } })
  }
} finally { await browser.close() }
assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
if (falhas.length) { console.error(`${falhas.length} caso(s) com falha. Capturas em ${pasta}`); process.exit(1) }
console.log('Prova #4124 (caixa) no navegador: tudo ok')
