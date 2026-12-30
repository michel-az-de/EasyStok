// #4133: Novo pedido. Resposta perdida do Registrar (N1), aviso da ficha (N2), celular sem cliente (N3) e o nome de
// quem não abriu (N4). Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_TEST_URL=http://127.0.0.1:5735 node ferramentas/prova-4133-novo-pedido-navegador.mjs
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
import assert from 'node:assert/strict'
import { abrir, abrirAnaPelaFicha, ate, browser, encerrar, falhas, pix, reabrirAna, trava, CLIENTE, CLIENTES, PEDIDOS } from './apoio-3537-formulario.mjs'

const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const RECUSA = 'Pedido recusado nesta prova.'
const RECUSADO = { status: 400, json: { error: { code: 'VALIDATION_ERROR', message: RECUSA } } }
const INCERTO = 'Não deu para saber se o pedido foi registrado. Confira em Pedidos antes de registrar de novo.'
const FALA_DO_INCERTO = /Não deu para saber se o pedido|Não foi possível confirmar|Não consegui confirmar|sem confirmação/
const FICHA = /A ficha do cliente não carregou/
const SEM_ESCOLHA = 'Escolha o cliente para preencher o cadastro e o endereço.'
const CARLA = { id: 'cli-1', revisao: 1, nome: 'Carla Souza', telefone: '', email: '', ativo: true, orderCount: 0, ehCliente: false }

// Cada parte roda num processo próprio; a prova-4133-novo-pedido-cliente-navegador.mjs só escolhe a outra.
const PARTES = { resposta: /^(segue: )?(N1|R11) /, cliente: /^(segue: )?N[234] / }
const PARTE = process.env.PARTE_4133 ?? 'resposta'
async function caso(nome, fn) {
  assert.equal(Object.values(PARTES).filter((parte) => parte.test(nome)).length, 1, `${nome}: cada caso roda em uma parte, e só uma`)
  if (!PARTES[PARTE].test(nome)) return
  const cenas = []
  const usar = async (feita) => {
    const a = await feita
    a.page.setDefaultTimeout(10000)
    a.posts = 0
    a.page.on('request', (r) => { if (r.method() === 'POST' && /\/conversas\/conv-cli-\d\/pedido$/.test(new URL(r.url()).pathname)) a.posts += 1 })
    cenas.push(a)
    return a
  }
  try { await fn(usar); console.log(`ok    ${nome}`) } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 420)
    falhas.push(`${nome}: ${motivo}`); console.log(`FALHA ${nome}`)
  } finally { for (const a of cenas) await a.contexto.close() }
}
const celular = { viewport: { width: 390, height: 844 } }
const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
const quadro = (a) => a.page.getByRole('region', { name: 'Pedido sem confirmação', exact: true })
const registrar = (onde) => onde.getByRole('button', { name: /^Registrar( pedido| e receber)?$/ })
const noCliente = (a) => a.page.getByRole('region', { name: 'Cliente do pedido', exact: true })

// Monta o pedido da Ana e registra com a resposta perdida: a leitura do pedido também falha.
async function perder(a, janela, resposta) {
  const entrega = await a.montar(janela)
  await pix(entrega)
  const vez = { perder: true }
  await a.page.route(/\/conversas\/conv-cli-0\/pedido$/, (route) => {
    if (route.request().method() !== 'POST' || !vez.perder) return route.fallback()
    return resposta ? route.fulfill(resposta) : route.abort()
  })
  a.mock.falharLerPedido = true
  await registrar(janela).and(a.page.locator(':not([aria-disabled="true"])')).click()
  await a.page.getByText(FALA_DO_INCERTO).first().waitFor()
  await a.page.waitForTimeout(800)
  a.mock.falharLerPedido = false
  return vez
}
const anaPelaLista = async (a) => {
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  return a.regiaoDoPedido
}

const resposta = (nome, opcoes, erro) => caso(nome, async (usar) => {
  const a = await usar(abrir(opcoes))
  const janela = await anaPelaLista(a)
  await perder(a, janela, erro)
  assert.equal(await a.page.getByText(FALA_DO_INCERTO).count(), 1, 'um recado só na tela')
  assert.equal(await quadro(a).getByRole('alert').textContent(), INCERTO)
  await botao(quadro(a), 'Ver em Pedidos').waitFor()
  await botao(quadro(a), 'Conferi: não virou pedido').waitFor()
  const onde = await quadro(a).evaluate((el) => {
    const r = el.getBoundingClientRect()
    return { focado: document.activeElement === el, visivel: r.top >= 0 && r.bottom <= innerHeight && el.contains(document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)) }
  })
  assert.deepEqual(onde, { focado: true, visivel: true })
  assert.equal(await registrar(janela).getAttribute('aria-disabled'), 'true', 'Registrar travado')
  await registrar(janela).click({ force: true })
  await a.page.waitForTimeout(800)
  assert.equal(a.posts, 1, 'um POST só')
})

const n1 = [
  () => resposta('N1 rede caída: um quadro só, visível e focado, 1 POST', {}),
  () => resposta('N1 500 no celular: um quadro só, visível e focado, 1 POST', celular, INTERNO),
  () => caso('N1 Ver em Pedidos abre a lista e a trava continua ao reabrir, até a conferência', async (usar) => {
    const { a, ana } = await abrirAnaPelaFicha()
    await usar(a)
    const vez = await perder(a, ana, INTERNO)
    await botao(quadro(a), 'Ver em Pedidos').click()
    await ana.waitFor({ state: 'hidden' })
    assert.equal(await a.page.evaluate(() => window.location.hash), PEDIDOS)
    await botao(a.page, 'Novo pedido').first().waitFor()
    await a.irPara(CLIENTES)
    const volta = await reabrirAna(a)
    await volta.getByText(/1 item · /).first().waitFor()
    await quadro(a).waitFor()
    await registrar(volta).click({ force: true })
    await a.page.waitForTimeout(800)
    assert.equal(a.posts, 1, 'reabrir não registra de novo')
    vez.perder = false
    await botao(quadro(a), 'Conferi: não virou pedido').click()
    await quadro(a).waitFor({ state: 'hidden' })
    await registrar(volta).and(a.page.locator(':not([aria-disabled="true"])')).click()
    await ate(() => a.posts === 2, 'o Registrar volta depois da conferência')
    await a.page.waitForTimeout(800)
    assert.equal(a.posts, 2, 'um POST por Registrar')
  }),
  () => caso('N1 resposta sem o número do pedido: o quadro fala sozinho', async (usar) => {
    const a = await usar(abrir())
    const janela = await anaPelaLista(a)
    await perder(a, janela, { json: { data: {} } })
    await quadro(a).waitFor()
    assert.equal(await a.page.getByText('Pedido criado no EasyStok, atualizando a tela…').count(), 0, 'o aviso de ação não fica junto do quadro')
    assert.equal(await botao(a.page, 'Fechar aviso').count(), 0)
    assert.equal(a.posts, 1)
  }),
  () => caso('R11 Ver em Pedidos, com a janela aberta dentro de Pedidos, relê a lista', async (usar) => {
    const a = await usar(abrir())
    let leituras = 0
    a.page.on('request', (r) => { if (r.method() === 'GET' && new URL(r.url()).pathname === '/api/pedidos') leituras += 1 })
    const janela = await anaPelaLista(a)
    await perder(a, janela, INTERNO)
    const antes = leituras
    await botao(quadro(a), 'Ver em Pedidos').click()
    await a.regiaoDoPedido.waitFor({ state: 'hidden' })
    assert.equal(await a.page.evaluate(() => window.location.hash), PEDIDOS)
    await ate(() => leituras > antes, 'releu a lista de pedidos')
  }),
  () => caso('R11 Ver em Pedidos mostra os mais recentes mesmo com filtro lembrado', async (usar) => {
    const a = await usar(abrir({ tela: `${PEDIDOS}/abertos-de-dias-anteriores` }))
    const FILTROS = ['search', 'status', 'desde', 'entregaDesde', 'entregaAte']
    const filtrosDe = (lida) => FILTROS.filter((f) => f in lida)
    const lidas = []
    a.page.on('request', (r) => { const u = new URL(r.url()); if (r.method() === 'GET' && u.pathname === '/api/pedidos') lidas.push(Object.fromEntries(u.searchParams)) })
    const janela = await anaPelaLista(a)
    await perder(a, janela, INTERNO)
    // A lista por trás da janela está filtrada: o Atualizar dela lê com os filtros.
    await a.page.evaluate(() => window.dispatchEvent(new Event('focus')))
    lidas.length = 0
    await botao(quadro(a), 'Ver em Pedidos').click()
    await a.regiaoDoPedido.waitFor({ state: 'hidden' })
    await ate(() => lidas.length > 0, 'releu a lista de pedidos')
    await a.page.waitForTimeout(500)
    assert.deepEqual(filtrosDe(lidas.at(-1)), [], 'a última leitura vem sem filtro')
    assert.equal(lidas.at(-1).page, '1')
  }),
  () => caso('N1 sem o módulo Cadastros: sem Ver em Pedidos, com a conferência', async (usar) => {
    const a = await usar(abrir())
    await a.page.route('**/api/auth/me/modulos', (route) => route.fulfill({ json: { data: { modulos: [{ id: 'atendimento', liberado: true }], acoes: { verPedidos: true, atenderConversas: true } } } }))
    await a.page.goto(new URL('#/', a.page.url()).href, { timeout: 60000 })
    await a.page.reload({ timeout: 60000 })
    await a.page.getByText('Abrir Atendimento', { exact: true }).click({ timeout: 30000 })
    await a.page.getByPlaceholder('Buscar conversa').fill('ana')
    await botao(a.page, 'Novo pedido de Ana Paula').click()
    const janela = a.regiaoDoPedido
    await perder(a, janela, INTERNO)
    await botao(quadro(a), 'Conferi: não virou pedido').waitFor()
    assert.equal(await botao(a.page, 'Ver em Pedidos').count(), 0)
    assert.equal(await quadro(a).getByRole('alert').textContent(), INCERTO)
    assert.equal(a.posts, 1)
  }),
  () => caso('segue: N1 recusa certa (400) fala no rodapé, sem o quadro', async (usar) => {
    const a = await usar(abrir())
    const janela = await anaPelaLista(a)
    const entrega = await a.montar(janela)
    await pix(entrega)
    await a.page.route(/\/conversas\/conv-cli-0\/pedido$/, (route) => (route.request().method() === 'POST' ? route.fulfill(RECUSADO) : route.fallback()))
    await registrar(janela).and(a.page.locator(':not([aria-disabled="true"])')).click()
    await janela.getByRole('alert').filter({ hasText: RECUSA }).first().waitFor()
    await a.page.waitForTimeout(500)
    assert.equal(await quadro(a).count(), 0)
    assert.equal(a.posts, 1)
  }),
]

const fichaFalha = async (a, antes) => {
  await a.page.route('**/dossie', (route) => route.fulfill(INTERNO))
  await a.abrirSemCliente()
  antes?.()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await a.page.getByText(FICHA).first().waitFor()
  await a.page.waitForTimeout(500)
  assert.equal(await a.page.getByText(FICHA).count(), 1, 'uma vez só')
  assert.equal(await a.regiaoDoPedido.getByText(FICHA).count(), 1, 'dentro da janela')
  await a.page.getByRole('button', { name: /^← Voltar para/ }).click()
  await a.regiaoDoPedido.waitFor({ state: 'hidden' })
  await a.page.waitForTimeout(400)
  assert.equal(await a.page.getByText(FICHA).count(), 0, 'sai com a janela')
}
const semFicha = async (a) => {
  assert.equal(await noCliente(a).getByRole('textbox', { name: 'E-mail' }).isVisible(), false, 'campos travados fora da tela')
  await noCliente(a).getByText(SEM_ESCOLHA).waitFor()
}
const comFicha = async (a) => {
  await noCliente(a).getByRole('textbox', { name: 'E-mail' }).waitFor({ state: 'visible' })
  assert.equal(await noCliente(a).getByText(SEM_ESCOLHA).isVisible(), false)
}
const semTelefone = (a) => a.page.route('**/api/clientes/buscar**', (route) => route.fulfill({ json: { data: [CARLA] } }))

const n2n3 = [
  () => caso('N2 a ficha que não carrega aparece uma vez, na janela, e sai com ela', async (usar) => fichaFalha(await usar(abrir()))),
  () => caso('N2 com pedido em andamento o aviso também fica dentro da janela', async (usar) => {
    const a = await usar(abrir())
    await fichaFalha(a, () => { a.mock.gerado = true })
  }),
  () => caso('segue: N2 a leitura do cliente anterior que falha não avisa', async (usar) => {
    const a = await usar(abrir())
    const presa = trava()
    let pedidas = 0
    await a.page.route('**/conv-cli-0/dossie', async (route) => { pedidas += 1; await presa.espera; await route.fulfill(INTERNO) })
    const janela = await anaPelaLista(a)
    await ate(() => pedidas > 0, 'a leitura da ficha da Ana')
    await a.escolherCliente(janela, 'bru', 'Bruno Lima')
    await a.aberto('Novo pedido de Bruno Lima').waitFor()
    presa.soltar()
    await a.page.waitForTimeout(800)
    assert.equal(await a.page.getByText(FICHA).count(), 0)
  }),
  () => caso('N3 390 sem cliente: uma linha no lugar dos campos e o primeiro prato sem rolar', async (usar) => {
    const a = await usar(abrir(celular))
    await a.abrirSemCliente()
    const somar = a.page.getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first()
    await somar.waitFor()
    await semFicha(a)
    const base = await somar.evaluate((el) => el.getBoundingClientRect().bottom)
    assert.ok(base <= 844, `primeiro prato a ${base} px`)
    await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
    await comFicha(a)
  }),
  () => caso('N3 390 cliente sem celular: os campos voltam e a linha sai', async (usar) => {
    const a = await usar(abrir(celular))
    await semTelefone(a)
    await a.abrirSemCliente()
    await semFicha(a)
    await a.escolherCliente(a.aberto('Novo pedido'), 'car', 'Carla Souza')
    await noCliente(a).getByText(/está sem celular no cadastro/).waitFor()
    await comFicha(a)
  }),
  () => caso('N3 o celular digitado não passa para outro cliente', async (usar) => {
    const a = await usar(abrir())
    await a.page.route('**/api/clientes/buscar**', (route) => route.fulfill({ json: { data: [CARLA, { ...CARLA, id: 'cli-2', nome: 'Diego Melo' }] } }))
    await a.abrirSemCliente()
    const digitado = noCliente(a).getByRole('textbox', { name: /^Celular com DDD/ })
    await a.escolherCliente(a.aberto('Novo pedido'), 'car', 'Carla Souza')
    await digitado.fill('(11) 98888-7777')
    await a.escolherCliente(a.aberto('Novo pedido'), 'die', 'Diego Melo')
    await noCliente(a).getByText('Diego Melo está sem celular no cadastro.', { exact: true }).waitFor()
    assert.equal(await digitado.inputValue(), '')
  }),
  () => caso('N3 número de fora do Brasil não abre a conversa', async (usar) => {
    const a = await usar(abrir())
    await semTelefone(a)
    let abertas = 0
    await a.page.route('**/api/atendimento/conversas/do-cliente', (route) => { abertas += 1; return route.fallback() })
    await a.abrirSemCliente()
    await a.escolherCliente(a.aberto('Novo pedido'), 'car', 'Carla Souza')
    await noCliente(a).getByRole('textbox', { name: /^Celular com DDD/ }).fill('+51 987 654 321')
    await botao(noCliente(a), 'Abrir pedido').click()
    await noCliente(a).getByText('Este número não é do Brasil. Digite um celular do Brasil com DDD.', { exact: true }).waitFor()
    assert.equal(abertas, 0)
  }),
  () => caso('segue: N3 1440 sem cliente os campos continuam', async (usar) => {
    const a = await usar(abrir())
    await a.abrirSemCliente()
    await comFicha(a)
    assert.equal(await noCliente(a).getByRole('textbox', { name: 'E-mail' }).isDisabled(), true)
  }),
]

// Falha a abertura; o texto e o "Tentar de novo" acompanham o erro, e nada vira pedido.
const falhaAoAbrir = async (a, erro) => {
  const vez = { erro }
  await a.page.route('**/api/atendimento/conversas/do-cliente', (route) => route.fulfill(vez.erro))
  return vez
}
const naoAbriu = async (a, onde, frase, repete) => {
  const alerta = onde.getByRole('alert').filter({ hasText: /não abriu/ })
  await alerta.first().waitFor()
  const lido = await alerta.first().evaluate((el) => (el.querySelector('p') ?? el).textContent.trim())
  assert.ok(lido.startsWith(frase), `dito: ${lido}`)
  assert.equal(await botao(onde, 'Tentar de novo').count(), repete ? 1 : 0, repete ? 'deixa tentar' : 'recusa sem Tentar de novo')
  assert.equal(a.posts, 0)
}

const n4 = [
  () => caso('N4 da lista de Clientes: diz de quem, na rede e na recusa', async (usar) => {
    const a = await usar(abrir({ tela: CLIENTES }))
    const vez = await falhaAoAbrir(a, INTERNO)
    await botao(a.page, 'Novo pedido de Ana Paula').click()
    // A faixa da lista só tem "Entendi": repetir é clicar de novo na linha.
    await naoAbriu(a, a.page.locator('main').last(), 'O pedido de Ana Paula não abriu.', false)
    await botao(a.page, 'Entendi').click()
    vez.erro = RECUSADO
    await botao(a.page, 'Novo pedido de Ana Paula').click()
    await a.page.getByText(RECUSA).waitFor()
    await naoAbriu(a, a.page.locator('main').last(), 'O pedido de Ana Paula não abriu.', false)
  }),
  () => caso('N4 da ficha: diz de quem; sem nome, a frase de hoje', async (usar) => {
    for (const [nome, frase] of [['Ana Paula', 'O pedido de Ana Paula não abriu.'], ['', 'O pedido deste cliente não abriu.']]) {
      const a = await usar(abrir({ tela: CLIENTES }))
      await a.page.route(/\/api\/clientes(\?.*)?$/, (route) => route.fulfill({ json: { data: [{ ...CLIENTE['cli-0'], nome }], meta: { total: 1, totalCount: 1 } } }))
      await a.page.route(/\/api\/clientes\/cli-0(\?.*)?$/, (route) => route.fulfill({ json: { data: { cliente: { ...CLIENTE['cli-0'], nome }, enderecos: [], alteracoes: [] } } }))
      await falhaAoAbrir(a, INTERNO)
      await a.page.reload({ timeout: 60000 })
      await a.page.locator('tbody tr').first().getByRole('button', { name: /^Abrir ficha/ }).click()
      const ficha = a.page.getByRole('dialog', { name: 'Ficha do cliente', exact: true })
      await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
      await naoAbriu(a, ficha, frase, true)
    }
  }),
  () => caso('N4 da janela: diz de quem, e a recusa 400 fica sem Tentar de novo', async (usar) => {
    const a = await usar(abrir())
    const vez = await falhaAoAbrir(a, INTERNO)
    await a.abrirSemCliente()
    const janela = a.aberto('Novo pedido')
    await a.escolherCliente(janela, 'ana', 'Ana Paula')
    await naoAbriu(a, noCliente(a), 'O pedido de Ana Paula não abriu.', true)
    vez.erro = RECUSADO
    await botao(noCliente(a), 'Tentar de novo').click()
    await a.page.getByText(RECUSA).waitFor()
    await naoAbriu(a, noCliente(a), 'O pedido de Ana Paula não abriu.', false)
  }),
  () => caso('N4 do campo de celular: o nome vai junto', async (usar) => {
    const a = await usar(abrir())
    await semTelefone(a)
    await falhaAoAbrir(a, INTERNO)
    await a.abrirSemCliente()
    await a.escolherCliente(a.aberto('Novo pedido'), 'car', 'Carla Souza')
    await noCliente(a).getByRole('textbox', { name: /^Celular com DDD/ }).fill('(11) 98888-7777')
    await botao(noCliente(a), 'Abrir pedido').click()
    await naoAbriu(a, noCliente(a), 'O pedido de Carla Souza não abriu.', true)
  }),
]

// Três por vez para caber no tempo do CI; o navegador é um só.
const fila = [...n1, ...n2n3, ...n4]
await Promise.all([1, 2, 3].map(async () => { while (fila.length) await fila.shift()() }))
await encerrar('ok prova-4133-novo-pedido-navegador: resposta perdida, aviso da ficha, celular sem cliente e nome no que não abriu')
