// #4003: o cabecalho da conversa, a ficha "De onde veio" e a saida animada do menu, no console real (modo API, HTTP controlado).
//   A. 1280/1440/1920: com caminho, `[data-veio-de]` dentro de `h2 small`, que fica em uma linha;
//   B. 1280/1440/1920: cliente novo de nome longo: nome e selo na mesma linha, selo sem esticar, sem sobra na linha (nome inteiro em 1920);
//   C. sem caminho: sem `[data-veio-de]`, `small` em uma linha;  D. ficha: nenhuma seta e o ultimo item visual de uma linha;
//   E. menu: animacao de entrada, Esc zera `role=menu`, copia inert/aria-hidden some em ate 400 ms, foco volta ao botao;
//   F. Enter, Esc, Enter seguidos: menu aberto, foco em menuitem, seta move o foco;  G. reduce: sem copia;  H. nenhum pageerror.
// PLAYWRIGHT_MODULE e CONSOLE_URL vem do runner (rodar-provas.mjs).
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'

const agora = Date.parse('2026-12-29T23:13:00-03:00') // #4158: hora fixa no pior caso, em que o prazo do WhatsApp cai em "amanhã"
const antes = (min) => new Date(agora - min * 60000).toISOString()
const base = { situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', naoLidas: 0, slaRespostaMinutos: 5, dentroDaJanela: true, origem: null }
const resumo = (id, c) => ({ ...base, id, ultimaMensagemEntradaEm: c.espera != null ? antes(c.espera) : null, aguardaResposta: c.espera != null,
  ultimaMensagemEm: antes(c.espera ?? c.ha ?? 60), ultimaMensagemTexto: c.texto, iniciadaEm: antes(c.inicio ?? c.espera ?? c.ha ?? 60), ...c })
const ORIGEM_INSTAGRAM = { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false }
const NOME_LONGO = 'Cliente De Teste Com Nome Bem Comprido'
const aberta = { situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null }
const conversas = [
  resumo('c-sem', { canal: 'WhatsApp', contatoNome: 'Cliente Tres', contatoIdExterno: '5511990000001', clienteId: '33333333-3333-4333-8333-333333333301', temPedido: true, ha: 15, texto: 'Chegou tudo certo, valeu', numeroComanda: 54 }),
  resumo('c-ana-w', { ...aberta, canal: 'WhatsApp', contatoNome: 'Ana', contatoIdExterno: '5511990000003', clienteId: '33333333-3333-4333-8333-333333333303', temPedido: false, espera: 6, inicio: 7, texto: 'Prefiro continuar por aqui, pode ser?', numeroComanda: 57 }),
  resumo('c-ana-s', { ...aberta, canal: 'ChatSite', contatoNome: 'Ana', contatoIdExterno: 'visitante-1', clienteId: '33333333-3333-4333-8333-333333333303', temPedido: false, espera: 8, inicio: 8, texto: 'Oi, vi o anúncio e queria ver o cardápio', numeroComanda: 56, origem: ORIGEM_INSTAGRAM }),
  resumo('c-atraso', { canal: 'WhatsApp', contatoNome: 'Cliente Atraso', contatoIdExterno: '5511990000011', clienteId: '33333333-3333-4333-8333-333333333311', temPedido: false, espera: 1380, inicio: 1380, texto: 'Pode ser sem lactose?', numeroComanda: 59, origem: ORIGEM_INSTAGRAM }),
  // #4070: o caminho só aparece com mais de um canal; a mesma pessoa tem uma conversa antiga no chat do site.
  resumo('c-atraso-s', { canal: 'ChatSite', contatoNome: 'Cliente Atraso', contatoIdExterno: 'visitante-2', clienteId: '33333333-3333-4333-8333-333333333311', temPedido: false, ha: 3000, inicio: 3000, texto: 'Obrigada' }),
  // #4026 (T3): WhatsApp com motivo gravado e sem hora: a API não dá a hora da passagem, então a faixa já diz tudo o que a dica diria.
  resumo('c-passou', { canal: 'WhatsApp', contatoNome: 'Cliente Passou', contatoIdExterno: '5511990000012', clienteId: '33333333-3333-4333-8333-333333333312', temPedido: false, espera: 4, inicio: 4, texto: 'Oi, tudo bem?', situacao: 'Assumida', assumidaPorUsuarioId: null, assumidaPorNome: null, motivoEscalada: 'Cliente pediu a dona' }),
  resumo('c-longo', { ...aberta, canal: 'WhatsApp', contatoNome: NOME_LONGO, contatoIdExterno: '5511990000009', clienteId: '33333333-3333-4333-8333-333333333309', temPedido: false, espera: 3, inicio: 3, texto: 'Oi, quero fazer um pedido', numeroComanda: 58 }),
]
const mensagens = (c) => c.aguardaResposta
  ? [{ id: `${c.id}-m`, direcao: 'Entrada', texto: c.ultimaMensagemTexto, enviadaEm: c.ultimaMensagemEm, tipoConteudo: 'Texto', autor: 'Cliente', status: 'Entregue' }]
  : [{ id: `${c.id}-m`, direcao: 'Saida', texto: c.ultimaMensagemTexto, enviadaEm: c.ultimaMensagemEm, tipoConteudo: 'Texto', autor: 'Humano', status: 'Entregue', enviadaPorUsuarioId: usuario }]

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []
async function abrir(largura = 1440, { movimento = true, lembretes = 0, altura = 900 } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: movimento ? 'no-preference' : 'reduce' })
  await contexto.clock.setFixedTime(agora)
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true } })
    if (path === '/api/atendimento/lembretes' && route.request().method() === 'GET') {
      return ok(Array.from({ length: lembretes }, (_, i) => ({ id: `44444444-4444-4444-8444-4444444444${String(i).padStart(2, '0')}`, texto: `Retomar contato ${i + 1}`,
        venceEm: antes(30 + i), vistoEm: null, tipo: 'Manual', conversaId: null })))
    }
    if (path === '/api/atendimento/conversas') return ok(conversas)
    const [, id] = path.match(/\/conversas\/([^/]+)\/mensagens$/) ?? []
    if (id) return ok(mensagens(conversas.find((c) => c.id === id) ?? conversas[0]))
    if (path.endsWith('/pedido')) return ok(null)
    if (path.endsWith('/dossie')) {
      const c = conversas.find((x) => path.includes(`/${x.id}/`)) ?? conversas[0]
      return ok({ cliente: { id: c.clienteId, nome: c.contatoNome, telefone: `+${c.contatoIdExterno}` }, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    }
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (route.request().method() !== 'GET') return ok({})
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`)
  await page.locator('button[data-conversa-id]').first().waitFor({ timeout: 30000 })
  return page
}
async function caso(nome, rodar) {
  try { await rodar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(`${nome}: ${String(e.message).split('\n')[0]}`); console.log(`FALHA ${nome}: ${String(e.message).split('\n')[0]}`) }
  for (const contexto of browser.contexts()) await contexto.close()
}
async function abrirConversa(page, id) {
  await page.locator(`button[data-conversa-id="${id}"]`).click()
  await page.locator('[data-cabecalho-conversa] h2').waitFor()
  await page.waitForTimeout(300)
  assert.ok(await page.locator(`button[data-conversa-id="${id}"]`).evaluate((el) => el.getAttribute('aria-current') === 'true' || el.getAttribute('aria-pressed') === 'true' || el.className.includes('selec') || el.className.includes('ativ')), `conversa ${id} nao ficou selecionada`)
}
const medirLinha = (page) => page.locator('[data-cabecalho-conversa] h2 small').evaluate((el) => {
  const cs = getComputedStyle(el)
  return { altura: el.getBoundingClientRect().height, linha: parseFloat(cs.lineHeight) || parseFloat(cs.fontSize) * 1.2 }
})

try {
  for (const largura of [1280, 1440, 1920]) {
    await caso(`A ${largura}: com caminho, data-veio-de dentro de h2 small, uma linha`, async () => {
      const page = await abrir(largura)
      await abrirConversa(page, 'c-ana-w')
      assert.equal(await page.locator('[data-cabecalho-conversa] h2 small [data-veio-de]').count(), 1, '[data-veio-de] fora do h2 small')
      const m = await medirLinha(page)
      assert.ok(m.altura <= m.linha * 1.5, `h2 small com ${m.altura}px para linha de ${m.linha}px`)
    })
    await caso(`B ${largura}: cliente novo de nome longo: nome e selo na mesma linha, selo sem esticar, sem sobra`, async () => {
      const page = await abrir(largura)
      await abrirConversa(page, 'c-longo')
      await page.locator('[data-cabecalho-conversa] h2').getByText('Novo', { exact: true }).waitFor()
      assert.match(await page.locator('[data-cabecalho-conversa] h2').innerText(), new RegExp(NOME_LONGO))
      const d = await page.locator('[data-cabecalho-conversa] h2').evaluate((h2) => {
        const nome = h2.firstElementChild
        const selo = [...h2.children].find((c) => c !== nome && c.tagName !== 'SMALL' && /Novo/.test(c.textContent))
        const rn = nome.getBoundingClientRect(), rs = selo.getBoundingClientRect(), cs = getComputedStyle(selo), ch = getComputedStyle(h2)
        const faixa = document.createRange(); faixa.selectNodeContents(selo)
        const texto = faixa.getBoundingClientRect().width
        const extra = parseFloat(cs.paddingLeft) + parseFloat(cs.paddingRight) + parseFloat(cs.borderLeftWidth) + parseFloat(cs.borderRightWidth)
        const util = h2.clientWidth - parseFloat(ch.paddingLeft) - parseFloat(ch.paddingRight)
        return { dTop: Math.abs(rs.top - rn.top), seloW: rs.width, seloMax: texto + extra, cortado: nome.scrollWidth > nome.clientWidth + 1,
          nomeW: rn.width, gap: rs.left - rn.right, util, sobra: util - (rn.width + rs.width + (rs.left - rn.right)), texto: nome.textContent }
      })
      assert.ok(d.dTop < 6, `selo a ${d.dTop}px do topo do nome`)
      assert.ok(d.seloW <= d.seloMax + 2, `selo esticado: ${d.seloW}px para no maximo ${d.seloMax}px`)
      if (largura === 1920) assert.ok(!d.cortado, `nome cortado em 1920: ${JSON.stringify(d)}`)
      if (d.cortado) assert.ok(d.sobra <= 24, `sobra de ${d.sobra}px na linha do h2: ${JSON.stringify(d)}`)
    })
    await caso(`C ${largura}: sem caminho: sem data-veio-de e small em uma linha`, async () => {
      const page = await abrir(largura)
      await abrirConversa(page, 'c-sem')
      assert.equal(await page.locator('[data-cabecalho-conversa] [data-veio-de]').count(), 0, 'caminho no cabecalho de conversa sem caminho')
      const corte = await page.locator('[data-cabecalho-conversa] h2 small').evaluate((el) => ({ falta: el.scrollWidth - el.clientWidth, largura: el.clientWidth, titulo: el.parentElement.clientWidth }))
      assert.ok(corte.falta <= 1, `linha de apoio curta cortada com espaco sobrando: ${JSON.stringify(corte)}`)
      assert.ok(corte.largura >= corte.titulo - 1, `linha de apoio nao ocupa o titulo inteiro: ${JSON.stringify(corte)}`)
      const m = await medirLinha(page)
      assert.ok(m.altura <= m.linha * 1.5, `h2 small com ${m.altura}px para linha de ${m.linha}px`)
    })
  }

  await caso('C 390: o selo fica só com "Novo" e deixa o nome inteiro na linha', async () => {
    const page = await abrir(390)
    await abrirConversa(page, 'c-longo')
    const h2 = page.locator('[data-cabecalho-conversa] h2')
    assert.match(await h2.innerText(), /Novo/)
    assert.doesNotMatch(await h2.innerText(), /sem pedido/)
    // Um nome de uma palavra não pode quebrar no meio.
    const linhas = await h2.evaluate((el) => {
      const nome = el.firstElementChild
      const alvo = [...nome.querySelectorAll('*'), nome].find((n) => n.childElementCount === 0 && n.textContent.trim())
      alvo.textContent = 'Visitante'
      return Math.round(nome.getBoundingClientRect().height / parseFloat(getComputedStyle(alvo).lineHeight))
    })
    assert.equal(linhas, 1)
  })

  for (const largura of [1280, 1440]) {
    await caso(`D ${largura}: ficha: a origem do topo cabe numa linha, sem seta pendurada`, async () => {
      const page = await abrir(largura)
      await abrirConversa(page, 'c-ana-w')
      const linha = page.locator('[data-linha-do-topo]')
      await linha.locator('[data-de-onde-veio]').waitFor()
      const r = await linha.evaluate((el) => ({
        altura: el.getBoundingClientRect().height,
        linha: parseFloat(getComputedStyle(el).lineHeight),
        setas: el.querySelectorAll('[data-de-onde-veio] svg + svg').length,
      }))
      assert.ok(r.altura <= r.linha * 1.5, `linha do topo com ${r.altura}px para linha de ${r.linha}px`)
      assert.equal(r.setas, 0)
    })
  }

  for (const largura of [1280, 1440]) {
    for (const n of [1, 12]) {
      // #4069: o rótulo "Lembretes" saiu do topo (só ícone); o nome fica no aria-label e o número, no canto do botão.
      await caso(`I ${largura}: ${n} lembrete(s) vencido(s): o contador fica no canto do sino de lembretes, sem cobrir ícone`, async () => {
        const page = await abrir(largura, { lembretes: n, movimento: false })
        const sino = page.getByRole('button', { name: `Lembretes, ${n} ${n === 1 ? 'vencido' : 'vencidos'}`, exact: true }).first()
        await sino.locator('[data-contador-sino]').waitFor()
        const r = await sino.evaluate((el) => {
          const b = el.getBoundingClientRect(), c = el.querySelector('[data-contador-sino]').getBoundingClientRect(), i = el.querySelector('svg').getBoundingClientRect()
          return { contador: el.querySelector('[data-contador-sino]').textContent, texto: el.innerText.trim(), sobraDir: c.right - b.right, sobraTopo: b.top - c.top, janela: window.innerWidth - c.right, topo: c.top,
            cobertos: [...document.querySelectorAll('button svg')].filter((o) => !el.contains(o)).map((o) => o.getBoundingClientRect()).filter((o) => o.width && o.left < c.right && o.right > c.left && o.top < c.bottom && o.bottom > c.top).length, baseContador: c.bottom, meioIcone: i.top + i.height / 2 }
        })
        assert.equal(r.contador, n > 9 ? '9+' : String(n))
        assert.equal(r.texto, r.contador, `o botão só mostra o número: ${JSON.stringify(r)}`)
        // pendurado no canto por no máximo --e-2 à direita e --e-1 no topo
        assert.ok(r.sobraDir <= 8.5 && r.sobraTopo <= 4.5 && r.janela >= 0 && r.topo >= 0, `contador solto do botao: ${JSON.stringify(r)}`)
        assert.equal(r.cobertos, 0, `contador sobre o icone vizinho: ${JSON.stringify(r)}`)
        assert.ok(r.baseContador <= r.meioIcone + 4, `contador cobre o icone: ${JSON.stringify(r)}`)
      })
    }
  }
  await caso('J 390: celular: identificação e espera em uma linha, prazo inteiro na de baixo (#4158), caminho de origem depois, nada passa da janela', async () => {
    const page = await abrir(390, { altura: 844 })
    await abrirConversa(page, 'c-atraso')
    const r = await page.evaluate(() => {
      const cab = document.querySelector('[data-cabecalho-conversa]'), small = cab.querySelector('h2 small'), veio = small.querySelector('[data-veio-de]'), apoio = small.firstElementChild
      const caixa = (el) => { const b = el.getBoundingClientRect(); return { left: b.left, right: b.right, top: b.top, bottom: b.bottom, altura: b.height } }
      // Quem atende só entra na linha a partir de 760 px (#3437); aqui ele está no DOM, escondido.
      const [ident, espera, prazo] = [apoio.firstElementChild, ...[...apoio.lastElementChild.children].filter((el) => el.getClientRects().length)].map((el) => ({ ...caixa(el), sobra: el.scrollWidth - el.clientWidth, texto: el.innerText }))
      const linha = parseFloat(getComputedStyle(small).lineHeight) || parseFloat(getComputedStyle(small).fontSize) * 1.2, jan = window.innerWidth
      return { texto: small.innerText, linha, jan, cab: caixa(cab), apoio: { ...caixa(apoio), texto: apoio.innerText }, ident, espera, prazo, veio: veio && { ...caixa(veio), sobra: veio.scrollWidth - veio.clientWidth, texto: veio.innerText },
        estouro: [...cab.querySelectorAll('*')].filter((el) => el.getBoundingClientRect().width > 1 && el.getBoundingClientRect().right > jan + 1).map((el) => el.tagName + '.' + el.className) }
    })
    assert.match(r.apoio.texto, /nº 59/, `apoio sem a identificacao: ${JSON.stringify(r)}`)
    assert.ok(Math.abs(r.ident.top - r.espera.top) <= 1 && r.apoio.altura <= r.linha * 2.5, `apoio em mais de duas linhas (dobra o cabecalho): ${JSON.stringify(r)}`)
    assert.ok(r.prazo.top >= r.espera.bottom - 1 && r.prazo.sobra <= 1, `prazo cortado ou na linha da espera: ${JSON.stringify(r)}`)
    assert.match(r.prazo.texto, /aberto até amanhã 0h13$/)
    assert.doesNotMatch(r.apoio.texto.trim(), /·$/, `separador pendurado no fim do apoio: "${r.apoio.texto}"`)
    assert.ok(r.veio, '[data-veio-de] ausente')
    assert.ok(r.veio.top >= r.apoio.bottom - 1, `caminho na mesma linha do apoio no celular: ${JSON.stringify(r)}`)
    assert.doesNotMatch(r.veio.texto.trim(), /^·/, `separador no começo da linha do caminho: "${r.veio.texto}"`)
    assert.ok(r.veio.sobra <= 1 && r.veio.right <= r.jan && r.veio.bottom <= r.cab.bottom + 1, `caminho cortado ou fora do cabecalho: ${JSON.stringify(r)}`)
    assert.deepEqual(r.estouro, [], `filhos do cabecalho passam da janela: ${r.estouro.join(', ')}`)
  })
  await caso('J2 390: celular com caminho: a espera atrasada fica visível, sem reticências e sem sobrepor a identificação (#4026)', async () => {
    const page = await abrir(390, { altura: 844 })
    await abrirConversa(page, 'c-atraso')
    const r = await page.evaluate(() => {
      const apoio = document.querySelector('[data-cabecalho-conversa] h2 small').firstElementChild
      const [ident, espera] = [apoio.firstElementChild, ...[...apoio.lastElementChild.children].filter((el) => el.getClientRects().length)]
      const caixa = (el) => { const b = el.getBoundingClientRect(); return { left: b.left, right: b.right, sobra: el.scrollWidth - el.clientWidth } }
      return { apoio: caixa(apoio), ident: caixa(ident), espera: espera && { ...caixa(espera), texto: espera.innerText } }
    })
    assert.ok(r.espera && /\d/.test(r.espera.texto), `sem a espera atrasada na linha: ${JSON.stringify(r)}`)
    assert.ok(r.espera.right <= r.apoio.right + 1 && r.espera.sobra <= 1, `a espera passa da coluna: ${JSON.stringify(r)}`)
    assert.ok(r.ident.right <= r.espera.left + 1, `a identificação cobre a espera: ${JSON.stringify(r)}`)
    // Espera longa e prazo juntos: os dois ficam inteiros, cada um na sua linha (#4158).
    const l = await page.evaluate(() => {
      const apoio = document.querySelector('[data-cabecalho-conversa] h2 small').firstElementChild
      const [espera, prazo] = [...apoio.lastElementChild.children].filter((el) => el.getClientRects().length)
      espera.lastChild.textContent = 'Cliente espera há 12 h 40 min'
      const caixa = (el) => { const b = el.getBoundingClientRect(); return { left: b.left, right: b.right, sobra: el.scrollWidth - el.clientWidth } }
      return { apoio: caixa(apoio), espera: caixa(espera), prazo: caixa(prazo) }
    })
    assert.ok(l.espera.right <= l.apoio.right + 1 && l.espera.sobra <= 1, `a espera longa foi cortada: ${JSON.stringify(l)}`)
    assert.ok(l.prazo.right <= l.apoio.right + 1 && l.prazo.sobra <= 1, `o prazo foi cortado: ${JSON.stringify(l)}`)
  })
  // #4070: a faixa virou uma linha dentro da conversa: o motivo fica inteiro à vista, sem dica e sem reticências.
  await caso('T3 1440: linha "passou para você": o motivo fica inteiro à vista, mesmo na coluna estreita (#4026)', async () => {
    const page = await abrir(1440)
    await abrirConversa(page, 'c-passou')
    const linha = page.locator('[data-linha-passagem]')
    await linha.waitFor()
    assert.match(await linha.innerText(), /passou para você · Cliente pediu a dona/i)
    await linha.evaluate((el) => { el.style.maxWidth = '120px' })
    assert.equal(await linha.evaluate((el) => el.scrollWidth > el.clientWidth + 1 || el.scrollHeight > el.clientHeight + 1), false, 'o motivo foi cortado')
  })
  await caso('K: dica de texto cortado: fechada fica fora do DOM, abre so com a linha cortada e some ao sair', async () => {
    const page = await abrir(1440)
    await abrirConversa(page, 'c-sem')
    const linha = page.locator('[data-cabecalho-conversa] h2 small')
    const inicio = (await linha.innerText()).trim().slice(0, 12)
    const dicas = () => page.evaluate((t) => [...document.querySelectorAll('[data-dica]')].filter((d) => d.textContent.includes(t)).length, inicio)
    // Quem leva a reticência pode ser um pedaço da linha (#3437): vale o mesmo critério da dica (`Tooltip.jsx`).
    const cortada = () => linha.evaluate((el) => [el, ...el.querySelectorAll('*')].some((e) => getComputedStyle(e).textOverflow === 'ellipsis' && e.scrollWidth > e.clientWidth))
    assert.ok(inicio.length >= 8, `linha de apoio curta demais para a prova: "${inicio}"`)
    assert.equal(await dicas(), 0, 'a dica fechada repete no DOM o texto que ja esta na tela')
    assert.equal(await linha.getAttribute('aria-describedby'), null, 'a linha de apoio se descreve com o proprio texto')
    assert.equal(await cortada(), false, 'linha curta cortada em 1440')
    await linha.hover()
    await page.waitForTimeout(900)
    assert.equal(await dicas(), 0, 'a dica abriu com a linha inteira a vista')
    await page.mouse.move(2, 2)
    await linha.evaluate((el) => { el.style.maxWidth = '90px' })
    assert.equal(await cortada(), true, 'a linha nao ficou cortada com 90 px')
    await linha.hover()
    await page.waitForFunction((t) => [...document.querySelectorAll('[data-dica]')].some((d) => d.matches(':popover-open') && d.textContent.includes(t)), inicio, { timeout: 3000 })
    await page.mouse.move(2, 2)
    await page.waitForFunction((t) => ![...document.querySelectorAll('[data-dica]')].some((d) => d.textContent.includes(t)), inicio, { timeout: 3000 })
  })
  const gatilhoDe = (page) =>page.getByRole('button', { name: 'Mais opções da conversa' })
  await caso('L: dica do prazo explica a janela do canal; com a linha cortada, so ela abre (uma dica por vez)', async () => {
    const page = await abrir(1440)
    await abrirConversa(page, 'c-atraso') // tem espera, prazo e, depois, o caminho
    const linha = page.locator('[data-cabecalho-conversa] h2 small')
    const prazo = linha.locator('[aria-describedby]').filter({ visible: true }).first() // #3437: o nome de quem atende tem dica e, aqui, fica fora da linha
    await prazo.waitFor()
    const abertas = () => page.locator('[role="tooltip"]:popover-open').allInnerTexts()
    await prazo.hover({ position: { x: 4, y: 4 } })
    await page.waitForTimeout(900)
    const soPrazo = await abertas()
    assert.equal(soPrazo.length, 1, `dicas abertas sobre o prazo: ${JSON.stringify(soPrazo)}`)
    assert.match(soPrazo[0], /janela/i, `a dica do prazo explica a janela do canal: ${soPrazo[0]}`)
    await page.mouse.move(700, 500)
    await page.waitForTimeout(250)
    // Corta a linha logo antes do fim do prazo: a dica de fora (a linha inteira) passaria a abrir junto com a de dentro.
    await prazo.evaluate((p) => { const el = p.closest('small'); el.style.maxWidth = `${Math.round(p.getBoundingClientRect().right - el.getBoundingClientRect().left - 6)}px` })
    assert.ok(await linha.evaluate((el) => el.scrollWidth > el.clientWidth), 'a linha de apoio precisa estar cortada neste passo')
    await prazo.hover({ position: { x: 4, y: 4 } })
    await page.waitForTimeout(900)
    assert.deepEqual(await abertas(), soPrazo, 'com a linha cortada, so a dica de dentro abre')
  })

  await caso('E: menu: animacao de entrada, Esc zera role=menu, copia inert some em 400 ms, foco volta', async () => {
    const page = await abrir(1440)
    await abrirConversa(page, 'c-ana-w')
    const gatilho = gatilhoDe(page)
    await gatilho.click()
    await page.getByRole('menu').waitFor()
    const anim = await page.evaluate(() => {
      const menu = document.querySelector('[role="menu"]'), achadas = []
      for (let el = menu; el && el !== document.documentElement; el = el.parentElement) {
        for (const a of el.getAnimations()) achadas.push({ nome: a.animationName ?? '', ms: Number(a.effect.getTiming().duration) })
      }
      return achadas
    })
    assert.ok(anim.some((a) => a.nome && a.ms >= 100 && a.ms <= 260), `sem animacao de entrada de 100 a 260 ms: ${JSON.stringify(anim)}`)
    await page.waitForTimeout(400)
    // A saida dura 150 ms: quem a ve e um observador dentro da pagina, que nao depende do tempo de ida e volta da prova.
    await page.evaluate(() => {
      window.__saida = []
      const ver = () => window.__saida.push({ t: performance.now(), menus: [...document.querySelectorAll('[role="menu"]')].map((el) => ({ inert: el.closest('[inert]') !== null, oculto: el.closest('[aria-hidden="true"]') !== null })) })
      new MutationObserver(ver).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ['inert', 'aria-hidden', 'class'] })
    })
    await page.keyboard.press('Escape')
    await page.waitForFunction(() => !document.querySelector('[role="menu"]'), null, { timeout: 5000 })
    const saida = await page.evaluate(() => window.__saida)
    const comCopia = saida.filter((s) => s.menus.length)
    assert.ok(comCopia.length > 0, `o menu sumiu sem passar pela saida: ${JSON.stringify(saida)}`)
    assert.ok(comCopia.every((s) => s.menus.length === 1 && s.menus[0].inert && s.menus[0].oculto), `copia saindo sem inert/aria-hidden (segue na arvore de acessibilidade): ${JSON.stringify(comCopia)}`)
    const duracao = saida.find((s, i) => !s.menus.length && i > saida.indexOf(comCopia[0])).t - comCopia[0].t
    assert.ok(duracao >= 100 && duracao <= 1000, `a copia ficou ${Math.round(duracao)} ms; a saida dura 150 ms`)
    assert.ok(await gatilho.evaluate((el) => el === document.activeElement), 'o foco nao voltou ao botao do menu')
  })
  await caso('F: Enter, Esc, Enter: menu aberto, foco em menuitem, seta move o foco', async () => {
    const page = await abrir(1440)
    await abrirConversa(page, 'c-sem')
    const gatilho = gatilhoDe(page)
    await gatilho.focus()
    await page.keyboard.press('Enter')
    await page.getByRole('menu').waitFor()
    await page.waitForTimeout(300)
    await page.keyboard.press('Escape')
    await page.keyboard.press('Enter')
    assert.equal(await page.getByRole('menu').count(), 1, 'menu nao reabriu')
    const foco = () => page.evaluate(() => { const a = document.activeElement; return { dentro: Boolean(a?.closest('[role="menu"]')), papel: a?.getAttribute('role'), texto: a?.textContent }})
    await page.waitForFunction(() => document.activeElement?.closest('[role="menu"]'), null, { timeout: 1000 }).catch(() => {})
    const antes1 = await foco()
    assert.ok(antes1.dentro && antes1.papel === 'menuitem', `foco fora de um menuitem: ${JSON.stringify(antes1)}`)
    await page.keyboard.press('ArrowDown')
    const depois = await foco()
    assert.ok(depois.dentro && depois.texto !== antes1.texto, `a seta nao moveu o foco: ${JSON.stringify([antes1, depois])}`)
  })
  await caso('G: reducedMotion reduce: sem copia apos o Esc', async () => {
    const page = await abrir(1440, { movimento: false })
    await abrirConversa(page, 'c-ana-w')
    await gatilhoDe(page).click()
    await page.getByRole('menu').waitFor()
    await page.keyboard.press('Escape')
    const n = await page.evaluate(() => document.querySelectorAll('[role="menu"]').length)
    assert.equal(n, 0, `${n} menu(s) no DOM logo apos o Esc`)
  })
} finally {
  await browser.close()
}
assert.deepEqual(erros, [], `H: erros de pagina: ${erros.join(' | ')}`)
assert.deepEqual(falhas, [], falhas.join('\n'))
console.log('prova-4003-navegador ok')
