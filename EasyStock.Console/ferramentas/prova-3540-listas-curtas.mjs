/* eslint-disable no-console */
// #3540: Itens do cardápio e Receitas curtos no telefone e em duas colunas no monitor grande. Console real no modo
// API com HTTP controlado (sem chamada à loja): 43 pratos e 42 receitas, nomes longos, pendências e uma massa mista
// (14 sem receita, 14 com receita, 14 com baixa de insumos).
// Uso: node ferramentas/rodar-provas.mjs 3540   (sozinha: node ferramentas/prova-3540-listas-curtas.mjs)
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const pastaConsole = resolve(import.meta.dirname, '..')
let servidor = null
if (!process.env.CONSOLE_URL) {
  process.env.VITE_FONTE_DADOS = 'api'
  const { createServer } = await import('vite')
  servidor = await createServer({ root: pastaConsole, logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: false } })
  await servidor.listen()
}
const origem = process.env.CONSOLE_URL ?? servidor.resolvedUrls.local[0].replace(/\/$/, '')
const capturas = resolve(pastaConsole, '.build/3540')
mkdirSync(capturas, { recursive: true })

// Alturas medidas por esta prova no master 08f7b2ff2, sem esta mudança (já com o filtro de alérgenos da #3510).
const ANTES = {
  390: { itens: 7875, receitas: 7264, mista: 8796 },
  360: { itens: 8366, receitas: 7317, mista: 9764 },
  // #3555: em 1366 Receitas ganhou resumo, busca e filtros; a base de receitas e a da mista (que as inclui) passam a ser
  // as medidas desta mudança.
  // #3588: o alvo de toque do desktop passou de 40 para 44 px, e cada linha ganhou 4 px.
  // Polimento: a tela de Itens ficou mais baixa (2414 para 2347).
  // #3678: o alvo do desktop passou a 36 px; a base de 1366 foi remedida na #3678 com o CSS de 36 px.
  1366: { itens: 2347, receitas: 2169, mista: 2419 }, // o painel único encurtou Receitas em 1366
  1912: { itens: 2325, receitas: 2258, mista: 2262 },
}
const TETO = { 390: { itens: 5800, receitas: 3750 }, 1912: { itens: 1510, receitas: 1430 } }

const sabores = ['Lasanha Bolonhesa Clássica', 'Talharim Fresco', 'Fettuccine', 'Ravioli de Limão Siciliano e Mussarela', 'Ravioli de Ricota e Espinafre', 'Ravioli de Abóbora e Alho-Poró', 'Ravioli Tricolore de Peito de Peru Defumado', 'Molho Pomodoro', 'Nhoque de Batata']
const categorias = ['Massas recheadas', 'Massas frescas', 'Lasanhas', 'Molhos', 'Nhoques', 'Sobremesas']
const nomes = Array.from({ length: 43 }, (_, i) => `${sabores[i % sabores.length]} ${i % 2 ? '500 g' : '250 g'}${i >= 18 ? ` ${i}` : ''}`)
const pratos = nomes.map((nome, i) => ({
  cardapioItemId: `prato-${i}`, nome, preco: 28 + i, linha: i % 3 ? 'PrepararEmCasa' : 'ParaServir', porcao: i % 2 ? '500 g' : '250 g', categoria: categorias[i % 6],
  fotoUrl: i < 10 ? null : `/fotos-prova/${i}.png`, visivel: i % 7 !== 3, disponivel: i % 5 !== 4, ordem: i + 1, controlaSaldo: false, arquivado: false, emValidacao: i === 2, novidadeAte: null,
  secaoId: 'sec-1', porcoes: i === 5 ? 3 : 0, pendencias: i < 10 ? ['SemFoto'] : i < 26 ? ['DescricaoCurta'] : [],
}))
const semReceita = nomes.slice(0, 42).map((nome, i) => ({ cardapioItemId: `prato-${i}`, produtoId: null, nome, rendimentoBase: 1, rendimentoUnidade: 'Un', linhas: 0, custoTotal: null, custoPorRendimento: null, baixaAutomatica: false, porcoes: 0 }))
// Um terço sem receita, um terço com receita (metade com custo incompleto) e um terço baixando insumos.
const mista = semReceita.map((r, i) => (i % 3 === 0 ? r : {
  ...r, produtoId: `produto-${i}`, linhas: 3, rendimentoBase: 6, custoTotal: 42, custoPorRendimento: i % 6 === 1 ? null : 7, baixaAutomatica: i % 3 === 2,
}))
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=', 'base64')

const TELAS = {
  itens: { rota: 'cardapio/itens', linha: 'ol[class*="_lista_"] > li' },
  receitas: { rota: 'producao/receitas', linha: 'table[aria-label="Receitas por prato"] > tbody > tr' },
}
const falhas = [], erros = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }
const navegador = await chromium.launch({ headless: true })

async function abrir(tela, largura, altura, receitas = semReceita, cardapio = pratos, toque = largura < 760) {
  const contexto = await navegador.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', hasTouch: toque })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova', expiraEm: Date.now() + 3600000, empresa: { id: '11111111-1111-4111-8111-111111111111', nome: 'Loja de teste' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })))
  await contexto.route((u) => u.pathname.startsWith('/fotos-prova/'), (r) => r.fulfill({ contentType: 'image/png', body: PNG }))
  // A troca da baixa relê a lista: a resposta simulada guarda o que foi gravado.
  let gravadas = receitas
  await contexto.route((u) => u.pathname.startsWith('/api/'), (r) => {
    const caminho = new URL(r.request().url()).pathname
    const ok = (data) => r.fulfill({ json: { data } })
    if (caminho === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio', 'producao'].map((id) => ({ id, liberado: true })), acoes: { editarCardapio: true, editarProducao: true } })
    if (caminho.endsWith('/dica')) return ok({ texto: 'Dica de prova: descreva o recheio, o molho e o tempo de preparo do prato.', porIa: true })
    const baixa = caminho.match(/\/producao\/receitas\/([^/]+)\/baixa-automatica$/)
    if (baixa && r.request().method() === 'PUT') {
      gravadas = gravadas.map((x) => (x.produtoId === baixa[1] ? { ...x, baixaAutomatica: r.request().postDataJSON().ligada } : x))
      return ok(null)
    }
    if (r.request().method() !== 'GET') { erros.push(`escrita inesperada em ${caminho}`); return r.abort() }
    if (caminho.endsWith('/cardapio/gestao')) return ok(cardapio)
    if (caminho.endsWith('/producao/receitas')) return ok(gravadas)
    return ok([])
  })
  const pagina = await contexto.newPage()
  pagina.setDefaultTimeout(15000)
  pagina.on('pageerror', (e) => erros.push(e.message))
  await pagina.goto(`${origem}/#/m/${TELAS[tela].rota}`, { timeout: 90000 })
  await pagina.locator(TELAS[tela].linha).nth((tela === 'itens' ? cardapio : receitas).length - 1).waitFor({ timeout: 60000 })
  await pagina.waitForTimeout(600)
  return { contexto, pagina }
}

const medir = (pagina, tela) => pagina.evaluate(({ seletor, tela }) => {
  const cx = (e) => e.getBoundingClientRect()
  const rolador = [...document.querySelectorAll('*')].filter((e) => e.scrollHeight > e.clientHeight + 5 && /auto|scroll/.test(getComputedStyle(e).overflowY)).sort((a, b) => b.scrollHeight - a.scrollHeight)[0] ?? document.documentElement
  const linhas = [...document.querySelectorAll(seletor)]
  const aba = linhas[0].closest('[class*="_aba_"]')
  // Fora da conta: o que só o leitor de tela lê (1 px recortado) e o conteúdo de detalhe ou janela fechados.
  const naTela = (e) => {
    const r = cx(e), s = getComputedStyle(e)
    return r.width > 1 && r.height > 1 && s.visibility !== 'hidden' && s.clipPath === 'none' && !e.closest('dialog:not([open])')
  }
  const rotulo = (e) => e.getAttribute('aria-label') || e.textContent.trim().slice(0, 40) || e.tagName
  const alvos = [...aba.querySelectorAll('button, a[href], summary, select, input')].filter(naTela)
    // Na barra de filtros o alvo é a casca inteira: o rótulo de dentro também abre o campo.
    .map((e) => (e.type === 'checkbox' ? e.closest('label') : e.closest('[data-filtros] [class*="_campo_"]') ?? e))
    .map((e) => ({ nome: rotulo(e.querySelector?.('input, select') ?? e), l: Math.round(cx(e).width), a: Math.round(cx(e).height) }))
  const fora = [...aba.querySelectorAll('*')].filter((e) => naTela(e) && (cx(e).right > innerWidth + 0.5 || cx(e).left < -0.5)).map(rotulo)
  const dados = tela === 'itens'
    ? 'h3, [class*="_preco_"], [class*="_detalhe_"], [class*="_situacao_"], [class*="_rotuloPendencia_"], [class*="_rotuloChave_"]'
    : '[class*="_nome_"], [class*="_apoio_"], [class*="_situacao_"], td[data-rotulo="Rendimento"]:not(:empty)'
  const cortados = [], sobrepostos = []
  linhas.forEach((linha, i) => {
    // O nome da chave só some quando a lista vira linha com cabeçalho (área útil de 860 px ou mais).
    const textos = [...linha.querySelectorAll(dados)].filter((e) => !(aba.clientWidth >= 860 && e.matches('[class*="_rotuloChave_"]')))
    for (const e of textos) {
      const r = cx(e), l = cx(linha)
      if (!naTela(e) || (e.clientWidth > 0 && e.scrollWidth > e.clientWidth + 1) || r.left < l.left - 1 || r.right > l.right + 1 || r.bottom > l.bottom + 1) cortados.push(`${i}: ${rotulo(e)}`)
    }
    // Pedaços visíveis (linha a linha) de textos e alvos não podem se cobrir.
    const pecas = [...textos, ...linha.querySelectorAll('button, label, a[href]')].filter(naTela)
    for (let a = 0; a < pecas.length; a += 1) {
      for (let b = a + 1; b < pecas.length; b += 1) {
        if (pecas[a].contains(pecas[b]) || pecas[b].contains(pecas[a])) continue
        const cruza = [...pecas[a].getClientRects()].some((p) => [...pecas[b].getClientRects()].some((q) => Math.min(p.right, q.right) - Math.max(p.left, q.left) > 1.5 && Math.min(p.bottom, q.bottom) - Math.max(p.top, q.top) > 1.5))
        if (cruza) sobrepostos.push(`${i}: ${rotulo(pecas[a])} x ${rotulo(pecas[b])}`)
      }
    }
  })
  const base = cx(rolador).top - rolador.scrollTop
  const alturas = linhas.map((e) => cx(e).height).sort((a, b) => a - b)
  const quebrados = linhas.filter((l) => { const n = l.querySelector('h3, [class*="_nome_"]'); return cx(n).height > parseFloat(getComputedStyle(n).lineHeight) * 1.5 }).length
  const cabecalhos = [...aba.querySelectorAll('[class*="_colunas_"]')].filter(naTela).map((c) => {
    const preco = c.querySelector('[class*="_colunaPreco_"]')
    return { x: cx(c).left, d: cx(c).right, y: cx(c).top, preco: preco ? cx(preco).right : null }
  })
  const pedacos = (e) => [...(e?.getClientRects() ?? [])].map((r) => ({ x: r.left, d: r.right, y: r.top }))
  // Preço maior que a casa dele na grade invade a coluna vizinha.
  const precos = tela === 'itens' ? linhas.flatMap((l, i) => {
    const preco = l.querySelector('[class*="_preco_"]'), grade = preco.parentElement.closest('[class*="_prato_"]') ?? l.querySelector('[class*="_prato_"]') ?? l
    const colunasDaGrade = getComputedStyle(grade).gridTemplateColumns.split(' ').map(parseFloat)
    const casa = colunasDaGrade.length >= 7 ? colunasDaGrade[2] : null
    return casa !== null && preco.scrollWidth > casa + 0.5 ? [`${i}: ${preco.scrollWidth} px em casa de ${casa}`] : []
  }) : []
  // O Chromium devolve o cabeçalho repetido na posição do primeiro: quem prova que ele está pintado é o ponto na tela.
  const alto = aba.querySelector('thead')?.getBoundingClientRect()
  const cabecalhoNasColunas = alto ? [...new Set(linhas.map((l) => Math.round(cx(l).left)))].sort((a, b) => a - b)
    .map((x) => !!document.elementFromPoint(x + 20, alto.top + alto.height / 2)?.closest('thead')) : []
  // Largura que sobra para o rótulo da pendência ao lado do pedido de dica.
  const casasDoRotulo = linhas.flatMap((l) => {
    const casa = l.querySelector('[class*="_pendencia_"]'), botao = casa?.querySelector('button')
    return botao ? [Math.round(cx(casa).width - cx(botao).width - (parseFloat(getComputedStyle(casa).columnGap) || 0))] : []
  })
  return {
    casaDoRotulo: casasDoRotulo.length ? Math.min(...casasDoRotulo) : 0,
    areaUtil: aba.clientWidth, thead: pedacos(aba.querySelector('thead')), cabecalhoNasColunas, precos,
    total: rolador.scrollHeight, topo: Math.round(cx(linhas[0]).top - base), n: linhas.length,
    mediana: alturas[alturas.length >> 1], maior: alturas.at(-1), quebrados,
    lateral: Math.max(document.documentElement.scrollWidth - innerWidth, rolador.scrollWidth - rolador.clientWidth), fora, alvos, cortados, sobrepostos, cabecalhos,
    linhas: linhas.map((l) => {
      const preco = l.querySelector('[class*="_preco_"]'), resumo = l.querySelector('[class*="_resumo_"]')
      return { x: cx(l).left, d: cx(l).right, y: cx(l).top, largura: cx(l).width, preco: preco ? cx(preco).right : null, alturaDoPreco: preco ? cx(preco).height : null, resumo: resumo ? cx(resumo).width : null, texto: l.innerText, rendimento: getComputedStyle(l.querySelector('td[data-rotulo="Rendimento"]') ?? l, '::before').content }
    }),
  }
}, { seletor: TELAS[tela].linha, tela })

const perto = (a, b, folga = 2) => Math.abs(a - b) <= folga
const amostra = (lista) => (lista.length ? ` (${lista.length}: ${lista.slice(0, 3).join(' | ')})` : '')

function colunas(m, nome, equilibradas) {
  const xs = [...new Set(m.linhas.map((l) => Math.round(l.x)))].sort((a, b) => a - b)
  cobrar(xs.length === 2, `${nome}: duas colunas (${xs.join(', ')})`)
  const corte = m.linhas.findIndex((l) => Math.round(l.x) === xs[1])
  const lados = [m.linhas.slice(0, corte), m.linhas.slice(corte)]
  cobrar(corte > 0 && lados.every((lado, k) => lado.every((l, i) => Math.round(l.x) === xs[k] && (i === 0 || l.y > lado[i - 1].y))), `${nome}: a leitura desce a primeira coluna e depois a segunda, na ordem do documento`)
  cobrar(corte > 0 && perto(lados[0][0].y, lados[1]?.[0]?.y ?? -99), `${nome}: as duas colunas começam na mesma altura`)
  if (equilibradas) cobrar(Math.abs(lados[0].length - (lados[1]?.length ?? 0)) <= 2, `${nome}: colunas equilibradas (${lados[0].length} e ${lados[1]?.length})`)
  return { corte, lados }
}

for (const [largura, altura] of [[390, 800], [360, 800], [1366, 700], [1912, 914]]) {
  for (const [tela, chave, receitas] of [['itens', 'itens'], ['receitas', 'receitas', semReceita], ['receitas', 'mista', mista]]) {
    const nome = `${chave} ${largura}`
    const { contexto, pagina } = await abrir(tela, largura, altura, receitas)
    const m = await medir(pagina, tela)
    const antes = ANTES[largura][chave]
    console.log(`\n== ${nome}: ${m.total} px (antes ${antes}), topo ${m.topo}, linha mediana ${Math.round(m.mediana)} / maior ${Math.round(m.maior)}, nomes em 2+ linhas ${m.quebrados}`)
    await pagina.screenshot({ path: resolve(capturas, `${chave}-${largura}.png`) })
    cobrar(m.lateral <= 0 && m.fora.length === 0, `${nome}: sem rolagem lateral nem peça fora da tela${amostra(m.fora)}`)
    cobrar(m.cortados.length === 0, `${nome}: todo dado da linha visível e inteiro${amostra(m.cortados)}`)
    cobrar(m.sobrepostos.length === 0, `${nome}: nada sobreposto${amostra(m.sobrepostos)}`)

    if (tela === 'itens') {
      cobrar(m.n === 43 && m.linhas.every((l, i) => l.texto.includes(nomes[i])), `${nome}: os 43 pratos na ordem`)
    } else {
      cobrar(m.n === 42 && m.linhas.every((l, i) => {
        const r = receitas[i]
        const situacao = r.linhas === 0 ? 'Sem receita' : r.custoPorRendimento == null ? 'Custo incompleto' : 'por porção'
        return l.texto.includes(r.nome) && l.texto.includes(situacao) && (!r.linhas || l.texto.includes('3 insumos')) && (!r.baixaAutomatica || l.texto.includes('Baixa insumos ao produzir'))
      }), `${nome}: as 42 receitas com nome, situação, insumos e baixa`)
      if (largura < 760) cobrar(m.linhas.every((l, i) => !receitas[i].linhas || l.rendimento.includes('Rendimento')), `${nome}: o rendimento segue com o rótulo`)
    }

    if (largura < 760 && chave === 'itens') {
      const campo = pagina.getByLabel('Categoria', { exact: true })
      const cabe = () => campo.evaluate((s) => {
        const e = getComputedStyle(s), tinta = document.createElement('canvas').getContext('2d')
        tinta.font = `${e.fontWeight} ${e.fontSize} ${e.fontFamily}`
        return Math.ceil(tinta.measureText(s.selectedOptions[0].textContent).width) <= s.clientWidth - parseFloat(e.paddingLeft) - parseFloat(e.paddingRight)
      })
      cobrar(await cabe(), `${nome}: "Todas" aparece inteira na categoria`)
      await campo.selectOption('Massas recheadas')
      const filtrada = await medir(pagina, tela)
      cobrar(await cabe() && filtrada.lateral <= 0 && filtrada.fora.length === 0, `${nome}: a categoria escolhida aparece inteira, sem rolagem lateral`)
      await campo.selectOption('')
      await pagina.locator(TELAS.itens.linha).nth(41).waitFor()
      // O alvo de toque mede a casca do filtro porque o rótulo também abre o campo: aqui o toque prova isso.
      if (largura === 390) {
        await pagina.evaluate(() => {
          window.aberturas = []
          HTMLSelectElement.prototype.showPicker = function () { window.aberturas.push(this.labels[0]?.textContent) }
        })
        await pagina.locator('[data-filtros] label', { hasText: /^Categoria$/ }).tap()
        const abertas = await pagina.evaluate(() => window.aberturas)
        cobrar(abertas.length === 1 && abertas[0] === 'Categoria', `${nome}: tocar no rótulo "Categoria" abre a lista (${abertas.join(', ') || 'nenhuma'})`)
      }
    }
    if (largura < 760) {
      const pequenos = m.alvos.filter((a) => a.l < 48 || a.a < 48).map((a) => `${a.nome} ${a.l}x${a.a}`)
      cobrar(pequenos.length === 0, `${nome}: alvos de toque com 48 px ou mais${amostra(pequenos)}`)
      if (chave !== 'mista' && TETO[largura]) cobrar(m.total <= TETO[largura][chave], `${nome}: ${m.total} px <= ${TETO[largura][chave]}`)
      else cobrar(m.total < antes, `${nome}: menor que antes (${m.total} < ${antes})`)
      if (chave === 'itens') {
        if (largura === 390) cobrar(m.topo <= 350, `${nome}: o primeiro prato começa até 350 px (${m.topo})`)
        cobrar(m.linhas[5].alturaDoPreco <= 30, `${nome}: "A partir de" na mesma linha do preço (${m.linhas[5].alturaDoPreco} px)`)
      }
    } else if (largura === 1366) {
      cobrar(perto(m.total, antes), `${nome}: igual ao que era (${m.total} e ${antes})`)
      cobrar(new Set(m.linhas.map((l) => Math.round(l.x))).size === 1, `${nome}: uma coluna`)
      if (tela === 'itens') cobrar(m.cabecalhos.length === 1, `${nome}: um cabeçalho (${m.cabecalhos.length})`)
    } else {
      const { lados } = colunas(m, nome, chave !== 'mista')
      if (chave === 'mista') cobrar(m.total < antes, `${nome}: menor que antes (${m.total} < ${antes})`)
      else cobrar(m.total <= TETO[largura][chave], `${nome}: ${m.total} px <= ${TETO[largura][chave]}`)
      if (tela === 'receitas') {
        cobrar(m.cabecalhoNasColunas.length === 2 && m.cabecalhoNasColunas.every(Boolean) && lados.every((lado) => lado.every((l) => l.y > m.thead[0].y)), `${nome}: o cabeçalho aparece no topo das duas colunas (${m.cabecalhoNasColunas.join(', ')})`)
        const altos = m.alvos.filter((a) => /receita|baix/i.test(a.nome) && a.a > 44).map((a) => `${a.nome} ${a.a}`)
        cobrar(altos.length === 0, `${nome}: botões da linha em uma linha só${amostra(altos)}`)
      }
      cobrar(m.alvos.every((a) => a.a >= 36), `${nome}: controles com 36 px ou mais de altura${amostra(m.alvos.filter((a) => a.a < 36).map((a) => a.nome))}`)
      if (tela === 'itens') {
        cobrar(m.mediana <= 53, `${nome}: linha mediana até 53 px (${m.mediana})`)
        const menor = Math.min(...m.linhas.map((l) => l.resumo))
        cobrar(menor >= 200, `${nome}: nome do prato com 200 px ou mais (${Math.round(menor)})`)
        const [esq, dir] = [...m.cabecalhos].sort((a, b) => a.x - b.x)
        cobrar(m.cabecalhos.length === 2 && perto(esq.y, dir.y) && [esq, dir].every((c, k) => lados[k]?.[0] && perto(c.x, lados[k][0].x) && perto(c.d, lados[k][0].d) && perto(c.preco, lados[k][0].preco)), `${nome}: um cabeçalho alinhado no topo de cada coluna (${m.cabecalhos.length})`)
      }
    }

    // Teclado e dica: uma vez no telefone e uma no monitor grande.
    if ((largura === 390 || largura === 1912) && chave === 'itens') {
      const prato = nomes[1]
      await pagina.getByRole('button', { name: `Adicionar foto de ${prato}`, exact: true }).focus()
      const ordem = []
      // Polimento: no telefone o pedido de dica é item do ⋮ da linha, sem parada própria no Tab.
      const noMenu = largura < 760
      for (let i = 0; i < (noMenu ? 5 : 6); i += 1) {
        ordem.push(await pagina.evaluate(() => document.activeElement.getAttribute('aria-label')))
        await pagina.keyboard.press('Tab')
      }
      const esperada = [`Adicionar foto de ${prato}`, `Disponível hoje: ${prato}`, `No site: ${prato}`, `Pedir dica para ${prato}`, `Editar prato ${prato}`, `Mais opções de ${prato}`].filter((n) => !(noMenu && n.startsWith('Pedir dica')))
      cobrar(JSON.stringify(ordem) === JSON.stringify(esperada), `${nome}: Tab segue foto, chaves, dica, editar e menu (${ordem.join(' > ')})`)
      // O último prato da primeira coluna ganha a dica: ninguém pode trocar de coluna.
      let soltarDica; const dicaPresa = new Promise((r) => { soltarDica = r })
      await pagina.route('**/dica', async (r) => { await dicaPresa; await r.fallback() })
      if (noMenu) await pagina.getByRole('button', { name: `Mais opções de ${nomes[21]}`, exact: true }).click()
      await pagina.getByRole(noMenu ? 'menuitem' : 'button', { name: `Pedir dica para ${nomes[21]}`, exact: !noMenu }).click()
      // No telefone o menu fecha ao escolher: quem mostra que a IA está respondendo é o ⋮ da linha.
      if (noMenu) await pagina.locator(`button[aria-label="Mais opções de ${nomes[21]}"][aria-busy="true"]`).waitFor({ timeout: 3000 }).then(() => cobrar(true, `${nome}: o ⋮ da linha avisa que a dica está vindo`), () => cobrar(false, `${nome}: o ⋮ da linha avisa que a dica está vindo`))
      soltarDica()
      await pagina.getByText('Dica de prova:', { exact: false }).waitFor()
      const comDica = await medir(pagina, tela)
      cobrar(comDica.linhas.every((l, i) => perto(l.x, m.linhas[i].x)), `${nome}: abrir a dica não muda prato de coluna`)
      cobrar(comDica.lateral <= 0 && comDica.cortados.length === 0 && comDica.sobrepostos.length === 0, `${nome}: a dica cabe sem cortar nem cobrir${amostra([...comDica.cortados, ...comDica.sobrepostos])}`)
      await pagina.getByRole('button', { name: `Editar prato ${prato}`, exact: true }).focus()
      await pagina.keyboard.press('Enter')
      await pagina.locator('dialog[open] h2', { hasText: 'Editar prato' }).first().waitFor({ timeout: 8000 }).then(() => cobrar(true, `${nome}: Enter abre o editor`), () => cobrar(false, `${nome}: Enter abre o editor`))
    }
    if (largura === 1912 && chave === 'itens') {
      let soltarLista; const listaPresa = new Promise((r) => { soltarLista = r })
      await pagina.keyboard.press('Escape')
      await pagina.route('**/cardapio/gestao', async (r) => { await listaPresa; await r.fallback() })
      const atualizar = (estado) => pagina.locator(`button[aria-label="Atualizar o cardápio"]${estado}`).waitFor({ timeout: 3000 }).then(() => true, () => false)
      await pagina.reload(); soltarLista()
      await pagina.locator(TELAS.itens.linha).nth(41).waitFor()
      const outraLeitura = new Promise((r) => { soltarLista = r })
      await pagina.route('**/cardapio/gestao', async (r) => { await outraLeitura; await r.fallback() })
      await pagina.getByRole('button', { name: 'Atualizar o cardápio', exact: true }).click()
      const parado = await atualizar('[disabled][aria-busy="true"]')
      soltarLista()
      cobrar(parado && await atualizar(':not([disabled]):not([aria-busy])'), `${nome}: Atualizar mostra a leitura e volta a valer`)
      await pagina.unroute('**/cardapio/gestao')
      await pagina.reload()
      await pagina.locator(TELAS.itens.linha).nth(41).waitFor()
      await pagina.getByRole('searchbox').fill(nomes[18])
      await pagina.locator(TELAS.itens.linha).nth(1).waitFor({ state: 'detached' })
      const so = await medir(pagina, tela)
      cobrar(so.cabecalhos.length === 1 && so.linhas[0].largura > 1000, `${nome}: com um prato só, uma coluna e um cabeçalho (${so.cabecalhos.length}, ${Math.round(so.linhas[0].largura)} px)`)
    }
    if ((largura === 390 || largura === 1912) && chave === 'mista') {
      const [montar, editar] = [receitas[0], receitas[2]]
      await pagina.getByRole('button', { name: `Editar receita de ${editar.nome}`, exact: true }).focus()
      await pagina.keyboard.press('Tab')
      // A baixa passou para o menu da linha: o Tab seguinte ao lápis cai nele.
      const segundo = await pagina.evaluate(() => document.activeElement.getAttribute('aria-label') || '')
      cobrar(segundo === `Mais opções de ${editar.nome}`, `${nome}: Tab vai de Editar receita ao menu da linha (${segundo})`)
      // O item do menu diz o que o clique faz, conforme a baixa está ligada ou não.
      for (const ligada of [editar.baixaAutomatica, !editar.baixaAutomatica]) {
        const rotulo = ligada ? 'Parar de baixar insumos' : 'Baixar insumos ao produzir'
        await pagina.getByRole('button', { name: `Mais opções de ${editar.nome}`, exact: true }).click()
        await pagina.getByRole('menuitem').first().waitFor()
        const itens = (await pagina.getByRole('menuitem').allTextContents()).map((t) => t.trim())
        cobrar(itens.join() === rotulo, `${nome}: com a baixa ${ligada ? 'ligada' : 'desligada'}, o menu oferece "${rotulo}" (${itens.join(', ')})`)
        await pagina.getByRole('menuitem').first().click()
        const linha = pagina.locator(TELAS.receitas.linha).nth(receitas.indexOf(editar)).getByText('Baixa insumos ao produzir')
        await linha.waitFor({ state: ligada ? 'detached' : 'attached', timeout: 8000 }).then(() => cobrar(true, `${nome}: a linha mostra a troca`), () => cobrar(false, `${nome}: a linha mostra a troca`))
      }
      await pagina.getByRole('button', { name: `Montar receita de ${montar.nome}`, exact: true }).focus()
      await pagina.keyboard.press('Enter')
      await pagina.locator('dialog[open]', { hasText: `Receita de ${montar.nome}` }).first().waitFor({ timeout: 8000 }).then(() => cobrar(true, `${nome}: Enter abre a receita`), () => cobrar(false, `${nome}: Enter abre a receita`))
    }
    await contexto.close()
  }
}

// Poucas receitas no monitor grande: sem espaço para repetir o cabeçalho, a tabela fica em uma coluna.
for (const n of [1, 5, 6]) {
  const nome = `receitas 1912 com ${n}`
  const { contexto, pagina } = await abrir('receitas', 1912, 914, semReceita.slice(0, n))
  const m = await medir(pagina, 'receitas')
  console.log(`\n== ${nome}`)
  if (n < 6) {
    cobrar(m.cabecalhoNasColunas.length === 1 && m.cabecalhoNasColunas[0] && m.linhas.every((l) => l.largura > 1000 && l.y > m.thead[0].y), `${nome}: uma coluna, um cabeçalho em cima das linhas (${m.cabecalhoNasColunas.length} coluna, ${Math.round(m.linhas[0].largura)} px)`)
  } else {
    const { lados } = colunas(m, nome, true)
    cobrar(m.cabecalhoNasColunas.length === 2 && m.cabecalhoNasColunas.every(Boolean) && lados.every((lado) => lado.every((l) => l.y > m.thead[0].y)), `${nome}: cabeçalho nas duas colunas (${m.cabecalhoNasColunas.join(', ')})`)
  }
  cobrar(m.lateral <= 0 && m.cortados.length === 0 && m.sobrepostos.length === 0, `${nome}: nada cortado nem sobreposto${amostra([...m.cortados, ...m.sobrepostos])}`)
  await contexto.close()
}

// Preço de quatro e cinco dígitos cabe na casa dele, em uma linha.
const caros = pratos.map((p, i) => (i === 1 ? { ...p, preco: 1250 } : i === 22 ? { ...p, preco: 12500 } : p))
for (const [largura, altura] of [[390, 800], [360, 800], [1912, 914]]) {
  const nome = `preço alto ${largura}`
  const { contexto, pagina } = await abrir('itens', largura, altura, semReceita, caros)
  const m = await medir(pagina, 'itens')
  console.log(`\n== ${nome}`)
  cobrar(m.precos.length === 0, `${nome}: o preço cabe na coluna dele${amostra(m.precos)}`)
  cobrar(m.lateral <= 0 && m.fora.length === 0 && m.cortados.length === 0 && m.sobrepostos.length === 0, `${nome}: sem rolagem lateral, corte nem sobreposição${amostra([...m.cortados, ...m.sobrepostos])}`)
  cobrar(m.linhas[22].alturaDoPreco <= 48, `${nome}: preço sem quebrar em várias linhas (${m.linhas[22].alturaDoPreco} px)`)
  await contexto.close()
}

// Faixa do meio (área útil entre 620 e 859 px): o desenho compacto também vale ali.
for (const [tela, chave, receitas] of [['itens', 'itens'], ['receitas', 'receitas', semReceita], ['receitas', 'mista', mista]]) {
  const nome = `${chave} 800`
  const { contexto, pagina } = await abrir(tela, 800, 1000, receitas, caros)
  const m = await medir(pagina, tela)
  console.log(`\n== ${nome}: área útil ${m.areaUtil} px`)
  await pagina.screenshot({ path: resolve(capturas, `${chave}-800.png`) })
  cobrar(m.areaUtil > 620 && m.areaUtil < 860, `${nome}: mede a faixa do meio (${m.areaUtil} px)`)
  cobrar(m.lateral <= 0 && m.fora.length === 0 && m.cortados.length === 0 && m.sobrepostos.length === 0 && m.precos.length === 0, `${nome}: sem rolagem lateral, corte nem sobreposição${amostra([...m.fora, ...m.cortados, ...m.sobrepostos])}`)
  cobrar(m.alvos.every((a) => a.a >= 36), `${nome}: controles com 36 px ou mais de altura${amostra(m.alvos.filter((a) => a.a < 36).map((a) => `${a.nome} ${a.a}`))}`)
  await contexto.close()
}

// Monitor grande de toque: o alvo passa a 48 px e as colunas precisam abrir espaço para ele.
for (const [tela, chave, receitas] of [['itens', 'itens'], ['receitas', 'receitas', semReceita], ['receitas', 'mista', mista]]) {
  const nome = `${chave} 1912 toque`
  const { contexto, pagina } = await abrir(tela, 1912, 914, receitas, caros, true)
  const m = await medir(pagina, tela)
  console.log(`
== ${nome}`)
  cobrar(await pagina.evaluate(() => matchMedia('(pointer: coarse)').matches), `${nome}: mede com ponteiro de toque`)
  cobrar(new Set(m.linhas.map((l) => Math.round(l.x))).size === 2, `${nome}: duas colunas`)
  cobrar(m.lateral <= 0 && m.fora.length === 0 && m.cortados.length === 0 && m.sobrepostos.length === 0 && m.precos.length === 0, `${nome}: sem rolagem lateral, corte nem sobreposição${amostra([...m.fora, ...m.cortados, ...m.sobrepostos])}`)
  cobrar(m.alvos.every((a) => a.l >= 48 && a.a >= 48), `${nome}: alvos de toque com 48 px ou mais${amostra(m.alvos.filter((a) => a.l < 48 || a.a < 48).map((a) => `${a.nome} ${a.l}x${a.a}`))}`)
  // O toque não pode estreitar o rótulo: com 60 px "Descrição curta" saía cortada no Linux.
  if (tela === 'itens') cobrar(m.casaDoRotulo >= 68, `${nome}: o rótulo da pendência tem 68 px ou mais, como no mouse (${m.casaDoRotulo})`)
  await contexto.close()
}

// Última pendência resolvida: o pé do prato não remonta e o foco fica no lápis.
{
  const cardapio = pratos.map((p) => ({ ...p }))
  const { contexto, pagina } = await abrir('itens', 1912, 914, semReceita, cardapio)
  const linha = pagina.locator(TELAS.itens.linha).filter({ hasText: cardapio[0].nome }).first()
  const lapis = linha.getByRole('button', { name: /^Editar/ }).first()
  await lapis.focus()
  cardapio.forEach((p) => { p.pendencias = [] })
  // Clique sem mouse: o foco continua onde está enquanto a lista recarrega.
  await pagina.getByRole('button', { name: 'Atualizar o cardápio' }).evaluate((e) => e.click())
  await linha.locator('[class*="_rotuloPendencia_"]').waitFor({ state: 'detached' })
  cobrar(await lapis.evaluate((e) => e === document.activeElement), 'última pendência resolvida: o foco fica no lápis')
  await contexto.close()
}

cobrar(erros.length === 0, `sem erro de página nem escrita${amostra(erros)}`)
await navegador.close()
await servidor?.close()
console.log(falhas.length ? `\n${falhas.length} falha(s)` : '\nProva 3540 verde')
process.exit(falhas.length ? 1 : 0)
