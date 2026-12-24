// #4069: topo do Atendimento (título, interruptor da loja, cinco ícones, espaço de trabalho) e Ajuda do trilho.
// Console real com HTTP controlado. PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner; capturas em EVIDENCIAS_4069 (.build/4069).
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const pasta = resolve(process.env.EVIDENCIAS_4069 ?? join(import.meta.dirname, '../.build/4069'))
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
  resumo('c-tres', { canal: 'WhatsApp', contatoNome: 'Cliente Tres', contatoIdExterno: '5511990000001', clienteId: '33333333-3333-4333-8333-333333333301', temPedido: false, ha: 20 * 24 * 60, texto: 'Tem opção sem glúten?', numeroComanda: 54 }),
  resumo('c-quatro', { canal: 'WhatsApp', contatoNome: 'Cliente Quatro', contatoIdExterno: '5511990000002', clienteId: '33333333-3333-4333-8333-333333333302', temPedido: true, ha: 15, texto: 'Chegou tudo certo, valeu', numeroComanda: 55,
    origem: { plataforma: 'google', via: 'site', fonte: 'google', meio: 'cpc', campanha: 'Verão', tituloAnuncio: null, temIdClique: true } }),
  resumo('c-ana-w', { canal: 'WhatsApp', contatoNome: 'Ana', contatoIdExterno: '5511990000003', clienteId: '33333333-3333-4333-8333-333333333303', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 6, inicio: 7, naoLidas: 0, texto: 'Prefiro continuar por aqui, pode ser?', numeroComanda: 57 }),
  resumo('c-ana-s', { canal: 'ChatSite', contatoNome: 'Ana', contatoIdExterno: 'visitante-1', clienteId: '33333333-3333-4333-8333-333333333303', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 8, inicio: 8, naoLidas: 1, texto: 'Oi, vi o anúncio e queria ver o cardápio', numeroComanda: 56, origem: ORIGEM_INSTAGRAM }),
  resumo('c-bia', { canal: 'WhatsApp', contatoNome: 'Bia', contatoIdExterno: '5511990000004', clienteId: '33333333-3333-4333-8333-333333333304', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 1, inicio: 1, naoLidas: 2, texto: 'Bom dia, tem cardápio da semana?', numeroComanda: 58 }),
  resumo('c-vis-3', { canal: 'ChatSite', contatoNome: 'Visitante', contatoIdExterno: 'visitante-4', clienteId: null, temPedido: null, ha: 30, texto: 'Posso retirar na loja?', numeroComanda: 59 }),
  resumo('c-vis-1', { canal: 'ChatSite', contatoNome: null, contatoIdExterno: 'visitante-2', clienteId: null, temPedido: null, ha: 40, texto: 'Aceitam pagamento na entrega?', numeroComanda: 53,
    origem: { plataforma: 'outra', via: 'site_chat', fonte: 'direto', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false } }),
  resumo('c-vis-2', { canal: 'ChatSite', contatoNome: null, contatoIdExterno: 'visitante-3', clienteId: null, temPedido: null, ha: 60 * 24 * 15, texto: 'Vocês têm cardápio para festa?', numeroComanda: 52 }),
]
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
  const mock = { posts: 0, getsDepoisDoPost: 0, expediente: 'ForcarAberta', falar: (id) => { lidas.delete(id); falaNova.add(id) } }
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'entregas'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true } })
    const [, idLido] = path.match(/\/conversas\/([^/]+)\/marcar-lida$/) ?? []
    if (idLido && route.request().method() === 'POST') { lidas.add(idLido); mock.posts += 1; return ok({}) }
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
    if (path === '/api/atendimento/expediente') { if (route.request().method() !== 'GET') mock.expediente = route.request().postDataJSON()?.controleManual ?? mock.expediente; return ok({ horarios: [], controleManual: mock.expediente, mensagemLojaFechada: '' }) } // loja aberta: o prazo conta o relógio inteiro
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
  try { await rodar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 4).join(' | ')}`); console.log(`FALHA ${nome}`) }
  for (const contexto of browser.contexts()) await contexto.close()
}
const topo = (page) => page.locator('header').first()
const ICONES = [/^Lembretes/, /^Avisos/, /^Gestão$/, /^Entregas$/, /^Espaço de trabalho$/]
const botao = (page, nome) => topo(page).getByRole('button', { name: nome })
// Nada do topo passa da borda direita nem sai da viewport.
const semCorte = (page) => page.evaluate(() => {
  const l = document.documentElement.clientWidth
  return [...document.querySelector('header').querySelectorAll('button, a, input, h1:not(.sr)')]
    .filter((el) => { const r = el.getBoundingClientRect(); return r.width > 1 && (r.left < -0.5 || r.right > l + 0.5) })
    .map((el) => el.getAttribute('aria-label') || el.textContent)
})

try {
  await caso('título "Omnichannel" com o subtítulo; aba e trilho seguem "Atendimento"', async () => {
    const page = await abrir(1596)
    assert.equal(await page.getByRole('heading', { level: 1 }).innerText(), 'Omnichannel')
    assert.equal(await topo(page).getByText('Atendimento ao cliente').isVisible(), true)
    assert.match(await page.title(), /Atendimento/)
    assert.equal(await page.getByRole('navigation', { name: 'Navegação' }).getByRole('link', { name: 'Atendimento' }).count(), 1)
    await page.setViewportSize({ width: 900, height: 900 })
    assert.equal(await topo(page).getByText('Atendimento ao cliente').isVisible(), false, 'abaixo de 1024 px o subtítulo some')
  })
  await caso('a loja é um interruptor: fechar pede confirmação e só muda depois de confirmar', async () => {
    const page = await abrir(1596)
    const chave = topo(page).getByRole('switch', { name: 'Loja aberta' })
    assert.equal(await chave.isChecked(), true)
    assert.equal(await chave.evaluate((el) => getComputedStyle(el).backgroundColor), 'rgb(43, 106, 69)', 'ligado em verde')
    await topo(page).getByText('Loja aberta').click()
    const dialogo = page.locator('dialog[open]')
    await dialogo.waitFor()
    assert.equal(await page.locator('header input[role="switch"]').isChecked(), true, 'só muda depois de confirmar')
    await dialogo.getByRole('button', { name: /^Cancelar$/ }).click()
    assert.equal(await chave.isChecked(), true)
    await chave.click()
    await page.locator('dialog[open]').waitFor()
    for (const campo of await page.locator('dialog[open] textarea, dialog[open] input[type="text"]').all()) await campo.fill('Fim do expediente')
    await page.locator('dialog[open]').getByRole('button', { name: /^Fechar/ }).last().click()
    await topo(page).getByRole('switch', { name: 'Loja fechada' }).waitFor()
    assert.equal(await topo(page).getByRole('switch').isChecked(), false)
  })
  await caso('cinco ícones à direita, na ordem, com nome, dica, mesmo tamanho e sem borda nem fundo', async () => {
    const page = await abrir(1596)
    const medidas = []
    for (const nome of ICONES) {
      const alvo = botao(page, nome)
      assert.equal(await alvo.count(), 1, `${nome}`)
      medidas.push(await alvo.evaluate((el) => {
        const e = getComputedStyle(el), r = el.getBoundingClientRect(), svg = el.querySelector('svg').getBoundingClientRect()
        const texto = [...el.querySelectorAll('span')].some((s) => s.getBoundingClientRect().width > 1 && /[A-Za-zÀ-ú]/.test(s.textContent))
        return { x: r.left, w: r.width, h: r.height, svg: svg.width, borda: e.borderTopWidth === '0px' || e.borderTopColor === 'rgba(0, 0, 0, 0)', fundo: e.backgroundColor, texto }
      }))
      await alvo.hover()
      await page.getByRole('tooltip').filter({ visible: true }).first().waitFor({ timeout: 3000 })
      await page.mouse.move(0, 500)
    }
    assert.deepEqual(medidas.map((m) => m.x), medidas.map((m) => m.x).sort((a, b) => a - b), 'a ordem')
    for (const m of medidas) assert.deepEqual([m.w, m.h, m.svg, m.borda, m.fundo, m.texto], [36, 36, 20, true, 'rgba(0, 0, 0, 0)', false], JSON.stringify(medidas))
    const vaos = medidas.slice(1).map((m, i) => Math.round(m.x - medidas[i].x - medidas[i].w))
    assert.equal(new Set(vaos).size, 1, `espaçados igual: ${vaos}`)
  })
  await caso('"Buscar" saiu do topo e o atalho Ctrl+K segue vivo', async () => {
    const page = await abrir(1596)
    assert.equal(await botao(page, /Buscar/).count(), 0)
    await page.keyboard.press('Control+k')
    await page.locator('dialog[open]').getByRole('searchbox').or(page.locator('dialog[open] input')).first().waitFor()
  })
  await caso('espaço de trabalho abre, muda a largura e restaura', async () => {
    const page = await abrir(1596)
    await botao(page, 'Espaço de trabalho').click()
    const janela = page.getByRole('dialog', { name: 'Espaço de trabalho' })
    const campo = janela.getByRole('slider', { name: 'Largura de Conversas' })
    const padrao = await campo.inputValue()
    await campo.fill('400')
    assert.equal(await campo.inputValue(), '400')
    await janela.getByRole('button', { name: 'Restaurar espaço de trabalho' }).click()
    assert.equal(await campo.inputValue(), padrao)
  })
  await caso('cabeçalho de 52 px sem linha, colunas em cartão e "Ajuda" só com a interrogação', async () => {
    const page = await abrir(1596)
    const c = await topo(page).evaluate((el) => ({ h: el.getBoundingClientRect().height, linha: getComputedStyle(el).borderBottomWidth, fundo: getComputedStyle(el).backgroundColor }))
    assert.deepEqual([c.h, c.linha], [52, '0px'])
    const raios = await page.locator('main > [class*="coluna"]').evaluateAll((els) => els.map((el) => getComputedStyle(el).borderTopLeftRadius))
    assert.deepEqual(raios, ['14px', '14px', '14px'])
    const ajuda = page.getByRole('navigation', { name: 'Navegação' }).getByRole('button', { name: 'Ajuda' })
    assert.equal((await ajuda.innerText()).trim(), '')
    await page.screenshot({ path: join(pasta, 'topo-1596.png') })
  })
  for (const largura of [1596, 1100, 390]) {
    await caso(`sem corte a ${largura} px`, async () => {
      const page = await abrir(largura)
      assert.deepEqual(await semCorte(page), [])
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth))
      assert.ok(await topo(page).evaluate((el) => el.getBoundingClientRect().height) <= 66, 'uma linha só')
      if (largura === 390) assert.equal(await botao(page, /Mais opções/).count(), 1)
      await page.screenshot({ path: join(pasta, `topo-${largura}.png`) })
    })
  }
} finally { await browser.close() }
assert.deepEqual(erros, [], 'sem erro de página')
if (falhas.length) { console.error(falhas.join('\n')); process.exit(1) }
