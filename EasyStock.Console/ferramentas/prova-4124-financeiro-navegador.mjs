// #4124, Financeiro: a falha diz o que não aconteceu e dá uma saída; o que falta é dito de uma vez.
// Chromium, Console real, HTTP controlado: nada sai para API real.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4124-financeiro-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4124')
mkdirSync(pasta, { recursive: true })

const agora = new Date().toISOString()
const acoes = Object.fromEntries(['visualizarContasPagar', 'visualizarContasReceber', 'gerenciarContasPagar', 'gerenciarContasReceber', 'gerenciarCategoriasFinanceiras', 'gerenciarCentrosCusto', 'gerenciarCaixa', 'verCadastrosFinanceiros', 'verFechamentosLegados'].map((n) => [n, true]))
const parcela = () => ({ id: 'p1', numero: 1, valor: 100, saldo: 100, status: 'Pendente', dataVencimento: agora, pagamentos: [] })
const CONTA = { id: 'conta', descricao: 'Compra de embalagens', categoriaFinanceiraId: 'cat', centroCustoId: null, valorTotal: 100, totalPago: 0, pendente: 100, status: 'Aberta', dataEmissao: agora, parcelas: [parcela()] }
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const recusa = (message, status = 400) => ({ status, json: { error: { code: 'VALIDATION_ERROR', message } } })
const PROIBIDO = { status: 403, json: { error: { code: 'FORBIDDEN', message: 'Acesso negado' } } }
const SUMIU = { status: 404, json: { error: { code: 'NOT_FOUND', message: 'Recurso não encontrado.' } } }
const GENERICA = /Erro interno|Não deu certo|CorrelationId/
const AQUI = 'O que você digitou continua aqui.'
const OUTROS_DADOS = { status: 422, json: { error: { code: 'IDEMPOTENCY_PAYLOAD_MISMATCH', message: 'A chave de idempotencia ja foi usada com um corpo diferente.' } } }
const JA_SALVO = 'O envio anterior já foi salvo com outros dados. Feche e confira antes de criar outro.'

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function novaPagina(largura) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'u', nome: 'Pessoa de teste' } })))
  // `falha[chave]` é a resposta de erro da vez; sem ela, a rota responde bem. Escrita: a chave começa com o método.
  const mock = {}
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    if (metodo === 'GET' && mock.demora[path]) await (mock.demora[path].then ? mock.demora[path] : new Promise((r) => setTimeout(r, mock.demora[path])))
    const ok = (data, meta = {}) => route.fulfill({ json: { data, meta } })
    const chave = Object.keys(mock.falha).find((c) => mock.falha[c] && (metodo === 'GET' ? !c.includes(' ') && path.endsWith(c) : c.startsWith(`${metodo} `) && path.endsWith(c.split(' ')[1])))
    if (chave) return route.fulfill(mock.falha[chave])
    if (metodo !== 'GET') return ok(mock.conta)
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['financeiro'].map((id) => ({ id, liberado: true })), acoes })
    if (path === '/api/financeiro/categorias') return ok([{ id: 'cat', nome: 'Operação', tipo: 'Ambas', ativa: !mock.inativos }, ...mock.novas])
    if (path === '/api/financeiro/centros-custo') return ok([{ id: 'cc', nome: 'Cozinha', codigo: 'COZ', ativo: !mock.inativos }])
    if (path === '/api/financeiro/dashboard') return ok({ totalAVencer30dPagar: 100, totalAVencer30dReceber: 100, totalVencidoPagar: 0, totalVencidoReceber: 0, totalPagoMes: 100, totalRecebidoMes: 200, qtdContasPagarAVencer30d: 1, qtdContasReceberAVencer30d: 1 })
    if (path === '/api/financeiro/fluxo-caixa') return ok([{ inicioBucket: agora, fimBucket: agora, rotulo: 'Mês de teste', previstoPagar: 100, previstoReceber: 200, realizadoPagar: 50, realizadoReceber: 200 }])
    if (path.includes('anuncio')) return ok([{ plataforma: 'meta', campanha: 'Natal', totalPedidos: 2, valorTotal: 80, ticketMedio: 40 }])
    if (/^\/api\/contas-a-(pagar|receber)$/.test(path)) return ok(mock.vazio ? [] : [mock.conta], { total: mock.vazio ? 0 : 1 })
    if (/^\/api\/contas-a-(pagar|receber)\//.test(path)) return ok(mock.conta)
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([], { total: 0, totalCount: 0 })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(8000)
  page.on('pageerror', (e) => erros.push(e.message))
  return { contexto, page, mock }
}
// Uma página por largura: abrir o Console do zero a cada caso levava a prova para perto do teto de 180 s do CI.
const paginas = {}
const descartar = async (largura) => { await paginas[largura]?.contexto.close(); delete paginas[largura] }
async function abrir(largura, tela, { falha = {}, conta = CONTA, vazio = false, inativos = false } = {}) {
  const cena = paginas[largura] ??= await novaPagina(largura)
  Object.assign(cena.mock, { falha: { ...falha }, conta: structuredClone(conta), vazio, inativos, novas: [], demora: {} })
  // A tela vizinha no meio faz a da vez montar e ler de novo.
  await cena.page.goto(`${URL_CONSOLE}/#/m/financeiro/fechamentos-legados`, { timeout: 60000 })
  await cena.page.getByText('Nenhum fechamento do aparelho', { exact: true }).waitFor({ timeout: 60000 })
  await cena.page.goto(`${URL_CONSOLE}/#/m/financeiro/${tela}`)
  return cena
}
const caso = async (nome, largura, tela, opcoes, fn) => {
  if (process.env.SO && !new RegExp(process.env.SO).test(nome)) return
  let cena
  if (opcoes.paginaNova) await descartar(largura)
  try { cena = await abrir(largura, tela, opcoes); await fn(cena); console.log(`ok    ${largura} ${nome}`) } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 320)
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${motivo}`)
    await cena?.page.screenshot({ path: `${pasta}/falha-fin-${falhas.length}.png` }).catch(() => {})
    await descartar(largura)
  }
}
const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
// O alerta certo, uma vez só, sem frase genérica, e dentro da largura.
async function alerta(page, texto) {
  const alvo = page.getByRole('alert').filter({ hasText: texto })
  await alvo.first().waitFor()
  assert.equal(await alvo.count(), 1, `uma vez só: ${texto}`)
  assert.equal((await alvo.evaluate((el) => (el.querySelector('p') ?? el).textContent)).trim(), texto)
  assert.doesNotMatch(await page.locator('body').innerText(), GENERICA)
  assert.ok(await alvo.evaluate((el) => { const r = el.getBoundingClientRect(); return r.left >= 0 && r.right <= innerWidth && document.documentElement.scrollWidth <= innerWidth }), 'cabe na largura')
  return alvo
}
// A falha de leitura com o seu botão: repetir traz a tela de volta.
async function leitura(page, mock, chave, texto) {
  const aviso = await alerta(page, texto)
  mock.falha[chave] = null
  await botao(aviso.locator('xpath=ancestor-or-self::div[1]'), 'Tentar de novo').click()
  await aviso.waitFor({ state: 'detached' })
}
// #917: a chave que a gravação levou.
const chaveDoEnvio = async (page, fim, acao) => {
  const [pedido] = await Promise.all([page.waitForRequest((r) => r.method() === 'POST' && new URL(r.url()).pathname.endsWith(fim)), acao()])
  return pedido.headers()['idempotency-key']
}
// Passa do prazo de 2 min das chaves por corpo; a do formulário não pode vencer.
const adiantarRelogio = (page) => page.evaluate(() => { const real = Date.now.bind(Date); Date.now = () => real() + 3 * 60 * 1000 })
async function novaConta(page, { jaPaga = false } = {}) {
  await botao(page, 'Nova conta a pagar').click()
  const modal = page.getByRole('dialog', { name: 'Nova conta a pagar' })
  await modal.getByRole('textbox', { name: 'Descrição' }).fill('Gás')
  await modal.getByRole('combobox', { name: 'Categoria financeira' }).selectOption('cat')
  await modal.getByRole('textbox', { name: 'Valor total' }).fill('100')
  if (jaPaga) {
    await modal.getByRole('checkbox', { name: 'Já foi paga' }).check()
    await modal.getByRole('combobox', { name: 'Forma de pagamento' }).selectOption('pix')
  }
  await botao(modal, 'Salvar').click()
  return modal
}
const detalhe = async (page) => {
  await botao(page, 'Abrir conta Compra de embalagens').click()
  return page.getByRole('dialog', { name: 'Compra de embalagens' })
}
const RASCUNHO = { ...CONTA, status: 'Rascunho', parcelas: [parcela()] }
const PAGA = { ...CONTA, status: 'ParcialmentePaga', parcelas: [{ ...parcela(), pagamentos: [{ id: 'pg', valor: 10, metodo: 'pix', status: 'Confirmado', dataPagamento: agora }] }] }

const LEITURAS = [
  ['visao-geral', '/financeiro/dashboard', 'A visão geral não carregou.'],
  ['pagar', '/api/contas-a-pagar', 'As contas a pagar não carregaram.'],
  ['receber', '/api/contas-a-receber', 'As contas a receber não carregaram.'],
  ['extrato', '/caixa/movimentos', 'O extrato não carregou.'],
  ['relatorios', '/fluxo-caixa', 'O relatório não carregou.'],
  ['categorias', '/financeiro/categorias', 'As categorias não carregaram.'],
  ['centros-custo', '/financeiro/centros-custo', 'Os centros de custo não carregaram.'],
]
try {
  for (const largura of [1440, 390]) {
    await caso('F01 cada tela diz o que não carregou e repete a leitura', largura, 'fechamentos-legados', {}, async ({ page, mock }) => {
      for (const [tela, chave, texto] of LEITURAS) {
        mock.falha[chave] = INTERNO
        await page.goto(`${URL_CONSOLE}/#/m/financeiro/${tela}`)
        await leitura(page, mock, chave, texto)
      }
    })
    await caso('F01/F09 Relatórios: três falhas, três frases, cada uma com a sua saída', largura, 'relatorios', { falha: { '/fluxo-caixa': INTERNO, '/financeiro/categorias': INTERNO, anuncio: INTERNO, '/pedidos-por-anuncio': INTERNO, '/pedidos-por-campanha': INTERNO } }, async ({ page, mock }) => {
      await alerta(page, 'O relatório não carregou.')
      await alerta(page, 'Os pedidos por anúncio não carregaram.')
      // Cada botão fica mais perto da própria frase do que do aviso seguinte.
      const vaos = await botao(page, 'Tentar de novo').evaluateAll((bs) => bs.map((b) => {
        const { top, bottom } = b.getBoundingClientRect(), avisos = [...document.querySelectorAll('[role=alert]')].map((a) => a.getBoundingClientRect())
        return [top - Math.max(...avisos.filter((a) => a.bottom <= top).map((a) => a.bottom)), Math.min(...avisos.filter((a) => a.top >= bottom).map((a) => a.top)) - bottom]
      }))
      assert.equal(vaos.length, 3)
      for (const [dele, seguinte] of vaos) assert.ok(dele < seguinte, `botão a ${dele} px da frase dele e a ${seguinte} px da seguinte`)
      await leitura(page, mock, '/financeiro/categorias', 'As categorias e os centros de custo não carregaram.')
    })
    await caso('F01 conta que não abre e 403 sem botão', largura, 'pagar', { falha: { '/contas-a-pagar/conta': PROIBIDO } }, async ({ page }) => {
      await (largura < 700 ? page.getByRole('button', { name: 'Abrir conta Compra de embalagens' }).tap() : botao(page, 'Abrir conta Compra de embalagens').click())
      await alerta(page, 'Esta conta não abriu. Acesso negado. Peça a quem administra a loja.')
      assert.equal(await botao(page, 'Tentar de novo').count(), 0)
    })
    await caso('F01 conta que sumiu fecha a ficha e relê a lista', largura, 'pagar', { falha: { '/contas-a-pagar/conta': SUMIU } }, async ({ page }) => {
      await (largura < 700 ? page.getByRole('button', { name: 'Abrir conta Compra de embalagens' }).tap() : botao(page, 'Abrir conta Compra de embalagens').click())
      const aviso = await alerta(page, 'Esta conta não abriu.')
      assert.equal(await botao(page, 'Tentar de novo').count(), 0, 'repetir não traz de volta')
      const lista = page.waitForRequest((r) => new URL(r.url()).pathname === '/api/contas-a-pagar')
      await botao(page, 'Atualizar a lista').click()
      await lista
      await aviso.waitFor({ state: 'detached' })
      assert.equal(await page.getByRole('dialog').count(), 0, 'a ficha fecha')
    })
    await caso('F03 a conta recusada diz o que não foi salvo', largura, 'pagar', { falha: { 'POST /contas-a-pagar': recusa('Categoria financeira esta inativa.') } }, async ({ page }) => {
      await novaConta(page)
      await alerta(page, `A conta não foi salva. Esta categoria está inativa. Escolha outra. ${AQUI}`)
    })
    await caso('F15 a conta nova diz de uma vez o que falta', largura, 'pagar', {}, async ({ page }) => {
      await botao(page, 'Nova conta a pagar').click()
      await page.getByText('Falta: descrição, categoria e valor.', { exact: true }).waitFor()
    })
    await caso('F12 Visão geral diz o que fica de fora', largura, 'visao-geral', {}, async ({ page }) => {
      await page.getByText('Não conta o dinheiro que já está no caixa nem os pedidos a receber.', { exact: true }).waitFor()
      await page.getByText('soma contas, pedidos e Caixa', { exact: true }).first().waitFor()
    })
    await caso('F13/F17 fluxo previsto, planilha e Valor médio', largura, 'relatorios', {}, async ({ page }) => {
      // O botão da planilha aparece antes da tabela.
      await page.locator('td[data-rotulo="Previsto a pagar"]').first().waitFor()
      const nomes = await page.locator('table').first().locator('thead th').allTextContents()
      assert.deepEqual(nomes.slice(1, 3), ['Previsto a pagar', 'Previsto a receber'])
      // No celular a tabela empilha e o nome de cada valor vem do rótulo da célula.
      const rotulos = await page.locator('table').first().locator('tbody tr').first().locator('td').evaluateAll((tds) => tds.map((td) => td.dataset.rotulo))
      assert.deepEqual(rotulos.slice(0, 2), ['Previsto a pagar', 'Previsto a receber'])
      await page.locator('th', { hasText: 'Valor médio' }).waitFor({ state: 'attached' })
      const download = page.waitForEvent('download')
      await botao(page, 'Exportar planilha').click()
      const caminho = await (await download).path()
      const { readFileSync } = await import('node:fs')
      assert.match(readFileSync(caminho, 'utf8'), /Previsto a pagar.*Previsto a receber/)
      await botao(page, 'Como ler o fluxo de caixa').click()
      await page.getByText(/Soma o que vence no período, inclusive o que já foi pago\./).waitFor()
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'sem rolagem lateral')
    })
  }
  await caso('F02 pagamento recusado depois da conta salva', 1440, 'pagar', { falha: { 'POST /pagamentos': recusa('Valor do pagamento deve ser positivo.') } }, async ({ page }) => {
    await novaConta(page, { jaPaga: true })
    await alerta(page, 'A conta foi salva, mas o pagamento não foi registrado. Informe um valor maior que zero.')
  })
  await caso('F03 conta sem confirmação pode repetir sem duplicar, e fechar relê a lista', 1440, 'pagar', { falha: { 'POST /contas-a-pagar': INTERNO } }, async ({ page, mock }) => {
    let modal
    const primeira = await chaveDoEnvio(page, '/contas-a-pagar', async () => { modal = await novaConta(page) })
    await alerta(page, 'Não deu para saber se a conta foi salva. Pode tentar de novo: não vai duplicar.')
    assert.ok(primeira, 'a criação leva Idempotency-Key')
    const salvar = () => botao(modal, 'Salvar').click()
    assert.equal(await chaveDoEnvio(page, '/contas-a-pagar', salvar), primeira, 'mesmo corpo, mesma chave')
    await modal.getByRole('textbox', { name: 'Descrição' }).fill('Gás de cozinha')
    assert.equal(await chaveDoEnvio(page, '/contas-a-pagar', salvar), primeira, 'mudou um campo, mesma chave')
    await adiantarRelogio(page)
    mock.falha['POST /contas-a-pagar'] = OUTROS_DADOS
    assert.equal(await chaveDoEnvio(page, '/contas-a-pagar', salvar), primeira, 'depois de 2 minutos, mesma chave')
    await alerta(page, JA_SALVO)
    const lista = page.waitForRequest((r) => r.method() === 'GET' && new URL(r.url()).pathname === '/api/contas-a-pagar')
    await botao(modal, 'Cancelar').click()
    await botao(page, 'Sair').click()
    await lista
    mock.falha['POST /contas-a-pagar'] = INTERNO
    const depois = await chaveDoEnvio(page, '/contas-a-pagar', async () => { await novaConta(page) })
    assert.ok(depois && depois !== primeira, 'formulário novo, chave nova')
  })
  await caso('F03 editar a conta sem confirmação pode repetir', 1440, 'pagar/todas', { conta: RASCUNHO, falha: { 'PATCH /contas-a-pagar/conta': INTERNO } }, async ({ page }) => {
    await botao(await detalhe(page), 'Editar conta').click()
    const modal = page.getByRole('dialog', { name: 'Editar conta' })
    await modal.getByRole('textbox', { name: 'Descrição' }).fill('Compra de caixas')
    await botao(modal, 'Salvar').click()
    await alerta(page, 'Não deu para saber se a conta foi salva. Pode tentar de novo: não vai duplicar.')
  })
  await caso('F02 pagamento sem confirmação não afirma que falhou', 390, 'pagar', { falha: { 'POST /pagamentos': INTERNO } }, async ({ page }) => {
    await novaConta(page, { jaPaga: true })
    // O pagamento leva a mesma referência em toda tentativa: a API devolve o que já existe em vez de gravar outro.
    await alerta(page, 'A conta foi salva. Não deu para saber se o pagamento foi registrado. Pode tentar de novo: não vai duplicar.')
    // O aviso de cima não afirma o que este põe em dúvida.
    await page.getByText('A conta já foi criada e aparece na lista. Para mudar a conta, feche e abra o detalhe.', { exact: true }).waitFor()
  })
  await caso('F03 pagamento, parcela, categoria e centro de custo', 1440, 'pagar', { falha: { 'POST /pagamentos': INTERNO } }, async ({ page }) => {
    const conta = await detalhe(page)
    await botao(conta, 'Registrar pagamento').click()
    const modal = page.getByRole('dialog', { name: 'Registrar pagamento' })
    await modal.getByText('Falta: forma de pagamento.', { exact: true }).waitFor()
    await modal.getByRole('combobox', { name: 'Forma de pagamento' }).selectOption('pix')
    await modal.getByRole('button', { name: /^Pagar R/ }).click()
    await alerta(page, 'Não deu para saber se o pagamento foi registrado. Pode tentar de novo: não vai duplicar.')
    const relida = page.waitForRequest((r) => r.method() === 'GET' && new URL(r.url()).pathname === '/api/contas-a-pagar/conta')
    await botao(modal, 'Cancelar').click()
    await relida
  })
  await caso('F03/F15 parcela', 1440, 'pagar/todas', { conta: RASCUNHO, falha: { 'POST /parcelas': recusa('Ja existe parcela com numero 2.', 409) } }, async ({ page, mock }) => {
    const conta = await detalhe(page)
    await botao(conta, 'Adicionar parcela').click()
    const modal = page.getByRole('dialog', { name: 'Adicionar parcela' })
    await modal.getByText('Falta: valor.', { exact: true }).waitFor()
    await modal.getByRole('textbox', { name: 'Valor da parcela' }).fill('10')
    await botao(modal, 'Salvar').click()
    await alerta(page, `A parcela não foi salva. Já existe a parcela 2. ${AQUI}`)
    mock.falha['POST /parcelas'] = INTERNO
    const salvar = () => botao(modal, 'Salvar').click()
    const primeira = await chaveDoEnvio(page, '/parcelas', salvar)
    await alerta(page, 'Não deu para saber se a parcela foi salva. Pode tentar de novo: não vai duplicar.')
    assert.ok(primeira, 'a parcela leva Idempotency-Key')
    await modal.getByRole('textbox', { name: 'Valor da parcela' }).fill('20')
    assert.equal(await chaveDoEnvio(page, '/parcelas', salvar), primeira, 'mudou o valor, mesma chave')
    await adiantarRelogio(page)
    mock.falha['POST /parcelas'] = OUTROS_DADOS
    assert.equal(await chaveDoEnvio(page, '/parcelas', salvar), primeira, 'depois de 2 minutos, mesma chave')
    await alerta(page, JA_SALVO)
    // A recusa que vem depois da dúvida não prova que nada foi gravado: fechar relê a conta mesmo assim.
    mock.falha['POST /parcelas'] = recusa('Ja existe parcela com numero 2.', 409)
    await botao(modal, 'Salvar').click()
    await alerta(page, `A parcela não foi salva. Já existe a parcela 2. ${AQUI}`)
    const relida = page.waitForRequest((r) => r.method() === 'GET' && new URL(r.url()).pathname === '/api/contas-a-pagar/conta')
    await botao(modal, 'Cancelar').click()
    await relida
    await botao(conta, 'Adicionar parcela').click()
    await modal.getByRole('textbox', { name: 'Valor da parcela' }).fill('20')
    const depois = await chaveDoEnvio(page, '/parcelas', salvar)
    assert.ok(depois && depois !== primeira, 'formulário novo, chave nova')
  })
  // A categoria criada dentro da conta: a que já está na lista entra na escolha, sem a pessoa sair do formulário.
  for (const largura of [1440, 390]) await caso('F03 categoria criada na conta', largura, 'pagar', { falha: { 'POST /financeiro/categorias': INTERNO } }, async ({ page, mock }) => {
    await botao(page, 'Nova conta a pagar').click()
    const modal = page.getByRole('dialog', { name: 'Nova conta a pagar' })
    await botao(modal, '+ Nova categoria').click()
    await modal.getByRole('textbox', { name: /^Nome da nova categoria/ }).fill('Gás')
    await botao(modal, 'Criar categoria').click()
    await modal.getByText('Não deu para saber se a categoria foi salva. Pode tentar de novo: não vai duplicar.', { exact: true }).waitFor()
    const repetida = 'Já existe categoria ativa com este nome no mesmo nível.'
    mock.falha['POST /financeiro/categorias'] = recusa(repetida)
    await botao(modal, 'Criar categoria').click()
    await modal.getByText(`A categoria não foi salva. ${repetida} ${AQUI}`, { exact: true }).waitFor()
    mock.novas = [{ id: 'gas', nome: 'Gás', tipo: 'Despesa', ativa: true }]
    await botao(modal, 'Criar categoria').click()
    await modal.locator('option[value="gas"]').waitFor({ state: 'attached' })
    assert.equal(await modal.getByRole('combobox', { name: 'Categoria financeira' }).inputValue(), 'gas')
  })
  // Já existe com outra escrita ("GÁS", de Ambas): é ela que entra; a filha de mesmo nome, em outro nível, não.
  await caso('F03 categoria que já existe com outra escrita', 1440, 'pagar', { falha: { 'POST /financeiro/categorias': recusa('Já existe categoria ativa com este nome no mesmo nível.') } }, async ({ page, mock }) => {
    await botao(page, 'Nova conta a pagar').click()
    const modal = page.getByRole('dialog', { name: 'Nova conta a pagar' })
    await botao(modal, '+ Nova categoria').click()
    await modal.getByRole('textbox', { name: /^Nome da nova categoria/ }).fill('gás')
    mock.novas = [{ id: 'filha', nome: 'Gás', tipo: 'Despesa', ativa: true, parentId: 'cat' }, { id: 'gas', nome: 'GÁS', tipo: 'Ambas', ativa: true, parentId: null }]
    await botao(modal, 'Criar categoria').click()
    await modal.locator('option[value="gas"]').waitFor({ state: 'attached' })
    assert.equal(await modal.getByRole('combobox', { name: 'Categoria financeira' }).inputValue(), 'gas')
  })
  for (const largura of [1440, 390]) await caso('F03 a releitura das categorias que cai não leva a conta digitada', largura, 'pagar', { falha: { 'POST /financeiro/categorias': INTERNO } }, async ({ page, mock }) => {
    await botao(page, 'Nova conta a pagar').click()
    const modal = page.getByRole('dialog', { name: 'Nova conta a pagar' })
    await modal.getByRole('textbox', { name: 'Descrição' }).fill('Botijão')
    await botao(modal, '+ Nova categoria').click()
    await modal.getByRole('textbox', { name: /^Nome da nova categoria/ }).fill('Gás')
    await botao(modal, 'Criar categoria').click()
    const duvida = modal.getByText('Não deu para saber se a categoria foi salva. Pode tentar de novo: não vai duplicar.', { exact: true })
    await duvida.waitFor()
    // Desistir e abrir de novo começa limpo: o erro era do nome que saiu.
    await botao(modal, 'Não criar categoria').click()
    await botao(modal, '+ Nova categoria').click()
    assert.equal(await duvida.count(), 0, 'o erro antigo não volta sobre o campo vazio')
    await modal.getByRole('textbox', { name: /^Nome da nova categoria/ }).fill('Gás')
    Object.assign(mock.falha, { 'POST /financeiro/categorias': null, '/financeiro/categorias': INTERNO })
    const caiu = page.waitForResponse((r) => r.request().method() === 'GET' && r.url().endsWith('/financeiro/categorias') && r.status() === 500)
    await botao(modal, 'Criar categoria').click()
    await caiu
    await page.waitForTimeout(200)
    assert.equal(await modal.getByRole('textbox', { name: 'Descrição' }).inputValue(), 'Botijão')
    assert.equal(await modal.getByRole('combobox', { name: 'Categoria financeira' }).locator('option:checked').textContent(), 'Gás')
  })
  // O pagamento entrou e a conta não releu antes da lista: a tela segue de pé e diz o que não abriu.
  for (const [nome, acao, conta, tela, preencher] of [
    ['pagamento', 'Registrar pagamento', CONTA, 'pagar', async (modal) => { await modal.getByRole('combobox', { name: 'Forma de pagamento' }).selectOption('pix'); await modal.getByRole('button', { name: /^Pagar R/ }).click() }],
    ['parcela', 'Adicionar parcela', RASCUNHO, 'pagar/todas', async (modal) => { await modal.getByRole('textbox', { name: 'Valor da parcela' }).fill('10'); await botao(modal, 'Salvar').click() }],
    ['edição', 'Editar conta', RASCUNHO, 'pagar/todas', async (modal) => { await modal.getByRole('textbox', { name: 'Descrição' }).fill('Compra de caixas'); await botao(modal, 'Salvar').click() }],
  ]) await caso(`F03 ${nome} com a conta que não releu`, 1440, tela, { conta }, async ({ page, mock }) => {
    await botao(await detalhe(page), acao).click()
    const modal = page.getByRole('dialog', { name: acao })
    mock.falha['/contas-a-pagar/conta'] = INTERNO; mock.demora['/api/contas-a-pagar'] = 500
    const caiu = page.waitForResponse((r) => r.status() === 500)
    await preencher(modal)
    await caiu; await page.waitForTimeout(150)
    assert.equal(await page.getByRole('dialog', { name: 'Nova conta a pagar' }).count(), 0, 'a edição não vira conta nova no meio da gravação')
    await modal.waitFor({ state: 'detached' })
    await leitura(page, mock, '/contas-a-pagar/conta', 'Esta conta não abriu.')
    await page.getByRole('dialog', { name: 'Compra de embalagens' }).getByRole('heading', { name: /^Parcela 1/ }).waitFor()
  })
  for (const [tela, abrirNovo, texto, rota, falta] of [
    ['categorias', 'Nova categoria', 'A categoria não foi salva.', 'POST /financeiro/categorias', 'Falta: nome.'],
    ['centros-custo', 'Novo centro de custo', 'O centro de custo não foi salvo.', 'POST /financeiro/centros-custo', 'Falta: nome e código.'],
  ]) await caso(`F03/F15 ${tela}`, 1440, tela, { falha: { [rota]: recusa('Nome e obrigatorio.') } }, async ({ page, mock }) => {
    await botao(page, abrirNovo).click()
    const modal = page.getByRole('dialog')
    await modal.getByText(falta, { exact: true }).waitFor()
    await modal.getByRole('textbox', { name: 'Nome' }).fill('Teste')
    if (tela === 'centros-custo') await modal.getByRole('textbox', { name: 'Código' }).fill('TST')
    await botao(modal, 'Salvar').click()
    await alerta(page, `${texto} Informe o nome. ${AQUI}`)
    mock.falha[rota] = INTERNO
    await botao(modal, 'Salvar').click()
    await alerta(page, `Não deu para saber se ${tela === 'categorias' ? 'a categoria foi salva' : 'o centro de custo foi salvo'}. Confira na lista antes de repetir.`)
  })
  // Editar grava o mesmo por cima: aqui repetir não cria outro.
  await caso('F03 editar a categoria sem confirmação pode repetir', 1440, 'categorias', { falha: { 'PATCH /financeiro/categorias/cat': INTERNO, 'PUT /financeiro/categorias/cat': INTERNO } }, async ({ page }) => {
    await botao(page, 'Editar Operação').click()
    const modal = page.getByRole('dialog')
    await modal.getByRole('textbox', { name: 'Nome' }).fill('Operação da cozinha')
    await botao(modal, 'Salvar').click()
    await alerta(page, 'Não deu para saber se a categoria foi salva. Pode tentar de novo: não vai duplicar.')
  })
  await caso('F06 lista vazia por busca oferece limpar', 390, 'pagar', { vazio: true }, async ({ page }) => {
    const busca = page.getByRole('searchbox', { name: 'Buscar conta' })
    await busca.fill('nada')
    await botao(page, 'Limpar busca e filtros').click()
    assert.equal(await busca.inputValue(), '')
    await page.getByText('Nenhuma conta nesta lista', { exact: true }).or(page.getByText('Nenhuma conta a pagar ainda', { exact: true })).waitFor()
    assert.equal(await botao(page, 'Limpar busca e filtros').count(), 0)
  })
  // Página nova: o gerador que já veio num caso anterior não é buscado de novo.
  await caso('F18 planilha que não sai diz o que não foi gerado', 390, 'relatorios', { paginaNova: true }, async ({ page, contexto }) => {
    // O gerador vem da rede: numa publicação ou sem conexão o navegador responde em inglês ("Failed to fetch…").
    await contexto.route('**/componentes/baixarCsv.js*', (route) => route.abort())
    await botao(page, 'Exportar planilha').click()
    await alerta(page, 'A planilha não foi gerada. Recarregue a página e tente de novo.')
  })
  await caso('F19 emitir', 1440, 'pagar/todas', { conta: RASCUNHO, falha: { 'POST /emitir': recusa('Conta sem parcelas nao pode ser emitida.') } }, async ({ page }) => {
    await botao(await detalhe(page), 'Emitir conta').click()
    await botao(page.getByRole('dialog', { name: 'Emitir conta' }), 'Confirmar').click()
    await alerta(page, 'A conta não foi emitida. Adicione uma parcela antes de emitir.')
  })
  await caso('F19 cancelar leva o motivo digitado', 1440, 'pagar', { falha: { 'POST /cancelar': recusa('Conta paga nao pode ser cancelada — use estorno de pagamentos.') } }, async ({ page }) => {
    await botao(await detalhe(page), 'Cancelar conta').click()
    const modal = page.getByRole('dialog', { name: 'Cancelar conta' })
    await modal.getByRole('textbox', { name: 'Motivo' }).fill('Lançada em dobro')
    await botao(modal, 'Cancelar a conta').click()
    await alerta(page, `A conta não foi cancelada. Esta conta já foi paga. Estorne os pagamentos antes de cancelar. ${AQUI}`)
  })
  await caso('F19 estornar sem confirmação', 1440, 'pagar', { conta: PAGA, falha: { 'POST /estornar': INTERNO } }, async ({ page }) => {
    await botao(await detalhe(page), 'Estornar').click()
    const modal = page.getByRole('dialog', { name: 'Estornar registro' })
    await modal.getByRole('textbox', { name: 'Motivo' }).fill('Valor errado')
    await botao(modal, 'Confirmar').click()
    await alerta(page, 'Não deu para saber se o pagamento foi estornado. Confira na conta antes de repetir.')
  })
  await caso('F19 remover parcela', 1440, 'pagar/todas', { conta: { ...RASCUNHO, parcelas: [parcela(), { ...parcela(), id: 'p2', numero: 2 }] }, falha: { 'DELETE /parcelas/p2': recusa('So e possivel remover parcelas em conta Rascunho.') } }, async ({ page }) => {
    await (await detalhe(page)).getByRole('button', { name: 'Remover parcela' }).nth(1).click()
    await botao(page.getByRole('dialog', { name: 'Remover parcela' }), 'Confirmar').click()
    await alerta(page, 'A parcela não foi removida. Só dá para remover parcela de conta em rascunho.')
  })
  for (const [tela, item, texto] of [['categorias', 'Operação', 'A categoria não foi'], ['centros-custo', 'Cozinha', 'O centro de custo não foi']]) await caso(`F19 inativar ${tela}`, 1440, tela, { falha: { 'POST /inativar': recusa('Categoria possui contas abertas — finalize-as antes de inativar.', 409) } }, async ({ page, mock }) => {
    await botao(page, `Mais opções de ${item}`).click()
    await page.getByRole('menuitem', { name: 'Inativar' }).click()
    await page.getByRole('dialog').getByRole('button', { name: /^Inativar (categoria|centro de custo)$/ }).click()
    await alerta(page, `${texto} ${tela === 'categorias' ? 'inativada' : 'inativado'}. Há contas abertas nesta categoria. Pague ou cancele essas contas antes de inativar.`)
    mock.falha['POST /inativar'] = INTERNO
    await page.getByRole('dialog').getByRole('button', { name: /^Inativar (categoria|centro de custo)$/ }).click()
    await alerta(page, `Não deu para saber se ${tela === 'categorias' ? 'a categoria foi inativada' : 'o centro de custo foi inativado'}. Confira na lista antes de repetir.`)
  })
  for (const [tela, item, texto] of [['categorias', 'Operação', 'a categoria foi reativada'], ['centros-custo', 'Cozinha', 'o centro de custo foi reativado']]) await caso(`F19 reativar ${tela}`, 1440, tela, { inativos: true, falha: { 'POST /reativar': INTERNO } }, async ({ page }) => {
    await botao(page, `Mais opções de ${item}`).click()
    await page.getByRole('menuitem', { name: 'Reativar' }).click()
    await botao(page.getByRole('dialog'), 'Confirmar').click()
    await alerta(page, `Não deu para saber se ${texto}. Confira na lista antes de repetir.`)
  })
  // Criada ao editar, a categoria entra também na lista: o detalhe diz o nome dela, e não "Categoria indisponível".
  await caso('F03 categoria criada ao editar a conta', 1440, 'pagar/todas', { conta: RASCUNHO, falha: { 'POST /financeiro/categorias': recusa('Já existe categoria ativa com este nome no mesmo nível.') } }, async ({ page, mock }) => {
    const ficha = await detalhe(page)
    await botao(ficha, 'Editar conta').click()
    const modal = page.getByRole('dialog', { name: 'Editar conta' })
    await botao(modal, '+ Nova categoria').click()
    await modal.getByRole('textbox', { name: /^Nome da nova categoria/ }).fill('Gás')
    mock.novas = [{ id: 'gas', nome: 'Gás', tipo: 'Despesa', ativa: true }]
    await botao(modal, 'Criar categoria').click()
    await modal.locator('option[value="gas"]').waitFor({ state: 'attached' })
    mock.conta.categoriaFinanceiraId = 'gas'
    await botao(modal, 'Salvar').click()
    await modal.waitFor({ state: 'hidden' })
    await ficha.locator('dd').getByText('Gás', { exact: true }).waitFor()
  })
  // As categorias que caíram voltam pela saída que a pessoa usar, e enquanto não chegam o detalhe não diz que faltam.
  const COM_CENTRO = { ...CONTA, centroCustoId: 'cc' }, SEM_CATEGORIAS = { '/financeiro/categorias': INTERNO }
  for (const saida of ['Atualizar', 'Tentar de novo']) await caso(`F20 ${saida} traz de volta as categorias que não carregaram`, 1440, 'pagar', { conta: COM_CENTRO, falha: SEM_CATEGORIAS }, async ({ page, mock }) => {
    await (await detalhe(page)).getByText('Não carregou', { exact: true }).first().waitFor()
    await page.keyboard.press('Escape')
    if (saida === 'Tentar de novo') { mock.falha['/api/contas-a-pagar'] = INTERNO; await botao(page, 'Atualizar').click(); await botao(page, saida).waitFor() }
    let soltar
    mock.demora['/api/financeiro/categorias'] = new Promise((r) => { soltar = r }); mock.falha = {}
    await botao(page, saida).click()
    const conta = await detalhe(page)
    await conta.locator('dd').getByText('Carregando…', { exact: true }).nth(1).waitFor()
    soltar()
    for (const nome of ['Operação', 'Cozinha']) await conta.locator('dd').getByText(nome, { exact: true }).waitFor()
  })
  await caso('F20 detalhe sem os cadastros diz que não carregou', 1440, 'pagar', { conta: COM_CENTRO, falha: SEM_CATEGORIAS }, async ({ page }) => {
    const conta = await detalhe(page)
    await conta.getByText('Não carregou', { exact: true }).nth(1).waitFor()
    assert.equal(await conta.getByText(/Categoria indisponível|Sem centro de custo/).count(), 0)
  })
  await caso('F20 conta sem centro de custo não diz que ele não carregou', 1440, 'pagar', { falha: SEM_CATEGORIAS }, async ({ page }) => {
    const conta = await detalhe(page)
    await conta.locator('dd').getByText('Sem centro de custo', { exact: true }).waitFor()
    await conta.locator('dd').getByText('Não carregou', { exact: true }).waitFor()
  })
} finally { await browser.close() }
if (erros.length) console.log('pageerror:', erros.slice(0, 5))
if (falhas.length || erros.length) { console.log(`${falhas.length} caso(s) com falha`); process.exit(1) }
console.log('4124 financeiro navegador: ok')
