// #3537 F10d4: o que o impeccable apontou e o F10d3 não mediu, no navegador (cada item é hipótese; a prova mede).
//  (2) anel de foco do 1º e do último controle de largura cheia das colunas rolantes: não é recortado;
//  (4) foco não se perde: recarga da lista de janelas e última unidade (cápsula e linha do pedido);
//  (8) cadastro lento: 4 campos desabilitados, sem pulo, status só para leitor; nome de 80 letras não vaza (1912 e 390).
// HTTP controlado (nada sai para API ou WhatsApp reais).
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

async function abrir(largura, altura, opcoes = {}) {
  const toque = largura < 500
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => {
    if (sessionStorage.getItem('easystok.sessao')) return
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja do fecho' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } }))
  })
  const ana = { ...ANA, nome: opcoes.nome ?? ANA.nome }
  const conversa = () => ({ id: 'conv-cli-0', contatoNome: ana.nome, contatoIdExterno: ana.telefone.slice(1), clienteId: ana.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemPreview: '', precisaDeVoce: false })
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
    if (path === '/api/clientes') return ok([ana], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/clientes/buscar') return ok([ana])
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    if (path === '/api/clientes/cli-0' && opcoes.lentoMs) await new Promise((r) => setTimeout(r, opcoes.lentoMs))
    if (path === '/api/clientes/cli-0') return ok({ cliente: ana, enderecos: [endereco], alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) return gerado ? route.fulfill({ status: 503, json: { error: { code: 'HTTP_503', message: 'Releitura fora desta prova' } } }) : ok(null)
    if (path.endsWith('/dossie')) return ok({ cliente: ana, enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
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


const escolherQualquer = async (a) => {
  await a.pagina.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
  const opcao = a.page.getByRole('option').first()
  await opcao.waitFor()
  await a.tocar(opcao)
}
const somarCoxinha = (a) => a.tocar(a.menu.getByRole('button', { name: /^Somar Coxinha/ }).first())
const nomeDoFoco = (page) => page.evaluate(() => { const e = document.activeElement; return e ? `${e.tagName}|${e.getAttribute('aria-label') ?? e.textContent?.slice(0, 40)}|${e.closest('[data-foco-preferido]') ? 'lista-de-janelas' : ''}` : 'nenhum' })

try {
  // (2) anel dos controles de largura cheia nas colunas que rolam.
  for (const [largura, altura] of [[1912, 914], [1440, 900]]) {
    const a = await abrir(largura, altura)
    await conferir(`${largura} anel não é recortado nas colunas rolantes`, async () => {
      await somarCoxinha(a)
      await a.tocar(a.menu.getByRole('button', { name: /^Somar Panqueca/ }).first())
      await a.page.keyboard.press('Tab')
      const medidas = await a.page.evaluate(async () => {
        const rolante = (el) => { for (let p = el.parentElement; p; p = p.parentElement) { const o = getComputedStyle(p).overflowY; if (o === 'auto' || o === 'scroll') return p } return null }
        const pontos = [document.querySelector('[data-corpo-da-pagina] section[aria-label="Pedido"] button'), document.querySelector('[data-corpo-da-pagina] [data-prato] button')].filter(Boolean)
        const caixas = [...new Set(pontos.map(rolante).filter(Boolean))]
        const saida = []
        for (const box of caixas) {
          const caixa = box.getBoundingClientRect()
          const focaveis = [...box.querySelectorAll('button:not([disabled]), input:not([disabled]), select, textarea, a[href], [tabindex="0"]')].filter((e) => { const r = e.getBoundingClientRect(); return r.width > 0 && r.width >= caixa.width - 16 && r.left >= caixa.left - 1 })
          for (const el of [focaveis[0], focaveis[focaveis.length - 1]].filter(Boolean)) {
            el.focus()
            await new Promise((r) => setTimeout(r, 30))
            const c = getComputedStyle(el), r = el.getBoundingClientRect(), cx = box.getBoundingClientRect() // a caixa que recorta, já com o foco aplicado
            const alem = (parseFloat(c.outlineOffset) || 0) + (parseFloat(c.outlineWidth) || 0)
            saida.push({ el: (el.getAttribute('aria-label') || el.textContent || el.tagName).slice(0, 30), esq: Math.round((r.left - alem - cx.left) * 10) / 10, dir: Math.round((cx.right - (r.right + alem)) * 10) / 10, estilo: c.outlineStyle })
          }
        }
        return saida
      })
      console.log(largura, 'anel (folga esq/dir em px; negativo = recortado):', JSON.stringify(medidas))
      assert.ok(medidas.length >= 2, `mediu controles de largura cheia: ${JSON.stringify(medidas)}`)
      for (const m of medidas) assert.ok(m.estilo === 'none' || (m.esq >= 0 && m.dir >= 0), `anel recortado: ${JSON.stringify(m)}`)
    })
    await a.contexto.close()
  }

  // (4) recarga da lista de janelas: o foco que estava numa janela não vai para o corpo.
  {
    const a = await abrir(1440, 900)
    await conferir('foco: recarga da lista de janelas', async () => {
      await somarCoxinha(a)
      const entrega = a.pagina.getByRole('region', { name: 'Entrega e pagamento', exact: true })
      const botao = entrega.getByRole('combobox', { name: 'Dia e horário' })
      await botao.waitFor()
      await botao.focus()
      // Muda os itens sem mexer no foco (como o leitor de tela faz): a lista recarrega.
      await a.menu.getByRole('button', { name: /^Somar Panqueca/ }).first().evaluate((el) => el.click())
      await a.page.waitForTimeout(600)
      const foco = await nomeDoFoco(a.page)
      assert.match(foco, /lista-de-janelas/, `o foco continua na lista de janelas depois da recarga: ${foco}`)
    })
    await a.contexto.close()
  }

  // (4) última unidade: pela cápsula e pela linha do pedido.
  {
    const a = await abrir(1440, 900)
    await conferir('foco: tirar a última unidade pela cápsula', async () => {
      await a.tocar(a.menu.getByRole('button', { name: /^Somar Panqueca/ }).first())
      const tirar = a.menu.getByRole('button', { name: /^Tirar uma unidade de Panqueca/ })
      await tirar.focus()
      await a.page.keyboard.press('Enter')
      await a.menu.getByRole('button', { name: /^Somar Panqueca de Carne, R\$\s?30,00$/ }).waitFor()
      const foco = await nomeDoFoco(a.page)
      assert.match(foco, /Somar Panqueca/, `o foco vai ao somar da cápsula: ${foco}`)
    })
    await conferir('foco: tirar a última unidade pela linha do pedido', async () => {
      await a.tocar(a.menu.getByRole('button', { name: /^Somar Panqueca/ }).first())
      const tirar = a.pagina.getByRole('button', { name: 'Tirar um Panqueca de Carne' })
      await tirar.focus()
      await a.page.keyboard.press('Enter')
      await tirar.waitFor({ state: 'detached' })
      const foco = await nomeDoFoco(a.page)
      assert.match(foco, /Itens do pedido/, `o foco vai ao título dos itens: ${foco}`)
    })
    await a.contexto.close()
  }

  // (8) cadastro lento e nome longo.
  for (const [largura, altura] of [[1912, 914], [390, 844]]) {
    const longo = 'Maria'.repeat(16)
    const a = await abrir(largura, altura, { lentoMs: 1500, nome: longo })
    const dados = () => a.pagina.getByRole('textbox', { name: /^(Nome do cadastro|Telefone do cadastro|E-mail|CPF ou CNPJ)/ })
    // Altura da área dos 4 campos (do topo do 1º à base do último): é ela que não pode pular quando o cadastro chega.
    const alturaDosDados = () => dados().evaluateAll((l) => { const r = l.map((e) => e.getBoundingClientRect()); return Math.round(Math.max(...r.map((x) => x.bottom)) - Math.min(...r.map((x) => x.top))) })
    await conferir(`${largura} cadastro lento: sem pulo, desabilitado, status só para leitor`, async () => {
      const antes = { campos: await dados().count(), alt: await alturaDosDados() }
      await escolherQualquer(a)
      await a.page.waitForTimeout(400)
      const durante = { campos: await dados().count(), desab: await dados().evaluateAll((l) => l.every((e) => e.disabled)), alt: await alturaDosDados() }
      const status = a.pagina.getByRole('status').filter({ hasText: 'Carregando o cadastro' })
      const caixa = await status.first().evaluate((el) => { const r = el.getBoundingClientRect(); return { w: r.width, h: r.height } }, null, { timeout: 1000 }).catch(() => null)
      await a.page.waitForTimeout(1500)
      const depois = { campos: await dados().count(), alt: await alturaDosDados() }
      console.log(largura, 'cadastro lento (antes/durante/depois):', JSON.stringify({ antes, durante, depois, status: caixa }))
      assert.equal(durante.campos, 4, 'os 4 campos continuam na tela durante o carregamento')
      assert.equal(durante.desab, true, 'e desabilitados')
      // #4133: no celular e sem cliente os campos não aparecem; a altura vale do carregamento em diante.
      if (largura > 559) assert.equal(durante.alt, antes.alt, 'a faixa do cliente não pula ao começar a carregar')
      else assert.equal(depois.alt, durante.alt, 'a faixa do cliente não pula ao terminar de carregar')
      assert.ok(caixa && caixa.w <= 2 && caixa.h <= 2, `status só para leitor de tela (1px): ${JSON.stringify(caixa)}`)
      assert.equal(depois.campos, 4)
    })
    await conferir(`${largura} nome longo sem espaço não vaza`, async () => {
      const r = await a.page.evaluate(() => {
        const sec = document.querySelector('section[aria-label^="Novo pedido"]')
        const rolagemLateral = (el) => el.scrollWidth - el.clientWidth
        const filhos = [...document.querySelectorAll('section[aria-label="Cliente do pedido"] *')].filter((e) => { const r = e.getBoundingClientRect(); return r.right > sec.getBoundingClientRect().right + 1 })
        return { pagina: rolagemLateral(document.documentElement), secao: rolagemLateral(sec), vazando: filhos.length, primeiro: String(filhos[0]?.className ?? '') }
      })
      console.log(largura, 'nome de 80 letras:', JSON.stringify(r))
      assert.ok(r.pagina <= 0 && r.secao <= 0 && r.vazando === 0, `nome longo vaza ou rola de lado: ${JSON.stringify(r)}`)
    })
    await a.contexto.close()
  }
} finally {
  await browser.close()
}
if (erros.length) falhas.push(`erros de página: ${erros.slice(0, 3).join(' | ')}`)
if (falhas.length) { console.error(falhas.join('\n')); process.exit(1) }
console.log('ok prova-3537-f10d4-navegador: anel nas colunas, foco não perdido e cadastro lento/nome longo')
