// #4168: tela de Clientes. C1 "Tentar de novo" na faixa, C2 uma faixa só na ficha, C3 celular dito uma vez a menos,
// C4 atalho "Ver pedidos" no celular. Chromium, Console real, HTTP simulado: nada sai para API ou WhatsApp reais.
// Duas partes, cada uma num arquivo: aqui C1 e C3; em prova-4168-clientes-ficha-navegador.mjs, C2 e C4.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4168-clientes-navegador.mjs
//   FOTOS=<pasta>/<prefixo> grava as cenas em PNG antes de conferir.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5735'
const FOTOS = process.env.FOTOS

const AGORA = new Date('2026-12-30T15:00:00Z')
const pessoa = (id, nome, mais) => ({ id, revisao: 1, nome, email: '', documento: '', tipoPessoa: 'fisica', ativo: true, criadoEm: '2026-03-10T15:00:00Z', ...mais })
const ID = { marina: 'aaaaaaaa-1111-4222-8333-444444444444', otavio: 'bbbbbbbb-1111-4222-8333-444444444444', lia: 'cccccccc-1111-4222-8333-444444444444' }
const MARINA = pessoa(ID.marina, 'Marina Exemplo', { telefone: '+5511980000000', orderCount: 3, ehCliente: true, gastoTotal: 360, compras: 3, ticketMedio: 120, ultimaCompraEm: '2026-12-20T15:00:00Z', estagio: 'recorrente' })
const OTAVIO = pessoa(ID.otavio, 'Otávio Fixo', { telefone: '1130000000', orderCount: 0, ehCliente: false, gastoTotal: 0, compras: 0, estagio: 'sem_pedido' })
const LIA = pessoa(ID.lia, 'Lia Nova', { telefone: '+5511980000001', orderCount: 0, ehCliente: false, gastoTotal: 0, compras: 0, estagio: 'sem_pedido' })
const CLIENTES = [MARINA, OTAVIO, LIA]
const PEDIDOS = [1, 2, 3].map((n) => ({ id: `11111111-2222-3333-4444-55555555555${n}`, numeroDoDia: n, clienteId: ID.marina, clienteNome: MARINA.nome, status: 'entregue', total: 120, totalPago: 120, aReceber: 0, origem: 'whatsapp', criadoEm: '2026-12-20T15:00:00Z', alteradoEm: '2026-12-20T15:00:00Z', itensCount: 1 }))
const ACOES = Object.fromEntries(['verPedidos', 'atenderConversas', 'verCadastrosClientes', 'editarCadastrosClientes', 'criarPedidos'].map((nome) => [nome, true]))
const erroDaApi = (status, code, message) => ({ status, json: { error: { code, message } } })
const INTERNO = erroDaApi(500, 'INTERNAL_ERROR', 'Erro interno do servidor')
const PROIBIDO = erroDaApi(403, 'FORBIDDEN', 'Sem permissão.')

const browser = await chromium.launch({ headless: true })
const falhas = []
async function abrir(largura, { acoes = ACOES, favorito, toque = largura < 700 } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, deviceScaleFactor: FOTOS ? 2 : 1, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript((expiraEm) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })), AGORA.getTime() + 3600000)
  const mock = { falha: {}, segura: {}, lidos: {}, escrita: { json: { data: { ...MARINA, revisao: 2 } } }, chaves: [], corpos: [], escritas: [], parecidos: [], gravacoes: 0 }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const ler = async (chave, data, extra) => { mock.lidos[chave] = (mock.lidos[chave] ?? 0) + 1; await mock.segura[chave]; return mock.falha[chave] ? route.fulfill(mock.falha[chave]) : ok(data, extra) }
    if (req.method() !== 'GET') {
      mock.gravacoes++
      mock.chaves.push(req.headers()['idempotency-key'])
      mock.corpos.push(req.postDataJSON())
      await mock.segura.escrita
      const escrita = mock.escritas.shift() ?? mock.escrita
      return escrita === 'queda' ? route.abort() : route.fulfill(escrita)
    }
    if (/pdf/i.test(path)) return mock.pdf && !mock.falha.pdf ? route.fulfill({ body: mock.pdf, contentType: 'application/pdf' }) : ler('pdf', {})
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'pedidos'].map((id) => ({ id, liberado: true })), acoes })
    if (path === '/api/clientes') return url.searchParams.get('pageSize') === '10' ? ok(mock.parecidos) : ok(CLIENTES, { meta: { total: 3, totalCount: 3, page: 1, limit: 20, gastoTotalDaCarteira: 360 } })
    const c = CLIENTES.find((p) => path.startsWith(`/api/clientes/${p.id}`))
    if (c && path.endsWith('/dossie')) return ler('compras', { cliente: { id: c.id, nome: c.nome, telefone: c.telefone, email: null, observacoes: null, motivoBloqueio: null, fotoUrl: null }, enderecos: [], tags: [], notas: [], ultimosPedidos: [], itemFavorito: favorito ?? null, ultimaCompraEm: c.ultimaCompraEm ?? null, totalPedidos: c.compras, totalGasto: c.gastoTotal, bloqueado: false, conversasRecentes: [], pedidoEmAndamento: null, contatoInformado: null })
    if (c) return mock.falha.ficha ? route.fulfill(mock.falha.ficha) : ok({ cliente: c.id === ID.marina ? mock.salvo ?? c : c, enderecos: [], telefones: [], documentos: [], alteracoes: [] })
    if (path === '/api/pedidos') return ler('pedidos', url.search.includes(ID.marina) ? PEDIDOS : [], { meta: { total: 3, totalCount: 3 } })
    if (path.startsWith('/api/pedidos/')) return ok({ pedido: PEDIDOS[0], itens: [], eventos: [], pagamentos: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    return ok([], { meta: { total: 0, totalCount: 0 } })
  })
  const page = await contexto.newPage()
  await page.clock.setFixedTime(AGORA)
  page.setDefaultTimeout(5000)
  return { contexto, page, mock }
}

const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
const repetir = (onde) => botao(onde, 'Tentar de novo')
const tentando = (onde) => botao(onde, 'Tentando…')
const comFoco = (alvo) => alvo.evaluate((el) => el === document.activeElement).catch(() => false)
// Quem mede é a página: de fora, a máquina cheia atrasa a conta e a prova cai sem defeito.
const medirTentativa = (faixa) => faixa.evaluate((el) => {
  const nota = window.tentativaMedida = { ms: null, desligado: null }
  let inicio = null
  // Aparelho lento leva centenas de milésimos para desenhar a faixa e o resto da tela: o mínimo conta do quadro em que o sinal aparece.
  const { setAttribute } = Element.prototype
  const jaAtrasados = new Set()
  Element.prototype.setAttribute = function desenharDevagar(nome, valor) {
    const naFaixa = el.contains(this)
    if (nome === 'disabled' && !jaAtrasados.has(naFaixa)) {
      jaAtrasados.add(naFaixa)
      for (const fim = performance.now() + 400; performance.now() < fim;);
    }
    setAttribute.call(this, nome, valor)
  }
  new MutationObserver((_, observador) => {
    const tentando = [...el.querySelectorAll('button')].find((b) => b.textContent.trim() === 'Tentando…')
    if (tentando && nota.desligado === null) { nota.desligado = tentando.disabled; requestAnimationFrame(() => { inicio = performance.now() }) }
    if (tentando || nota.desligado === null) return
    nota.ms = inicio === null ? 0 : performance.now() - inicio
    observador.disconnect(); Element.prototype.setAttribute = setAttribute
  }).observe(el, { attributes: true, characterData: true, childList: true, subtree: true })
})
// #4168 (I3): repetir que falha em 20 ms ainda mostra que tentou.
async function repetiuEFalhou(page, faixa, cena, largura) {
  await faixa.scrollIntoViewIfNeeded()
  await foto(page, cena, largura)
  await medirTentativa(faixa)
  await repetir(faixa).click()
  await page.waitForFunction(() => window.tentativaMedida.ms !== null, null, { timeout: 10000 })
  const { ms, desligado } = await page.evaluate(() => window.tentativaMedida)
  assert.equal(desligado, true, 'desligado enquanto tenta')
  // Folga para a máquina cheia: com o relógio fixo, o quadro daqui é um temporizador, que atrasa. Contando do toque dá menos de 200.
  assert.ok(ms >= 400, `"Tentando…" ficou ${Math.round(ms)} ms`)
  await repetir(faixa).waitFor({ timeout: 2000 })
  assert.equal(await comFoco(faixa), true, 'o foco fica na faixa')
  // A foto atrasa o relógio da medida acima: a de "Tentando…" sai num clique à parte.
  if (!FOTOS) return
  await repetir(faixa).click()
  await foto(page, `${cena}-tentando`, largura)
  await repetir(faixa).waitFor({ timeout: 2000 })
}
const alertas = (d) => d.getByRole('alert')
const foto = async (page, cena, largura) => { if (FOTOS) await page.screenshot({ path: `${FOTOS}${cena}-${largura}.png` }) }
const ate = async (page, condicao, mensagem) => {
  for (let i = 0; i < 25 && !(await condicao()); i++) await page.waitForTimeout(80)
  assert.ok(await condicao(), mensagem)
}
const presa = () => { let soltar; const promessa = new Promise((r) => { soltar = r }); return { promessa, soltar } }
const ficha = async (page, nome = MARINA.nome) => {
  await botao(page, `Abrir ficha de ${nome}`).click()
  const d = page.getByRole('dialog', { name: 'Ficha do cliente', exact: true })
  await d.getByLabel('Dados de contato').waitFor()
  return d
}
const editarNome = async (page) => {
  const d = await ficha(page)
  await botao(d, 'Editar dados').click()
  await d.getByLabel(/^Nome/).first().fill('Marina Exemplo Silva')
  return d
}
const salvar = (d) => botao(d, 'Salvar cadastro').click()

const PARTES = { avisos: /^C[13] /, ficha: /^C[24] / }
const PARTE = PARTES[process.env.PARTE_4168 ?? 'avisos']
const casos = []
const caso = (nome, largura, fn, opcoes) => {
  assert.equal(Object.values(PARTES).filter((parte) => parte.test(nome)).length, 1, `${nome}: cada caso roda em uma parte, e só uma`)
  if (PARTE.test(nome)) casos.push({ nome, largura, fn, opcoes })
}

for (const largura of [1440, 390]) {
  caso('C1 gravação sem resposta ganha o botão, que repete e conclui', largura, async ({ page, mock }) => {
    const d = await editarNome(page)
    mock.escrita = 'queda'
    await salvar(d)
    const faixa = alertas(d).filter({ hasText: 'Não deu para saber' })
    await faixa.waitFor()
    await foto(page, 'salvar', largura)
    await repetir(faixa).waitFor({ timeout: 1500 })
    const trava = presa(); mock.segura.escrita = trava.promessa
    await repetir(faixa).click()
    await ate(page, async () => mock.gravacoes === 2, 'repetiu a gravação')
    assert.equal(await tentando(faixa).isDisabled(), true, 'desligado enquanto salva')
    trava.soltar()
    await ate(page, async () => await faixa.evaluate((el) => el === document.activeElement).catch(() => false), 'o foco fica no aviso')
    await repetir(faixa).waitFor({ timeout: 2000 })
    assert.equal(await repetir(faixa).isDisabled(), false, 'religa depois da falha')
    mock.escrita = { json: { data: { ...MARINA, nome: 'Marina Exemplo Silva', revisao: 2 } } }
    await repetir(faixa).click()
    await ate(page, async () => mock.gravacoes === 3 && (await faixa.count()) === 0, 'grava e a faixa sai')
  })
  caso('C1 PDF com 500 troca a frase pelo botão', largura, async ({ page, mock }) => {
    const d = await ficha(page)
    mock.falha.pdf = INTERNO
    await botao(d, 'Baixar PDF').click()
    const faixa = alertas(d).filter({ hasText: 'A ficha em PDF não foi baixada.' })
    await faixa.waitFor()
    await faixa.scrollIntoViewIfNeeded()
    await foto(page, 'pdf', largura)
    await repetir(faixa).waitFor({ timeout: 1500 })
    assert.doesNotMatch(await faixa.locator('p').innerText(), /Tente de novo/)
    const antes = mock.lidos.pdf
    await repetir(faixa).click()
    await ate(page, async () => mock.lidos.pdf > antes, 'baixou outra vez')
  })
  caso('C2 três falhas viram uma faixa que busca todas', largura, async ({ page, mock }) => {
    Object.assign(mock.falha, { compras: INTERNO, pedidos: INTERNO })
    const d = await ficha(page)
    await ate(page, async () => (mock.lidos.pedidos ?? 0) >= 2 && (mock.lidos.compras ?? 0) >= 1, 'as leituras saíram')
    await page.waitForTimeout(500)
    await foto(page, 'tres', largura)
    assert.equal(await alertas(d).count(), 1, 'uma faixa só')
    const faixa = alertas(d).first()
    assert.match(await faixa.innerText(), /^Parte da ficha não carregou: compras, sugestões e pedidos\./)
    for (const linha of ['As compras não carregaram.', 'As sugestões não carregaram.', 'Os pedidos não carregaram.']) assert.equal(await d.getByText(linha, { exact: true }).count(), 1, linha)
    assert.equal(await repetir(d).count(), 1, 'um botão só')
    const antes = { ...mock.lidos }
    const trava = presa(); Object.assign(mock.segura, { compras: trava.promessa, pedidos: trava.promessa })
    mock.falha = {}
    await repetir(faixa).click()
    await ate(page, async () => mock.lidos.compras > antes.compras && mock.lidos.pedidos >= antes.pedidos + 2, 'buscou as três de novo')
    assert.equal(await faixa.isVisible(), true, 'não pisca')
    assert.equal(await tentando(faixa).isDisabled(), true, 'desligado enquanto busca')
    trava.soltar()
    await faixa.waitFor({ state: 'detached' })
  })
  caso('C2 só os pedidos: a frase de hoje no topo', largura, async ({ page, mock }) => {
    mock.falha.pedidos = INTERNO
    const d = await ficha(page)
    await d.getByText('Os pedidos não carregaram.').first().waitFor()
    await page.waitForTimeout(400)
    await foto(page, 'uma', largura)
    assert.equal(await alertas(d).count(), 1)
    assert.match(await alertas(d).innerText(), /^Os pedidos não carregaram\./)
    assert.equal(await d.getByRole('tabpanel').getByRole('button').count(), 0, 'a linha do bloco não tem botão')
    assert.equal(await alertas(d).evaluate((el) => Boolean(el.compareDocumentPosition(el.closest('dialog').querySelector('[data-resumo-do-cliente]')) & Node.DOCUMENT_POSITION_FOLLOWING)), true, 'acima das colunas')
    delete mock.falha.pedidos
    await repetir(alertas(d)).click()
    await alertas(d).waitFor({ state: 'detached' })
  }, { favorito: { nome: 'Prato da casa', pedidos: 3 } })
  caso('C3 telefone fixo: o rodapé fala, a legenda sai', largura, async ({ page }) => {
    const d = await ficha(page, OTAVIO.nome)
    await d.getByText('Para abrir pedido, troque o telefone por um celular do Brasil em Editar dados.').waitFor()
    await foto(page, 'celular', largura)
    assert.equal(await d.getByText('Sem celular para pedido').count(), 1, 'o selo fica')
    assert.equal(await d.locator('[data-resumo-do-cliente]').getByText(/O pedido vai pelo WhatsApp/).filter({ visible: true }).count(), 0, 'sem legenda no cartão')
  })
}
caso('C3 quem não abre pedido continua com a legenda', 390, async ({ page }) => {
  const d = await ficha(page, OTAVIO.nome)
  await d.locator('[data-resumo-do-cliente]').getByText(/cadastre um celular do Brasil com DDD/).waitFor()
}, { acoes: { ...ACOES, atenderConversas: false } })
caso('C2 a 768, faixa sem rolagem lateral', 768, async ({ page, mock }) => {
  Object.assign(mock.falha, { compras: INTERNO, pedidos: INTERNO })
  const d = await ficha(page)
  await alertas(d).filter({ hasText: 'compras, sugestões e pedidos' }).waitFor({ timeout: 2000 })
  assert.ok((await repetir(d).boundingBox()).height >= 44, 'alvo de toque')
}, { toque: true })
caso('C1 recusa 409 fica sem botão', 1440, async ({ page, mock }) => {
  const d = await editarNome(page)
  mock.escrita = erroDaApi(409, 'CONFLICT', 'Este cadastro mudou.')
  await salvar(d)
  await alertas(d).filter({ hasText: 'mudou' }).waitFor()
  assert.equal(await repetir(d).count(), 0)
})
caso('C1 cadastro novo repete com a mesma chave; 400 sem botão', 1440, async ({ page, mock }) => {
  await botao(page, 'Novo cliente').click()
  const d = page.getByRole('dialog', { name: 'Novo cliente', exact: true })
  await d.getByLabel(/^Nome/).first().fill('Carla Teste')
  mock.escrita = INTERNO
  await salvar(d)
  await repetir(d).click()
  await ate(page, async () => mock.gravacoes === 2, 'repetiu')
  assert.ok(mock.chaves[0], 'tem chave'); assert.equal(mock.chaves[1], mock.chaves[0], 'a mesma chave')
  await repetir(d).waitFor({ timeout: 2000 })
  mock.escrita = erroDaApi(400, 'VALIDATION_ERROR', 'O limite deste cadastro acabou.')
  await repetir(d).click()
  await alertas(d).filter({ hasText: 'O limite' }).waitFor()
  assert.equal(await repetir(d).count(), 0, 'recusa sem botão')
})
caso('C2 sem permissão: uma faixa sem botão', 1440, async ({ page, mock }) => {
  Object.assign(mock.falha, { compras: PROIBIDO, pedidos: PROIBIDO })
  const d = await ficha(page)
  await ate(page, async () => (await d.getByText(/não carregou|não carregaram/).count()) >= 4, 'faixa e linhas')
  assert.equal(await alertas(d).count(), 1)
  assert.equal(await repetir(d).count(), 0)
})
caso('C4 atalho leva à aba Pedidos', 390, async ({ page }) => {
  const d = await ficha(page)
  const quadro = d.getByLabel('Números do cliente'); await quadro.waitFor()
  await d.getByRole('tab', { name: /Pedidos/ }).waitFor()
  await foto(page, 'atalho', 390)
  const atalho = botao(d, 'Ver pedidos')
  await atalho.waitFor({ timeout: 1500 })
  const com = (await quadro.boundingBox()).height
  const sem = await atalho.evaluate((el) => { const dd = el.parentElement; dd.style.display = 'none'; const h = el.closest('dl').getBoundingClientRect().height; dd.style.display = ''; return h })
  assert.ok(com - sem <= 24, `o quadro cresceu ${com - sem} px`)
  assert.ok((await atalho.boundingBox()).height >= 44, 'alvo de 44 px')
  await d.getByRole('tab', { name: /Endereços/ }).click()
  await atalho.scrollIntoViewIfNeeded()
  await atalho.click()
  const aba = d.getByRole('tab', { name: /Pedidos/ })
  await foto(page, 'atalho-depois', 390)
  assert.equal(await aba.getAttribute('aria-selected'), 'true')
  assert.equal(await aba.evaluate((el) => el === document.activeElement), true, 'foco na aba')
  const caixa = await aba.boundingBox()
  assert.ok(caixa.y >= 0 && caixa.y < 422, `a aba subiu para a tela (${caixa.y})`)
})
caso('C4 sem atalho a 1440', 1440, async ({ page }) => {
  const d = await ficha(page)
  await d.getByLabel('Números do cliente').waitFor()
  assert.equal(await botao(d, 'Ver pedidos').count(), 0)
})
caso('C4 sem atalho sem pedidos', 390, async ({ page }) => {
  const d = await ficha(page, LIA.nome)
  await d.getByLabel('Números do cliente').waitFor()
  assert.equal(await botao(d, 'Ver pedidos').count(), 0)
})

for (const largura of [768, 390]) {
  caso('C1 salvar: a segunda falha rápida dá sinal', largura, async ({ page, mock }) => {
    const d = await editarNome(page)
    mock.escrita = INTERNO
    await salvar(d)
    const faixa = alertas(d).filter({ has: page.locator('p') }).first()
    await repetir(faixa).waitFor()
    await repetiuEFalhou(page, faixa, 'i3-salvar', largura)
  })
  caso('C2 ficha: a segunda falha rápida dá sinal', largura, async ({ page, mock }) => {
    Object.assign(mock.falha, { compras: INTERNO, pedidos: INTERNO })
    const d = await ficha(page)
    const faixa = alertas(d).filter({ hasText: 'compras, sugestões e pedidos' })
    await faixa.waitFor()
    await repetiuEFalhou(page, faixa, 'i3-ficha', largura)
  })
  caso('C1 PDF: a segunda falha mantém o foco e o sucesso volta ao botão', largura, async ({ page, mock }) => {
    const d = await ficha(page)
    mock.falha.pdf = INTERNO
    await botao(d, 'Baixar PDF').click()
    const faixa = alertas(d).filter({ hasText: 'A ficha em PDF não foi baixada.' })
    await faixa.waitFor()
    await repetiuEFalhou(page, faixa, 'i3-pdf', largura)
    delete mock.falha.pdf
    mock.pdf = '%PDF-1.4 teste'
    await repetir(faixa).click()
    await faixa.waitFor({ state: 'detached' })
    await ate(page, () => comFoco(botao(d, 'Baixar PDF')), 'o foco vai para "Baixar PDF"')
  })
}
caso('C2 uma parte carrega antes: a frase não muda no meio', 1440, async ({ page, mock }) => {
  Object.assign(mock.falha, { compras: INTERNO, pedidos: INTERNO })
  const d = await ficha(page)
  const faixa = alertas(d)
  await faixa.filter({ hasText: 'compras, sugestões e pedidos' }).waitFor()
  const antes = await faixa.locator('p').innerText()
  const lidas = mock.lidos.compras
  const trava = presa(); mock.segura.pedidos = trava.promessa
  delete mock.falha.compras
  await repetir(faixa).click()
  await ate(page, async () => mock.lidos.compras > lidas, 'buscou as compras')
  await page.waitForTimeout(900)
  assert.equal(await faixa.locator('p').innerText(), antes, 'a frase não muda enquanto ainda lê')
  trava.soltar()
  await repetir(faixa).waitFor({ timeout: 3000 })
  assert.match(await faixa.locator('p').innerText(), /sugestões e pedidos\./)
  assert.doesNotMatch(await faixa.locator('p').innerText(), /compras,/)
})
caso('C2 tudo carregou: a faixa sai e o foco vai para o título', 1440, async ({ page, mock }) => {
  Object.assign(mock.falha, { compras: INTERNO, pedidos: INTERNO })
  const d = await ficha(page)
  const faixa = alertas(d).filter({ hasText: 'compras, sugestões e pedidos' })
  await faixa.waitFor()
  mock.falha = {}
  await repetir(faixa).click()
  await faixa.waitFor({ state: 'detached' })
  await ate(page, () => comFoco(d.locator('[data-titulo-do-dialogo]')), 'o foco vai para o título da janela')
})
caso('C2 o motivo só entra quando é o mesmo em todas as partes', 1440, async ({ page, mock }) => {
  const SO_O_QUE = 'Parte da ficha não carregou: compras, sugestões e pedidos.'
  const frase = async (compras, pedidos) => {
    Object.assign(mock.falha, { compras, pedidos })
    const d = await ficha(page)
    await alertas(d).filter({ hasText: 'compras, sugestões e pedidos' }).waitFor()
    const texto = await alertas(d).locator('p').innerText()
    await botao(d, 'Fechar').last().click()
    await d.waitFor({ state: 'detached' })
    return texto
  }
  assert.equal(await frase(PROIBIDO, INTERNO), SO_O_QUE, 'motivos diferentes: sem motivo')
  assert.notEqual(await frase(PROIBIDO, PROIBIDO), SO_O_QUE, 'o mesmo motivo: diz qual')
})
// #4168 (I1): trocar telefone ou documento depois de "Cadastrar mesmo assim" volta a perguntar.
for (const troca of [true, false]) {
  caso(`C1 repetido sem resposta: ${troca ? 'com o documento trocado pergunta de novo' : 'sem troca grava sem perguntar'}`, 1440, async ({ page, mock }) => {
    mock.parecidos = [{ ...LIA, documento: '39053344705' }, OTAVIO]
    await botao(page, 'Novo cliente').click()
    const d = page.getByRole('dialog', { name: 'Novo cliente', exact: true })
    await d.getByLabel(/^Nome/).first().fill('Carla Teste')
    await d.getByLabel(/^Telefone/).first().fill('1130000000')
    mock.escrita = INTERNO
    await salvar(d)
    await botao(d, 'Cadastrar mesmo assim').click()
    await repetir(d).waitFor()
    assert.equal(mock.gravacoes, 1)
    if (troca) await d.getByLabel(/^(CPF|CNPJ|Documento)/).first().fill('39053344705')
    await repetir(d).click()
    if (troca) {
      await botao(d, 'Cadastrar mesmo assim').waitFor({ timeout: 2000 })
      assert.equal(mock.gravacoes, 1, 'não grava sem perguntar')
    } else {
      await ate(page, async () => mock.gravacoes === 2, 'repetiu')
      assert.equal(mock.chaves[1], mock.chaves[0], 'a mesma chave')
      assert.equal(await botao(d, 'Cadastrar mesmo assim').count(), 0, 'sem perguntar')
    }
  })
}
// #4168: a edição salva sem resposta volta com 409 na repetição; a outra edição é a dela mesma.
const ALTERADO = erroDaApi(409, 'CLIENTE_ALTERADO', 'Outra edição foi salva para esta pessoa.')
const SALVA = { ...MARINA, nome: 'Marina Exemplo Silva', revisao: 2 }
const EMPRESA = { tipoPessoa: 'juridica', nomeFantasia: 'Loja Exemplo', inscricaoEstadual: '123456' }
const caiuDepoisDeGravar = async (page, mock, gravado) => {
  const d = await editarNome(page)
  mock.escrita = 'queda'
  await salvar(d)
  await repetir(d).waitFor()
  mock.salvo = gravado
  mock.escrita = ALTERADO
  return d
}
caso('C4 salvo sem resposta: repetir fecha como salvo', 1440, async ({ page, mock }) => {
  const d = await caiuDepoisDeGravar(page, mock, SALVA)
  await repetir(d).click()
  await d.waitFor({ state: 'detached', timeout: 3000 })
  await page.getByText('Cadastro salvo.').first().waitFor()
  assert.equal(mock.gravacoes, 2)
})
caso('C4 outra pessoa editou no meio: o conflito aparece', 1440, async ({ page, mock }) => {
  const d = await caiuDepoisDeGravar(page, mock, { ...MARINA, nome: 'Marina de Outra Mesa', revisao: 3 })
  await repetir(d).click()
  await alertas(d).filter({ hasText: 'Este cadastro mudou.' }).waitFor()
  assert.equal(mock.gravacoes, 2)
})
caso('C4 mudou mais um campo depois da queda: salva por cima com a revisão nova', 1440, async ({ page, mock }) => {
  const d = await caiuDepoisDeGravar(page, mock, SALVA)
  await d.getByLabel(/^Nome/).first().fill('Marina Exemplo Souza')
  mock.escritas = [ALTERADO]
  mock.escrita = { json: { data: { ...SALVA, nome: 'Marina Exemplo Souza', revisao: 3 } } }
  await repetir(d).click()
  await d.waitFor({ state: 'detached', timeout: 3000 })
  assert.equal(mock.gravacoes, 3)
  assert.equal(mock.corpos[2].revisao, 2)
  assert.equal(mock.corpos[2].nome, 'Marina Exemplo Souza')
})
// #4168: o servidor não grava como foi digitado: apaga os dados de empresa de quem não é e tira o espaço do telefone.
const fechaComoSalvo = async (page, mock, d) => {
  await repetir(d).click()
  await d.waitFor({ state: 'detached', timeout: 3000 })
  assert.equal(mock.gravacoes, 2)
}
caso('C4 pessoa jurídica que vira física: repetir fecha como salvo', 1440, async ({ page, mock }) => {
  mock.salvo = { ...MARINA, ...EMPRESA }
  const d = await ficha(page)
  await botao(d, 'Editar dados').click()
  await d.getByLabel('Tipo de pessoa').click()
  await page.getByRole('option', { name: /f.sica/i }).click()
  mock.escrita = 'queda'
  await salvar(d)
  await repetir(d).waitFor()
  mock.salvo = { ...MARINA, nomeFantasia: null, inscricaoEstadual: null, revisao: 2 }
  mock.escrita = ALTERADO
  await fechaComoSalvo(page, mock, d)
})
for (const [digitado, gravado] of [['+51 987 654 321', '+51987654321'], ['(+55) 11 97000-0000', '+5511970000000'], ['11 97000/0000', '11970000000']]) {
  caso(`C4 telefone "${digitado}": repetir fecha como salvo`, 1440, async ({ page, mock }) => {
    const d = await ficha(page)
    await botao(d, 'Editar dados').click()
    await d.getByLabel(/^Telefone/).first().fill(digitado)
    mock.escrita = 'queda'
    await salvar(d)
    await repetir(d).waitFor()
    mock.salvo = { ...MARINA, telefone: gravado, revisao: 2 }
    mock.escrita = ALTERADO
    await fechaComoSalvo(page, mock, d)
  })
}
caso('C4 repetir com o primeiro envio ainda gravando: fecha como salvo', 1440, async ({ page, mock }) => {
  const d = await caiuDepoisDeGravar(page, mock, SALVA)
  mock.escrita = erroDaApi(409, 'CONCURRENCY_CONFLICT', 'Os dados foram alterados por outro processo.')
  await fechaComoSalvo(page, mock, d)
})
for (const mudou of [false, true]) {
  caso(`C4 releitura que cai mantém o botão${mudou ? ', mesmo com outro campo mudado depois da queda' : ''}`, 1440, async ({ page, mock }) => {
    const d = await caiuDepoisDeGravar(page, mock, SALVA)
    if (mudou) await d.getByLabel(/^Nome/).first().fill('Marina Exemplo Souza')
    mock.falha.ficha = INTERNO
    await repetir(d).click()
    await ate(page, async () => mock.gravacoes === 2, 'tentou gravar')
    await repetir(d).waitFor({ timeout: 3000 })
    assert.equal(await alertas(d).filter({ hasText: 'Este cadastro mudou.' }).count(), 0, 'a releitura caída não é conflito')
    delete mock.falha.ficha
    if (mudou) {
      mock.escritas = [ALTERADO]
      mock.escrita = { json: { data: { ...SALVA, nome: 'Marina Exemplo Souza', revisao: 3 } } }
    }
    await repetir(d).click()
    await d.waitFor({ state: 'detached', timeout: 3000 })
    assert.equal(mock.gravacoes, mudou ? 4 : 3)
  })
}
for (const [oQue, antes, depois] of [['outro campo', {}, { email: 'outra@exemplo.com' }], ['o nome fantasia da empresa', EMPRESA, { ...EMPRESA, nomeFantasia: 'Loja Nova' }]]) {
  caso(`C4 outra pessoa mudou ${oQue}: o conflito aparece e nada é gravado por cima`, 1440, async ({ page, mock }) => {
    mock.salvo = { ...MARINA, ...antes }
    const d = await caiuDepoisDeGravar(page, mock, { ...SALVA, ...depois, revisao: 3 })
    await repetir(d).click()
    await alertas(d).filter({ hasText: 'Este cadastro mudou.' }).waitFor()
    assert.equal(mock.gravacoes, 2)
  })
}

async function rodar({ nome, largura, fn, opcoes }) {
  const cena = await abrir(largura, opcoes)
  try {
    await cena.page.goto(`${URL_CONSOLE}/#/m/cadastros/clientes`, { timeout: 40000 })
    await cena.page.getByRole('button', { name: `Abrir ficha de ${MARINA.nome}` }).waitFor({ timeout: 30000 })
    await fn(cena)
    assert.equal(await cena.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth && [...document.querySelectorAll('dialog[open]')].every((el) => el.scrollWidth <= el.clientWidth)), true, 'sem rolagem lateral')
    console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${e.message.split('\n').filter(Boolean).slice(0, 4).join(' | ').slice(0, 300)}`)
  } finally { await cena.contexto.close() }
}
for (let i = 0; i < casos.length; i += 3) await Promise.all(casos.slice(i, i + 3).map(rodar))
await browser.close()
console.log(falhas.length ? `${falhas.length} de ${casos.length} falharam` : `${casos.length} casos ok`)
process.exit(falhas.length ? 1 : 0)
