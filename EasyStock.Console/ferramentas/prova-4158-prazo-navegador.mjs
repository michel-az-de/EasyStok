// #4158: perto do fim da janela do WhatsApp, o cabeçalho da conversa mostra inteira a hora até quando dá para responder,
// no console real (modo API, HTTP controlado). No celular ela sumia nas reticências, com qualquer hora no relógio.
// Em cada largura, às 14h13 e às 23h13 (prazo "amanhã"), com e sem o botão Assumir, que tira 84 px da coluna:
//   a espera e o prazo aparecem inteiros; o que cabe ao lado fica ao lado e o que não cabe desce (`linhas`);
//   o ponto só aparece entre dois pedaços da mesma linha; a identificação encolhe, mas o número dela fica à vista.
// #3437: de 768 a 1440 px, com mouse e com toque, a espera e o prazo têm linha própria embaixo da identificação, que corre por
// baixo dos botões: inteiros dentro do cabeçalho, nenhum texto por cima de outro nem de botão. Sem os dois, a altura não muda.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const INSTAGRAM = { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false }

const HORAS = { tarde: '2026-12-29T14:13:00-03:00', noite: '2026-12-29T23:13:00-03:00' }
const LARGURAS = [320, 360, 390, 430, 560, 740]
const LARGAS = [768, 1024, 1180, 1440]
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
    linhas: { tarde: 'i/e2/p2 i/e2/p ? i/e/p ? iep', noite: 'i/e2/p2 i/e2/p2 ? i/e/p ie/p iep' } },
  { id: 'c-aberta', nome: 'Cliente Sem Dono', numero: 63, ha: 1380, dono: null, situacao: 'Aberta', fala: 'Vocês entregam hoje?', prazo: { tarde: '15h13', noite: 'amanhã 0h13' },
    linhas: { tarde: 'i/p2 i/p i/p ip ip ip', noite: 'i/p2 i/p2 ? i/p ip ip' } },
]
// Respondida há pouco: a janela está longe do fim e o cabeçalho não mostra espera nem hora.
const LIMPA = { id: 'c-limpa', nome: 'Cliente Sem Hora', numero: 64, ha: 30, respondida: true }
const TODOS = [...CASOS, LIMPA]

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []
async function abrir(hora, opcoes = {}) {
  const agora = Date.parse(HORAS[hora]), antes = (min) => new Date(agora - min * 60000).toISOString()
  const resumo = ({ id, nome, numero, ha, respondida = false, dono = usuario, situacao = 'Assumida', fala = 'Pode ser sem lactose?' }, canal = 'WhatsApp') => ({ id, canal, contatoNome: nome,
    contatoIdExterno: `55119900000${TODOS.findIndex((c) => c.nome === nome)}0`, clienteId: `33333333-3333-4333-8333-33333333330${TODOS.findIndex((c) => c.nome === nome)}`, temPedido: false,
    situacao, assumidaPorUsuarioId: dono, assumidaPorNome: dono && 'Dona de teste', naoLidas: 0, slaRespostaMinutos: 5, dentroDaJanela: canal === 'WhatsApp', origem: canal === 'WhatsApp' ? INSTAGRAM : null,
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
async function abrirConversa(page, { id, nome, dono }) {
  const voltar = page.locator('[data-voltar-conversas]')
  if (await voltar.count()) await voltar.click()
  await page.locator(`button[data-conversa-id="${id}"]`).click()
  const cabecalho = page.locator('[data-cabecalho-conversa]')
  await cabecalho.locator('h2').filter({ hasText: nome }).waitFor()
  const apoio = cabecalho.locator('[data-linha-apoio]')
  await (id === LIMPA.id ? apoio.filter({ hasText: `nº ${LIMPA.numero}` }) : apoio.getByText(/aberto até/).last()).waitFor()
  assert.equal(await cabecalho.getByRole('button', { name: /^Assumir/ }).count(), dono === null ? 1 : 0, `botão Assumir em ${id}`)
  await page.evaluate(() => document.fonts.ready)
}
// Lê a linha pelo texto, letra a letra, para não depender de como ela é montada: de cada pedaço, as linhas que ocupa, o que a tela
// mostra dele (`vista`, já descontadas as caixas que escondem a sobra) e se o ponto antes dele está à vista.
const medir = (page) => page.locator('[data-linha-apoio]').evaluate((small) => {
  const apoio = small.firstElementChild, nos = [], passos = document.createTreeWalker(apoio, NodeFilter.SHOW_TEXT)
  let texto = ''
  while (passos.nextNode()) { nos.push([texto.length, passos.currentNode]); texto += passos.currentNode.data }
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
  const fora = [...small.closest('[data-cabecalho-conversa]').querySelectorAll('button')].filter((b) => { const { left, right, width } = b.getBoundingClientRect(); return width > 0 && (left < 0 || right > window.innerWidth) })
  const cab = small.closest('[data-cabecalho-conversa]').getBoundingClientRect()
  const topos = [...small.closest('[data-cabecalho-conversa]').querySelectorAll('button')].map((b) => b.getBoundingClientRect()).filter((b) => b.width > 0).map((b) => b.top - cab.top)
  return { alt: Math.round(cab.height), topoDosBotoes: Math.round(Math.min(...topos)), palavra: pedaco(/Atendimento/), cabecalho: { esq: cab.left, dir: cab.right }, coluna: { esq: small.getBoundingClientRect().left, dir: small.getBoundingClientRect().right }, i: pedaco(/nº \d+( · (?!Cliente espera|aberto até)[^·]+)?/), numero: pedaco(/nº \d+/), e: pedaco(/Cliente espera há [^·]*[^· ]/), p: pedaco(/aberto até .+/),
    base: c.bottom, caminho: veio && [...desenho(veio)].find((b) => b.width > 0)?.top, reticencias: letra.measureText('…').width, fora: fora.map((b) => b.getAttribute('aria-label') ?? b.innerText) }
})
// Texto à vista por cima de outro texto (nós diferentes) ou de um botão.
const cruzamentos = (page) => page.locator('[data-cabecalho-conversa]').evaluate((cab) => {
  const c = cab.getBoundingClientRect(), textos = [], passos = document.createTreeWalker(cab, NodeFilter.SHOW_TEXT)
  while (passos.nextNode()) {
    const no = passos.currentNode, pai = no.parentElement
    if (!no.data.trim() || pai.closest('.sr, [aria-hidden="true"], [role="tooltip"]')) continue
    let e = c.left, d = c.right
    for (let p = pai; p !== cab.parentElement; p = p.parentElement) {
      const s = getComputedStyle(p), b = p.getBoundingClientRect()
      if (s.clipPath !== 'none' && b.width <= 1) d = e
      else if (s.overflowX !== 'visible') { e = Math.max(e, b.left); d = Math.min(d, b.right) }
    }
    const f = document.createRange(); f.selectNodeContents(no)
    for (const r of f.getClientRects()) textos.push({ no, left: Math.max(r.left, e), right: Math.min(r.right, d), top: r.top, bottom: r.bottom })
  }
  const vistos = textos.filter((x) => x.right - x.left > 1), botoes = [...cab.querySelectorAll('button')]
  const sobre = (a, b) => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 2 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 4
  return vistos.flatMap((a, n) => [
    ...vistos.slice(n + 1).filter((b) => b.no !== a.no && sobre(a, b)).map((b) => `${a.no.data} x ${b.no.data}`),
    ...botoes.filter((b) => !b.contains(a.no) && sobre(a, b.getBoundingClientRect())).map((b) => `${a.no.data} x [${b.getAttribute('aria-label') ?? b.innerText}]`),
  ])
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
async function redimensionar(page, width) {
  await page.setViewportSize({ width, height: 900 })
  await page.evaluate(() => new Promise((ok) => requestAnimationFrame(() => requestAnimationFrame(ok))))
}
async function conferirLargas(page, cena, hora, c) {
  await redimensionar(page, 1440)
  await abrirConversa(page, c)
  for (const largura of LARGAS) {
    await redimensionar(page, largura)
    await page.locator('[data-cabecalho-conversa]').waitFor()
    const r = { ...await medir(page), cruza: await cruzamentos(page) }
    caso(`${c.id} ${cena} ${largura}`, r, () => {
      assert.deepEqual(r.cruza, [], 'texto por cima de texto ou de botão:')
      assert.ok(inteiro(r.numero, { esq: r.cabecalho.esq, dir: Math.min(r.i.vista.dir, r.cabecalho.dir) - (inteiro(r.i, r.cabecalho) ? 0 : r.reticencias) }), 'número do atendimento cortado:')
      assert.deepEqual(r.fora, [], 'botão do cabeçalho fora da tela:')
      assert.equal(r.caminho != null, c.id === 'c-dois', 'caminho entre os canais:')
      // Cabeçalho estreito perde a palavra "Atendimento" e fica só com o número.
      assert.equal(r.palavra.linhas.length > 0, r.cabecalho.dir - r.cabecalho.esq >= 640, 'palavra "Atendimento":')
      // No toque o botão fica a 8 px do topo, onde já está sem espera nem hora: não anda de uma conversa para outra.
      if (cena === 'toque') assert.equal(r.topoDosBotoes, 8, 'botões mudaram de altura:')
      if (r.caminho != null) assert.ok(Math.abs(r.caminho - r.i.linhas[0].topo) < 8, 'o caminho saiu da linha da identificação:')
      if (c === LIMPA) {
        assert.ok(!r.e && !r.p, 'espera ou hora onde não devia:')
        assert.equal(r.alt, cena === 'toque' ? 64 : 48, 'altura do cabeçalho sem espera nem hora:')
        return
      }
      assert.equal(r.p?.texto, `aberto até ${c.prazo[hora]}`)
      assert.equal(r.e?.texto, c.espera && `Cliente espera há ${c.espera}`)
      assert.ok(inteiro(r.p, r.cabecalho), 'prazo cortado:')
      assert.ok(!r.e || inteiro(r.e, r.cabecalho), 'espera cortada:')
      assert.equal(mapa(r), c.espera ? 'i/ep' : 'i/p', 'pedaço na linha errada:')
      const primeiro = r.e ?? r.p
      assert.equal(primeiro.ponto.visivel, false, 'ponto abre a linha:')
      assert.ok(Math.abs(primeiro.linhas[0].esq - r.coluna.esq) <= 1, 'o que desceu não abre a linha:')
      if (r.e) assert.ok(r.p.ponto.visivel && r.p.ponto.meio > r.e.linhas[0].dir && r.p.ponto.meio < r.p.linhas[0].esq, 'sem ponto entre a espera e o prazo:')
    })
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
    for (const c of TODOS) {
      if (celular && c !== LIMPA) await conferirCelular(page, hora, c)
      await conferirLargas(page, cena, hora, c)
    }
    await page.context().close()
  }))
} finally { await browser.close() }
assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
assert.equal(falhas.length, 0, `${falhas.length} caso(s) com falha`)
