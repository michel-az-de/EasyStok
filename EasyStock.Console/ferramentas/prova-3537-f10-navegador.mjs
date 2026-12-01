// #3537 F10: o "Novo pedido" abre DENTRO do Console, com o formulário inteiro desde a abertura, mesmo sem cliente.
// Casos: (a) menu, trilho e topo à vista e clicáveis; (b) todas as seções sem cliente, dentro da área em 1912x914;
// (c) item, janela e pagamento sem cliente sobrevivem à escolha; (d) nenhuma escrita antes da escolha; (e) o menu
// navega, fica e guarda o rascunho, e o Voltar do navegador volta à lista; (f) rascunho do cliente soma, pedido em
// andamento avisa sem apagar; (g) durante o Registrar o menu não navega; (h) sem rolagem lateral em 1912, 1440 e 390.
// HTTP controlado (nada sai para API ou WhatsApp reais). Prints em PRINTS_DIR.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve, join } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const PRINTS = process.env.PRINTS_DIR ?? resolve(import.meta.dirname, '../.build/3537')
mkdirSync(PRINTS, { recursive: true })

const ANA = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0, ehCliente: false }
const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
const CATEGORIAS = ['Lasanhas', 'Salgados', 'Sobremesas']
const NOMES = ['Lasanha Bolonhesa', 'Coxinha', 'Pudim', 'Lasanha Quatro Queijos', 'Empada', 'Brigadeiro', 'Lasanha de Frango', 'Esfiha', 'Torta de Limão', 'Risole', 'Mousse', 'Quibe']
const IDS = ['lasanha', 'coxinha', 'pudim', 'lasanha4', 'empada', 'brigadeiro', 'lasanhaf', 'esfiha', 'torta', 'risole', 'mousse', 'quibe']
const itensDoCardapio = IDS.map((id, i) => ({
  id, nome: NOMES[i], categoria: CATEGORIAS[i < 4 ? 0 : i < 8 ? 1 : 2], precoCentavos: 1800, estoqueAtual: id === 'quibe' ? 0 : id === 'coxinha' ? 2 : 9,
  disponivel: true, linha: 'paraServir', fotoUrl: `/api/fotos/${id}.svg`,
}))
const cardapio = { itens: itensDoCardapio, porcoes: { lasanha: [{ id: 'p600', rotulo: '600 g', preco: 48, disponivel: true, padrao: true }, { id: 'p1000', rotulo: '1 kg', preco: 79, disponivel: true, padrao: false }] } }
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const janelaDeEntrega = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
const PEDIDO = '11111111-2222-3333-4444-555555555555'
const CHAVE_RASCUNHOS = 'easystok.rascunhos.pedido:empresa:tatiana'

const falhas = []
const erros = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 4).join(' ').slice(0, 220)}`) } }
const browser = await chromium.launch({ headless: true })

async function abrir(largura, altura, { emAndamento = false, rascunhoDoCliente = null, demoraRegistro = 250, abrirForm = true } = {}) {
  const toque = largura < 500
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(([chave, rascunho]) => {
    if (sessionStorage.getItem('easystok.sessao')) return
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja do fecho' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } }))
    if (rascunho) sessionStorage.setItem(chave, JSON.stringify({ 'cli-0': rascunho }))
  }, [CHAVE_RASCUNHOS, rascunhoDoCliente])
  const conversa = () => ({ id: 'conv-cli-0', contatoNome: ANA.nome, contatoIdExterno: ANA.telefone.slice(1), clienteId: ANA.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null, ...(emAndamento ? { pedidoEmAndamentoId: PEDIDO, pedidoStatus: 'aguardando_pagamento' } : {}) })
  const mock = { escritas: [], corpos: [] }
  let aberta = false, gerado = false
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    if (path.startsWith('/api/fotos/')) return route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="80" height="80"><rect width="80" height="80" fill="#c96"/></svg>' })
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (metodo !== 'GET') mock.escritas.push(`${metodo} ${path}`)
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (path.endsWith('/simulacao')) {
      const soma = (req.postDataJSON()?.itens ?? []).reduce((s, i) => s + (i.quantidade ?? i.qtd ?? 0) * (i.variacaoId ? 48 : 18), 0)
      return ok({ frete: 8, total: soma + 8, freteACombinar: false })
    }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/conv-cli-0/pedido') {
      mock.corpos.push(req.postDataJSON()); gerado = true
      await new Promise((r) => setTimeout(r, demoraRegistro))
      return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null })
    }
    if (metodo !== 'GET') return route.fulfill({ status: 500, json: { error: { code: 'HTTP_500', message: 'Escrita fora desta prova' } } })
    if (path.endsWith('/comandas-cliente')) return ok([])
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
    if (path === '/api/clientes') return ok([ANA], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/clientes/buscar') return ok([ANA])
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    if (path === '/api/clientes/cli-0') return ok({ cliente: ANA, enderecos: [endereco], alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) return emAndamento ? ok({ pedidoId: PEDIDO, numeroComanda: '42', status: 'aguardando_pagamento', itens: [], total: 26, totalPago: 0, frete: 8 }) : ok(gerado ? { pedidoId: PEDIDO, numeroComanda: '42', status: 'aguardando_pagamento', itens: [], total: 26, totalPago: 0, frete: 8 } : null)
    if (path.endsWith('/dossie')) return ok({ cliente: ANA, enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/cadastros/metodos-pagamento') return ok([{ id: 'm1', codigo: 'debito', nome: 'Cartão de débito', ativo: true }])
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok(cardapio)
    if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [janelaDeEntrega] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(8000)
  page.on('pageerror', (e) => erros.push(e.message))
  const tocar = (alvo) => (toque ? alvo.tap() : alvo.click())
  await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 120000 })
  const novo = page.getByRole('button', { name: /^(Novo|Continuar) pedido$/ })
  try { await novo.first().waitFor({ timeout: 60000 }) } catch (e) { await page.screenshot({ path: join(PRINTS, 'f10-sem-botao.png') }); throw new Error(`sem botão Novo pedido; erros: ${erros.join(' | ')}; texto: ${(await page.locator('body').innerText()).replace(/\s+/g, ' ').slice(0, 300)}`) }
  const pagina = page.getByRole('region', { name: 'Novo pedido', exact: true })
  if (abrirForm) { await tocar(novo.first()); await pagina.waitFor() }
  return { contexto, page, mock, tocar, pagina, novo, toque }
}

const escolherCliente = async (a) => {
  await a.pagina.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
  const opcao = a.page.getByRole('option', { name: /Ana Paula/ })
  await opcao.waitFor()
  await a.tocar(opcao)
  await a.page.getByRole('region', { name: /^Novo pedido de Ana Paula$|^Pedido registrado$/ }).or(a.page.getByRole('region', { name: 'Novo pedido de Ana Paula' })).first().waitFor()
}
const cardapioDe = (a) => a.pagina.getByRole('region', { name: 'Cardápio do dia', exact: true })
const montarSemCliente = async (a) => {
  const menu = cardapioDe(a)
  const lasanha = menu.getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first()
  await lasanha.waitFor({ timeout: 30000 })
  await a.tocar(lasanha); await a.tocar(lasanha)
  await a.tocar(menu.getByRole('button', { name: /^Somar Coxinha/ }).first())
  await a.pagina.getByText(/3 itens · /).first().waitFor()
  const entrega = a.pagina.getByRole('region', { name: 'Entrega e pagamento', exact: true })
  await entrega.getByRole('combobox', { name: 'Dia e horário' }).selectOption({ index: 1 })
  await a.tocar(entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Maquininha/i }).first())
  return entrega
}
// F10b: o cartão do prato (foto, cápsulas, disponibilidade) e a primeira visão da página.
const cartaoDe = (a, nome) => cardapioDe(a).locator('li[data-prato]').filter({ has: a.page.getByRole('heading', { name: nome, exact: true }) })
const geometriaDaPrimeiraVisao = (page) => page.evaluate(() => {
  const dentro = (e, r) => { const b = e.getBoundingClientRect(); return b.height > 0 && b.top >= r.top - 1 && b.bottom <= r.bottom + 1 && b.left >= r.left - 1 && b.right <= r.right + 1 }
  const area = document.querySelector('[data-area-do-pedido]').getBoundingClientRect()
  const menu = document.querySelector('[data-area-do-pedido] [aria-label="Cardápio do dia"]')
  const centro = document.querySelector('[data-area-do-pedido] [aria-label="Pedido"]').parentElement
  const caixaMenu = menu.getBoundingClientRect()
  const pratos = [...menu.querySelectorAll('li[data-prato]')]
  const aviso = [...document.querySelectorAll('[data-area-do-pedido] label')].find((l) => /Avisar/.test(l.textContent))
  const escolha = [...document.querySelectorAll('[data-area-do-pedido] *')].filter((e) => e.children.length === 0 && e.textContent.trim() === 'Escolha o cliente' && e.getBoundingClientRect().height > 0)
  const resumo = [...document.querySelectorAll('[data-area-do-pedido] [aria-label="Resumo do pedido"] dd')].map((e) => Math.round(e.getBoundingClientRect().height))
  const h3 = (t) => [...document.querySelectorAll('[data-area-do-pedido] h3')].find((e) => e.textContent.trim() === t)
  return {
    pratosInteiros: pratos.filter((e) => dentro(e, caixaMenu)).length,
    avisoInteiro: aviso ? dentro(aviso, centro.getBoundingClientRect()) : false,
    escolhas: escolha.length,
    cadastrarEndereco: [...document.querySelectorAll('[data-area-do-pedido] button')].filter((e) => /Cadastrar endereço/.test(e.textContent)).length,
    resumo,
    margemJanela: Math.round(h3('Janela de entrega')?.getBoundingClientRect().left ?? -1) - Math.round(h3('Entrega')?.getBoundingClientRect().left ?? -2),
    registrar: dentro(document.querySelector('[data-area-do-pedido] button[class*="registrar"]'), area),
    resumoDentro: dentro(document.querySelector('[data-area-do-pedido] [aria-label="Resumo do pedido"]'), area),
    paginaRola: document.documentElement.scrollHeight - innerHeight,
  }
})
const semRolagemLateral = async (page) => {
  const r = await page.evaluate(() => ({
    pagina: document.documentElement.scrollWidth - document.documentElement.clientWidth,
    fora: [...document.querySelectorAll('[data-area-do-pedido] *')].filter((e) => { const b = e.getBoundingClientRect(); return b.width > 0 && b.right > document.documentElement.clientWidth + 1 }).slice(0, 4).map((e) => `${e.tagName.toLowerCase()}.${String(e.className).slice(0, 30)}:${Math.round(e.getBoundingClientRect().right)}`),
  }))
  return r.pagina > 0 || r.fora.length ? JSON.stringify(r) : 0
}
const foto = (page, nome) => page.screenshot({ path: join(PRINTS, nome) })

// 1912x914: abertura sem cliente, montagem sem cliente, escolha do cliente.
{
  const a = await abrir(1912, 914)
  await conferir('(a) menu, trilho e topo à vista e clicáveis', async () => {
    const r = await a.page.evaluate(() => {
      const fora = []
      for (const e of document.querySelectorAll('header, aside, nav')) {
        const b = e.getBoundingClientRect()
        if (b.width < 8 || b.height < 8 || getComputedStyle(e).visibility === 'hidden') continue
        const alvo = document.elementFromPoint(b.x + b.width / 2, b.y + b.height / 2)
        if (!alvo || !(e === alvo || e.contains(alvo))) fora.push(`${e.tagName.toLowerCase()}[${e.getAttribute('aria-label') ?? ''}]`)
      }
      const dentro = document.querySelector('[data-area-do-pedido]')
      return { fora, area: Boolean(dentro), dialogoAberto: Boolean(document.querySelector('dialog[open]')) }
    })
    assert.equal(r.area, true, 'sem área do pedido marcada')
    assert.equal(r.dialogoAberto, false, 'há <dialog> aberto cobrindo o sistema')
    assert.deepEqual(r.fora, [], `cobertos: ${r.fora}`)
  })
  await conferir('(b) todas as seções sem cliente, dentro da área, sem rolar', async () => {
    const p = a.pagina
    await p.getByRole('combobox', { name: 'Buscar cliente' }).waitFor()
    for (const nome of ['Nome do cadastro', 'Telefone do cadastro', 'E-mail', 'CPF ou CNPJ', 'Endereço de entrega']) assert.equal(await p.getByRole('textbox', { name: nome, exact: true }).isDisabled(), true, `${nome} habilitado`)
    await cardapioDe(a).getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor({ timeout: 30000 })
    await p.getByRole('heading', { name: 'Itens do pedido' }).waitFor()
    await p.getByRole('region', { name: 'Entrega e pagamento', exact: true }).waitFor()
    await p.getByRole('complementary', { name: 'Resumo do pedido' }).waitFor()
    assert.equal(await p.getByRole('checkbox', { name: /Pago agora/ }).isDisabled(), true, 'Pago agora habilitado')
    assert.equal(await p.getByRole('checkbox', { name: /Avisar/ }).isDisabled(), true, 'aviso habilitado')
    await p.getByText('Depois do cliente').first().waitFor()
    assert.equal(await p.getByRole('button', { name: 'Registrar pedido' }).getAttribute('aria-disabled'), 'true')
    const g = await a.page.evaluate(() => {
      const area = document.querySelector('[data-area-do-pedido]').getBoundingClientRect()
      const fora = []
      for (const [rotulo, sel] of [['cliente', '[aria-label="Cliente do pedido"]'], ['cardapio', '[aria-label="Cardápio do dia"]'], ['pedido', '[aria-label="Pedido"]'], ['entrega', '[aria-label="Entrega e pagamento"]'], ['resumo', '[aria-label="Resumo do pedido"]'], ['registrar', 'button[class*="registrar"]']]) {
        const e = document.querySelector(`[data-area-do-pedido] ${sel}`)
        if (!e) { fora.push(`${rotulo} ausente`); continue }
        const b = e.getBoundingClientRect()
        if (b.height < 20 || b.top < area.top - 1 || b.bottom > area.bottom + 1 || b.left < area.left - 1 || b.right > area.right + 1) fora.push(`${rotulo} ${Math.round(b.top)}-${Math.round(b.bottom)} fora de ${Math.round(area.top)}-${Math.round(area.bottom)}`)
      }
      const rolando = [...document.querySelectorAll('[data-area-do-pedido] [data-corpo-da-pagina]')].map((e) => e.scrollHeight - e.clientHeight)
      return { fora, rolando, pagina: document.documentElement.scrollHeight - innerHeight }
    })
    assert.deepEqual(g.fora, [], g.fora.join('; '))
    assert.ok(g.rolando.every((r) => r <= 1) && g.pagina <= 1, `rola: ${JSON.stringify(g)}`)
  })
  await conferir('(1,3,4,5,6) primeira visão sem cliente: 5 pratos inteiros, aviso inteiro, um só "Escolha o cliente", resumo em uma linha', async () => {
    await cardapioDe(a).locator('li[data-prato]').first().waitFor()
    const g = await geometriaDaPrimeiraVisao(a.page)
    assert.ok(g.pratosInteiros >= 5, `pratos inteiros ${g.pratosInteiros}`)
    assert.equal(g.avisoInteiro, true, 'aviso ao cliente fora da área visível do centro')
    assert.equal(g.escolhas, 1, `"Escolha o cliente" visível ${g.escolhas}x`)
    assert.equal(g.cadastrarEndereco, 0, '"Cadastrar endereço" sem cliente')
    assert.ok(g.resumo.every((h) => h <= 30), `valores do resumo quebram: ${g.resumo}`)
    assert.equal(g.margemJanela, 0, `"Janela de entrega" desalinhada em ${g.margemJanela}px`)
  })
  await conferir('(1,2) cápsulas lado a lado com preço e disponibilidade com dado, em linguagem curta', async () => {
    const lasanha = cartaoDe(a, 'Lasanha Bolonhesa')
    const c = lasanha.locator('[data-capsula]')
    assert.equal(await c.count(), 2)
    const [x, y] = await Promise.all([c.nth(0).boundingBox(), c.nth(1).boundingBox()])
    assert.ok(Math.abs(x.y - y.y) < 4 && y.x > x.x, 'cápsulas não estão lado a lado')
    assert.match(await c.nth(0).innerText(), /600 g.*R\$\s*48,00/s)
    assert.match(await c.nth(1).innerText(), /1 kg.*R\$\s*79,00/s)
    assert.ok(await lasanha.locator('img').count() >= 1, 'sem foto')
    assert.match(await lasanha.innerText(), /Disponível · 9/)
    assert.match(await cartaoDe(a, 'Coxinha').innerText(), /Só 2 restantes/)
    assert.match(await cartaoDe(a, 'Quibe').innerText(), /Esgotado/)
    assert.ok((await cartaoDe(a, 'Coxinha').locator('[data-capsula] svg').count()) >= 1, 'prato sem porção sem o "+"')
  })
  await conferir('(2) esgotado avisa, sugere outro prato e ainda vende (RN-48)', async () => {
    const cartao = cartaoDe(a, 'Quibe')
    assert.match(await cartao.innerText(), /Esgotado, mas ainda vende/)
    assert.match(await cartao.innerText(), /No lugar dele: /)
    const quibe = cartao.locator('[data-capsula] button').first()
    assert.equal(await quibe.isDisabled(), false, 'esgotado travado')
    await quibe.click()
    await cartao.getByRole('button', { name: /Tirar uma unidade de Quibe/ }).click()
    await cardapioDe(a).evaluate((e) => { e.scrollTop = 0 })
    await a.pagina.getByText('Nenhum item ainda').first().waitFor()
  })
  await conferir('(3) ingredientes e detalhes continua acessível', async () => {
    const b = cartaoDe(a, 'Empada').getByRole('button', { name: /Ingredientes e detalhes de Empada/ })
    assert.ok((await b.boundingBox()).height >= 36)
  })
  await foto(a.page, 'f10-1912-sem-cliente.png')
  await conferir('(h) 1912 sem rolagem lateral', async () => assert.equal(await semRolagemLateral(a.page), 0))

  await montarSemCliente(a)
  await conferir('(d) nenhuma escrita antes da escolha', async () => assert.deepEqual(a.mock.escritas, []))
  await conferir('(1) a cápsula mostra a quantidade no pedido e como tirar', async () => {
    const c = cartaoDe(a, 'Lasanha Bolonhesa').locator('[data-capsula]').first()
    assert.match(await c.innerText(), /2/)
    await c.getByRole('button', { name: /Tirar uma unidade de Lasanha Bolonhesa 600 g/ }).waitFor()
  })
  await conferir('(4) com itens: coluna do meio rola, resumo e rodapé ficam fixos, página não rola', async () => {
    const g = await geometriaDaPrimeiraVisao(a.page)
    assert.equal(g.registrar && g.resumoDentro, true, 'resumo ou rodapé fora da área')
    assert.ok(g.paginaRola <= 1, `página rola ${g.paginaRola}`)
    assert.ok(g.pratosInteiros >= 5, `pratos inteiros ${g.pratosInteiros}`)
    assert.ok(g.resumo.every((h) => h <= 30), `valores do resumo quebram: ${g.resumo}`)
  })
  await a.page.evaluate(() => { document.querySelector('[data-area-do-pedido] [aria-label="Pedido"]').parentElement.scrollTop = 0 })
  await foto(a.page, 'f10-1912-com-itens.png')
  await escolherCliente(a)
  const depois = a.page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
  await conferir('(c) item, quantidade, janela e pagamento sobrevivem à escolha', async () => {
    await depois.getByText(/3 itens · /).first().waitFor()
    assert.equal(await depois.getByLabel(/^Unidades de Lasanha/).first().inputValue(), '2')
    assert.equal(await depois.getByLabel('Unidades de Coxinha').first().inputValue(), '1')
    assert.equal(await depois.getByRole('region', { name: 'Entrega e pagamento', exact: true }).locator('input[type="date"]').inputValue(), amanha)
    assert.equal(await depois.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Maquininha/i }).first().isChecked(), true)
    assert.equal(await depois.getByRole('textbox', { name: 'Nome do cadastro', exact: true }).isDisabled(), false)
  })
  await conferir('(d) só a abertura da conversa depois da escolha', async () => assert.deepEqual(a.mock.escritas, ['POST /api/atendimento/conversas/do-cliente']))
  await conferir('(c) a cópia sem cliente some depois de passar para o cliente', async () => {
    const guardado = await a.page.evaluate((k) => JSON.parse(sessionStorage.getItem(k) ?? '{}'), CHAVE_RASCUNHOS)
    assert.deepEqual(Object.keys(guardado), ['cli-0'], JSON.stringify(Object.keys(guardado)))
  })
  await a.page.waitForTimeout(600)
  await conferir('(5) com cliente: um só "Escolha o cliente" fora, e a nota do endereço não repete a opção marcada', async () => {
    const t = await depois.innerText()
    assert.equal((t.match(/Escolha o cliente/g) ?? []).length, 0)
    assert.equal(/Entrega no endereço salvo/.test(t), false, 'nota repete o endereço marcado')
  })
  await foto(a.page, 'f10-1912-com-cliente.png')

  // (e) o menu navega, fica na tela clicada e guarda o rascunho; reabrir restaura; o Voltar do navegador volta à lista.
  await conferir('(e) clique no menu navega, fica e guarda o rascunho', async () => {
    const link = a.page.locator('[data-conteudo-console] > aside a:not([aria-current])').first()
    const destino = await link.getAttribute('href')
    await link.click()
    await a.page.waitForFunction((h) => location.hash === new URL(h, location.href).hash, destino)
    await a.page.waitForTimeout(400)
    assert.equal(await a.page.getByRole('region', { name: /^Novo pedido/ }).count(), 0, 'o formulário continuou aberto')
    assert.equal(await a.page.evaluate(() => location.hash), new URL(destino, 'http://x').hash)
    assert.equal(await a.page.evaluate(() => [...document.querySelectorAll('[data-area-do-pedido] > *')].every((e) => getComputedStyle(e).display !== 'none')), true, 'tela de baixo ficou escondida')
    const guardado = await a.page.evaluate((k) => JSON.parse(sessionStorage.getItem(k) ?? '{}')['cli-0']?.itens?.length ?? 0, CHAVE_RASCUNHOS)
    assert.equal(guardado, 2)
  })
  await conferir('(e) reabrir restaura e o Voltar do navegador mostra a lista com a hash intacta', async () => {
    await a.page.evaluate(() => { location.hash = '#/m/cadastros/pedidos' })
    await a.page.waitForFunction(() => location.hash.endsWith('/pedidos'))
    const hash = await a.page.evaluate(() => location.hash)
    await a.tocar(a.novo.first())
    await a.pagina.waitFor()
    await escolherCliente(a)
    await a.page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true }).getByText(/3 itens · /).first().waitFor()
    await a.page.goBack()
    await a.page.getByRole('region', { name: /^Novo pedido/ }).waitFor({ state: 'detached' })
    assert.equal(await a.page.evaluate(() => location.hash), hash)
    await a.page.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).first().waitFor()
  })
  await a.contexto.close()
}

// 1440: abertura sem cliente.
{
  const a = await abrir(1440, 900)
  await a.pagina.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  await foto(a.page, 'f10-1440-sem-cliente.png')
  await conferir('(h) 1440 sem rolagem lateral', async () => assert.equal(await semRolagemLateral(a.page), 0))
  await a.contexto.close()
}

// 390: página inteira.
{
  const a = await abrir(390, 844)
  await a.pagina.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  await conferir('(h) 390 sem rolagem lateral', async () => assert.equal(await semRolagemLateral(a.page), 0))
  const sobra = await a.page.evaluate(() => { const c = document.querySelector('[data-area-do-pedido] [data-corpo-da-pagina]'); return c ? c.scrollHeight - c.clientHeight : 0 })
  await a.page.setViewportSize({ width: 390, height: Math.min(5000, 844 + Math.max(0, sobra)) })
  await a.page.waitForTimeout(400)
  await foto(a.page, 'f10-390-sem-cliente.png')
  await conferir('(h) 390 alvos de toque de 44 px', async () => {
    const pequenos = await a.page.evaluate(() => [...document.querySelectorAll('[data-area-do-pedido] button, [data-area-do-pedido] input:not([type=hidden])')].filter((e) => { const b = e.getBoundingClientRect(); return b.width > 0 && b.height > 0 && b.height < 43.5 && !e.closest('label') }).map((e) => `${e.tagName}:${e.getAttribute('aria-label') ?? e.textContent.slice(0, 20)}:${Math.round(e.getBoundingClientRect().height)}`))
    assert.deepEqual(pequenos.slice(0, 5), [])
  })
  await a.contexto.close()
}

// (f) rascunho anterior do cliente soma e avisa; pedido em andamento avisa e não apaga o que foi montado.
{
  const a = await abrir(1912, 914, { rascunhoDoCliente: { clienteId: 'cli-0', nome: 'Ana Paula', passo: 'revisar', itens: [{ sku: 'coxinha', qtd: 2, obs: '', nome: 'Coxinha' }], janela: null, meio: null, entrega: 'entrega', endereco: null, enderecoCadastrado: null } })
  await cardapioDe(a).getByRole('button', { name: /^Somar Coxinha/ }).first().waitFor({ timeout: 30000 })
  await a.tocar(cardapioDe(a).getByRole('button', { name: /^Somar Coxinha/ }).first())
  await escolherCliente(a)
  const p = a.page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
  await conferir('(f) o rascunho do cliente soma com o montado e avisa', async () => {
    await p.getByText(/3 itens · /).first().waitFor()
    assert.equal(await p.getByLabel('Unidades de Coxinha').first().inputValue(), '3')
    await p.getByText(/Somei/).first().waitFor()
  })
  await a.contexto.close()
  const b = await abrir(1912, 914, { emAndamento: true })
  await cardapioDe(b).getByRole('button', { name: /^Somar Coxinha/ }).first().waitFor({ timeout: 30000 })
  await b.tocar(cardapioDe(b).getByRole('button', { name: /^Somar Coxinha/ }).first())
  await escolherCliente(b)
  await conferir('(f) com pedido em andamento os itens não entram, avisa e não apaga', async () => {
    await b.page.getByText(/ficaram de fora/i).first().waitFor({ timeout: 6000 }).catch(async () => { throw new Error(`sem aviso; tela: ${(await b.page.locator('[data-area-do-pedido]').innerText()).replace(/\s+/g, ' ').slice(300, 1700)}`) })
    const guardado = await b.page.evaluate(() => Object.values(sessionStorage).some((v) => /coxinha/.test(v)))
    assert.equal(guardado, true, 'a montagem sem cliente foi apagada')
  })
  await b.contexto.close()
}

// (g) durante o Registrar o menu não navega.
{
  const a = await abrir(1912, 914, { demoraRegistro: 2500 })
  await montarSemCliente(a)
  await escolherCliente(a)
  const p = a.page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
  const registrar = p.getByRole('button', { name: 'Registrar pedido' })
  await registrar.and(a.page.locator(':not([aria-disabled="true"])')).waitFor()
  const hash = await a.page.evaluate(() => location.hash)
  const link = a.page.locator('[data-conteudo-console] > aside a:not([aria-current])').first()
  const caixa = await link.boundingBox()
  await registrar.click()
  await conferir('(g) menu e topo ficam inertes e não navegam no Registrar', async () => {
    await a.page.getByRole('button', { name: 'Registrando…' }).waitFor()
    assert.equal(await a.page.evaluate(() => [...document.querySelectorAll('[data-conteudo-console] > div > header, [data-conteudo-console] > aside')].every((e) => e.closest('[inert]') !== null)), true, 'não está inert')
    await a.page.mouse.click(caixa.x + caixa.width / 2, caixa.y + caixa.height / 2)
    assert.equal(await a.page.evaluate(() => location.hash), hash)
    await a.page.getByRole('region', { name: 'Pedido registrado', exact: true }).waitFor({ timeout: 15000 })
  })
  await a.contexto.close()
}

await browser.close()
if (erros.length) falhas.push(`erros de página: ${[...new Set(erros)].slice(0, 3).join(' | ')}`)
if (falhas.length) { console.error(`FALHOU (${falhas.length}):\n- ${falhas.join('\n- ')}`); process.exit(1) }
console.log('prova-3537-f10-navegador: ok')
