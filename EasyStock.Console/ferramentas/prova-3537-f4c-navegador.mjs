// #3537 F4c: no "Novo pedido" de verdade, os itens são o cardápio de escolha da #3536: foto, porções com preço,
// categorias, busca e disponibilidade (o indisponível aparece e não entra), com o "+" e o "−" no rascunho. Em 1440 e
// 390, sem rolagem lateral e sem foco coberto pelo resumo fixo. HTTP controlado.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { appendFileSync, mkdirSync, rmSync } from 'node:fs'
import { resolve, join } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const saida = resolve(import.meta.dirname, '../.build/3537')
mkdirSync(saida, { recursive: true })
const registro = join(saida, 'f4c-medidas.jsonl')
rmSync(registro, { force: true })

const pessoa = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0 }
const conversa = () => ({ id: 'conv-cli-0', contatoNome: pessoa.nome, contatoIdExterno: pessoa.telefone.slice(1), clienteId: pessoa.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null })
const FOTO = 'data:image/svg+xml,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="72" height="72"><rect width="72" height="72" fill="#b4532a"/><circle cx="36" cy="36" r="22" fill="#f2c14e"/></svg>')
const prato = (id, nome, categoria, mais = {}) => ({ id, nome, categoria, precoCentavos: 1800, estoqueAtual: 5, disponivel: true, linha: 'paraServir', ...mais })
const porcao = (id, rotulo, preco, mais = {}) => ({ id, rotulo, preco, disponivel: true, padrao: false, ...mais })
const cardapio = {
  itens: [
    prato('lasanha', 'Lasanha Bolonhesa', 'Lasanhas', { imagemUrl: FOTO }),
    prato('nhoque', 'Nhoque de batata', 'Massas', { disponivel: false }),
    prato('caldo', 'Caldo verde', 'Caldos', { estoqueAtual: 0 }),
    prato('pudim', 'Pudim de leite condensado com calda de caramelo e raspas de laranja', 'Doces'),
    ...['Coxinha', 'Empada', 'Quibe', 'Esfiha', 'Risole', 'Croquete'].map((nome) => prato(nome.toLowerCase(), nome, 'Salgados')),
  ],
  porcoes: { lasanha: [porcao('p600', '600 g', 48, { padrao: true }), porcao('p1000', '1 kg', 79), porcao('fam', 'Família', 110, { disponivel: false })] },
}

const browser = await chromium.launch({ headless: true })
const erros = []
try {
  for (const [largura, altura] of [[1440, 900], [390, 844]]) {
    const toque = largura < 500
    const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
    await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja do cardápio' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
    let aberta = false
    await contexto.route('**/api/**', async (route) => {
      const req = route.request(), path = new URL(req.url()).pathname
      if (!path.startsWith('/api/')) return route.continue()
      const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
      if (req.method() === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
      if (path.endsWith('/simulacao')) return route.fulfill({ status: 409, json: { error: { code: 'SEM_SIMULACAO', message: 'Simulação fora desta prova' } } })
      assert.ok(req.method() === 'GET' || path.endsWith('/marcar-lida'), `Escrita inesperada: ${req.method()} ${path}`)
      if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
      if (path === '/api/clientes') return ok([pessoa], { meta: { total: 1, totalCount: 1 } })
      if (path === '/api/clientes/buscar') return ok([pessoa])
      if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
      if (path === '/api/clientes/cli-0') return ok({ cliente: pessoa, alteracoes: [] })
      if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
      if (path.endsWith('/mensagens')) return ok([])
      if (path.endsWith('/pedido')) return ok(null)
      if (path.endsWith('/dossie')) return ok({ cliente: pessoa, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
      if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
      if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
      if (path === '/api/atendimento/comanda/cardapio') return ok(cardapio)
      if (path === '/api/notificacoes/badge') return ok({ count: 0 })
      return ok([])
    })
    const page = await contexto.newPage()
    page.setDefaultTimeout(12000)
    page.on('pageerror', (e) => erros.push(e.message))
    const tocar = (alvo) => (toque ? alvo.tap() : alvo.click())
    await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`)
    await tocar(page.getByRole('button', { name: 'Novo pedido', exact: true }))
    const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
    await escolha.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
    await tocar(escolha.getByRole('option', { name: /Ana Paula/ }))
    const janela = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
    await janela.waitFor()
    const menu = janela.getByRole('region', { name: 'Cardápio do dia', exact: true })
    const busca = menu.getByRole('searchbox', { name: 'Buscar no cardápio' })
    await busca.waitFor()
    const unidades = (nome) => janela.getByRole('region', { name: 'Pedido', exact: true }).getByRole('textbox', { name: `Unidades de ${nome}`, exact: true })
    const linhasDoPedido = () => janela.getByRole('region', { name: 'Pedido', exact: true }).getByRole('textbox', { name: /^Unidades de / }).count()
    const prato1 = (nome) => menu.getByRole('button', { name: new RegExp(`^Somar ${nome}`) }).first()

    // Categorias, foto, porções com preço.
    const categorias = (await menu.getByRole('heading', { level: 3 }).allInnerTexts()).map((t) => t.replace(/\s+/g, ' ').trim())
    assert.deepEqual(categorias, ['Lasanhas 1', 'Massas 1', 'Caldos 1', 'Doces 1', 'Salgados 6'])
    assert.equal(await menu.locator('li[data-prato]').filter({ has: page.getByRole('heading', { name: 'Lasanha Bolonhesa', exact: true }) }).locator('img').first().getAttribute('src'), FOTO, 'foto do prato')
    const porcoes = menu.getByRole('group', { name: 'Porções de Lasanha Bolonhesa' })
    assert.match(await porcoes.innerText(), /600 g[\s\S]*48,00[\s\S]*1 kg[\s\S]*79,00[\s\S]*Família[\s\S]*110,00[\s\S]*esgotada/)

    // O indisponível aparece e não entra; o esgotado continua vendendo (D7).
    assert.equal(await prato1('Nhoque de batata').isVisible(), true)
    assert.match(await menu.locator('li[data-prato]').filter({ has: page.getByRole('heading', { name: 'Nhoque de batata', exact: true }) }).innerText(), /Fora do dia/)
    assert.equal(await prato1('Nhoque de batata').isDisabled(), true, 'fora do dia não soma')
    assert.equal(await porcoes.getByRole('button', { name: /^Somar Lasanha Bolonhesa Família/ }).isDisabled(), true, 'porção esgotada não soma')
    await prato1('Nhoque de batata').click({ force: true })
    await porcoes.getByRole('button', { name: /^Somar Lasanha Bolonhesa Família/ }).click({ force: true })
    assert.equal(await linhasDoPedido(), 0, 'o indisponível não entrou no rascunho')
    assert.equal(await prato1('Caldo verde').isDisabled(), false, 'esgotado continua vendendo')

    // "+" e "−" no rascunho do pedido: porção, prato inteiro (porção padrão) e prato sem porção.
    await tocar(porcoes.getByRole('button', { name: /^Somar Lasanha Bolonhesa 1 kg/ }))
    await tocar(porcoes.getByRole('button', { name: /^Somar Lasanha Bolonhesa 1 kg/ }))
    assert.equal(await unidades('Lasanha Bolonhesa · 1 kg').inputValue(), '2')
    await tocar(menu.getByRole('button', { name: 'Tirar uma unidade de Lasanha Bolonhesa 1 kg' }))
    assert.equal(await unidades('Lasanha Bolonhesa · 1 kg').inputValue(), '1')
    await tocar(prato1('Lasanha Bolonhesa'))
    assert.equal(await unidades('Lasanha Bolonhesa · 600 g').inputValue(), '1', 'o toque no prato soma a porção padrão')
    await tocar(prato1('Coxinha'))
    assert.equal(await unidades('Coxinha').inputValue(), '1')
    await tocar(menu.getByRole('button', { name: 'Tirar uma unidade de Coxinha' }))
    assert.equal(await unidades('Coxinha').count(), 0, 'o "−" na última unidade tira a linha')
    // Com observação em uma linha, o "−" do cardápio age na linha que o "+" soma (a sem observação).
    await tocar(prato1('Empada'))
    await janela.getByRole('textbox', { name: 'Observação de Empada' }).fill('sem azeitona')
    await tocar(prato1('Empada'))
    assert.equal(await unidades('Empada').count(), 2)
    await tocar(menu.getByRole('button', { name: 'Tirar uma unidade de Empada' }))
    assert.equal(await unidades('Empada').count(), 1)
    assert.equal(await janela.getByRole('textbox', { name: 'Observação de Empada' }).inputValue(), 'sem azeitona')
    await janela.getByText('3 itens', { exact: false }).first().waitFor()

    // Busca.
    await busca.fill('caldo')
    assert.equal(await menu.getByRole('heading', { level: 3 }).count(), 1)
    await busca.fill('zzz')
    await menu.getByText('Nada com “zzz” no cardápio de hoje.').waitFor()
    await busca.fill('')

    // Nada de rolagem lateral, nem na página nem dentro da janela.
    const lado = await janela.evaluate((dialogo) => {
      const d = dialogo.getBoundingClientRect()
      const nome = (el) => `${el.tagName.toLowerCase()}.${String(el.className).slice(0, 40)}`
      const todos = [dialogo, ...dialogo.querySelectorAll('*')]
      return {
        pagina: document.documentElement.scrollWidth - window.innerWidth,
        rolam: todos.filter((el) => el.scrollWidth > el.clientWidth + 1 && ['auto', 'scroll'].includes(getComputedStyle(el).overflowX)).map(nome),
        fora: todos.filter((el) => { const r = el.getBoundingClientRect(); return r.width > 1 && (r.right > d.right + 1 || r.left < d.left - 1) }).map(nome),
      }
    })

    // Foco por teclado em cada controle do cardápio: nenhum fica debaixo do resumo fixo (nem de outra coisa).
    await busca.focus()
    const cobertos = []
    let focados = 0
    for (let i = 0; i < 60; i += 1) {
      const medida = await page.evaluate(() => {
        const el = document.activeElement
        if (!el?.closest('[aria-label="Cardápio do dia"]')) return null
        const r = el.getBoundingClientRect()
        const alvo = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)
        const quem = alvo?.closest('[aria-label="Resumo do pedido"]') ? 'resumo' : `${alvo?.tagName}.${String(alvo?.className).slice(0, 30)}`
        return { coberto: !(alvo && (el === alvo || el.contains(alvo))), nome: `${(el.getAttribute('aria-label') || el.textContent || el.type || '').trim().slice(0, 24)} <- ${quem} @${Math.round(r.top)}-${Math.round(r.bottom)}` }
      })
      if (!medida) break
      focados += 1
      if (medida.coberto) cobertos.push(medida.nome)
      await page.keyboard.press('Tab')
    }

    // O resumo: ao lado do cardápio no computador; no celular, no fim da rolagem não sobra nada debaixo dele.
    const resumo = await janela.evaluate((dialogo) => {
      const aside = dialogo.querySelector('[aria-label="Resumo do pedido"]')
      const principal = aside.previousElementSibling
      for (let el = aside.parentElement; el; el = el.parentElement) el.scrollTop = el.scrollHeight
      const a = aside.getBoundingClientRect(), p = principal.getBoundingClientRect()
      return { aoLado: p.right <= a.left + 1, sobraNoFim: Math.round(p.bottom - a.top), altura: Math.round(a.height) }
    })

    await janela.evaluate((dialogo) => dialogo.querySelector('[aria-label="Cardápio do dia"]').scrollIntoView({ block: 'start' }))
    await page.screenshot({ path: join(saida, `f4c-${largura}.png`) })
    appendFileSync(registro, `${JSON.stringify({ largura, altura, lado, focados, cobertos, resumo })}\n`)

    assert.deepEqual(lado, { pagina: 0, rolam: [], fora: [] }, `sem rolagem lateral (${largura})`)
    assert.ok(focados >= 15, `o teclado percorre o cardápio (${focados})`)
    assert.deepEqual(cobertos, [], `foco coberto (${largura})`)
    if (toque) assert.ok(resumo.sobraNoFim <= 1, `o resumo não cobre o fim do formulário: ${JSON.stringify(resumo)}`)
    else assert.equal(resumo.aoLado, true, 'o resumo fica ao lado, fora da coluna dos itens')
    await contexto.close()
  }
  assert.deepEqual(erros, [])
  console.log('ok prova-3537-f4c-navegador: cardápio com foto, porções, categorias, busca e disponibilidade no Novo pedido, 1440 e 390')
} finally { await browser.close() }
