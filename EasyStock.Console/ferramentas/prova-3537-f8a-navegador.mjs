// #3537 F8a: polimento de layout do "Novo pedido" (P1-1, P1-2, P1-3, P2-1, P2-7 e P2-10 da crítica). Em 390 o rodapé da
// janela leva só a faixa, o erro, o motivo e o botão, e o resumo deixa de ser fixo; a faixa vira atalho até as linhas; o
// prato com porções mostra o preço da porção do "+"; em 1440 o painel é só conferência, sem a lista e dentro da tela; no
// escuro ele segue a cor da janela. Gerar continua uma vez só e a hash da tela de origem não muda. HTTP controlado.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { appendFileSync, mkdirSync, rmSync } from 'node:fs'
import { resolve, join } from 'node:path'
import { escolherJanela } from './apoio-3537-janela.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const saida = resolve(import.meta.dirname, '../.build/3537')
mkdirSync(saida, { recursive: true })
const registro = join(saida, 'f8a-medidas.jsonl')
rmSync(registro, { force: true })

const ANA = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0 }
const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
const prato = (id, nome, categoria) => ({ id, nome, categoria, precoCentavos: 1800, estoqueAtual: 5, disponivel: true, linha: 'paraServir' })
const porcao = (id, rotulo, preco, mais = {}) => ({ id, rotulo, preco, disponivel: true, padrao: false, ...mais })
const SALGADOS = ['Coxinha', 'Empada', 'Quibe', 'Esfiha', 'Risole', 'Croquete', 'Pastel', 'Bolinha']
const cardapio = {
  itens: [prato('lasanha', 'Lasanha Bolonhesa', 'Lasanhas'), prato('escondidinho', 'Escondidinho', 'Lasanhas'), ...SALGADOS.map((n) => prato(n.toLowerCase(), n, 'Salgados'))],
  porcoes: {
    lasanha: [porcao('p600', '600 g', 48, { padrao: true }), porcao('p1000', '1 kg', 79)],
    // A porção padrão esgotou: o "+" soma a primeira disponível, e o preço da linha é o dela.
    escondidinho: [porcao('media', 'Média', 99, { padrao: true, disponivel: false }), porcao('pequena', 'Pequena', 22)],
  },
}
const comanda = { linkId: 'k-1', nome: 'Mesa da Ana', podeEditar: true, expiraEm: new Date(Date.now() + 3600000).toISOString(),
  selecao: [{ cardapioItemId: 'coxinha', variacaoId: null, qtd: 2, nome: 'Coxinha', observacao: null, preco: 18 }] }
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const janelaDeEntrega = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
const PEDIDO = '11111111-2222-3333-4444-555555555555'

const falhas = []
const erros = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 3).join(' ').slice(0, 260)}`) } }

const browser = await chromium.launch({ headless: true })

// `semCelular`: a busca acha o telefone (a montagem abre), mas nem o cadastro nem a conversa o têm.
async function abrir(largura, altura, { semCelular = false } = {}) {
  const toque = largura < 500
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja do layout' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
  const cadastrado = semCelular ? { ...ANA, telefone: null } : ANA
  const conversa = () => ({ id: 'conv-cli-0', contatoNome: ANA.nome, contatoIdExterno: semCelular ? 'visita-do-site' : ANA.telefone.slice(1), clienteId: ANA.id, vinculoRevisao: 1, canal: semCelular ? 'Chat' : 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null })
  let abertas = [comanda], aberta = false, gerado = false
  const escritas = []
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const recusa = (status, message) => route.fulfill({ status, json: { error: { code: `HTTP_${status}`, message } } })
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (path.endsWith('/simulacao')) return recusa(409, 'Simulação fora desta prova')
    if (metodo !== 'GET') escritas.push(`${metodo} ${path}`)
    if (metodo === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
    if (metodo === 'DELETE' && path.includes('/comandas-cliente/')) { abertas = []; return route.fulfill({ status: 204 }) }
    // Gerar demora: o segundo clique chega com o primeiro ainda no ar.
    if (metodo === 'POST' && path === '/api/atendimento/conversas/conv-cli-0/pedido') { await new Promise((r) => setTimeout(r, 600)); gerado = true; return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null }) }
    if (metodo === 'POST' && path === `/api/pedidos/${PEDIDO}/recibo-cliente`) return ok({ situacao: 'enviado', pdfEnviado: true })
    if (metodo !== 'GET') return recusa(500, 'Escrita fora desta prova')
    if (path.endsWith('/comandas-cliente')) return ok(abertas)
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
    if (path === '/api/clientes') return ok([ANA], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/clientes/buscar') return ok([ANA])
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    if (path === '/api/clientes/cli-0') return ok({ cliente: cadastrado, enderecos: [endereco], alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) return gerado ? recusa(503, 'Releitura fora desta prova') : ok(null)
    if (path.endsWith('/dossie')) return ok({ cliente: cadastrado, enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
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
  const novo = page.getByRole('button', { name: 'Novo pedido', exact: true })
  await novo.waitFor({ timeout: 90000 })
  const origem = await page.evaluate(() => location.hash)
  await tocar(novo)
  const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
  await escolha.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
  await tocar(escolha.getByRole('option', { name: /Ana Paula/ }))
  const janela = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
  await janela.waitFor()
  const menu = janela.getByRole('region', { name: 'Cardápio do dia', exact: true })
  await menu.getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor({ timeout: 30000 })
  // #3537 F10b: o prato virou cartão; o toque do "+" é na primeira cápsula vendável (a porção padrão esgotada não conta).
  const linhaDoPrato = (nome) => menu.locator('li[data-prato]').filter({ has: menu.page().getByRole('heading', { name: nome, exact: true }) }).locator('[data-capsula] button:not([aria-label^="Tirar"]):not([disabled])').first()
  return { contexto, page, janela, menu, linhaDoPrato, tocar, toque, escritas, origem }
}

// Mede a janela com a área que rola em uma fração do caminho: 0 é o topo, 1 é o fim.
const medir = (janela, fracao) => janela.evaluate((dialogo, fracao) => {
  const aside = dialogo.querySelector('[aria-label="Resumo do pedido"]')
  const filhoDoDialogo = (el) => { while (el.parentElement !== dialogo) el = el.parentElement; return el }
  const botao = [...dialogo.querySelectorAll('button')].find((b) => /^Registrar/.test(b.textContent.trim()))
  const area = filhoDoDialogo(aside), rodape = filhoDoDialogo(botao)
  area.scrollTop = (area.scrollHeight - area.clientHeight) * fracao
  const caixa = (el) => { const r = el.getBoundingClientRect(); return { topo: Math.round(r.top), base: Math.round(r.bottom), altura: Math.round(r.height) } }
  const b = botao.getBoundingClientRect()
  const noPonto = document.elementFromPoint(b.left + b.width / 2, b.top + b.height / 2)
  const rola = (el) => el.scrollHeight > el.clientHeight + 1 && ['auto', 'scroll'].includes(getComputedStyle(el).overflowY)
  // #3537 F10d2: o espaço útil é o do Console, não o da página: do fim da barra do topo até a base da área de trabalho
  // (o elemento logo depois da barra, que já desconta a barra de abas do celular). A página guarda 8 px de margem embaixo
  // (medido: 786 -> 778 em 390 e 850 -> 842 em 1440); sem esse número fixo a prova mediria a página contra ela mesma.
  const topoDoApp = [...document.querySelectorAll('header')].find((h) => { const r = h.getBoundingClientRect(); return r.height > 0 && r.top <= 1 && r.width >= innerWidth * 0.5 })
  const trabalho = topoDoApp?.nextElementSibling?.getBoundingClientRect()
  const moldura = { topo: Math.round(topoDoApp ? topoDoApp.getBoundingClientRect().bottom : 0), baseUtil: Math.round(trabalho ? trabalho.bottom : innerHeight) }
  return {
    moldura,
    foraDaArea: rodape !== area, botao: botao.textContent.trim(),
    botaoNaTela: b.height > 0 && b.top >= 0 && b.bottom <= innerHeight + 0.5 && Boolean(noPonto) && botao.contains(noPonto),
    tela: innerHeight, pagina: caixa(dialogo), corpoRola: rola(area), area: caixa(area), rodape: caixa(rodape), resumo: caixa(aside),
    posicaoDoResumo: getComputedStyle(aside).position, alturaMaxima: getComputedStyle(aside).maxHeight,
    resumoRola: rola(aside), rodapeRola: rola(rodape),
    lateral: Math.max(document.documentElement.scrollWidth - innerWidth, area.scrollWidth - area.clientWidth, rodape.scrollWidth - rodape.clientWidth),
  }
}, fracao)
const POSICOES = [['topo', 0], ['meio', 0.5], ['fim', 1]]

// O mesmo `medir` serve só para levar a área que rola a um ponto.
const rolar = medir
const anotar = (dados) => appendFileSync(registro, `${JSON.stringify(dados)}\n`)

try {
  for (const [largura, altura] of [[390, 844], [1440, 900]]) {
    const onde = (nome) => `${largura} ${nome}`
    const { contexto, page, janela, menu, linhaDoPrato, tocar, toque, escritas, origem } = await abrir(largura, altura)
    const foto = (nome) => page.screenshot({ path: join(saida, `f8a-${largura}-${nome}.png`) })
    const entrega = janela.getByRole('region', { name: 'Entrega e pagamento', exact: true })
    const resumo = janela.getByRole('complementary', { name: 'Resumo do pedido' })
    const comandaAberta = janela.getByRole('region', { name: 'Comanda aberta do cliente' })
    await comandaAberta.waitFor()

    // Pedido do dono: os dados do cliente e o endereço continuam à vista.
    await conferir(onde('cadastro à vista'), async () => {
      const campos = janela.getByRole('region', { name: 'Cliente do pedido' }).getByRole('textbox')
      assert.ok(await campos.count() >= 3, `campos do cadastro: ${await campos.count()}`)
      assert.equal(await campos.first().isVisible(), true)
      assert.equal(await janela.getByRole('region', { name: 'Cliente do pedido' }).getByRole('radio').first().isVisible(), true, 'endereços à vista')
    })
    await foto('topo')

    // P1-1 e P2-7: em nenhum ponto da rolagem um botão da comanda, dentro da área visível, fica debaixo de outra coisa.
    await conferir(onde('P1-1 comanda sem cobertura'), async () => {
      const visto = await janela.evaluate((dialogo) => {
        let area = dialogo.querySelector('[aria-label="Resumo do pedido"]')
        while (area.parentElement !== dialogo) area = area.parentElement
        const botoes = [...dialogo.querySelectorAll('[aria-label="Comanda aberta do cliente"] button')]
        const cobertos = new Set()
        for (let y = 0; y <= area.scrollHeight - area.clientHeight; y += 24) {
          area.scrollTop = y
          const a = area.getBoundingClientRect()
          for (const b of botoes) {
            const r = b.getBoundingClientRect(), meio = r.top + r.height / 2
            if (meio > a.top && meio < a.bottom && !b.contains(document.elementFromPoint(r.left + r.width / 2, meio))) cobertos.add(b.textContent.trim())
          }
        }
        area.scrollTop = 0
        return { botoes: botoes.length, cobertos: [...cobertos] }
      })
      assert.deepEqual(visto, { botoes: 2, cobertos: [] })
    })
    await tocar(comandaAberta.getByRole('button', { name: 'Descartar comanda', exact: true }))
    await tocar(comandaAberta.getByRole('button', { name: 'Confirmar descarte da comanda' }))
    await comandaAberta.waitFor({ state: 'detached' })

    // P1-2: sem item não há para onde ir.
    await conferir(onde('P1-2 faixa vazia'), async () => {
      assert.equal(await janela.getByText('Nenhum item ainda').first().isVisible(), true)
      assert.equal(await janela.getByRole('button', { name: /Nenhum item/ }).count(), 0)
    })

    // P1-3: o preço da linha é o da porção que o "+" soma.
    await conferir(onde('P1-3 preço da porção padrão'), async () => {
      const texto = await linhaDoPrato('Lasanha Bolonhesa').innerText()
      assert.match(texto, /48,00/, texto)
      assert.doesNotMatch(texto, /18,00/)
    })
    await conferir(onde('P1-3 padrão esgotada'), async () => {
      const texto = await linhaDoPrato('Escondidinho').innerText()
      assert.match(texto, /22,00/, texto)
      assert.doesNotMatch(texto, /18,00|99,00/)
    })
    await conferir(onde('P1-3 prato sem porção'), async () => assert.match(await linhaDoPrato('Coxinha').innerText(), /18,00/))

    for (const nome of ['Lasanha Bolonhesa', 'Escondidinho', 'Coxinha', 'Empada', 'Quibe', 'Esfiha', 'Risole', 'Croquete']) await tocar(linhaDoPrato(nome))
    await janela.getByText(/8 itens · /).first().waitFor()
    // 48 + 22 + 6 x 18: o total da faixa confere com os preços das linhas.
    await conferir(onde('P1-3 total'), async () => assert.match(await janela.getByText(/8 itens · /).first().innerText(), /178,00/))
    await escolherJanela(janela)
    await tocar(janela.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByText(/Maquininha/i).first())

    // P1-1: avisar, Pago agora e descarte moram em "Entrega e pagamento"; o rodapé fica enxuto.
    await conferir(onde('P1-1 opções em Entrega e pagamento'), async () => {
      assert.equal(await entrega.getByRole('checkbox', { name: /Pago agora/ }).count(), 1, 'Pago agora')
      assert.equal(await entrega.getByRole('checkbox', { name: /^Avisar / }).count(), 1, 'Avisar')
      assert.equal(await entrega.getByRole('button', { name: 'Descartar rascunho' }).count(), 1, 'Descartar rascunho')
      assert.equal(await resumo.getByRole('checkbox').count(), 0, 'o resumo não tem caixas')
      assert.equal(await resumo.getByRole('button', { name: /^Registrar/ }).count(), 0, 'o resumo não tem o botão principal')
    })

    // P1-1, P2-1 e P2-7: o botão está sempre na tela, em um rodapé fora da área que rola.
    for (const [nome, fracao] of POSICOES) {
      const m = await medir(janela, fracao)
      anotar({ largura, altura, posicao: nome, ...m })
      await foto(`rolagem-${nome}`)
      await conferir(onde(`rodapé no ${nome}`), () => {
        assert.equal(m.foraDaArea, true, 'o botão está dentro da área que rola')
        assert.equal(m.botaoNaTela, true, `botão fora da tela: ${JSON.stringify(m.rodape)}`)
        assert.ok(m.lateral <= 0, `rolagem lateral ${m.lateral}`)
        assert.equal(m.resumoRola, false, 'rolagem dentro de rolagem no resumo')
        assert.equal(m.rodapeRola, false, 'rolagem dentro de rolagem no rodapé')
        // Do fim da barra do topo até a base útil do Console, sem sobra nem corte (medido contra o Console, não contra a página).
        assert.ok(Math.abs(m.pagina.topo - m.moldura.topo) <= 1 && m.moldura.baseUtil - m.pagina.base >= 7 && m.moldura.baseUtil - m.pagina.base <= 9, `a página não ocupa o espaço útil: ${JSON.stringify([m.moldura, m.pagina])}`)
        assert.ok(m.rodape.base <= m.tela + 1 && Math.abs(m.rodape.base - m.pagina.base) <= 1 && Math.abs(m.rodape.topo - m.area.base) <= 1, `rodapé encostado, sem faixa: ${JSON.stringify([m.area, m.rodape])}`)
        if (toque) {
          assert.notEqual(m.posicaoDoResumo, 'sticky', 'o resumo ainda é fixo no celular')
          assert.ok(m.rodape.altura <= 200, `rodapé com ${m.rodape.altura} px`)
          // Piso FIXO: o layout aprovado mede 475 px em 390x844 (f8a-medidas.jsonl); 471 dá 4 px de folga. Uma fórmula
          // que depende da própria página passaria mesmo com a página encolhida, por isso o número não depende de nada.
          assert.ok(m.area.altura >= 471, `área que rola com ${m.area.altura} px`)
        } else {
          assert.ok(m.rodape.altura <= 100, `rodapé com ${m.rodape.altura} px`)
          assert.ok(m.resumo.topo >= m.area.topo - 1 && m.resumo.base <= m.area.base + 1, `a conferência saiu da tela: ${JSON.stringify([m.area, m.resumo])}`)
        }
      })
    }

    // P2-1: no computador o painel é só conferência; no celular ela fecha o formulário, com a lista.
    await conferir(onde('P2-1 conferência'), async () => {
      assert.equal(await resumo.getByRole('list').isVisible(), toque, toque ? 'a conferência do celular lista os itens' : 'lista repetida ao lado das linhas')
      assert.equal(await resumo.getByText('Total', { exact: true }).isVisible(), true)
      assert.ok(await resumo.getByRole('button', { name: /^Alterar / }).count() >= 3)
      assert.equal(await resumo.getByRole('textbox').count(), 0, 'o painel não tem campo')
    })
    if (!toque) {
      await page.setViewportSize({ width: largura, height: 420 })
      const vistas = []
      for (const [nome, fracao] of POSICOES) {
        const m = await medir(janela, fracao)
        vistas.push(m)
        anotar({ largura, altura: 420, posicao: nome, ...m })
        await conferir(onde(`P2-1 tela baixa no ${nome}`), () => {
          assert.notEqual(m.alturaMaxima, 'none', 'o painel não tem altura máxima')
          // #3537 F10c2: com a tela baixa o painel guarda a altura útil (320 px) e a rolagem é a do corpo da página.
          if (m.resumo.altura <= m.area.altura) assert.ok(m.resumo.topo >= m.area.topo - 1 && m.resumo.base <= m.area.base + 1, `a conferência saiu da tela: ${JSON.stringify([m.area, m.resumo])}`)
          else { assert.equal(m.corpoRola, true, 'o corpo da página não rola'); assert.ok(m.resumo.altura >= 320 && m.resumo.altura <= 321, `painel com ${m.resumo.altura} px`) }
        })
      }
      // #3537 F10d2: "rola" e 320 px não bastam. Rolando o corpo, o topo e a base do resumo precisam passar pela área
      // visível (senão um pedaço da conferência fica inalcançável) e o Registrar precisa receber o clique (elementFromPoint).
      await conferir(onde('P2-1 tela baixa: resumo alcançável e Registrar clicável'), () => {
        assert.ok(vistas.some((m) => m.resumo.topo >= m.area.topo - 1 && m.resumo.topo <= m.area.base), `o topo do resumo nunca fica à vista: ${JSON.stringify(vistas.map((m) => [m.area, m.resumo]))}`)
        assert.ok(vistas.some((m) => m.resumo.base <= m.area.base + 1 && m.resumo.base >= m.area.topo), `a base do resumo nunca fica à vista: ${JSON.stringify(vistas.map((m) => [m.area, m.resumo]))}`)
        assert.ok(vistas.every((m) => m.botaoNaTela), 'o Registrar não recebe o clique em alguma posição da rolagem')
        assert.ok(vistas.every((m) => Math.abs(m.pagina.topo - m.moldura.topo) <= 1 && m.moldura.baseUtil - m.pagina.base >= 7 && m.moldura.baseUtil - m.pagina.base <= 9), `a página não ocupa o espaço útil: ${JSON.stringify(vistas.map((m) => [m.moldura, m.pagina]))}`)
      })
      await foto('baixa')
      await page.setViewportSize({ width: largura, height: altura })
    }

    // P1-2: a faixa leva às linhas, que continuam depois do cardápio.
    await conferir(onde('P1-2 atalho até as linhas'), async () => {
      await rolar(janela, 0)
      await tocar(janela.getByRole('button', { name: /^8 itens · / }))
      const titulo = janela.getByRole('heading', { name: 'Itens do pedido', exact: true })
      // A espera só sincroniza com o toque: se estourar, quem acusa é a asserção abaixo, com a medida.
      await page.waitForFunction((h) => {
        const dialogo = h.closest('section[aria-label^="Novo pedido"]')
        let area = h
        while (area.parentElement !== dialogo) area = area.parentElement
        const a = area.getBoundingClientRect(), r = h.getBoundingClientRect()
        return r.top >= a.top - 1 && r.bottom <= a.bottom + 1
      }, await titulo.elementHandle(), { timeout: 10000 }).catch(() => {})
      const m = await titulo.evaluate((h) => {
        const dialogo = h.closest('section[aria-label^="Novo pedido"]')
        let area = h
        while (area.parentElement !== dialogo) area = area.parentElement
        const a = area.getBoundingClientRect(), r = h.getBoundingClientRect()
        const cardapioDoDia = dialogo.querySelector('[aria-label="Cardápio do dia"]')
        return { doTopo: Math.round(r.top - a.top), cabeNaArea: r.top >= a.top - 1 && r.bottom <= a.bottom + 1, area: { topo: a.top, base: a.bottom }, esquerda: r.left, direita: r.right, focado: document.activeElement === h, depoisDoCardapio: Boolean(cardapioDoDia.compareDocumentPosition(h) & Node.DOCUMENT_POSITION_FOLLOWING) }
      })
      anotar({ largura, atalho: m })
      // No computador as três colunas ficam lado a lado: o título já está à vista e só precisa continuar dentro da área.
      if (toque) assert.ok(m.doTopo >= 0 && m.doTopo <= 80, `título a ${m.doTopo} px do topo da área`)
      else assert.ok(m.cabeNaArea && m.doTopo >= 0 && m.esquerda >= 0 && m.direita <= largura, `título fora da área: ${JSON.stringify(m)}`)
      assert.equal(m.focado, true, 'o foco vai para o título das linhas')
      assert.equal(m.depoisDoCardapio, true, 'as linhas não subiram para antes do cardápio')
      const primeira = await janela.getByRole('textbox', { name: 'Unidades de Lasanha Bolonhesa · 600 g' }).boundingBox()
      assert.ok(primeira.y > 0 && primeira.y + primeira.height < altura, `primeira linha em y=${primeira.y}`)
      // #3537 F10d2: no computador as colunas ficam lado a lado e o título já está à vista; então o atalho só vale se título
      // e 1ª linha estiverem juntos dentro da área visível (e da largura da tela), com o foco no título (asserção acima).
      if (!toque) assert.ok(primeira.y >= m.area.topo - 1 && primeira.y + primeira.height <= m.area.base + 1 && primeira.x >= 0 && primeira.x + primeira.width <= largura, `a 1ª linha não está visível na coluna: ${JSON.stringify([primeira, m.area])}`)
    })
    await foto('itens')

    // P1-1: com "Pago agora" o botão continua à mão, e o motivo leva ao "Como recebeu", que mudou de lugar.
    const pagoAgora = janela.getByRole('checkbox', { name: /Pago agora/ })
    await pagoAgora.check()
    await janela.getByText('Escolha como recebeu o pagamento').first().waitFor()
    for (const [nome, fracao] of POSICOES) {
      const m = await medir(janela, fracao)
      anotar({ largura, altura, pagoAgora: nome, ...m })
      await conferir(onde(`Pago agora no ${nome}`), () => {
        assert.equal(m.botao, 'Registrar e receber')
        assert.equal(m.foraDaArea && m.botaoNaTela, true, `"Registrar e receber" fora do alcance: ${JSON.stringify(m.rodape)}`)
        assert.ok(m.rodape.altura <= (toque ? 200 : 100), `rodapé com ${m.rodape.altura} px`)
      })
    }
    await conferir(onde('Como recebeu em Entrega e pagamento'), async () => {
      assert.equal(await entrega.getByLabel('Como recebeu').count(), 1)
      await rolar(janela, 0)
      await janela.getByRole('button', { name: 'Registrar e receber' }).click({ force: true })
      const comoRecebeu = entrega.getByLabel('Como recebeu')
      await page.waitForFunction((s) => { const r = s.getBoundingClientRect(); return document.activeElement === s && r.top >= 0 && r.bottom <= innerHeight }, await comoRecebeu.elementHandle(), { timeout: 10000 }).catch(() => {})
      const foco = await comoRecebeu.evaluate((s) => { const r = s.getBoundingClientRect(); return { focado: document.activeElement === s, naTela: r.top >= 0 && r.bottom <= innerHeight } })
      assert.deepEqual(foco, { focado: true, naTela: true })
    })
    await entrega.getByLabel('Como recebeu').scrollIntoViewIfNeeded().catch(() => {})
    await foto('pago-agora')
    assert.equal(escritas.filter((e) => e.endsWith('/conv-cli-0/pedido')).length, 0, 'bloqueado não gera')
    await pagoAgora.uncheck()

    // P2-10: no escuro o painel tem a cor da janela.
    await page.emulateMedia({ colorScheme: 'dark' })
    await rolar(janela, toque ? 1 : 0)
    await conferir(onde('P2-10 painel no escuro'), async () => {
      const cores = await janela.evaluate((d) => ({ janela: getComputedStyle(d.parentElement).backgroundColor, painel: getComputedStyle(d.querySelector('[aria-label="Resumo do pedido"]')).backgroundColor }))
      anotar({ largura, escuro: cores })
      assert.equal(cores.painel, cores.janela)
      assert.notEqual(cores.painel, 'rgb(18, 18, 18)')
    })
    await foto('escuro')
    await page.emulateMedia({ colorScheme: 'light' })

    // Gerar uma vez só, mesmo com clique duplo, sem mexer na hash da tela de origem.
    const registrar = janela.getByRole('button', { name: 'Registrar pedido', exact: true })
    await registrar.dblclick()
    const sucesso = page.getByRole('region', { name: 'Pedido registrado', exact: true })
    await sucesso.waitFor()
    await sucesso.getByText(/Recibo enviado ao cliente/).waitFor()
    await conferir(onde('um pedido só e a mesma hash'), async () => {
      assert.equal(escritas.filter((e) => e.endsWith('/conv-cli-0/pedido')).length, 1, JSON.stringify(escritas))
      assert.equal(await page.evaluate(() => location.hash), origem)
    })
    assert.equal(await menu.count(), 0)
    await contexto.close()
  }

  // Sem celular: o aviso e o campo ficam junto da caixa "Avisar", fora da conferência.
  {
    const { contexto, page, janela, linhaDoPrato, tocar } = await abrir(390, 844, { semCelular: true })
    await tocar(linhaDoPrato('Coxinha'))
    const entrega = janela.getByRole('region', { name: 'Entrega e pagamento', exact: true })
    const resumo = janela.getByRole('complementary', { name: 'Resumo do pedido' })
    await conferir('390 sem celular em Entrega e pagamento', async () => {
      await janela.getByRole('checkbox', { name: /precisa do celular/ }).waitFor()
      assert.equal(await entrega.getByRole('checkbox', { name: /precisa do celular/ }).count(), 1)
      assert.equal(await entrega.getByRole('textbox', { name: 'Celular com DDD', exact: true }).count(), 1)
      assert.equal(await entrega.getByRole('button', { name: 'Salvar celular' }).count(), 1)
      assert.equal(await resumo.getByRole('textbox').count(), 0)
    })
    await entrega.getByRole('checkbox', { name: /precisa do celular/ }).scrollIntoViewIfNeeded().catch(() => {})
    await page.screenshot({ path: join(saida, 'f8a-390-sem-celular.png') })
    await contexto.close()
  }

  assert.deepEqual(erros, [], 'erros de página')
  assert.deepEqual(falhas, [])
  console.log('ok prova-3537-f8a-navegador: rodapé com o botão, atalho até as linhas, preço da porção, conferência no computador e escuro, 390 e 1440')
} finally { await browser.close() }
