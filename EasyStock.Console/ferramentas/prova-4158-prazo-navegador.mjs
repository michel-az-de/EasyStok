// #4158: perto do fim da janela do WhatsApp, o cabeçalho da conversa mostra inteira a hora até quando dá para responder,
// no console real (modo API, HTTP controlado). No celular ela sumia nas reticências, com qualquer hora no relógio.
// Em cada largura, às 14h13 e às 23h13 (prazo "amanhã"), com e sem o botão Assumir, que tira 84 px da coluna:
//   a espera e o prazo aparecem inteiros; o que cabe ao lado fica ao lado e o que não cabe desce (`linhas`);
//   o ponto só aparece entre dois pedaços da mesma linha; a identificação encolhe, mas o número dela fica à vista.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const INSTAGRAM = { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false }

const HORAS = { tarde: '2026-12-29T14:13:00-03:00', noite: '2026-12-29T23:13:00-03:00' }
const LARGURAS = [320, 360, 390, 430, 560, 740]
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

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []
async function abrir(hora) {
  const agora = Date.parse(HORAS[hora]), antes = (min) => new Date(agora - min * 60000).toISOString()
  const resumo = ({ id, nome, numero, ha, respondida = false, dono = usuario, situacao = 'Assumida', fala = 'Pode ser sem lactose?' }, canal = 'WhatsApp') => ({ id, canal, contatoNome: nome,
    contatoIdExterno: `55119900000${CASOS.findIndex((c) => c.nome === nome)}0`, clienteId: `33333333-3333-4333-8333-33333333330${CASOS.findIndex((c) => c.nome === nome)}`, temPedido: false,
    situacao, assumidaPorUsuarioId: dono, assumidaPorNome: dono && 'Dona de teste', naoLidas: 0, slaRespostaMinutos: 5, dentroDaJanela: canal === 'WhatsApp', origem: canal === 'WhatsApp' ? INSTAGRAM : null,
    numeroComanda: numero, aguardaResposta: !respondida, ultimaMensagemEntradaEm: antes(ha), ultimaMensagemEm: antes(respondida ? ha - 5 : ha), iniciadaEm: antes(ha), ultimaMensagemTexto: respondida ? 'Pode sim, já separo.' : fala })
  // A mesma pessoa com uma conversa antiga no chat do site: aí o caminho entre os canais ganha a linha dele.
  const conversas = [...CASOS.map((c) => resumo(c)), resumo({ ...CASOS[0], id: 'c-site', numero: null, ha: 3000, respondida: true }, 'ChatSite')]
  const mensagem = (c, direcao, texto, enviadaEm) => ({ id: `${c.id}-${direcao}`, direcao, texto, enviadaEm, tipoConteudo: 'Texto', status: 'Entregue', autor: direcao === 'Entrada' ? 'Cliente' : 'Humano' })
  const mensagens = (c) => c.aguardaResposta ? [mensagem(c, 'Entrada', c.ultimaMensagemTexto, c.ultimaMensagemEm)]
    : [mensagem(c, 'Entrada', 'Pode ser sem lactose?', c.ultimaMensagemEntradaEm), mensagem(c, 'Saida', c.ultimaMensagemTexto, c.ultimaMensagemEm)]
  const contexto = await browser.newContext({ viewport: { width: 390, height: 844 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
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
  await cabecalho.locator('[data-linha-apoio]').getByText(/aberto até/).last().waitFor()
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
    if (antes >= 0 && antes >= m.index - 2) { const d = trecho(antes, antes + 1), [l] = d.linhas; p.ponto = { visivel: l.esq >= d.vista.esq - 1 && l.dir <= d.vista.dir + 1, meio: (l.esq + l.dir) / 2 } }
    return p
  }
  const c = apoio.getBoundingClientRect(), veio = small.querySelector('[data-veio-de]')
  const letra = document.createElement('canvas').getContext('2d')
  letra.font = getComputedStyle(ponta(texto.indexOf('nº'))[0].parentElement).font
  const fora = [...small.closest('[data-cabecalho-conversa]').querySelectorAll('button')].filter((b) => { const { left, right, width } = b.getBoundingClientRect(); return width > 0 && (left < 0 || right > window.innerWidth) })
  return { coluna: { esq: small.getBoundingClientRect().left, dir: small.getBoundingClientRect().right }, i: pedaco(/nº \d+( · (?!Cliente espera|aberto até)[^·]+)?/), numero: pedaco(/nº \d+/), e: pedaco(/Cliente espera há [^·]*[^· ]/), p: pedaco(/aberto até .+/),
    base: c.bottom, caminho: veio && veio.getClientRects()[0].top, reticencias: letra.measureText('…').width, fora: fora.map((b) => b.getAttribute('aria-label') ?? b.innerText) }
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

try {
  for (const hora of Object.keys(HORAS)) {
    const page = await abrir(hora)
    for (const c of CASOS) {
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
    await page.context().close()
  }
} finally { await browser.close() }
assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
assert.equal(falhas.length, 0, `${falhas.length} caso(s) com falha`)
