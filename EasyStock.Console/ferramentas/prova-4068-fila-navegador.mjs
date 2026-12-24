// #4068: a fila em três grupos, cartão limpo e a faixa de não entregue só com falha recente (HTTP controlado, sem chamada à loja).
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const pasta = resolve(process.env.EVIDENCIAS_4068 ?? join(import.meta.dirname, '../.build/4068'))
mkdirSync(pasta, { recursive: true })
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'

const agora = Date.now()
const antes = (min) => new Date(agora - min * 60000).toISOString()
const base = { situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', naoLidas: 0, slaRespostaMinutos: 5, dentroDaJanela: true, origem: null }
const resumo = (id, c) => ({ ...base, id, ultimaMensagemEntradaEm: c.espera != null ? antes(c.espera) : null, aguardaResposta: c.espera != null,
  ultimaMensagemEm: antes(c.espera ?? c.ha ?? 60), ultimaMensagemTexto: c.texto, iniciadaEm: antes(c.inicio ?? c.espera ?? c.ha ?? 60), ...c })
const sem = (texto) => ({ texto })
const ORIGEM_INSTAGRAM = { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false }
// Caso de exemplo (tudo inventado): a pessoa entrou pelo chat do site (Instagram) e passou para o WhatsApp; as duas conversas esperam.
const conversas = [
  resumo('g-nova', { canal: 'WhatsApp', contatoNome: 'Renata Alves', contatoIdExterno: '5511990000001', clienteId: null, temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, espera: 2, naoLidas: 2, texto: 'Somos 4 pessoas', numeroComanda: 61 }),
  resumo('g-espera', { canal: 'WhatsApp', contatoNome: 'Paula Lima', contatoIdExterno: '5511990000002', clienteId: null, temPedido: true, espera: 30, texto: 'Pode ser às 18h?', numeroComanda: 60 }),
  resumo('g-atende', { canal: 'WhatsApp', contatoNome: 'Carlos Teste', contatoIdExterno: '5511990000003', clienteId: null, temPedido: true, ha: 90, texto: 'Separei sem glúten', numeroComanda: 59 }),
  resumo('g-velha', { canal: 'WhatsApp', contatoNome: 'Marta Velha', contatoIdExterno: '5511990000004', clienteId: null, temPedido: false, espera: 3000, texto: 'Ainda tem?', numeroComanda: 58 }),
  resumo('g-fim', { canal: 'ChatSite', contatoNome: 'Joana Antiga', contatoIdExterno: 'visitante-9', clienteId: null, temPedido: false, ha: 4000, texto: 'Obrigada', numeroComanda: 57 }),
]
let falhaHa = 60
const falha = () => ({ conversaId: 'g-atende', contatoNome: 'Carlos Teste', contatoIdExterno: '5511990000003', canal: 'WhatsApp', conversaAberta: true, mensagem: { id: 'f1', direcao: 'Saida', texto: 'Seu pedido saiu', enviadaEm: antes(falhaHa), status: 'Falhou', tipoConteudo: 'Texto', autor: 'Humano' } })
// Só as da Ana esperam resposta; nas outras a última fala é da loja, senão todas contariam como "esperando".
const mensagens = (c) => c.aguardaResposta
  ? [{ id: `${c.id}-m`, direcao: 'Entrada', texto: c.ultimaMensagemTexto, enviadaEm: c.ultimaMensagemEm, tipoConteudo: 'Texto', autor: 'Cliente', status: 'Entregue' }]
  : [{ id: `${c.id}-m`, direcao: 'Saida', texto: c.ultimaMensagemTexto, enviadaEm: c.ultimaMensagemEm, tipoConteudo: 'Texto', autor: 'Humano', status: 'Entregue', enviadaPorUsuarioId: usuario }]

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []
async function abrir(largura = 1440, { movimento = false } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: movimento ? 'no-preference' : 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  // O servidor de mentira guarda o estado de leitura: o POST marcar-lida zera o naoLidas daquela conversa no que o GET devolve.
  const lidas = new Set(), falaNova = new Set()
  const mock = { posts: 0, getsDepoisDoPost: 0, falar: (id) => { lidas.delete(id); falaNova.add(id) } }
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true } })
    const [, idLido] = path.match(/\/conversas\/([^/]+)\/marcar-lida$/) ?? []
    if (idLido && route.request().method() === 'POST') { lidas.add(idLido); mock.posts += 1; return ok({}) }
    if (path === '/api/atendimento/conversas/nao-entregues') return ok([falha()])
    if (path === '/api/atendimento/conversas') {
      const depois = mock.posts > 0 // decidido ANTES de montar e entregar a resposta: só conta a leitura que já nasce depois do POST
      await ok(conversas.map((c) => (falaNova.has(c.id) ? { ...c, naoLidas: 1 } : lidas.has(c.id) ? { ...c, naoLidas: 0 } : c)))
      if (depois) mock.getsDepoisDoPost += 1
      return
    }
    const [, id] = path.match(/\/conversas\/([^/]+)\/mensagens$/) ?? []
    if (id) return ok(mensagens(conversas.find((c) => c.id === id) ?? conversas[0]))
    if (path.endsWith('/pedido')) return ok(null)
    if (path.endsWith('/dossie') && !path.includes('c-ana')) return ok({ cliente: null, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path.endsWith('/dossie')) return ok({ cliente: { id: '33333333-3333-4333-8333-333333333303', nome: 'Ana', telefone: '+5511990000003' }, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' }) // loja aberta: o prazo conta o relógio inteiro
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (route.request().method() !== 'GET') return ok({})
    return ok([])
  })
  const page = await contexto.newPage()
  page.mock = mock
  page.setDefaultTimeout(10000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`)
  await page.locator('button[data-conversa-id]').first().waitFor({ timeout: 30000 })
  return page
}
async function caso(nome, rodar) {
  try { await rodar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0]}`) }
  for (const contexto of browser.contexts()) await contexto.close()
}
const cartao = (page, id) => page.locator(`button[data-conversa-id="${id}"]`)
const ids = (page) => page.locator('button[data-conversa-id]').evaluateAll((els) => els.map((el) => el.dataset.conversaId))
const vencidos = (page) => page.getByRole('button', { name: /Vencidos e encerrados/ })
try {
  await caso('três grupos com número, o terceiro fechado, busca abre', async () => {
    const page = await abrir()
    assert.deepEqual(await ids(page), ['g-espera', 'g-nova', 'g-atende'], 'quem espera há mais tempo primeiro; vencidos fechados')
    assert.deepEqual(await page.locator('h3').filter({ hasText: /atendimento/i }).allInnerTexts().then((t) => t.map((x) => x.replace(/\s+/g, ' '))), ['Aguardando atendimento 2', 'Em atendimento 1'])
    assert.equal(await vencidos(page).getAttribute('aria-expanded'), 'false')
    assert.match((await vencidos(page).innerText()).replace(/\s+/g, ' '), /Vencidos e encerrados 2 1 sem resposta/)
    assert.equal(await page.getByRole('button', { name: /^(Todas|Precisa de você)/ }).count(), 0, 'os chips saíram')
    assert.equal(await page.getByRole('heading', { name: 'Conversas' }).count(), 1)
    await page.getByRole('searchbox').fill('Joana')
    assert.equal(await vencidos(page).getAttribute('aria-expanded'), 'true')
    assert.deepEqual(await ids(page), ['g-fim'])
    assert.equal(await page.getByText('Ninguém esperando agora.').count(), 0, 'na busca não')
  })
  await caso('cartão limpo: sem borda, sem fundo parado, sem número; pisca some ao abrir', async () => {
    const page = await abrir(1440, { movimento: true })
    const estilo = (id) => cartao(page, id).evaluate((el) => { const s = getComputedStyle(el); return { borda: s.borderTopWidth, contorno: s.outlineStyle, fundo: s.backgroundColor, animacao: s.animationName, sombra: s.boxShadow } })
    const parado = await estilo('g-atende')
    assert.deepEqual({ ...parado, animacao: null }, { borda: '0px', contorno: 'none', fundo: 'rgba(0, 0, 0, 0)', animacao: null, sombra: 'none' })
    assert.match((await estilo('g-nova')).animacao, /piscaDoNovo/)
    assert.equal((await estilo('g-nova')).contorno, 'none')
    const texto = await cartao(page, 'g-nova').innerText()
    assert.doesNotMatch(texto, /#61|Visto/)
    assert.match(texto, /2 min/)
    await cartao(page, 'g-nova').click()
    await page.waitForFunction(() => !getComputedStyle(document.querySelector('[data-conversa-id="g-nova"]')).animationName.includes('pisca'))
  })
  await caso('teclado: J, K, setas, Home, End, A e Ctrl+Enter', async () => {
    const page = await abrir()
    const foco = () => page.evaluate(() => document.activeElement?.dataset?.conversaId)
    await cartao(page, 'g-espera').focus()
    for (const [tecla, id] of [['j', 'g-nova'], ['k', 'g-espera'], ['ArrowDown', 'g-nova'], ['ArrowUp', 'g-espera'], ['End', 'g-atende'], ['Home', 'g-espera']]) {
      await page.keyboard.press(tecla)
      assert.equal(await foco(), id, tecla)
    }
    await page.keyboard.press('Enter')
    await page.locator('textarea').first().fill('Pode sim')
    await page.keyboard.press('Control+Enter')
    await page.waitForFunction(() => document.querySelector('[data-conversa-id="g-nova"]').getAttribute('aria-current') === 'true')
  })
  await caso('grupo 1 vazio diz que ninguém espera', async () => {
    const guardadas = conversas.splice(0, 2)
    try {
      const page = await abrir()
      await page.getByText('Ninguém esperando agora.').waitFor()
    } finally { conversas.unshift(...guardadas) }
  })
  await caso('não entregue: faixa só com falha recente; janela com X e ESC', async () => {
    const page = await abrir()
    const faixa = page.getByRole('button', { name: /^1 mensagem não chegou Ver$/ })
    await faixa.click()
    const janela = page.getByRole('dialog', { name: 'Mensagens que não chegaram' })
    for (const nome of [/Reenviar/, 'Abrir conversa', 'Fechar']) assert.equal(await janela.getByRole('button', { name: nome }).count(), 1, String(nome))
    await page.keyboard.press('Escape')
    await janela.waitFor({ state: 'detached' })
    falhaHa = 30 * 60
    const depois = await abrir()
    assert.equal(await depois.getByText(/não chegou/).count(), 0, 'falha velha fica fora')
  })
  await caso('celular: mesma fila, alvos de 48 px, sem corte', async () => {
    falhaHa = 60
    const page = await abrir(390)
    assert.ok((await vencidos(page).boundingBox()).height >= 48)
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), 390)
  })
} finally {
  await browser.close()
}
assert.deepEqual(erros, [], 'sem erro na página')
assert.deepEqual(falhas, [])
