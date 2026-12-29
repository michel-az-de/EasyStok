// Toda tela do Console, no modo API, usa a mesma moldura do Atendimento. HTTP controlado, no PC (1596, 1366 e 1180), no tablet (901 e 641),
// no notebook com zoom (683 e 768) e no celular (390 e 360), tela por tela do catálogo (`dominio/modulos.js`); tela nova entra sozinha.
// A janela muda de largura com a tela aberta. O celular, que tem toque, é outro contexto.
// A. Um título só: o h1 mora na barra e é o nome do catálogo (com abas na barra, o do módulo e o da aba); não repete no conteúdo.
// B. Nada vaza para o lado, nem dentro do conteúdo; nada se sobrepõe na barra e, do tablet para cima, nenhuma aba fica escondida.
//    As abas ficam no mesmo lugar em todas as telas do módulo; no PC, logo depois do título.
// C. No máximo um botão cheio (a cor de ação) por tela: na barra, no formulário ou, com a lista vazia, no aviso.
// D. A busca da tela mora na linha de filtros, com a lupa.
// E. No celular, a ação que segue trabalhando depois de o menu do topo fechar marca o ⋮ até terminar.
import assert from 'node:assert/strict'
import { createRequire, registerHooks } from 'node:module'
import { globSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'

registerHooks({ resolve(spec, contexto, proximo) {
  if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
    try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
  }
  return proximo(spec, contexto)
} })
const { MODULOS, TELA_OPERACAO, hashDoModulo, telasDoMenu } = await import('../src/dominio/modulos.js')
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const raiz = resolve(import.meta.dirname, '..')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
// Quem entra é a dona: toda ação que o código consulta está liberada.
const fontes = globSync('src/**/*.{js,jsx}', { cwd: raiz }).map((a) => readFileSync(resolve(raiz, a), 'utf8')).join('\n')
// Há chave lida por colchete (`acoes[lado === 'pagar' ? 'gerenciarContasPagar' : …]`): o nome da ação escrito no código também vale.
const acoes = Object.fromEntries([...fontes.matchAll(/acoes\??\.(\w+)|acao: '(\w+)'|'((?:visualizar|gerenciar|editar|criar|cancelar|registrar|excluir|aprovar)[A-Z]\w+)'/g)].map((m) => [m[1] ?? m[2] ?? m[3], true]))
// Seis telas com dados, para a prova não medir só tela vazia: com foto, o banco de imagens põe os quatro botões na barra.
const hoje = new Date().toISOString()
// O número do dia segue o dia da loja: em UTC, depois das 21 h já seria o de amanhã.
const diaDaLoja = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' }).format(new Date())
const DADOS = {
  '/api/fornecedores': [{ id: 'f1', nome: 'Distribuidora Itália', ativo: true, documento: null, telefone: '11900002005', categoria: 'Insumos' }],
  '/api/lojas': [{ id: 'l1', nome: 'Loja', ativa: true }],
  '/api/produtos/desempenho': { resumo: {}, produtos: [] },
  '/api/pedidos/resumo': { pedidos: 1, vendas: 1, vendido: 314, ticketMedio: 314, aReceber: { valor: 0, pedidos: 0 }, aguardandoPagamento: 0, aguardandoAprovacao: 0, emAndamento: 1, atrasados: 0, cancelados: { valor: 0, pedidos: 0 }, primeiraCompra: 1, recompra: 0, maisVendidos: [], anterior: null },
  '/api/pedidos': [{ id: 'pd1', clienteId: 'c1', clienteNome: 'Cliente de Exemplo', clienteApt: 'ap 100', clienteTelefone: '11900001000', status: 'aguardando', total: 314, totalPago: 314, origem: 'web', itensCount: 1, criadoEm: hoje, alteradoEm: hoje, numeroDoDia: 8, dataNumero: diaDaLoja, aReceber: 0, itensResumo: [{ nome: 'Lasanha Verde 1 kg', quantidade: 1, unidade: 'un' }], situacaoDesde: hoje, atrasado: false }],
  '/api/kds/pedidos': ['aguardando', 'pronto'].map((status, i) => ({ id: `k${i}`, numeroCurto: `K${i}`, clienteNome: 'Cliente de Exemplo da Silva', clienteApt: 'ap 100', janela: null, agendadoParaEm: hoje, status, statusRotulo: status, linhas: [], itens: [{ nome: 'Ravioli de Abóbora e Alho-Poró 500 g', variacao: null, qtd: 1, observacao: null, linha: null, molho: null }], inicioPrevistoEm: null, atrasado: false, pagoEm: hoje, criadoEm: hoje, observacoes: null, endereco: 'Rua de Exemplo, 1000 - Bairro, São Paulo - SP', requerAprovacao: false, motivoRequerAprovacao: null, aReceber: 143, numeroComanda: null, numeroDoDia: i + 1, confirmadoPeloClienteEm: null })),
  '/api/contas-a-receber': [{ id: 'cr1', descricao: 'Encomenda corporativa', valorTotal: 440, totalRecebido: 0, pendente: 440, status: 'Aberta', dataEmissao: hoje, origem: 'Manual', parcelas: [{ id: 'p1', numero: 1, valor: 440, valorPago: 0, saldo: 440, dataVencimento: hoje, status: 'Pendente', pagamentos: [] }] }],
  '/api/acervo/imagens': [{ id: 'im1', titulo: 'Lasanha pronta', origem: 'Fotografia', formato: '4:5', itensJson: '[]', sha256: 'fixture', aprovadoEm: hoje }],
  '/api/acervo/cobertura': [{ itemId: 'i1', nome: 'Molho Bolonhesa 500 ml', canal: 'site', total: 0, fotografias: 0, geradas: 0, comunicacoes: 0, adequadas: 0, candidatas: 0, pendentes: 0, fotosNoCardapio: 0, formatosPendentes: ['1:1', '3:2'] }],
}
const telas = MODULOS.flatMap((m) => m.telas.filter((t) => !t.indisponivelNaApi && !(m.id === 'atendimento' && t.id === 'balcao')).map((t) => ({ modulo: m, tela: t, hash: hashDoModulo(m.id, t.id) })))
assert.ok(telas.length >= 40, `catálogo com ${telas.length} telas`)
// O título exato, pelo mesmo critério da moldura: com abas na barra, módulo e aba; sem abas, a operação leva o nome do módulo.
const doMenu = (m) => telasDoMenu(m, { fonteApi: true, acoes })
const comAbas = (m) => doMenu(m).length > 1 && doMenu(m).some((t) => t.tipo === TELA_OPERACAO)
const tituloDe = (m, t) => comAbas(m) ? `${m.nome}: ${t.rotulo}` : t.tipo === TELA_OPERACAO || !doMenu(m).includes(t) ? m.nome : t.rotulo

const browser = await chromium.launch({ headless: true })
const falhas = []
const LARGURAS = { mesa: [[1596, 760], [1366, 760], [1180, 760], [901, 760], [768, 1024], [683, 700], [641, 900]], toque: [[390, 844], [360, 740]] }
// O celular fica conectado, como o da loja: a conta mostra um aviso a mais.
const sessao = (persistente) => JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, persistente, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Dona de teste' } })
const contextos = new Map()
for (const [aparelho, [[largura, altura]]] of Object.entries(LARGURAS)) {
  const movel = largura <= 640
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: movel, hasTouch: movel, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', serviceWorkers: 'block' })
  // #4131: seis páginas abrem juntas; na máquina lenta do CI uma delas passou dos 30 s do padrão.
  contexto.setDefaultNavigationTimeout(60000)
  await contexto.addInitScript((s) => sessionStorage.setItem('easystok.sessao', s), sessao(movel))
  await contexto.route('**/api/**', (route) => {
    const caminho = new URL(route.request().url()).pathname
    if (!caminho.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (caminho === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map(({ id }) => ({ id, liberado: true })), acoes })
    if (caminho === '/api/notificacoes/badge') return ok({ count: 0 })
    if (caminho === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    // Os aparelhos vêm fora do envelope.
    if (caminho === '/api/mobile/devices') return route.fulfill({ json: [] })
    if (DADOS[caminho]) return ok(DADOS[caminho], { meta: { totalCount: 1, total: 1, pages: 1, page: 1, limit: 20 } })
    return ok([], { meta: { totalCount: 0, total: 0, page: 1, limit: 20 } })
  })
  contextos.set(aparelho, contexto)
}

const medir = (nomeDoModulo) => {
  // `checkVisibility` também descarta o que está dentro de "Mais filtros" fechado.
  const visivel = (el) => { const r = el.getBoundingClientRect(); return r.width > 1 && r.height > 1 && el.checkVisibility({ visibilityProperty: true }) && !el.closest('.sr') }
  const barra = document.querySelector('header')
  const main = document.querySelector('main')
  const acao = (() => { const i = document.createElement('i'); i.style.color = 'var(--acao)'; document.body.append(i); const cor = getComputedStyle(i).color; i.remove(); return cor })()
  const nome = (el) => (el.getAttribute('aria-label') || el.textContent).trim()
  // Do título vale a caixa do texto à vista: ele vaza da própria caixa quando não cabe, e o nome da aba é só para o leitor de tela.
  const caixa = (el) => { if (el.tagName !== 'H1') return el.getBoundingClientRect(); const f = document.createRange(); f.selectNode(el.firstChild); return f.getBoundingClientRect() }
  const sobrepostos = (els) => els.flatMap((a, i) => els.slice(i + 1).filter((b) => {
    const [x, y] = [caixa(a), caixa(b)]
    return !a.contains(b) && !b.contains(a) && Math.min(x.right, y.right) - Math.max(x.left, y.left) > 2 && Math.min(x.bottom, y.bottom) - Math.max(x.top, y.top) > 2
  }).map((b) => `${nome(a)} x ${nome(b)}`))
  const titulos = [...document.querySelectorAll('h1')].filter(visivel)
  // Na Cozinha cada pedido traz a sua ação cheia no cartão; a regra de um só vale para o resto da tela.
  const cheios = [...document.querySelectorAll('button, a')].filter((b) => visivel(b) && !b.disabled && getComputedStyle(b).backgroundColor === acao && !/: Pedido nº /.test(nome(b)))
  const texto = titulos[0]?.firstChild
  const partidas = texto?.nodeType !== 3 ? [] : [...texto.textContent.matchAll(/\S+/g)].filter((p) => {
    const f = document.createRange(); f.setStart(texto, p.index); f.setEnd(texto, p.index + p[0].length)
    return new Set([...f.getClientRects()].map((r) => Math.round(r.top))).size > 1
  }).map((p) => p[0])
  const alto = (rotulo) => [...(barra?.querySelectorAll(`button[aria-label^="${rotulo}"]`) ?? [])].filter(visivel).map((b) => Math.round(b.getBoundingClientRect().top))[0]
  // A aba aberta já diz o nome da tela: o conteúdo não repete nem ele nem o título. O nome do módulo não vira h2; em h3 é nome de grupo (Avisos).
  const nomesNaBarra = [...titulos.map((t) => t.textContent), ...[...(barra?.querySelectorAll('nav [aria-current="page"]') ?? [])].filter(visivel).map((a) => a.textContent)].map((t) => t.trim())
  // Caixa com rolagem própria esconde o que passa da borda sem alargar a página. Ficam de fora as que rolam de propósito:
  // abas, texto cortado com reticências e, no celular, tabela, colunas da Cozinha e faixa de chips.
  const cortadas = [...(main?.querySelectorAll('*') ?? [])].filter((c) => {
    const estilo = getComputedStyle(c)
    return /auto|scroll|hidden/.test(estilo.overflowX) && c.scrollWidth - c.clientWidth > 1 && visivel(c) && estilo.textOverflow !== 'ellipsis' &&
      !c.matches('input, select, textarea, [role="tablist"]') &&
      // No celular a tabela e as colunas da Cozinha passam de lado e os filtros de linha viram faixa rolável.
      !(innerWidth <= 640 && c.matches('[class*="_colunas_"], [class*="_chipsFiltro_"], :has(> table)'))
  }).map((c) => `${c.tagName.toLowerCase()}.${c.getAttribute('class')} +${c.scrollWidth - c.clientWidth}px`)
  const daBarra = [...(barra?.querySelectorAll('button, a') ?? [])].filter((el) => visivel(el) && !el.closest('nav'))
  return {
    cortadas,
    // Os ícones comuns ficam no canto: sem ações na tela, nada mais os empurra para lá.
    ateOCanto: daBarra.length ? Math.round(barra.getBoundingClientRect().right - Math.max(...daBarra.map((el) => el.getBoundingClientRect().right))) : null,
    barra: barra?.innerText.replace(/\s+/g, ' ') ?? '',
    alertas: [...document.querySelectorAll('[role="alert"]')].filter(visivel).map((a) => a.textContent.trim()).filter(Boolean),
    foraDaJanela: [...(barra?.querySelectorAll('h1, button, a') ?? [])].filter((el) => visivel(el) && !el.closest('nav')).filter((el) => { const r = caixa(el); return r.left < -1 || r.right > innerWidth + 1 }).map(nome),
    h1: titulos.map((t) => t.textContent.trim()), h1NaBarra: titulos.every((t) => barra?.contains(t)),
    repetido: [...(main?.querySelectorAll('h2, h3, legend') ?? [])].filter((t) => visivel(t) && (nomesNaBarra.includes(t.textContent.trim()) || (t.tagName === 'H2' && t.textContent.trim() === nomeDoModulo))).map((t) => t.textContent.trim()),
    // Na Cozinha e nas Entregas quem rola é a caixa `.conteudo`, dentro do `main`.
    vaza: Math.max(document.documentElement.scrollWidth - innerWidth, ...[main, ...[...(main?.querySelectorAll('[class*="_conteudo_"]') ?? [])].filter((c) => getComputedStyle(c).overflowY !== 'visible')].filter(Boolean).map((c) => c.scrollWidth - c.clientWidth)),
    // Onde as abas começam e quanto elas distam do título.
    abas: (() => { const a = [...(barra?.querySelectorAll('nav a') ?? [])].find(visivel); return a && titulos[0] ? { x: Math.round(a.getBoundingClientRect().left), vao: Math.round(a.getBoundingClientRect().left - caixa(titulos[0]).right) } : null })(),
    partidas, buscaDesceu: innerWidth <= 640 && (alto('Buscar') === undefined || alto('Menu') === undefined || alto('Buscar') !== alto('Menu')),
    sobrepostos: sobrepostos([...(barra?.querySelectorAll('h1, button, a') ?? [])].filter(visivel)),
    abaEscondida: innerWidth > 640 && [...(barra?.querySelectorAll('nav') ?? [])].some((n) => n.scrollWidth > n.clientWidth),
    // Exceção: "Abrir o caixa" é a ação que o caixa fechado espera, ao lado do saldo inicial.
    cheios: cheios.map(nome), cheiosForaDaBarra: cheios.filter((b) => !barra?.contains(b) && !b.closest('form, [role="dialog"], [class*="_vazio_"]')).map(nome).filter((n) => n !== 'Abrir o caixa'),
    buscas: [...(main?.querySelectorAll('input') ?? [])].filter((i) => visivel(i) && (i.matches('[type="search"], [data-lupa]') || /^Buscar/.test(i.labels?.[0]?.textContent ?? ''))).map((i) => Boolean(i.closest('[data-filtros]')) && i.hasAttribute('data-lupa')),
  }
}

// Uma página por módulo e aparelho; entre as telas do módulo a troca é pelo endereço, como no menu.
const fila = Object.keys(LARGURAS).flatMap((aparelho) => MODULOS.map((m) => ({ aparelho, daquele: telas.filter((t) => t.modulo === m) })))
// Com a loja online desligada, "Novo pedido" fica parado com o motivo escrito ao lado: é a barra mais cheia.
const pedidos = telas.filter((t) => t.tela.id === 'pedidos')
fila.push(...Object.keys(LARGURAS).map((aparelho) => ({ aparelho, daquele: pedidos, lojaDesligada: true })))
const vistas = Object.fromEntries(Object.values(LARGURAS).flat().map(([largura]) => [largura, { buscas: 0, cheios: 0 }]))
const modulosComAbas = new Set()
const trabalhar = async () => {
  for (let v; (v = fila.shift());) {
    const { aparelho, daquele, lojaDesligada } = v
    if (!daquele.length) continue
    const page = await contextos.get(aparelho).newPage()
    if (lojaDesligada) await page.route('**/api/atendimento/comanda/cardapio', (route) => route.fulfill({ json: { data: [], meta: { lojaDisponivel: false } } }))
    let erros = []
    const abasEm = new Map()
    page.on('pageerror', (e) => erros.push(e.message))
    for (const { modulo, tela, hash } of daquele) {
      let onde = `${modulo.id}/${tela.id} (${aparelho})`
      const nomes = [tela.rotulo, modulo.nome, `${modulo.nome}: ${tela.rotulo}`]
      const confere = (certo, motivo) => { if (!certo) falhas.push(`${onde}: ${motivo}`) }
      try {
        erros = []
        await page.goto(`${URL_CONSOLE}/${hash}`)
        // O título muda junto com a tela: esperar por ele evita medir a anterior.
        await page.waitForFunction((n) => [...document.querySelectorAll('h1')].some((h) => n.includes(h.textContent.trim())), nomes, { timeout: 15000 })
        await page.waitForFunction(() => document.querySelector('main') && !/Carregando|Atualizando(?! a cada)/.test(document.querySelector('main').innerText), null, { timeout: 8000 })
        await page.evaluate(() => document.fonts.ready)
        for (const [largura, altura] of LARGURAS[aparelho]) {
          onde = `${modulo.id}/${tela.id}${lojaDesligada ? ' com a loja desligada' : ''} a ${largura}`
          await page.setViewportSize({ width: largura, height: altura })
          await page.evaluate(() => new Promise((ok) => requestAnimationFrame(() => requestAnimationFrame(ok))))
          const m = await page.evaluate(medir, modulo.nome)
          confere(m.h1.length === 1 && m.h1NaBarra, `um h1 na barra (tem ${JSON.stringify(m.h1)}, na barra: ${m.h1NaBarra})`)
          confere(m.h1.every((h) => h === tituloDe(modulo, tela)), `o título é "${tituloDe(modulo, tela)}" (${m.h1})`)
          confere(m.repetido.length === 0, `o título e a aba não repetem no conteúdo (${m.repetido})`)
          confere(m.alertas.length === 0, `nenhum erro na tela (${m.alertas.join('; ')})`)
          confere(m.foraDaJanela.length === 0, `nada da barra fora da janela (${m.foraDaJanela.join('; ')})`)
          confere(m.vaza <= 0, `nada vaza para o lado (${m.vaza} px)`)
          confere(m.cortadas.length === 0, `nenhuma caixa corta o conteúdo para o lado (${m.cortadas.join('; ')})`)
          confere(m.ateOCanto !== null && m.ateOCanto <= 32, `os ícones da barra ficam no canto direito (sobram ${m.ateOCanto} px)`)
          confere(m.sobrepostos.length === 0, `nada se sobrepõe na barra (${m.sobrepostos.join('; ')})`)
          confere(!m.abaEscondida, 'nenhuma aba escondida na barra')
          if (m.abas && largura > 640) {
            const antes = abasEm.get(largura)
            if (!antes) abasEm.set(largura, { onde, x: m.abas.x })
            else confere(Math.abs(antes.x - m.abas.x) <= 1, `as abas não mudam de lugar entre as telas (${m.abas.x} px; em ${antes.onde}, ${antes.x} px)`)
            if (largura >= 1180) confere(m.abas.vao >= 0 && m.abas.vao <= 40, `as abas vêm logo depois do título (${m.abas.vao} px)`)
          }
          confere(m.partidas.length === 0, `nenhuma palavra do título partida em duas linhas (${m.partidas.join(', ')})`)
          confere(!m.buscaDesceu, 'no celular a busca e o menu existem, na mesma linha')
          confere(m.cheios.length <= 1, `um botão cheio por tela (${m.cheios.join(', ')})`)
          confere(m.cheiosForaDaBarra.length === 0, `o botão cheio mora na barra ou no aviso de lista vazia (${m.cheiosForaDaBarra.join(', ')})`)
          confere(m.buscas.every(Boolean), 'a busca mora na linha de filtros, com a lupa')
          confere(erros.length === 0, `erro de página: ${erros[0]}`)
          if (lojaDesligada && largura > 640) confere(/desligada/i.test(m.barra), `o motivo do botão parado está escrito na barra (${m.barra})`)
          vistas[largura].buscas += m.buscas.length; vistas[largura].cheios += m.cheios.length
        }
      } catch (e) { falhas.push(`${onde}: ${e.message.split('\n')[0]}`) }
    }
    if (abasEm.size && daquele.length > 1) modulosComAbas.add(daquele[0].modulo.id)
    await page.close()
  }
}
await Promise.all(Array.from({ length: 6 }, trabalhar))
{
  const page = await contextos.get('toque').newPage()
  let responder
  const resposta = new Promise((ok) => { responder = ok })
  // Sem a prévia, a conversão fica no menu em vez do aviso no alto da lista.
  await page.route('**/migrar-categorias/previa', (route) => route.fulfill({ status: 500, json: { error: { message: 'Falha' } } }))
  await page.route('**/migrar-categorias', async (route) => { await resposta; await route.fulfill({ json: { data: { secoesCriadas: 0, itensLigados: 0 } } }) })
  try {
    await page.goto(`${URL_CONSOLE}/${hashDoModulo('cardapio', 'categorias')}`)
    const mais = page.getByRole('button', { name: 'Mais opções da tela' })
    await mais.click()
    await page.getByRole('button', { name: 'Converter as categorias antigas' }).click()
    await page.locator('button[aria-label="Mais opções da tela"][aria-busy="true"][aria-expanded="false"]').waitFor({ timeout: 3000 })
    responder()
    await page.locator('button[aria-label="Mais opções da tela"]:not([aria-busy])').waitFor({ timeout: 3000 })
  } catch (e) { falhas.push(`cardapio/categorias: o ⋮ marca a conversão em andamento (${e.message.split('\n')[0]})`) }
  await page.close()
}
// O Início tem barra própria: os comandos ficam numa linha só, dentro dela, sem cobrir o título.
// O título é a data de hoje: o relógio fica numa de nome comprido e já passada (a sessão de prova não vence nela).
for (const [aparelho, larguras] of Object.entries(LARGURAS)) {
  const page = await contextos.get(aparelho).newPage()
  try {
    await page.clock.setFixedTime(new Date('2026-11-30T15:00:00Z'))
    await page.goto(`${URL_CONSOLE}/#/`)
    await page.locator('header h1').waitFor({ timeout: 8000 })
    await page.evaluate(() => document.fonts.ready)
    for (const [largura, altura] of larguras) {
      await page.setViewportSize({ width: largura, height: altura })
      await page.evaluate(() => new Promise((ok) => requestAnimationFrame(() => requestAnimationFrame(ok))))
      const m = await page.evaluate(() => {
        const barra = document.querySelector('header').getBoundingClientRect()
        const itens = [...document.querySelectorAll('header h1, header button')].filter((el) => el.getClientRects().length).map((el) => ({ nome: el.getAttribute('aria-label') ?? el.textContent.trim(), botao: el.tagName === 'BUTTON', caixa: el.getBoundingClientRect() }))
        const meios = itens.filter((i) => i.botao).map((i) => (i.caixa.top + i.caixa.bottom) / 2)
        return { botoes: meios.length, fora: itens.filter(({ caixa: r }) => r.top < barra.top - 1 || r.bottom > barra.bottom + 1 || r.right > innerWidth + 1).map((i) => i.nome), degrau: Math.round(Math.max(...meios) - Math.min(...meios)) }
      })
      const { sobrepostos } = await page.evaluate(medir, '')
      if (m.botoes < 2) falhas.push(`início a ${largura}: a barra tem os seus botões (${m.botoes})`)
      if (sobrepostos.length) falhas.push(`início a ${largura}: nada se sobrepõe na barra (${sobrepostos.join('; ')})`)
      if (m.fora.length) falhas.push(`início a ${largura}: nada sai da barra (${m.fora.join('; ')})`)
      if (m.degrau > 2) falhas.push(`início a ${largura}: os botões da barra ficam numa linha só (degrau de ${m.degrau} px)`)
    }
  } catch (e) { falhas.push(`início (${aparelho}): ${e.message.split('\n')[0]}`) }
  await page.close()
}
{
  const page = await contextos.get('toque').newPage()
  // Deitado, o celular tem menos altura que a conta: ela rola por dentro, e o Sair segue ao alcance.
  for (const [largura, altura] of [[390, 844], [360, 740], [320, 640], [844, 340], [640, 280], [568, 320]]) {
    for (const [onde, hash] of [['Menu', hashDoModulo('cardapio', 'categorias')], ['Início', '#/']]) {
      try {
        await page.setViewportSize({ width: largura, height: altura })
        await page.goto(`${URL_CONSOLE}/${hash}`)
        await page.reload()
        if (onde === 'Menu') await page.getByRole('button', { name: /^Menu de / }).click()
        const avatar = (onde === 'Menu' ? page.locator('dialog') : page.locator('header')).getByRole('button', { name: /^Conta de / })
        await avatar.click()
        const camada = page.getByRole('group', { name: 'Conta', exact: true })
        const sair = camada.getByRole('button', { name: 'Sair deste aparelho', exact: true })
        await sair.waitFor({ timeout: 3000 })
        const caixa = (el) => { const r = el.getBoundingClientRect(); return { esquerda: Math.round(r.left), topo: Math.round(r.top), direita: Math.round(r.right), baixo: Math.round(r.bottom) } }
        const daConta = await camada.evaluate(caixa), doAvatar = await avatar.evaluate(caixa)
        if (daConta.esquerda < 8 || daConta.direita > largura - 8 || daConta.topo < 8 || daConta.baixo > altura - 8) falhas.push(`${onde} a ${largura}: a conta abre inteira na tela (${JSON.stringify(daConta)})`)
        if (daConta.topo < doAvatar.baixo && daConta.baixo > doAvatar.topo && daConta.esquerda < doAvatar.direita) falhas.push(`${onde} a ${largura}: a conta não cobre o avatar (${JSON.stringify({ daConta, doAvatar })})`)
        await sair.scrollIntoViewIfNeeded()
        const doSair = await sair.evaluate(caixa)
        if (doSair.topo < daConta.topo || doSair.baixo > daConta.baixo) falhas.push(`${onde} a ${largura}: o Sair fica ao alcance (${JSON.stringify({ daConta, doSair })})`)
      } catch (e) { falhas.push(`${onde} a ${largura}: ${e.message.split('\n')[0]}`) }
    }
  }
  await page.close()
}
await browser.close()
if (falhas.length) { console.error(`${falhas.length} falha(s):\n- ${falhas.slice(0, 60).join('\n- ')}`); process.exit(1) }
// Sem busca, sem botão cheio ou sem módulo com abas, a prova estaria medindo tela em branco.
for (const [largura, v] of Object.entries(vistas)) assert.ok(v.buscas >= 5 && v.cheios >= 5, `a prova mediu telas de verdade a ${largura} (${JSON.stringify(v)})`)
const esperados = MODULOS.filter(comAbas).map((m) => m.id).sort()
assert.ok(esperados.length >= 2, `o catálogo tem os módulos com abas, Atendimento e Entregas (${esperados})`)
assert.deepEqual([...modulosComAbas].sort(), esperados, 'a prova mediu as abas de todos os módulos que as têm')
console.log(`ok prova-topo-das-telas-navegador: ${telas.length} telas em ${Object.values(LARGURAS).flat().length} larguras`)
