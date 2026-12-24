// #3537 F10d2 (itens 1, 2 e 6 do F10d): o que o F10d1 provou só no domínio, agora no navegador.
//  (1) troco digitado sem cliente continua na tela depois de escolher o cliente e vai nas observações do POST; trocado
//      por Pix antes do cliente, o POST não leva troco;
//  (6) sem cliente, "Alterar endereço" foca o combo de cliente (o campo de endereço está desabilitado);
//  (2, RN-48) prato com 2 SKUs agrupados, o 2º esgotado: aviso só na cápsula dele e no nome acessível, o clique soma
//      o SKU certo, alternativa e ficha por SKU; prato comum e prato com porções ficam como estavam.
// HTTP controlado (nada sai para API ou WhatsApp reais). Prints agrupados em PRINTS_DIR.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve, join } from 'node:path'
import { escolherJanela } from './apoio-3537-janela.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const PRINTS = process.env.PRINTS_DIR ?? resolve(import.meta.dirname, '../.build/3537')
mkdirSync(PRINTS, { recursive: true })

const ANA = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0, ehCliente: false }
const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
const prato = (id, nome, mais = {}) => ({ id, nome, categoria: 'Lasanhas', precoCentavos: 4800, estoqueAtual: 9, disponivel: true, linha: 'paraServir', ...mais })
const cardapio = {
  itens: [
    prato('lb600', 'Lasanha Bolonhesa Clássica 600 g', { pesoExibicao: '600 g', estoqueAtual: 5 }),
    prato('lb1k', 'Lasanha Bolonhesa Clássica 1 kg', { pesoExibicao: '1 kg', precoCentavos: 7900, estoqueAtual: 0 }),
    prato('panqueca', 'Panqueca de Carne', { precoCentavos: 3000 }),
    prato('lasanha4', 'Lasanha Quatro Queijos'),
    prato('coxinha', 'Coxinha', { categoria: 'Salgados', precoCentavos: 1800 }),
  ],
  porcoes: { lasanha4: [{ id: 'q600', rotulo: '600 g', preco: 52, disponivel: true, padrao: true }, { id: 'q1k', rotulo: '1 kg', preco: 84, disponivel: false, padrao: false }] },
}
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const janelaDeEntrega = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
const PEDIDO = '11111111-2222-3333-4444-555555555555'

const falhas = []
const erros = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 4).join(' ').slice(0, 260)}`) } }
const browser = await chromium.launch({ headless: true })

async function abrir(largura, altura) {
  const toque = largura < 500
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => {
    if (sessionStorage.getItem('easystok.sessao')) return
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja do fecho' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } }))
  })
  const conversa = () => ({ id: 'conv-cli-0', contatoNome: ANA.nome, contatoIdExterno: ANA.telefone.slice(1), clienteId: ANA.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemPreview: '', precisaDeVoce: false })
  const mock = { escritas: [], corpos: [] }
  let aberta = false, gerado = false
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (metodo !== 'GET') mock.escritas.push(`${metodo} ${path}`)
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (path.endsWith('/simulacao')) return ok({ frete: 8, total: 74, freteACombinar: false })
    if (metodo === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/conv-cli-0/pedido') {
      mock.corpos.push(req.postDataJSON()); gerado = true
      await new Promise((r) => setTimeout(r, 250))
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
    if (path.endsWith('/pedido')) return gerado ? route.fulfill({ status: 503, json: { error: { code: 'HTTP_503', message: 'Releitura fora desta prova' } } }) : ok(null)
    if (path.endsWith('/dossie')) return ok({ cliente: ANA, enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok(cardapio)
    if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [janelaDeEntrega] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.on('pageerror', (e) => erros.push(e.message))
  const tocar = (alvo) => (toque ? alvo.tap() : alvo.click())
  await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 120000 })
  const novo = page.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).first()
  await novo.waitFor({ timeout: 60000 })
  const pagina = page.locator('section[aria-label^="Novo pedido"]')
  await tocar(novo); await pagina.waitFor()
  const menu = pagina.getByRole('region', { name: 'Cardápio do dia', exact: true })
  await menu.getByRole('button', { name: /^Somar Coxinha/ }).first().waitFor({ timeout: 30000 })
  return { contexto, page, mock, tocar, pagina, menu, toque }
}

const escolherCliente = async (a) => {
  await a.pagina.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
  const opcao = a.page.getByRole('option', { name: /Ana Paula/ })
  await opcao.waitFor()
  await a.tocar(opcao)
  await a.page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true }).waitFor()
}
const meioDe = (a, nome) => a.pagina.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: nome }).first()
const valorDe = (texto) => Number(String(texto).replace(/[^\d,.]/g, '').replace(',', '.'))
const trocoDe = (a) => a.pagina.getByRole('textbox', { name: /Troco para/ })
const registrar = async (a) => {
  const entrega = a.pagina.getByRole('region', { name: 'Entrega e pagamento', exact: true })
  await escolherJanela(entrega)
  await a.tocar(a.pagina.getByRole('button', { name: /^Registrar pedido/ }))
  await a.page.getByRole('region', { name: 'Pedido registrado', exact: true }).waitFor()
}
// Item + Dinheiro na entrega + troco 50, tudo ainda sem cliente.
const montarComTroco = async (a) => {
  await a.tocar(a.menu.getByRole('button', { name: /^Somar Coxinha/ }).first())
  await a.tocar(meioDe(a, /Dinheiro na entrega/i))
  const troco = trocoDe(a)
  await troco.waitFor()
  await troco.pressSequentially('50')
  assert.equal(valorDe(await troco.inputValue()), 50, `o troco digitado aparece no campo: ${await troco.inputValue()}`)
  return troco
}

try {
  // (1) troco sobrevive à escolha do cliente e vai nas observações.
  {
    const a = await abrir(1440, 900)
    await conferir('troco: sem cliente, escolhe o cliente, registra', async () => {
      await montarComTroco(a)
      await escolherCliente(a)
      assert.equal(valorDe(await trocoDe(a).inputValue()), 50, 'o troco continua na tela depois de escolher o cliente')
      await registrar(a)
      assert.equal(a.mock.corpos.length, 1, 'um POST de registro')
      assert.match(a.mock.corpos[0].observacoes ?? '', /troco para .*50,00/i, `o POST leva o troco: ${JSON.stringify(a.mock.corpos[0].observacoes)}`)
    })
    await a.contexto.close()
  }
  // (1) dinheiro com troco trocado por Pix antes do cliente: o POST não leva troco.
  {
    const a = await abrir(1440, 900)
    await conferir('troco: trocado por Pix antes do cliente', async () => {
      await montarComTroco(a)
      await a.tocar(meioDe(a, /Link de pagamento \(Pix/))
      assert.equal(await trocoDe(a).count(), 0, 'com Pix o campo de troco some')
      await escolherCliente(a)
      assert.equal(await trocoDe(a).count(), 0, 'o troco não volta depois do cliente')
      await registrar(a)
      assert.equal(a.mock.corpos.length, 1)
      assert.doesNotMatch(a.mock.corpos[0].observacoes ?? '', /troco/i, `o POST não leva troco: ${JSON.stringify(a.mock.corpos[0].observacoes)}`)
    })
    await a.contexto.close()
  }
  // (6) sem cliente, "Alterar endereço" foca o combo de cliente.
  {
    const a = await abrir(1440, 900)
    await conferir('endereço sem cliente leva ao combo de cliente', async () => {
      await a.tocar(a.menu.getByRole('button', { name: /^Somar Coxinha/ }).first())
      await a.tocar(a.pagina.getByRole('button', { name: 'Alterar endereço' }).first())
      await a.page.waitForTimeout(150)
      const focado = await a.pagina.getByRole('combobox', { name: 'Buscar cliente' }).evaluate((el) => el === document.activeElement)
      assert.equal(focado, true, 'o foco vai ao combo de cliente')
    })
    await a.contexto.close()
  }
  // F10d3 (item 3): a busca do cardápio mostra anel quando ganha o foco (antes só a cor da borda mudava).
  for (const [largura, altura] of [[1440, 900], [390, 844]]) {
    const a = await abrir(largura, altura)
    await conferir(`${largura} foco: a busca do cardápio tem anel`, async () => {
      const busca = a.menu.getByRole('searchbox').or(a.menu.locator('input[type="search"], input[type="text"]')).first()
      await busca.focus()
      // #4067: o anel do campo é o contorno fino mais a borda na mesma tinta, colados: juntos, 2 px ou mais.
      const anel = await busca.evaluate((el) => { const c = getComputedStyle(el.closest('label') ?? el.parentElement); return { estilo: c.outlineStyle, contorno: parseFloat(c.outlineWidth), borda: parseFloat(c.borderTopWidth), recuo: parseFloat(c.outlineOffset), mesmaCor: c.outlineColor === c.borderTopColor } })
      assert.ok(anel.estilo !== 'none' && anel.contorno >= 1 && anel.contorno + anel.borda >= 2 && anel.recuo === 0 && anel.mesmaCor, `anel do campo de busca: ${JSON.stringify(anel)}`)
    })
    await a.contexto.close()
  }
  // (2, RN-48) apresentações agrupadas.
  for (const [largura, altura] of [[1912, 914], [390, 844]]) {
    const a = await abrir(largura, altura)
    const cartao = (nome) => a.menu.locator('li[data-prato]').filter({ has: a.page.getByRole('heading', { name: nome, exact: true }) })
    const grupo = cartao('Lasanha Bolonhesa Clássica')
    await conferir(`${largura} agrupado: aviso só na cápsula do SKU esgotado`, async () => {
      await grupo.waitFor()
      const caps = grupo.locator('[data-capsula]')
      assert.equal(await caps.count(), 2, 'duas cápsulas')
      const botao600 = grupo.getByRole('button', { name: /^Somar Lasanha Bolonhesa Clássica 600 g, R\$\s?48,00/ })
      const botao1k = grupo.getByRole('button', { name: /^Somar Lasanha Bolonhesa Clássica 1 kg, R\$\s?79,00, esgotada/ })
      assert.equal(await botao600.count(), 1, 'a 600 g tem nome acessível sem aviso')
      assert.doesNotMatch(await botao600.getAttribute('aria-label'), /esgotada/)
      assert.equal(await botao1k.count(), 1, 'a 1 kg avisa "esgotada" no nome acessível')
      assert.equal(await grupo.getByText('esgotada', { exact: true }).count(), 1, 'um aviso visível no cartão')
      assert.equal(await caps.nth(1).getByText('esgotada', { exact: true }).count(), 1, 'o aviso está na cápsula da 1 kg')
      assert.equal(await caps.nth(0).getByText('esgotada', { exact: true }).count(), 0, 'a 600 g não avisa')
      assert.equal(await botao1k.isDisabled(), false, 'a esgotada continua vendendo (RN-48)')
    })
    await conferir(`${largura} agrupado: o clique soma o SKU certo`, async () => {
      await a.tocar(grupo.getByRole('button', { name: /^Somar Lasanha Bolonhesa Clássica 1 kg/ }))
      await grupo.getByRole('button', { name: /^Somar Lasanha Bolonhesa Clássica 1 kg.*, 1 no pedido$/ }).waitFor()
      assert.doesNotMatch(await grupo.getByRole('button', { name: /^Somar Lasanha Bolonhesa Clássica 600 g/ }).getAttribute('aria-label'), /no pedido/, 'a 600 g não somou')
    })
    await conferir(`${largura} agrupado: alternativa e ficha por SKU`, async () => {
      const alt = grupo.getByText(/No lugar de 1 kg: .*Panqueca de Carne/)
      assert.equal(await alt.count(), 1, 'a alternativa vem do SKU que esgotou')
      assert.equal(await grupo.getByText(/No lugar de 600 g/).count(), 0, 'a 600 g não tem alternativa')
      await a.tocar(grupo.getByRole('button', { name: 'Ingredientes e detalhes de Lasanha Bolonhesa Clássica' }))
      // Uma ficha por SKU: duas "Como sai" no cartão agrupado, uma no prato comum.
      await grupo.getByText('Como sai', { exact: true }).first().waitFor()
      assert.equal(await grupo.getByText('Como sai', { exact: true }).count(), 2, 'uma ficha por SKU')
      // F10d3: cada ficha do grupo diz de qual tamanho é (título curto), na ordem das cápsulas.
      const titulos = await grupo.getByRole('heading', { level: 5 }).allTextContents()
      assert.deepEqual(titulos.map((t) => t.trim()), ['600 g', '1 kg'], 'cada ficha do grupo tem o título do tamanho')
      for (const t of ['600 g', '1 kg']) assert.equal(await grupo.getByRole('group', { name: `Ficha de ${t}` }).getByText('Como sai', { exact: true }).count(), 1, `a ficha de ${t} é um grupo rotulado`)
    })
    await conferir(`${largura} agrupado: prato comum e prato com porções sem mudança`, async () => {
      const coxinha = cartao('Coxinha')
      assert.equal(await coxinha.locator('[data-capsula]').count(), 1)
      await a.tocar(coxinha.getByRole('button', { name: 'Ingredientes e detalhes de Coxinha' }))
      await coxinha.getByText('Como sai', { exact: true }).waitFor()
      assert.equal(await coxinha.getByRole('heading', { level: 5 }).count(), 0, 'prato comum aberto não ganha título de ficha')
      assert.equal(await coxinha.locator('[data-capsula] small').count(), 0, 'prato comum sem aviso')
      assert.match(await coxinha.getByRole('button', { name: /^Somar Coxinha/ }).first().getAttribute('aria-label'), /^Somar Coxinha, R\$\s?18,00(, \d+ no pedido)?$/)
      const porcoes = cartao('Lasanha Quatro Queijos')
      assert.equal(await porcoes.locator('[data-capsula]').count(), 2)
      const q1k = porcoes.getByRole('button', { name: /^Somar Lasanha Quatro Queijos 1 kg, R\$\s?84,00, esgotada/ })
      assert.equal(await q1k.count(), 1, 'porção esgotada avisa como antes')
      assert.equal(await q1k.isDisabled(), true, 'porção esgotada continua desabilitada')
      assert.equal(await porcoes.getByRole('button', { name: /^Somar Lasanha Quatro Queijos 600 g, R\$\s?52,00$/ }).isDisabled(), false)
    })
    await conferir(`${largura} agrupado: sem corte, sem sobreposição, sem rolagem lateral`, async () => {
      await grupo.scrollIntoViewIfNeeded()
      const m = await grupo.evaluate((li) => {
        const c = li.getBoundingClientRect(), caps = [...li.querySelectorAll('[data-capsula]')].map((e) => e.getBoundingClientRect())
        const dentro = caps.every((r) => r.left >= c.left - 1 && r.right <= c.right + 1 && r.top >= c.top - 1 && r.bottom <= c.bottom + 1)
        const sobrepoe = caps.some((r, i) => caps.some((s, j) => j > i && r.left < s.right - 1 && s.left < r.right - 1 && r.top < s.bottom - 1 && s.top < r.bottom - 1))
        const cortadas = [...li.querySelectorAll('[data-capsula] button')].filter((b) => b.scrollWidth > b.clientWidth + 1).length
        return { dentro, sobrepoe, cortadas, lateral: document.documentElement.scrollWidth - innerWidth }
      })
      assert.deepEqual(m, { dentro: true, sobrepoe: false, cortadas: 0, lateral: 0 })
    })
    await a.page.screenshot({ path: join(PRINTS, `f10d2-agrupado-${largura}.png`) })
    await a.contexto.close()
  }
  assert.deepEqual(erros, [], 'erros de página')
  assert.deepEqual(falhas, [])
  console.log('ok prova-3537-f10d2-navegador: troco sem cliente, endereço sem cliente e apresentações agrupadas (RN-48) no navegador')
} finally { await browser.close() }
