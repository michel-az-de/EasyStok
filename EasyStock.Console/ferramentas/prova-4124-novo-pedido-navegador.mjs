// #4124: as falhas do Novo pedido dizem o que não aconteceu e têm saída (itens P06, P07, P15, P18 e P19).
// Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_TEST_URL=http://127.0.0.1:5735 node ferramentas/prova-4124-novo-pedido-navegador.mjs
import assert from 'node:assert/strict'
import { abrir, ate, browser, erros, falhas, PRINTS } from './apoio-3537-formulario.mjs'

// Os corpos que a API manda de verdade (GlobalExceptionHandler e DataValidation).
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const recusado = (message) => ({ status: 400, json: { error: { code: 'VALIDATION_ERROR', message } } })
const GENERICA = /Erro interno|Não deu certo|CorrelationId/

// O teto do rodar-provas.mjs é de 180 s por arquivo: P15, P18 e P19 rodam na prova-4124-novo-pedido-busca-navegador.mjs, noutro processo.
const PARTES = { registrar: /^P0[67] /, busca: /^P1[589] / }
const PARTE = process.env.PARTE_4124 ?? 'registrar'
async function caso(nome, largura, fn, opcoes = {}) {
  assert.equal(Object.values(PARTES).filter((parte) => parte.test(nome)).length, 1, `${nome}: cada caso roda em uma parte, e só uma`)
  if (!PARTES[PARTE].test(nome)) return
  const a = await abrir({ viewport: { width: largura, height: largura < 700 ? 844 : 900 }, ...opcoes })
  try { await fn(a); console.log(`ok    ${largura} ${nome}`) } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 420)
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${motivo}`)
    await a.page.screenshot({ path: `${PRINTS}/4124-novo-pedido-${PARTE}-${falhas.length}.png` }).catch(() => {})
  } finally { await a.contexto.close() }
}
// `erro` é a resposta da vez; sem ela, a rota do apoio responde.
async function simular(page, rota) {
  const vez = { erro: null, pedidas: [] }
  await page.route(rota, (route) => { vez.pedidas.push(route.request().url()); return vez.erro ? route.fulfill(vez.erro) : route.fallback() })
  return vez
}
// O texto do aviso, inteiro, uma vez só, sem a frase genérica ao lado, e cabendo na largura.
async function aviso(janela, texto) {
  const alvo = janela.getByRole('alert').filter({ hasText: texto.slice(0, 30) })
  await alvo.first().waitFor()
  assert.equal(await alvo.count(), 1, 'um aviso só')
  const lido = await alvo.evaluate((el) => (el.querySelector('p') ?? el).textContent.trim())
  assert.equal(lido, texto)
  assert.doesNotMatch(await janela.innerText(), GENERICA, 'sem frase genérica na janela')
  assert.ok(await alvo.evaluate((el) => { const r = el.getBoundingClientRect(); return r.left >= 0 && r.right <= innerWidth }), 'o aviso cabe na largura')
  assert.ok(await janela.page().evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'sem rolagem lateral')
  await janela.page().screenshot({ path: `${PRINTS}/4124-novo-pedido-aviso-${await janela.page().evaluate(() => innerWidth)}-${texto.slice(0, 12).trim()}.png` })
  return alvo
}
const tentar = (onde) => onde.getByRole('button', { name: 'Tentar de novo', exact: true })

for (const largura of [1440, 390]) {
  await caso('P06 a recusa do Registrar diz que o pedido não foi registrado', largura, async (a) => {
    await a.abrirSemCliente()
    await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
    const janela = a.regiaoDoPedido
    const entrega = await a.montar(janela)
    await entrega.getByText('Link de pagamento (Pix ou cartão)').click()
    a.mock.falharGerar = true
    await janela.getByRole('button', { name: /^Registrar/ }).click()
    await aviso(janela, 'O pedido não foi registrado. Pedido recusado nesta prova. O que você montou continua aqui.')
  })

  await caso('P06 cadastro que não salvou: diz o que houve com os dois, sem afirmar o que não sabe', largura, async (a) => {
    const vez = { erro: null }
    await a.page.route(/\/api\/clientes\/cli-0$/, (route) => (route.request().method() === 'PATCH' ? route.fulfill(vez.erro) : route.fallback()))
    await a.abrirSemCliente()
    await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
    const janela = a.regiaoDoPedido
    const entrega = await a.montar(janela)
    await entrega.getByText('Link de pagamento (Pix ou cartão)').click()
    await janela.getByRole('textbox', { name: 'E-mail' }).fill('ana@exemplo.test')
    for (const [erro, dito] of [
      [recusado('E-mail inválido.'), 'O pedido não foi registrado. O cadastro não foi salvo. E-mail inválido. O que você montou continua aqui.'],
      [INTERNO, 'O pedido não foi registrado. Não deu para saber se o cadastro foi salvo. Pode tentar de novo: não vai duplicar. O que você montou continua aqui.'],
    ]) {
      vez.erro = erro
      await janela.getByRole('button', { name: /^Registrar/ }).click()
      await janela.getByRole('alert').filter({ hasText: dito }).waitFor()
      await aviso(janela, dito)
    }
  })

  await caso('P07 o cardápio que não carregou diz isso e volta no Tentar de novo', largura, async (a) => {
    const rota = await simular(a.page, '**/api/atendimento/comanda/cardapio**')
    rota.erro = INTERNO
    await a.page.reload({ timeout: 60000 })
    await a.abrirSemCliente()
    const janela = a.aberto('Novo pedido')
    const menu = janela.getByRole('region', { name: 'Cardápio do dia', exact: true })
    const falhou = await aviso(menu, 'O cardápio não carregou.')
    assert.doesNotMatch(await a.page.locator('body').innerText(), /Cardápio: |Não deu certo/, 'nem a faixa da página repete a frase antiga')
    const antes = rota.pedidas.length
    await tentar(falhou).click()
    await ate(() => rota.pedidas.length > antes, 'a releitura do cardápio')
    await a.page.waitForTimeout(500)
    assert.equal(await janela.getByText(/Cardápio: |Erro interno|Não deu certo/).count(), 0, 'a repetição que falha não soma outro aviso')
    rota.erro = null
    await tentar(falhou).click()
    await menu.getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor()
    assert.equal(await menu.getByRole('alert').count(), 0, 'o aviso sai quando carrega')
  })

  await caso('P15 sem vaga e sem data: fala dos próximos dias; com data: fala do dia', largura, async (a) => {
    await a.abrirSemCliente()
    const janela = a.aberto('Novo pedido')
    await janela.getByText('Nenhuma janela com vaga nos próximos dias para estes itens.', { exact: true }).waitFor()
    await janela.getByLabel('Ver janelas do dia').fill(new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' }))
    await janela.getByText('Nenhuma janela com vaga neste dia para estes itens. Tente outra data.', { exact: true }).waitFor()
    assert.equal(await janela.getByText(/Para abrir vagas/).count(), 0, 'quem não abre a tela de janelas não é mandado a ela')
  }, { janelas: [] })

  await caso('P15 quem abre a tela de janelas lê onde abrir vagas', largura, async (a) => {
    await a.page.route('**/api/auth/me/modulos', (route) => route.fulfill({ json: { data: { modulos: ['atendimento', 'cadastros', 'entregas'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true, ajustarEntrega: true } } } }))
    await a.page.reload({ timeout: 60000 })
    await a.abrirSemCliente()
    const janela = a.aberto('Novo pedido')
    await janela.getByText('Nenhuma janela com vaga nos próximos dias para estes itens. Para abrir vagas: Entregas, Janelas de entrega.', { exact: true }).waitFor()
    assert.equal(await janela.getByRole('link', { name: /Janelas de entrega/ }).count(), 0, 'é texto, não link')
  }, { janelas: [] })

  await caso('P18 a busca que falha diz que os clientes não carregaram e repete a mesma busca', largura, async (a) => {
    const rota = await simular(a.page, '**/api/clientes/buscar**')
    await a.abrirSemCliente()
    const cliente = a.aberto('Novo pedido').getByRole('region', { name: 'Cliente do pedido' })
    rota.erro = recusado('Busca recusada nesta prova.')
    await cliente.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
    await aviso(cliente, 'Os clientes não carregaram. Busca recusada nesta prova.')
    rota.erro = INTERNO
    await cliente.getByRole('combobox', { name: 'Buscar cliente' }).fill('paula')
    const falhou = await aviso(cliente, 'Os clientes não carregaram.')
    rota.erro = null
    const antes = rota.pedidas.length
    await tentar(falhou).click()
    await ate(() => rota.pedidas.length > antes, 'a repetição da busca')
    assert.equal(rota.pedidas.at(-1), rota.pedidas[antes - 1], 'a mesma busca')
    await falhou.waitFor({ state: 'detached' })
  })

  await caso('P19 o cadastro que falha diz isso e volta no Tentar de novo', largura, async (a) => {
    const rota = await simular(a.page, /\/api\/clientes\/cli-0(\?|$)/)
    // A falha começa depois que o pedido abre: antes disso o cadastro também é lido para abrir.
    await a.page.route('**/api/atendimento/conversas/do-cliente', (route) => { rota.erro = INTERNO; return route.fallback() })
    await a.abrirSemCliente()
    await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
    const cliente = a.regiaoDoPedido.getByRole('region', { name: 'Cliente do pedido' })
    const falhou = await aviso(cliente, 'O cadastro do cliente não carregou.')
    rota.erro = null
    await tentar(falhou).click()
    await falhou.waitFor({ state: 'detached' })
    await a.page.waitForFunction(() => [...document.querySelectorAll('input')].some((i) => i.value === 'Ana Paula'))
  })
}
await browser.close()
assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
if (falhas.length) { console.error(`${falhas.length} caso(s) com falha. Capturas em ${PRINTS}`); process.exit(1) }
console.log('Prova #4124 (novo pedido) no navegador: tudo ok')
