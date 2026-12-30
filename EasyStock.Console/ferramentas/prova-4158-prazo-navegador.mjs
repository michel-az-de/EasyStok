// #4158: perto do fim da janela do WhatsApp, o cabeçalho da conversa mostra inteira a hora até quando dá para responder,
// no console real (modo API, HTTP controlado). No celular ela sumia nas reticências, com qualquer hora no relógio.
//   A. 320 a 430 px, às 14h13 e às 23h13 (prazo "amanhã"): com a espera na linha, o prazo desce inteiro, sem o ponto;
//   B. sem a espera, os dois seguem na mesma linha e só a identificação encolhe;  C. deitado, tudo cabe em uma linha;
//   D. texto maior que a coluna (o aviso de canal sem regra, a 320 px) leva reticências, nunca corte seco.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const INSTAGRAM = { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false }

// `ha`: minutos desde a fala do cliente. A restrição ocupa a faixa da conversa, e aí é o cabeçalho que diz a espera.
const CASOS = [
  { id: 'c-dois', nome: 'Cliente Dois Canais', cliente: 1, numero: 59, ha: 1380, espera: '23 h', prazo: { tarde: '15h13', noite: 'amanhã 0h13' } },
  { id: 'c-um', nome: 'Cliente Um Canal', cliente: 2, numero: 60, ha: 1330, espera: '22 h 10', prazo: { tarde: '16h03', noite: 'amanhã 1h03' } },
  { id: 'c-resp', nome: 'Cliente Respondido', cliente: 3, numero: 61, ha: 1380, prazo: { tarde: '15h13', noite: 'amanhã 0h13' } },
]
const HORAS = { tarde: '2026-12-29T14:13:00-03:00', noite: '2026-12-29T23:13:00-03:00' }

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []
async function abrir(hora) {
  const agora = Date.parse(HORAS[hora]), antes = (min) => new Date(agora - min * 60000).toISOString()
  const resumo = ({ id, nome, cliente, numero = null, ha, espera }, canal = 'WhatsApp') => ({ id, canal, contatoNome: nome, contatoIdExterno: `551199000000${cliente}`,
    clienteId: `33333333-3333-4333-8333-33333333330${cliente}`, temPedido: false, situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', naoLidas: 0,
    slaRespostaMinutos: 5, dentroDaJanela: canal === 'WhatsApp', origem: canal === 'WhatsApp' ? INSTAGRAM : null, numeroComanda: numero, aguardaResposta: Boolean(espera),
    ultimaMensagemEntradaEm: antes(ha), ultimaMensagemEm: antes(espera ? ha : ha - 5), iniciadaEm: antes(ha), ultimaMensagemTexto: espera ? 'Pode ser sem lactose?' : 'Pode sim, já separo.' })
  // A mesma pessoa com uma conversa antiga no chat do site: aí o caminho entre os canais ganha a linha dele.
  const conversas = [...CASOS.map((c) => resumo(c)), resumo({ ...CASOS[0], id: 'c-site', numero: null, ha: 3000, espera: null }, 'ChatSite')]
  const mensagem = (c, direcao, texto, enviadaEm) => ({ id: `${c.id}-${direcao}`, direcao, texto, enviadaEm, tipoConteudo: 'Texto', status: 'Entregue', autor: direcao === 'Entrada' ? 'Cliente' : 'Humano' })
  const mensagens = (c) => [mensagem(c, 'Entrada', 'Pode ser sem lactose?', c.ultimaMensagemEntradaEm), ...(c.aguardaResposta ? [] : [mensagem(c, 'Saida', c.ultimaMensagemTexto, c.ultimaMensagemEm)])]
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
async function abrirConversa(page, { id, nome }) {
  const voltar = page.locator('[data-voltar-conversas]')
  if (await voltar.count()) await voltar.click()
  await page.locator(`button[data-conversa-id="${id}"]`).click()
  await page.locator('[data-cabecalho-conversa] h2').filter({ hasText: nome }).waitFor()
  await page.locator('[data-linha-apoio]').getByText(/^aberto até/).waitFor()
}
// Cada pedaço da linha: onde o texto começa e termina, e `corte`, onde a tela para de mostrá-lo (a janela ou a caixa que esconde a sobra).
const medir = (page) => page.locator('[data-linha-apoio]').evaluate((small) => {
  const pedaco = (el) => {
    if (!el) return null
    const f = document.createRange(); f.selectNodeContents(el)
    const t = f.getBoundingClientRect()
    let corte = window.innerWidth
    for (let p = el; p; p = p.parentElement) if (getComputedStyle(p).overflowX !== 'visible') corte = Math.min(corte, p.getBoundingClientRect().right)
    return { texto: el.textContent.trim(), esq: t.left, dir: t.right, topo: t.top, corte }
  }
  const porTexto = (re) => pedaco([...small.querySelectorAll('span')].filter((s) => re.test(s.textContent.trim())).at(-1))
  return { inicio: small.getBoundingClientRect().left, fim: small.firstElementChild.getBoundingClientRect().right, ident: porTexto(/^(Atendimento )?nº/), espera: porTexto(/^· Cliente espera há/), prazo: porTexto(/^aberto até/),
    caminho: pedaco(small.querySelector('[data-veio-de]')), rola: document.documentElement.scrollWidth - window.innerWidth }
})
const PONTO = 9.5 // px do " · " antes do prazo, que não entra no texto medido
const inteiro = (p) => p.dir <= p.corte + 1
const naMesmaLinha = (a, b) => Math.abs(a.topo - b.topo) <= 2
const abaixo = (a, b) => a.topo - b.topo > 8
// A identificação divide a linha com o vizinho: encostada nele, e só encolhe o que falta para ele caber.
const divideALinha = ({ ident, fim }, vizinho, folga = 0) => naMesmaLinha(ident, vizinho)
  && Math.abs(vizinho.esq - Math.min(ident.dir, ident.corte) - folga) <= 2 && (inteiro(ident) || vizinho.dir >= fim - 2)
const caso = (nome, r, verificar) => {
  try { verificar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(nome); console.log(`FALHA ${nome}: ${e.message.split('\n')[0]} ${JSON.stringify(r)}`) }
}

try {
  for (const hora of Object.keys(HORAS)) {
    const page = await abrir(hora)
    for (const c of CASOS) {
      await abrirConversa(page, c)
      for (const largura of [320, 360, 390, 430, 740]) {
        const deitado = largura > 520
        await page.setViewportSize({ width: largura, height: deitado ? 360 : 844 })
        const r = await medir(page)
        caso(`${deitado ? 'C' : c.espera ? 'A' : 'B'} ${c.id} ${hora} ${largura}`, r, () => {
          assert.equal(r.prazo.texto, `aberto até ${c.prazo[hora]}`)
          assert.ok(inteiro(r.prazo), 'prazo cortado:')
          assert.equal(r.rola, 0, 'a tela rola de lado:')
          if (r.caminho) assert.ok(abaixo(r.caminho, r.prazo), 'o caminho não ficou abaixo do prazo:')
          if (!c.espera) return assert.ok(!r.espera && divideALinha(r, r.prazo, PONTO), 'sem espera, a linha quebrou ou a identificação encolheu à toa:')
          assert.equal(r.espera.texto, `· Cliente espera há ${c.espera}`)
          assert.ok(inteiro(r.espera) && divideALinha(r, r.espera), 'espera cortada, longe da identificação ou empurrando ela à toa:')
          if (deitado) return assert.ok(naMesmaLinha(r.espera, r.prazo), 'deitado, o prazo desceu sem precisar:')
          assert.ok(abaixo(r.prazo, r.espera) && Math.abs(r.prazo.esq - r.inicio) <= 1, 'o prazo não abre a linha de baixo:')
        })
      }
      await page.setViewportSize({ width: 390, height: 844 })
    }
    await page.setViewportSize({ width: 320, height: 844 })
    const r = await page.locator('[data-linha-apoio]').evaluate((small) => {
      const apoio = small.firstElementChild, prazo = apoio.lastElementChild
      prazo.lastElementChild.textContent = 'Canal sem regra cadastrada'
      return { sobra: prazo.scrollWidth - prazo.clientWidth, dir: prazo.getBoundingClientRect().right, coluna: apoio.getBoundingClientRect().right, corte: getComputedStyle(prazo).textOverflow }
    })
    caso(`D ${hora} 320`, r, () => assert.ok(r.sobra > 0 && r.dir <= r.coluna + 1 && r.corte === 'ellipsis', 'texto maior que a coluna com corte seco:'))
    await page.context().close()
  }
} finally { await browser.close() }
assert.deepEqual(erros, [], `erros na página: ${erros.join(' | ')}`)
assert.equal(falhas.length, 0, `${falhas.length} caso(s) com falha`)
