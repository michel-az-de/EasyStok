// #4158: perto do fim da janela do WhatsApp, o cabeçalho da conversa mostra inteira a hora até quando dá para responder,
// no console real (modo API, HTTP controlado). No celular ela sumia nas reticências, com qualquer hora no relógio.
// Em cada largura, às 14h13 e às 23h13 (prazo "amanhã"), com e sem o botão Assumir, que tira 84 px da coluna:
//   a espera e o prazo aparecem inteiros; o que cabe ao lado fica ao lado e o que não cabe desce (`linhas`);
//   o ponto só aparece entre dois pedaços da mesma linha; a identificação encolhe, mas o número dela fica à vista.
// #3437: de 768 a 1440 px, com mouse e com toque, a espera e o prazo têm linha própria embaixo da identificação, que corre por
// baixo dos botões: inteiros dentro do cabeçalho, nenhum texto por cima de outro nem de botão. Sem nada nessa linha, a altura não muda.
// Quem atende fica à vista em toda largura: no cabeçalho estreito desce para a linha da espera, porque ao lado do Assumir não cabe
// e, escondido, a conversa de uma colega parecia livre. Só "Aguardando equipe" sai de vista: o Assumir já diz.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const INSTAGRAM = { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false }

const HORAS = { tarde: '2026-12-29T14:13:00-03:00', noite: '2026-12-29T23:13:00-03:00' }
const LARGURAS = [320, 360, 390, 430, 560, 740]
// O que conta é o que sobra dentro do cabeçalho: abaixo de 640 px sai a palavra "Atendimento"; abaixo de 590, quem atende desce se há
// Assumir; abaixo de 400, desce sempre e o avatar sai. A 890 e a 1280 sobram 590 e 592, o aperto maior com quem atende ainda ao lado
// do Assumir; a 870 sobram 570, e ele já desceu.
// Com a lista e a ficha alargadas a conversa fica do tamanho de quando o cardápio está aberto: a 1180 px sobra menos de 400; a 1280, um pouco mais.
const APERTOS = { '1180 apertada': { janela: 1180, balcao: 430, ficha: 390 }, '1280 apertada': { janela: 1280, balcao: 360, ficha: 380 } }
// Largura da janela e o que sobra nela. Se a lista ou a ficha mudar de tamanho, escolha de novo as janelas que ficam junto dos limites.
const LARGAS = { 768: 468, 870: 570, 890: 590, 1024: 724, 1180: 492, 1280: 592, 1440: 712, '1180 apertada': 296, '1280 apertada': 404 }
// Do topo do cabeçalho até o avatar, o nome e os botões: o que está no ar desde antes da linha da espera.
const PARADOS = { mouse: { avatar: 6, nome: 4, botoes: 6 }, toque: { avatar: 14, nome: 12, botoes: 8 } }
const COLEGA = '99999999-9999-4999-8999-999999999999'
// `ha`: minutos desde a fala do cliente. Quando a faixa da conversa diz outra coisa (restrição, passagem), é o cabeçalho que diz a espera.
// `linhas`: por largura, quem divide a linha com quem. i = identificação, e = espera, p = prazo, "/" = desceu, 2 = o pedaço ocupa
// duas linhas, ? = a menos de 8 px de mudar de linha, onde a fonte da máquina decide e valem só as outras regras.
const CASOS = [
  { id: 'c-dois', nome: 'Cliente Dois Canais', numero: 59, ha: 1380, espera: '23 h', prazo: { tarde: '15h13', noite: 'amanhã 0h13' },
    linhas: { tarde: '? ie/p ie/p ie/p iep iep', noite: '? ie/p ie/p ie/p iep iep' } },
  { id: 'c-um', nome: 'Cliente Um Canal', numero: 60, ha: 1330, espera: '22 h 10', prazo: { tarde: '16h03', noite: 'amanhã 1h03' },
    linhas: { tarde: 'i/e/p ? ie/p ie/p iep iep', noite: 'i/e/p ? ie/p ie/p iep iep' } },
  { id: 'c-resp', nome: 'Cliente Respondido', numero: 61, ha: 1380, respondida: true, prazo: { tarde: '15h13', noite: 'amanhã 0h13' },
    linhas: { tarde: '? ip ip ip ip ip', noite: 'i/p ? ip ip ip ip' } },
  { id: 'c-mil', nome: 'Cliente Numero Grande', numero: 1234, ha: 1380, respondida: true, prazo: { tarde: '15h13', noite: 'amanhã 0h13' },
    linhas: { tarde: '? ip ip ip ip ip', noite: 'i/p ? ip ip ip ip' } },
  { id: 'c-passada', nome: 'Cliente Passado', numero: 62, ha: 1330, dono: null, espera: '22 h 10', prazo: { tarde: '16h03', noite: 'amanhã 1h03' },
    quem: 'Aguardando equipe', linhas: { tarde: 'i/e2/p2 i/e2/p ? i/e/p ? iep', noite: 'i/e2/p2 i/e2/p2 ? i/e/p ie/p iep' } },
  { id: 'c-aberta', nome: 'Cliente Sem Dono', numero: 63, ha: 1380, dono: null, situacao: 'Aberta', fala: 'Vocês entregam hoje?', prazo: { tarde: '15h13', noite: 'amanhã 0h13' },
    quem: 'Precisa de você', linhas: { tarde: 'i/p2 i/p i/p ip ip ip', noite: 'i/p2 i/p2 ? i/p ip ip' } },
]
// Respondida há pouco: a janela está longe do fim e o cabeçalho não mostra espera nem hora.
const LIMPA = { id: 'c-limpa', nome: 'Cliente Sem Hora', numero: 64, ha: 30, respondida: true }
// Conversas de colega, só do tablet para cima (no celular o cabeçalho não diz quem atende).
const LONGO = { id: 'c-longo', nome: 'Cliente de Nome Longo', numero: 1066, ha: 30, respondida: true, dono: COLEGA, donoNome: 'Maria Fernanda Albuquerque', quem: 'Com Maria Fernanda Albuquerque' }
const DE_COLEGA = [
  { id: 'c-ana', nome: 'Cliente da Colega', numero: 1065, ha: 1330, espera: '22 h 10', dono: COLEGA, donoNome: 'Ana Lima', quem: 'Com Ana Lima', prazo: { tarde: '16h03', noite: 'amanhã 1h03' } }, LONGO,
]
const TODOS = [...CASOS, LIMPA, ...DE_COLEGA], SEM_HORA = [LIMPA, LONGO]

// O pacote troca a lista que mistura seletores com e sem `:has` por `:is(...)`, com o peso do mais forte: `.quemNaLinha` nessa lista
// ficava escondido no ar e à vista aqui, que serve a fonte. Medido no pacote de 30/12/2026.
const css = readFileSync(new URL('../src/features/atendimento/atendimento.module.css', import.meta.url), 'utf8')
assert.match(css, /^\.quemNaLinha \{ display: none;/m, 'quem atende some da linha por regra própria, fora de lista com :has')

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []
async function abrir(hora, opcoes = {}) {
  const agora = Date.parse(HORAS[hora]), antes = (min) => new Date(agora - min * 60000).toISOString()
  const resumo = ({ id, nome, numero, ha, respondida = false, dono = usuario, donoNome = 'Dona de teste', situacao = 'Assumida', fala = 'Pode ser sem lactose?' }, canal = 'WhatsApp') => ({ id, canal, contatoNome: nome,
    contatoIdExterno: `55119900000${TODOS.findIndex((c) => c.nome === nome)}0`, clienteId: `33333333-3333-4333-8333-33333333330${TODOS.findIndex((c) => c.nome === nome)}`, temPedido: false,
    situacao, assumidaPorUsuarioId: dono, assumidaPorNome: dono && donoNome, naoLidas: 0, slaRespostaMinutos: 5, dentroDaJanela: canal === 'WhatsApp', origem: canal === 'WhatsApp' ? INSTAGRAM : null,
    numeroComanda: numero, aguardaResposta: !respondida, ultimaMensagemEntradaEm: antes(ha), ultimaMensagemEm: antes(respondida ? ha - 5 : ha), iniciadaEm: antes(ha), ultimaMensagemTexto: respondida ? 'Pode sim, já separo.' : fala })
  // A mesma pessoa com uma conversa antiga no chat do site: aí o caminho entre os canais ganha a linha dele.
  const conversas = [...TODOS.map((c) => resumo(c)), resumo({ ...CASOS[0], id: 'c-site', numero: null, ha: 3000, respondida: true }, 'ChatSite')]
  const mensagem = (c, direcao, texto, enviadaEm) => ({ id: `${c.id}-${direcao}`, direcao, texto, enviadaEm, tipoConteudo: 'Texto', status: 'Entregue', autor: direcao === 'Entrada' ? 'Cliente' : 'Humano' })
  const mensagens = (c) => c.aguardaResposta ? [mensagem(c, 'Entrada', c.ultimaMensagemTexto, c.ultimaMensagemEm)]
    : [mensagem(c, 'Entrada', 'Pode ser sem lactose?', c.ultimaMensagemEntradaEm), mensagem(c, 'Saida', c.ultimaMensagemTexto, c.ultimaMensagemEm)]
  const contexto = await browser.newContext({ viewport: { width: 390, height: 844 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', ...opcoes })
  await contexto.clock.setFixedTime(agora)
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true } })
    if (path === '/api/atendimento/conversas') return ok(conversas)
    const [, id] = path.match(/\/conversas\/([^/]+)\/mensagens$/) ?? []
    if (id) return ok(mensagens(conversas.find((c) => c.id === id)))
    if (path.endsWith('/pedido') || path.endsWith('/rascunho-assistente')) return ok(null)
    if (path.endsWith('/dossie')) return ok({ cliente: null, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    return ok(route.request().method() === 'GET' ? [] : {})
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 60000 })
  await abrirFilaInteira(page)
  return page
}
async function abrirConversa(page, { id, nome, numero, dono }) {
  // Só no celular a conversa aberta toma o lugar da lista e ganha o Voltar: espera a tela da largura nova, senão clica no botão que está saindo.
  await page.waitForFunction(() => !document.querySelector('[data-cabecalho-conversa]') || !document.querySelector('[data-voltar-conversas]') === innerWidth >= 760)
  const voltar = page.locator('[data-voltar-conversas]')
  if (await voltar.isVisible()) await voltar.click()
  await page.locator(`button[data-conversa-id="${id}"]`).click()
  const cabecalho = page.locator('[data-cabecalho-conversa]')
  await cabecalho.locator('h2').filter({ hasText: nome }).waitFor()
  const apoio = cabecalho.locator('[data-linha-apoio]')
  await (SEM_HORA.some((c) => c.id === id) ? apoio.filter({ hasText: `nº ${numero}` }) : apoio.getByText(/aberto até/).last()).waitFor()
  assert.equal(await cabecalho.getByRole('button', { name: /^Assumir/ }).count(), dono === undefined ? 0 : 1, `botão Assumir em ${id}`)
  await page.evaluate(() => document.fonts.ready)
}
// Lê a linha pelo texto, letra a letra, para não depender de como ela é montada: de cada pedaço, as linhas que ocupa, o que a tela
// mostra dele (`vista`, já descontadas as caixas que escondem a sobra) e se o ponto antes dele está à vista.
const medir = (page, quem = null) => page.locator('[data-linha-apoio]').evaluate((small, quem) => {
  const apoio = small.firstElementChild, nos = [], passos = document.createTreeWalker(apoio, NodeFilter.SHOW_TEXT)
  let texto = ''
  while (passos.nextNode()) if (passos.currentNode.parentElement.checkVisibility()) { nos.push([texto.length, passos.currentNode]); texto += passos.currentNode.data }
  const ponta = (i) => { const [inicio, no] = nos.findLast(([n]) => n <= i); return [no, Math.min(i - inicio, no.length)] }
  const vista = (no) => {
    const v = { esq: 0, dir: window.innerWidth }
    for (let p = no.parentElement; p; p = p.parentElement) if (getComputedStyle(p).overflowX !== 'visible') { const b = p.getBoundingClientRect(); v.esq = Math.max(v.esq, b.left); v.dir = Math.min(v.dir, b.right) }
    return v
  }
  const trecho = (de, ate) => {
    const f = document.createRange(); f.setStart(...ponta(de)); f.setEnd(...ponta(ate - 1)); f.setEnd(f.endContainer, f.endOffset + 1)
    const linhas = []
    for (const r of f.getClientRects()) {
      if (r.width < 0.5) continue
      const l = linhas.find((x) => Math.abs(x.topo - r.top) < 4)
      if (l) { l.esq = Math.min(l.esq, r.left); l.dir = Math.max(l.dir, r.right) } else linhas.push({ esq: r.left, dir: r.right, topo: r.top })
    }
    return { texto: texto.slice(de, ate), linhas, vista: vista(ponta(de)[0]) }
  }
  const pedaco = (re) => {
    const m = re.exec(texto)
    if (!m) return null
    const p = trecho(m.index, m.index + m[0].length), antes = texto.lastIndexOf('·', m.index)
    if (antes >= 0 && antes >= m.index - 2) { const d = trecho(antes, antes + 1), [l] = d.linhas; p.ponto = { visivel: !!l && l.esq >= d.vista.esq - 1 && l.dir <= d.vista.dir + 1, meio: l && (l.esq + l.dir) / 2 } }
    return p
  }
  const c = apoio.getBoundingClientRect(), veio = small.querySelector('[data-veio-de]')
  // O caminho pode não ter caixa própria: vale o que ele desenha.
  const desenho = (no) => { const f = document.createRange(); f.selectNodeContents(no); return f.getClientRects() }
  const letra = document.createElement('canvas').getContext('2d')
  letra.font = getComputedStyle(ponta(texto.indexOf('nº'))[0].parentElement).font
  const topo = small.closest('[data-cabecalho-conversa]'), cab = topo.getBoundingClientRect(), estilo = getComputedStyle(topo)
  const botoes = [...topo.querySelectorAll('button')].filter((b) => b.getBoundingClientRect().width > 0)
  const fora = botoes.filter((b) => { const { left, right } = b.getBoundingClientRect(); return left < cab.left || right > cab.right + 1 })
  const noTopo = (el) => el.getBoundingClientRect().width > 0 ? el.getBoundingClientRect().top - cab.top : null
  const alturas = { avatar: noTopo(topo.querySelector('h2').previousElementSibling), nome: noTopo(topo.querySelector('h2').firstElementChild), botoes: Math.min(...botoes.map(noTopo)) }
  return { alt: Math.round(cab.height), alturas, dentro: cab.width - parseFloat(estilo.paddingLeft) - parseFloat(estilo.paddingRight), palavraLida: texto.includes('Atendimento'), cabecalho: { esq: cab.left, dir: cab.right }, coluna: { esq: small.getBoundingClientRect().left, dir: small.getBoundingClientRect().right }, i: pedaco(new RegExp(`nº \\d+( · (?!Cliente espera|aberto até)[^·]+?(?=${quem ? `${quem}|` : ''}Cliente espera|aberto até| · |$))?`)), numero: pedaco(/nº \d+/), q: quem && pedaco(new RegExp(quem)), e: pedaco(/Cliente espera há [^·]*[^· ]/), p: pedaco(/aberto até .+/),
    base: c.bottom, caminho: veio && [...desenho(veio)].find((b) => b.width > 0)?.top, reticencias: letra.measureText('…').width, fora: fora.map((b) => b.getAttribute('aria-label') ?? b.innerText) }
}, quem)
// Os textos à vista no cabeçalho e os que passam por cima de outro texto (nós diferentes) ou de um botão.
const textosDoCabecalho = (page) => page.locator('[data-cabecalho-conversa]').evaluate((cab) => {
  const c = cab.getBoundingClientRect(), textos = [], passos = document.createTreeWalker(cab, NodeFilter.SHOW_TEXT)
  while (passos.nextNode()) {
    const no = passos.currentNode, pai = no.parentElement
    if (!no.data.trim() || pai.closest('.sr, [role="tooltip"]')) continue
    let e = c.left, d = c.right
    for (let p = pai; p !== cab.parentElement; p = p.parentElement) {
      const s = getComputedStyle(p), b = p.getBoundingClientRect()
      if (s.clipPath !== 'none' && b.width <= 1) d = e
      else if (s.overflowX !== 'visible') { e = Math.max(e, b.left); d = Math.min(d, b.right) }
    }
    const f = document.createRange(); f.selectNodeContents(no)
    for (const r of f.getClientRects()) textos.push({ no, inteiro: r.left >= e - 1 && r.right <= d + 1, left: Math.max(r.left, e), right: Math.min(r.right, d), top: r.top, bottom: r.bottom })
    // Texto nas reticências vem em duas caixas na mesma linha: a do texto todo e a do pedaço à vista. Vale a segunda.
    const nele = textos.filter((x) => x.no === no), cortada = nele.find((x) => nele.some((y) => y !== x && Math.abs(y.top - x.top) < 4 && y.right > x.right))
    if (cortada) textos.splice(textos.indexOf(nele[0]), nele.length, { ...cortada, inteiro: false })
  }
  const vistos = textos.filter((x) => x.right - x.left > 1), botoes = [...cab.querySelectorAll('button')]
  const sobre = (a, b) => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 2 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 4
  return { vistos: vistos.map((v) => ({ texto: v.no.data.trim(), inteiro: v.inteiro, largura: Math.round(v.right - v.left) })), cruza: vistos.flatMap((a, n) => [
    ...vistos.slice(n + 1).filter((b) => b.no !== a.no && sobre(a, b)).map((b) => `${a.no.data} x ${b.no.data}`),
    ...botoes.filter((b) => !b.contains(a.no) && sobre(a, b.getBoundingClientRect())).map((b) => `${a.no.data} x [${b.getAttribute('aria-label') ?? b.innerText}]`),
  ]) }
})
const mapa = (r) => {
  let linha = null
  return ['i', 'e', 'p'].filter((k) => r[k]).map((k) => {
    const { linhas } = r[k], desceu = linha != null && linhas[0].topo - linha > 8
    linha = linhas[0].topo
    return `${desceu ? '/' : ''}${k}${linhas.length > 1 ? linhas.length : ''}`
  }).join('')
}
const inteiro = ({ linhas, vista }, { esq, dir }) => linhas.length > 0 && linhas.every((l) => l.esq >= Math.max(vista.esq, esq) - 1 && l.dir <= Math.min(vista.dir, dir) + 1)
const caso = (nome, r, verificar) => {
  try { verificar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(nome); console.log(`FALHA ${nome}: ${e.message.split('\n')[0]} ${JSON.stringify(r)}`) }
}

async function conferirCelular(page, hora, c) {
  await page.setViewportSize({ width: 390, height: 844 })
  await abrirConversa(page, c)
  for (const [n, largura] of LARGURAS.entries()) {
    await page.setViewportSize({ width: largura, height: largura > 520 ? 360 : 844 })
    const r = await medir(page)
    caso(`${c.id} ${hora} ${largura}`, r, () => {
      assert.equal(r.p?.texto, `aberto até ${c.prazo[hora]}`)
      assert.equal(r.e?.texto, c.espera && `Cliente espera há ${c.espera}`)
      assert.ok(inteiro(r.p, r.coluna), 'prazo cortado:')
      assert.ok(!r.e || inteiro(r.e, r.coluna), 'espera cortada:')
      const esperado = c.linhas[hora].split(' ')[n]
      if (esperado !== '?') assert.equal(mapa(r), esperado, 'pedaço na linha errada:')
      let anterior = r.i
      for (const k of [r.e, r.p].filter(Boolean)) {
        const junto = Math.abs(k.linhas[0].topo - anterior.linhas[0].topo) < 4, fim = Math.min(anterior.linhas[0].dir, anterior.vista.dir), inicio = k.linhas[0].esq
        assert.equal(k.ponto.visivel, junto, `ponto ${junto ? 'sumiu entre dois pedaços' : 'abre a linha'}:`)
        if (junto) assert.ok(Math.abs(inicio - fim - 8) <= 2 && Math.abs((inicio + fim) / 2 - k.ponto.meio) <= 2, 'pedaços colados ou afastados, ou ponto fora do meio:')
        else assert.ok(Math.abs(inicio - r.coluna.esq) <= 1, 'o que desceu não abre a linha:')
        anterior = k
      }
      // As reticências cobrem o fim da caixa: o número tem de acabar antes delas.
      const fim = Math.min(r.i.vista.dir, r.coluna.dir) - (inteiro(r.i, r.coluna) ? 0 : r.reticencias)
      assert.ok(inteiro(r.numero, { esq: r.coluna.esq, dir: fim }), 'número do atendimento cortado:')
      const vizinhos = [r.e, r.p].filter((k) => k && Math.abs(k.linhas[0].topo - r.i.linhas[0].topo) < 4)
      if (!inteiro(r.i, r.coluna)) assert.ok(r.coluna.dir - Math.max(r.i.vista.dir, ...vizinhos.map((k) => k.linhas[0].dir)) <= 2, 'identificação encolhida com espaço sobrando:')
      assert.deepEqual(r.fora, [], 'botão do cabeçalho fora da tela:')
      assert.equal(r.caminho != null, c.id === 'c-dois', 'caminho entre os canais:')
      if (r.caminho != null) assert.ok(r.caminho >= r.base - 1, 'o caminho não ficou abaixo do prazo:')
    })
  }
}
// Entre 759 e 760 px a tela é montada de novo: a medida espera dois quadros.
async function redimensionar(page, largura) {
  const aperto = APERTOS[largura]
  await page.setViewportSize({ width: aperto?.janela ?? Number(largura), height: 900 })
  await page.evaluate(async (aperto) => {
    const palco = document.querySelector('[class*="palcoTres"]')?.style
    for (const coluna of ['balcao', 'ficha']) {
      if (!palco || (!aperto && !window.antes)) break
      const nome = `--largura-${coluna}`
      window.antes ??= {}
      window.antes[nome] ??= palco.getPropertyValue(nome)
      palco.setProperty(nome, aperto ? `${aperto[coluna]}px` : window.antes[nome])
    }
    await new Promise((ok) => requestAnimationFrame(() => requestAnimationFrame(ok)))
  }, aperto ?? null)
}
const larguraDentro = (page) => page.locator('[data-cabecalho-conversa]').evaluate((cab) => {
  const estilo = getComputedStyle(cab)
  return cab.getBoundingClientRect().width - parseFloat(estilo.paddingLeft) - parseFloat(estilo.paddingRight)
})
async function conferirLargas(page, cena, hora, c) {
  await redimensionar(page, 1440)
  await abrirConversa(page, c)
  for (const [largura, dentro] of Object.entries(LARGAS)) {
    await redimensionar(page, largura)
    await page.locator('[data-cabecalho-conversa]').waitFor()
    // A lista e a ficha se ajustam depois da janela: com a máquina ocupada, dois quadros não bastam. A medida abaixo é a que decide.
    for (let i = 0; i < 40 && (await larguraDentro(page)) !== dentro; i++) await page.waitForTimeout(100)
    const rotulo = c.quem ?? 'Você respondendo', r = { ...await medir(page, rotulo), ...await textosDoCabecalho(page), lido: await page.locator('[data-cabecalho-conversa]').ariaSnapshot() }
    caso(`${c.id} ${cena} ${largura}`, r, () => {
      const estreito = r.dentro < 590
      assert.equal(r.dentro, dentro, 'coluna da conversa com outra largura:')
      assert.deepEqual(r.cruza, [], 'texto por cima de texto ou de botão:')
      assert.ok(inteiro(r.numero, { esq: r.cabecalho.esq, dir: Math.min(r.i.vista.dir, r.cabecalho.dir) - (inteiro(r.i, r.cabecalho) ? 0 : r.reticencias) }), 'número do atendimento cortado:')
      assert.deepEqual(r.fora, [], 'botão do cabeçalho fora da tela:')
      assert.equal(r.caminho != null, c.id === 'c-dois', 'caminho entre os canais:')
      // Cabeçalho estreito mostra só o número; a palavra "Atendimento" fica para quem ouve a tela.
      assert.equal(r.vistos.some((v) => v.texto === 'Atendimento'), r.dentro >= 640, 'palavra "Atendimento":')
      assert.ok(r.palavraLida, 'o leitor de tela perdeu a palavra "Atendimento":')
      const quem = r.vistos.filter((v) => v.texto === rotulo)
      const semRotulo = estreito && rotulo === 'Aguardando equipe'
      assert.equal(quem.length, semRotulo ? 0 : 1, 'quem atende à vista:')
      assert.equal(r.lido.split(rotulo).length - 1, 1, 'o leitor de tela diz quem atende uma vez:')
      // Só o nome comprido de uma colega leva a reticência, ao lado do botão no cabeçalho apertado: inteiro, cobria o nome do cliente.
      if (!semRotulo) assert.ok(quem[0].inteiro || c === LONGO && !estreito && r.dentro < 640 && quem[0].largura >= 100, 'quem atende cortado:')
      const naLinha = !semRotulo && (r.dentro < 400 || estreito && !!c.quem)
      assert.equal(!!r.q, naLinha, 'quem atende na linha errada:')
      // Avatar, nome e botões não andam de uma conversa para outra.
      for (const [parte, y] of Object.entries(PARADOS[cena === 'toque' ? 'toque' : 'mouse'])) {
        if (parte === 'avatar' && r.dentro < 400) assert.equal(r.alturas.avatar, null, 'avatar à vista no aperto:')
        else assert.ok(Math.abs(r.alturas[parte] - y) <= 1, `${parte} saiu do lugar (${y} para ${r.alturas[parte]}):`)
      }
      if (r.caminho != null) assert.ok(Math.abs(r.caminho - r.i.linhas[0].topo) < 8, 'o caminho saiu da linha da identificação:')
      if (SEM_HORA.includes(c)) {
        assert.ok(!r.e && !r.p, 'espera ou hora onde não devia:')
        assert.equal(r.alt, (cena === 'toque' ? 64 : 48) + (naLinha ? 16 : 0), 'altura do cabeçalho sem espera nem hora:')
      } else {
        assert.equal(r.p?.texto, `aberto até ${c.prazo[hora]}`)
        assert.equal(r.e?.texto, c.espera && `Cliente espera há ${c.espera}`)
      }
      // Quem atende, a espera e o prazo, nesta ordem, inteiros embaixo da identificação; a linha só dobra quando o próximo não cabe.
      let anterior = null
      for (const k of [r.q, r.e, r.p].filter(Boolean)) {
        assert.ok(k.linhas.length === 1 && inteiro(k, r.cabecalho), `"${k.texto}" cortado:`)
        const [l] = k.linhas, aoLado = !!anterior && anterior.dir + 8 + l.dir - l.esq <= r.cabecalho.dir - 12
        if (!anterior) assert.ok(l.topo - r.i.linhas[0].topo > 8, `"${k.texto}" na linha da identificação:`)
        else assert.equal(Math.abs(l.topo - anterior.topo) < 4, aoLado, `"${k.texto}" na linha errada:`)
        assert.ok(Math.abs(l.esq - (aoLado ? anterior.dir + 8 : r.coluna.esq)) <= 1, `"${k.texto}" fora do lugar:`)
        if (k !== r.q) assert.equal(k.ponto.visivel, aoLado, `ponto antes de "${k.texto}":`)
        if (k !== r.q && aoLado) assert.ok(k.ponto.meio > anterior.dir && k.ponto.meio < l.esq, 'ponto fora do vão:')
        anterior = l
      }
    })
  }
}
// A dica da linha de apoio repete a linha inteira: abre quando algo está nas reticências e fica calada quando tudo está à vista,
// mesmo com a linha da espera passando por baixo dos botões, mais larga que a coluna do nome. A de quem atende é a mesma ao lado dos
// botões e na linha: o nome inteiro da colega, ou o próximo passo da conversa que é minha.
async function conferirDica(page) {
  const dica = page.locator('[role="tooltip"]:popover-open')
  const linha = page.locator('[data-linha-apoio]'), botoes = page.locator('[data-controle-conversa]'), DO_NOME = `antes de responder\\. ${LONGO.donoNome} cuida desta conversa\\.$`
  for (const [c, largura, alvo, esperada] of [
    [DE_COLEGA[0], 1180, linha.getByText('nº 1065'), null], [LONGO, 768, linha.getByText('nº 1066'), LONGO.quem],
    [LONGO, 1280, botoes.getByText(LONGO.quem), DO_NOME], [LONGO, 768, linha.getByText(LONGO.quem, { exact: true }), DO_NOME],
    [LIMPA, 1440, botoes.getByText('Você respondendo'), 'Próximo passo sugerido'], [LIMPA, '1180 apertada', linha.getByText('Você respondendo', { exact: true }), 'Próximo passo sugerido'],
  ]) {
    await redimensionar(page, 1440)
    await abrirConversa(page, c)
    await redimensionar(page, largura)
    await page.mouse.move(5, 5)
    await alvo.hover()
    await page.waitForTimeout(800)
    const texto = await dica.count() ? await dica.first().innerText() : null
    caso(`dica de ${c.id} a ${largura}: ${esperada ?? 'calada'}`, { texto }, () => esperada ? assert.match(texto ?? '', new RegExp(esperada)) : assert.equal(texto, null, 'a dica repete o que está inteiro na tela:'))
  }
}
const CENAS = [
  { cena: 'tarde', hora: 'tarde', celular: true },
  { cena: 'noite', hora: 'noite', celular: true },
  { cena: 'toque', hora: 'noite', opcoes: { viewport: { width: 1440, height: 900 }, hasTouch: true, isMobile: false, colorScheme: 'dark' } },
]

try {
  await Promise.all(CENAS.map(async ({ cena, hora, celular, opcoes }) => {
    const page = await abrir(hora, opcoes)
    assert.equal(await page.evaluate(() => matchMedia('(pointer: coarse)').matches), cena === 'toque', `ponteiro da cena ${cena}`)
    for (const c of [LIMPA, ...CASOS, ...DE_COLEGA]) {
      if (celular && CASOS.includes(c)) await conferirCelular(page, hora, c)
      await conferirLargas(page, cena, hora, c)
    }
    if (cena === 'tarde') await conferirDica(page)
    await page.context().close()
  }))
} finally { await browser.close() }
assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
assert.equal(falhas.length, 0, `${falhas.length} caso(s) com falha`)
