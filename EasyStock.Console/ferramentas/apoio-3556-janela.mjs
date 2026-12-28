/* eslint-disable no-console */
// #3556: apoio das provas de navegador da janela da receita. Console real no modo API com HTTP controlado (nenhuma
// chamada à loja): linha pronta e foco, unidade pela família, rodapé de decisão, insumo novo, descarte, Voltar do
// navegador, cópia de outro tamanho, salvar e montar a próxima e a vista da lista guardada no histórico.
// Dividida em quatro provas (prova-3556-receita-janela-*navegador.mjs): numa só levava 119 s e o CI, com o teto de 180 s
// por prova e quatro em paralelo, a matou em 8ba0a6574 (o navegador fechou e as seções seguintes caíram em cascata).
// Uso: node ferramentas/rodar-provas.mjs 3556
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
const capturas = resolve(pastaConsole, '.build/3556')
mkdirSync(capturas, { recursive: true })

const L500 = 'Lasanha Bolonhesa 500 g', L250 = 'Lasanha Bolonhesa 250 g', NHOQUE = 'Nhoque de Batata 250 g', MOLHO = 'Molho Pomodoro 500 g'
const casos = [[L500, 48, '500 g'], [L250, 26, '250 g'], [NHOQUE, 20, '250 g'], [MOLHO, 30, '500 g'],
  ...Array.from({ length: 60 }, (_, i) => [`Prato ${String(i + 1).padStart(2, '0')} 300 g`, 15 + i, '300 g'])]
const LINHAS = 'table[aria-label="Receitas por prato"] > tbody > tr'
const falhas = [], erros = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }

function lojaDeProva() {
  const pratos = casos.map(([nome, preco, porcao], i) => ({ cardapioItemId: `prato-${i}`, nome, preco, porcao, porcoes: 0, linha: 'PrepararEmCasa', categoria: 'Massas', visivel: true, disponivel: true, ordem: i + 1, controlaSaldo: false, arquivado: false, pendencias: [] }))
  const receitas = casos.map(([nome], i) => ({ cardapioItemId: `prato-${i}`, produtoId: i === 0 ? 'produto-0' : null, nome, rendimentoBase: i === 0 ? 2 : 1, rendimentoUnidade: 'Un', linhas: i === 0 ? 2 : 0, custoTotal: i === 0 ? 3.5 : null, custoPorRendimento: i === 0 ? 1.75 : null, baixaAutomatica: false, porcoes: 0 }))
  const insumos = [
    { produtoId: 'farinha', nome: 'Farinha', unidade: 'G', saldo: 1000, custo: 0.01, receitas: 1 },
    { produtoId: 'queijo', nome: 'Queijo', unidade: 'Kg', saldo: 2, custo: 40, receitas: 0 },
    { produtoId: 'caixa', nome: 'Caixa', unidade: 'Un', saldo: 10, custo: 1.5, receitas: 1, embalagem: true },
  ]
  const detalhes = { 'produto-0': [{ insumoId: 'farinha', insumo: 'Farinha', quantidade: 200, unidade: 'G', custo: 2 }, { insumoId: 'caixa', insumo: 'Caixa', quantidade: 1, unidade: 'Un', custo: 1.5 }] }
  return { pratos, receitas, insumos, detalhes, escritas: [], falhaSalvar: false, falhaInsumo: false, portao: null, portaoInsumo: null }
}

async function abrir(navegador, largura, altura, { editar = true, direta = false } = {}) {
  const loja = lojaDeProva()
  const contexto = await navegador.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', hasTouch: largura < 760 })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova', expiraEm: Date.now() + 3600000, empresa: { id: '11111111-1111-4111-8111-111111111111', nome: 'Loja de teste' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })))
  await contexto.route((u) => u.pathname.startsWith('/api/'), async (r) => {
    const caminho = new URL(r.request().url()).pathname, metodo = r.request().method()
    const ok = (data) => r.fulfill({ json: { data } })
    const falha = (status, message) => r.fulfill({ status, json: { error: { message } } })
    if (caminho === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio', 'producao'].map((id) => ({ id, liberado: true })), acoes: { editarCardapio: editar, editarProducao: editar } })
    if (metodo !== 'GET') {
      const corpo = r.request().postDataJSON?.() ?? null
      loja.escritas.push({ metodo, caminho, corpo })
      if (metodo === 'POST' && caminho.endsWith('/producao/insumos')) {
        if (loja.portaoInsumo) await loja.portaoInsumo
        if (loja.falhaInsumo) return falha(400, 'Já existe um insumo com esse nome.')
        loja.insumos.push({ produtoId: 'ins-novo', nome: corpo.nome, unidade: corpo.unidade, saldo: corpo.saldoInicial ?? 0, custo: corpo.custo, receitas: 0 })
        return ok({ produtoId: 'ins-novo' })
      }
      const ligar = caminho.match(/receitas\/pratos\/(prato-\d+)\/ligar$/)
      if (ligar) return ok({ produtoId: `produto-${ligar[1].slice(6)}` })
      const gravar = caminho.match(/^\/api\/produtos\/produto-(\d+)\/composicao$/)
      if (gravar) {
        if (loja.portao) await loja.portao
        if (loja.falhaSalvar) return falha(500, 'Falha de prova ao salvar.')
        const receita = loja.receitas[Number(gravar[1])]
        Object.assign(receita, { produtoId: `produto-${gravar[1]}`, linhas: corpo.linhas.length, rendimentoBase: corpo.rendimentoBase, custoTotal: 1, custoPorRendimento: 1 })
        loja.detalhes[receita.produtoId] = corpo.linhas.map((l) => ({ ...l, insumo: loja.insumos.find((i) => i.produtoId === l.insumoId)?.nome }))
        return ok({})
      }
      erros.push(`escrita inesperada em ${metodo} ${caminho}`)
      return r.abort()
    }
    if (caminho.endsWith('/cardapio/gestao')) return ok(loja.pratos)
    if (caminho.endsWith('/producao/receitas')) return ok(loja.receitas)
    if (caminho.endsWith('/producao/insumos')) return ok(loja.insumos)
    const detalhe = loja.receitas.find((x) => x.produtoId && caminho.endsWith(`/producao/receitas/${x.produtoId}`))
    if (detalhe) return ok({ ...detalhe, unidadeMedidaBase: 'Un', linhas: loja.detalhes[detalhe.produtoId] ?? [] })
    return ok([])
  })
  const pagina = await contexto.newPage()
  pagina.setDefaultTimeout(8000)
  pagina.on('pageerror', (e) => erros.push(e.message))
  const t = telaDe(pagina)
  // `direta`: o endereço de Receitas é a primeira entrada do histórico dentro do Console.
  if (direta) await pagina.goto(`${origem}/#/m/producao/receitas`, { timeout: 90000 })
  else {
    await pagina.goto(`${origem}/#/m/producao/insumos`, { timeout: 90000 })
    await pagina.getByText('Farinha').first().waitFor({ timeout: 60000 })
    await t.ir('#/m/producao/receitas')
  }
  await pagina.locator(LINHAS).nth(casos.length - 1).waitFor({ timeout: 60000 })
  return { contexto, pagina, loja, ...t }
}

const limpo = (texto) => texto.replace(/\s+/g, ' ').trim()
function telaDe(pagina) {
  const pausa = (ms = 350) => pagina.waitForTimeout(ms)
  const linhas = () => pagina.locator('dialog[open] li[data-linha]')
  const botao = (name) => pagina.getByRole('button', { name, exact: true })
  return {
    pausa, linhas, botao,
    ir: async (hash) => { await pagina.evaluate((h) => { location.hash = h }, hash); await pausa(600) },
    voltar: async () => { await pagina.goBack({ timeout: 5000 }).catch(() => {}); await pausa(600) },
    hash: () => pagina.evaluate(() => location.hash),
    janelas: () => pagina.locator('dialog[open]').count(),
    pergunta: () => pagina.getByText('Sair sem salvar?').isVisible(),
    insumo: (i) => linhas().nth(i).getByRole('combobox', { name: /^Insumo/ }),
    quantidade: (i) => linhas().nth(i).getByRole('textbox', { name: 'Quantidade', exact: true }),
    unidade: (i) => linhas().nth(i).getByRole('combobox', { name: 'Unidade', exact: true }),
    quantidades: () => pagina.locator('dialog[open] li[data-linha]').getByRole('textbox', { name: 'Quantidade', exact: true }).evaluateAll((es) => es.map((e) => e.value)),
    rendimento: () => pagina.locator('dialog[open]').getByRole('textbox', { name: /^Rendimento/ }),
    decisao: async () => limpo(await pagina.getByRole('group', { name: 'Decisão da receita' }).innerText()),
    aoVivo: async () => limpo((await pagina.locator('dialog[open] [aria-live="polite"]').allInnerTexts()).join(' ')),
    // O pé preso: a altura dele, o que mora nele e o que está na mesma linha.
    rodape: () => pagina.evaluate(() => {
      const d = document.querySelector('dialog[open]'), grupo = d.querySelector('[aria-label="Decisão da receita"]'), pe = grupo.parentElement
      const botao = (t) => [...d.querySelectorAll('button')].find((b) => b.textContent.trim() === t)
      const rotulo = [...d.querySelectorAll('label')].find((l) => l.textContent.trim().startsWith('Margem desejada'))
      const campo = rotulo.control, proxima = botao('Salvar e montar a próxima')
      const caixa = (e) => e.getBoundingClientRect()
      const p = caixa(pe), n = caixa(grupo.querySelector('dl')), c = caixa(campo), cancelar = caixa(botao('Cancelar')), salvar = caixa(botao('Salvar receita'))
      const antesDoPe = (e) => !pe.contains(e) && Boolean(e.compareDocumentPosition(pe) & Node.DOCUMENT_POSITION_FOLLOWING)
        && Boolean(botao('Mais um insumo').compareDocumentPosition(e) & Node.DOCUMENT_POSITION_FOLLOWING)
      return {
        altura: Math.ceil(p.height), naTela: p.top >= 0 && p.bottom <= innerHeight + 0.5, quatro: grupo.querySelectorAll('dl > div').length,
        margemNoPe: pe.contains(campo), proximaNoPe: Boolean(proxima && pe.contains(proxima)),
        margemNoFimDoCorpo: antesDoPe(campo), proximaNoFimDoCorpo: Boolean(proxima && antesDoPe(proxima)),
        margemNaLinha: Math.abs(caixa(rotulo).top - n.top) <= 4 && c.left >= n.right, campo: Math.round(c.width),
        acoesNaLinha: Math.abs(cancelar.top - salvar.top) <= 1,
        proximaNaLinha: Boolean(proxima) && Math.abs(caixa(proxima).top - salvar.top) <= 1,
      }
    }),
    texto: async () => limpo(await pagina.locator('dialog[open]').first().innerText()),
    focoNaLinha: () => pagina.evaluate(() => { const a = document.activeElement; const li = a?.closest('li[data-linha]'); return li ? `${[...li.parentElement.children].indexOf(li)}:${a.tagName}` : a?.tagName }),
    abrirReceita: async (nome, verbo = 'Montar') => { await botao(`${verbo} receita de ${nome}`).click(); await pagina.getByRole('form', { name: `Receita de ${nome}` }).waitFor(); await linhas().first().waitFor(); await pausa(300) },
    descartar: async () => { await pagina.keyboard.press('Escape'); await botao('Sair').click(); await pausa(500) },
  }
}

async function janelaDeReceita(navegador, largura, altura) {
  const s = await abrir(navegador, largura, altura)
  const { pagina, loja } = s
  const nome = `${largura}`
  await pagina.screenshot({ path: resolve(capturas, `lista-${largura}.png`) })

  // 8: a oferta na lista, só para quem tem irmão, sem aumentar a linha no computador.
  const linhaDe = (n) => pagina.locator(LINHAS).filter({ hasText: n })
  cobrar(await s.botao(`Copiar de 500 g para ${L250}`).count() === 1 && await linhaDe(NHOQUE).getByRole('button', { name: /^Copiar de/ }).count() === 0, `${nome}: oferta de cópia só no tamanho com irmão`)
  const oferta = await s.botao(`Copiar de 500 g para ${L250}`).evaluate((b) => {
    const celula = b.closest('td'), montar = [...celula.querySelectorAll('button')].find((x) => x.getAttribute('aria-label')?.startsWith('Montar receita de ')) /* o botão diz "Montar"; o nome completo é o rótulo */
    const o = b.getBoundingClientRect(), m = montar?.getBoundingClientRect()
    return { coluna: celula.cellIndex, esquerda: Boolean(m) && o.right <= m.left + 0.5, vao: m ? Math.round(m.left - o.right) : null, desvio: m ? Math.round(Math.abs(o.top + o.bottom - m.top - m.bottom) / 2) : null }
  })
  cobrar(oferta.coluna === 4 && oferta.esquerda && oferta.vao <= 24 && oferta.desvio <= 1, `${nome}: oferta em Ações, junto e à esquerda de Montar receita (${JSON.stringify(oferta)})`)
  if (largura < 760) await linhaDe(L250).screenshot({ path: resolve(capturas, `oferta-${largura}.png`) })
  cobrar(await pagina.evaluate(() => document.documentElement.scrollWidth - innerWidth) <= 0 && await pagina.locator(LINHAS).evaluateAll((trs) => trs.every((tr) => tr.getBoundingClientRect().right <= innerWidth + 0.5)), `${nome}: lista com a oferta sem rolagem lateral`)
  if (largura >= 760) {
    const alturas = [await linhaDe(L250).boundingBox(), await linhaDe(NHOQUE).boundingBox()].map((b) => Math.round(b.height))
    cobrar(Math.abs(alturas[0] - alturas[1]) <= 1, `${nome}: a oferta não aumenta a linha (${alturas.join(' e ')})`)
    const montar = [await s.botao(`Montar receita de ${L250}`).boundingBox(), await s.botao(`Montar receita de ${NHOQUE}`).boundingBox()].map((b) => `${Math.round(b.x)}+${Math.round(b.width)}`)
    cobrar(montar[0] === montar[1], `${nome}: Montar receita segue na mesma coluna e largura (${montar.join(' e ')})`)
  }

  // O pé preso: no telefone só os números, Cancelar e Salvar; no computador a margem desejada entra na linha dos números.
  const celular = largura < 760
  const cobrarPe = async (estado) => {
    const pe = await s.rodape()
    const lugar = celular
      ? !pe.margemNoPe && !pe.proximaNoPe && pe.margemNoFimDoCorpo && pe.proximaNoFimDoCorpo
      : pe.margemNoPe && pe.margemNaLinha && pe.campo <= 112 && pe.proximaNoPe && pe.proximaNaLinha
    cobrar(pe.altura <= (celular ? 200 : 170) && pe.naTela && pe.quatro === 4 && pe.acoesNaLinha && lugar, `${nome}: pé ${estado} (${JSON.stringify(pe)})`)
  }

  // 1, 2: linha pronta, foco, sem pergunta quando nada mudou.
  await s.abrirReceita(NHOQUE)
  cobrar(await s.linhas().count() === 1 && await s.focoNaLinha() === '0:SELECT', `${nome}: abre com 1 linha e foco no insumo (${await s.focoNaLinha()})`)
  await cobrarPe('sem custo')
  await s.botao('Cancelar').click(); await s.pausa()
  cobrar(await s.janelas() === 0, `${nome}: cancelar sem alteração fecha direto`)
  await s.abrirReceita(NHOQUE)
  await s.insumo(0).selectOption('farinha'); await s.pausa(150)
  cobrar(await s.focoNaLinha() === '0:SELECT' && await s.unidade(0).inputValue() === 'G', `${nome}: escolher o insumo mantém o foco e a unidade da família (${await s.focoNaLinha()})`)
  const unidades = () => s.unidade(0).locator('option').evaluateAll((os) => os.map((o) => o.value).join(','))
  cobrar(await unidades() === 'G,Kg', `${nome}: só a família na lista (${await unidades()})`)
  await s.insumo(0).selectOption('caixa')
  cobrar(await s.unidade(0).inputValue() === 'Un' && await unidades() === 'Un', `${nome}: unidade por unidade`)
  await s.insumo(0).selectOption('farinha')
  await s.quantidade(0).fill('100'); await s.pausa(150)

  // 5, 6: decisão no rodapé, parte do custo e estoque.
  let decisao = await s.decisao()
  cobrar(['R$ 1,00', 'R$ 20,00', 'R$ 19,00', '95%', '5%', 'só insumos'].every((t) => decisao.toLowerCase().includes(t.toLowerCase())), `${nome}: rodapé com custo, venda, margem e CMV (${decisao})`)
  let texto = await s.texto()
  cobrar(['100% do custo', 'Em estoque: 1.000 g', 'O estoque permite 10 receitas', 'limita: Farinha'].every((t) => texto.includes(t)), `${nome}: parte do custo, saldo e o que limita`)
  const margem = pagina.getByRole('textbox', { name: 'Margem desejada (%)' })
  cobrar(await margem.inputValue() === '', `${nome}: margem desejada começa vazia`)
  await margem.fill('80'); cobrar((await s.aoVivo()).includes('Preço para essa margem: R$ 5,00'), `${nome}: preço que daria 80%, anunciado`)
  await cobrarPe('com o preço da margem')
  if (celular) {
    // Pelo teclado: o último botão do corpo não pode parar atrás do pé preso.
    await margem.focus(); await pagina.keyboard.press('Tab'); await s.pausa(200)
    cobrar(await pagina.evaluate(() => { const c = document.activeElement, r = c.getBoundingClientRect(); return c.textContent.trim() === 'Salvar e montar a próxima' && c.contains(document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)) }), `${nome}: Salvar e montar a próxima em foco fica visível`)
    await pagina.screenshot({ path: resolve(capturas, `fim-${largura}.png`) })
  }
  await margem.fill('100'); cobrar((await s.aoVivo()).includes('Use uma margem de 0 a 99%'), `${nome}: margem fora da faixa avisa`)
  await margem.fill('')
  await s.botao('Mais um insumo').click(); await s.pausa(200)
  cobrar(await s.linhas().count() === 2 && await s.focoNaLinha() === '1:SELECT' && (await s.decisao()).includes('R$ 1,00'), `${nome}: linha nova focada e vazia fora da conta (${await s.focoNaLinha()})`)
  await pagina.screenshot({ path: resolve(capturas, `janela-${largura}.png`) })
  const caixa = await pagina.evaluate(() => { const d = document.querySelector('dialog[open]'); const b = [...d.querySelectorAll('button')].find((x) => x.textContent.trim() === 'Salvar receita').getBoundingClientRect(); const g = d.querySelector('[aria-label="Decisão da receita"]').getBoundingClientRect(); const c = d.querySelector('form').parentElement; return { salvar: Math.round(b.bottom), topo: Math.round(g.top), tela: innerHeight, lateral: c.scrollWidth - c.clientWidth } })
  cobrar(caixa.salvar <= caixa.tela && caixa.topo >= 0 && caixa.lateral <= 0, `${nome}: rodapé na tela e sem rolagem lateral (${JSON.stringify(caixa)})`)

  // 4, 11, 13: a pergunta de descarte por Esc, Cancelar e Voltar.
  await pagina.keyboard.press('Escape'); await s.pausa(200)
  cobrar(await s.pergunta(), `${nome}: Esc com rascunho pergunta`)
  await s.botao('Continuar').click()
  await s.botao('Cancelar').click(); await s.pausa(200)
  cobrar(await s.pergunta() && await s.janelas() === 1, `${nome}: Cancelar faz a mesma pergunta`)
  await s.botao('Continuar').click()
  await s.voltar()
  cobrar(await s.pergunta() && await s.janelas() === 1, `${nome}: Voltar pergunta`)
  await pagina.screenshot({ path: resolve(capturas, `descarte-${largura}.png`) })
  await s.botao('Continuar').click(); await s.pausa(200)
  cobrar(!(await s.pergunta()) && await s.janelas() === 1, `${nome}: Continuar volta à edição`)
  cobrar(await s.quantidade(0).inputValue() === '100', `${nome}: continuar editando mantém o rascunho`)
  // #4071: o Voltar faz o que o Esc faz, e o segundo gesto na pergunta sai.
  await s.voltar(); await s.voltar(); await s.pausa(600)
  cobrar(await s.janelas() === 0 && await s.hash() === '#/m/producao/receitas', `${nome}: segundo Voltar sai e fica em Receitas (${await s.hash()})`)
  await s.abrirReceita(NHOQUE); await s.quantidade(0).fill('100')
  await s.voltar(); await s.botao('Sair').click(); await s.pausa(600)
  cobrar(await s.janelas() === 0 && await s.hash() === '#/m/producao/receitas', `${nome}: descartar fecha e fica em Receitas (${await s.hash()})`)
  await s.voltar()
  cobrar(await s.hash() === '#/m/producao/insumos', `${nome}: mais um Voltar mostra a tela anterior (${await s.hash()})`)

  // 7 e 1: salvar e montar a próxima; falha mantém tudo; a linha vazia não entra.
  await s.ir('#/m/producao/receitas')
  await s.abrirReceita(NHOQUE)
  await s.insumo(0).selectOption('farinha'); await s.quantidade(0).fill('100'); await s.botao('Mais um insumo').click()
  loja.falhaSalvar = true
  await s.botao('Salvar e montar a próxima').click(); await pagina.getByText('Falha de prova ao salvar.').waitFor(); await s.pausa()
  cobrar(await pagina.getByRole('form', { name: `Receita de ${NHOQUE}` }).count() === 1 && await s.linhas().count() === 2 && await s.quantidade(0).inputValue() === '100', `${nome}: falha ao salvar mantém tudo`)
  console.log(`      pé com o aviso de falha: ${(await s.rodape()).altura}px`)
  loja.falhaSalvar = false
  await s.botao('Salvar e montar a próxima').click(); await pagina.getByRole('form', { name: `Receita de ${MOLHO}` }).waitFor(); await s.linhas().first().waitFor(); await s.pausa(500)
  cobrar(await s.janelas() === 1 && await s.linhas().count() === 1 && await s.quantidade(0).inputValue() === '' && await s.focoNaLinha() === '0:SELECT', `${nome}: abre a próxima limpa e com foco (${await s.focoNaLinha()})`)
  const gravadas = loja.escritas.filter((e) => e.caminho.endsWith('/composicao'))
  cobrar(gravadas.at(-1)?.corpo.linhas.length === 1, `${nome}: a linha vazia não entra no salvar`)
  await s.voltar()
  cobrar(await s.janelas() === 0 && await s.hash() === '#/m/producao/receitas', `${nome}: Voltar na próxima limpa só fecha a janela`)
  await s.voltar()
  cobrar(await s.hash() === '#/m/producao/insumos', `${nome}: sem entrada fantasma depois da próxima (${await s.hash()})`)

  // 3: insumo novo dentro da janela.
  await s.ir('#/m/producao/receitas')
  await s.abrirReceita(MOLHO)
  await s.rendimento().fill('3')
  await s.botao('Novo insumo').click()
  const novo = pagina.getByRole('group', { name: 'Novo insumo' })
  await novo.getByRole('textbox', { name: 'Nome do insumo' }).fill('Tomate')
  await novo.getByRole('textbox', { name: 'Preço pago' }).fill('10')
  await novo.getByRole('textbox', { name: 'Quantidade comprada' }).fill('1')
  await novo.getByRole('textbox', { name: 'Tem hoje (opcional)' }).fill('500')
  // Foco pelo teclado: o campo não pode parar atrás do rodapé preso.
  await pagina.keyboard.press('Shift+Tab'); await pagina.keyboard.press('Tab')
  cobrar(await pagina.evaluate(() => { const c = document.activeElement, r = c.getBoundingClientRect(); return c.contains(document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)) }), `${nome}: campo em foco no insumo novo fica visível, fora de trás do rodapé`)
  await pagina.screenshot({ path: resolve(capturas, `insumo-novo-${largura}.png`) })
  // Tela baixa (celular deitado): o rodapé deixa de ficar preso, senão cobre a janela quase inteira.
  const tamanho = pagina.viewportSize()
  await pagina.setViewportSize({ width: 844, height: 390 })
  cobrar(await pagina.evaluate(() => getComputedStyle(document.querySelector('dialog[open] [aria-label="Decisão da receita"]').parentElement).position) === 'static', `${nome}: em tela baixa o rodapé não fica preso sobre a receita`)
  await pagina.setViewportSize(tamanho)
  loja.falhaInsumo = true
  await s.botao('Criar insumo').click(); await pagina.locator('dialog[open]').getByText('Já existe um insumo com esse nome.').waitFor()
  cobrar(await novo.getByRole('textbox', { name: 'Nome do insumo' }).inputValue() === 'Tomate', `${nome}: erro do insumo fica na janela`)
  loja.falhaInsumo = false
  const antes = loja.escritas.filter((e) => e.caminho.endsWith('/composicao')).length
  let criarJa
  loja.portaoInsumo = new Promise((r) => { criarJa = r })
  await novo.getByRole('textbox', { name: 'Tem hoje (opcional)' }).press('Enter'); await s.pausa()
  cobrar(await s.insumo(0).isDisabled(), `${nome}: enquanto cria o insumo, a escolha da linha não muda por baixo`)
  loja.portaoInsumo = null; criarJa(); await novo.waitFor({ state: 'detached' }); await s.pausa()
  const criado = loja.escritas.filter((e) => e.caminho.endsWith('/producao/insumos')).at(-1)?.corpo
  cobrar(criado?.nome === 'Tomate' && criado.unidade === 'G' && criado.custo === 0.01 && criado.saldoInicial === 500, `${nome}: insumo criado com o preço da compra (${JSON.stringify(criado)})`)
  cobrar(await s.insumo(0).inputValue() === 'ins-novo' && await s.rendimento().inputValue() === '3' && loja.escritas.filter((e) => e.caminho.endsWith('/composicao')).length === antes, `${nome}: seleciona o criado, preserva o rascunho e não grava a receita`)
  await s.descartar()

  // 8: copiar pela lista e pela janela.
  const gravacoes = loja.escritas.length
  await s.botao(`Copiar de 500 g para ${L250}`).click(); await s.linhas().nth(1).waitFor(); await s.pausa()
  texto = await s.texto()
  cobrar(JSON.stringify(await s.quantidades()) === '["100","1"]' && await s.rendimento().inputValue() === '2' && texto.includes('Confira a embalagem'), `${nome}: cópia em porções escala, menos a embalagem (${await s.quantidades()})`)
  await pagina.screenshot({ path: resolve(capturas, `copia-${largura}.png`) })
  await pagina.keyboard.press('Escape'); await s.pausa(200)
  cobrar(await s.pergunta() && loja.escritas.length === gravacoes, `${nome}: copiar só preenche o rascunho`)
  await s.botao('Sair').click(); await s.pausa()
  await s.abrirReceita(L250)
  await s.quantidade(0).fill('7')
  await s.botao('Copiar de 500 g').click(); await s.botao('Manter o rascunho').click()
  cobrar(JSON.stringify(await s.quantidades()) === '["7"]', `${nome}: manter o rascunho`)
  await s.botao('Copiar de 500 g').click(); await s.botao('Substituir').click(); await s.linhas().nth(1).waitFor()
  cobrar(JSON.stringify(await s.quantidades()) === '["100","1"]', `${nome}: substituir depois de confirmar`)
  await s.descartar()

  // 11: janela por cima.
  await s.abrirReceita(NHOQUE, 'Editar')
  await s.botao('Buscar receita').click(); await s.pausa()
  cobrar(await s.janelas() === 2, `${nome}: pesquisa por cima`)
  await s.voltar()
  cobrar(await s.janelas() === 1 && await pagina.getByRole('form', { name: `Receita de ${NHOQUE}` }).count() === 1, `${nome}: Voltar fecha só a de cima`)
  await s.voltar()
  cobrar(await s.janelas() === 0 && await s.hash() === '#/m/producao/receitas', `${nome}: o Voltar seguinte fecha a receita`)

  // 12: a vista da lista fica no histórico.
  const busca = pagina.getByRole('searchbox', { name: 'Buscar prato' })
  const ordem = pagina.getByRole('combobox', { name: 'Ordenar por' })
  const marcado = () => pagina.getByRole('radiogroup', { name: 'Filtrar pratos' }).locator('[aria-checked="true"]').innerText()
  const rolagem = () => pagina.evaluate(() => Math.round(Math.max(0, ...[...document.querySelectorAll('*')].filter((e) => e.querySelector('table[aria-label="Receitas por prato"]')).map((e) => e.scrollTop))))
  await pagina.getByRole('radio', { name: /^Sem receita/ }).click(); await busca.fill('prato'); await ordem.selectOption('maiorPreco')
  await s.botao('Montar receita de Prato 05 300 g').scrollIntoViewIfNeeded(); await s.pausa(500)
  const antesDeSair = await rolagem()
  await s.abrirReceita('Prato 05 300 g'); await s.voltar()
  await s.ir('#/m/producao/insumos'); await s.voltar(); await pagina.locator(LINHAS).first().waitFor(); await s.pausa(800)
  const vista = { busca: await busca.inputValue(), ordem: await ordem.inputValue(), filtro: limpo(await marcado()), rolagem: await rolagem(), antes: antesDeSair }
  cobrar(vista.busca === 'prato' && vista.ordem === 'maiorPreco' && vista.filtro.startsWith('Sem receita') && antesDeSair > 0 && Math.abs(vista.rolagem - antesDeSair) <= 2, `${nome}: Voltar traz busca, filtro, ordem e rolagem (${JSON.stringify(vista)})`)
  await s.ir('#/m/producao/insumos'); await s.ir('#/m/producao/receitas'); await pagina.locator(LINHAS).first().waitFor(); await s.pausa()
  cobrar(await busca.inputValue() === '' && await ordem.inputValue() === 'cardapio' && limpo(await marcado()).startsWith('Todas'), `${nome}: entrada nova pelo menu começa limpa`)

  // 14: Voltar com a gravação no ar não fecha, não pergunta nem troca a tela; no fim não sobra entrada fantasma.
  await s.abrirReceita('Prato 06 300 g')
  await s.insumo(0).selectOption('farinha'); await s.quantidade(0).fill('10')
  let soltar
  loja.portao = new Promise((r) => { soltar = r })
  await s.botao('Salvar receita').click(); await s.botao('Salvando…').waitFor()
  for (const vez of ['primeiro', 'segundo']) {
    await s.voltar()
    cobrar(await s.janelas() === 1 && !(await s.pergunta()) && await s.hash() === '#/m/producao/receitas' && await s.botao('Salvando…').count() === 1, `${nome}: ${vez} Voltar durante a gravação mantém a janela`)
  }
  loja.portao = null; soltar()
  await pagina.locator('dialog[open]').waitFor({ state: 'detached' }); await s.pausa(600)
  cobrar(await s.janelas() === 0 && await s.hash() === '#/m/producao/receitas', `${nome}: gravação concluída fecha a janela e fica em Receitas`)
  await s.voltar()
  cobrar(await s.hash() === '#/m/producao/insumos', `${nome}: sem entrada fantasma depois da gravação (${await s.hash()})`)
  await s.contexto.close()
}

export async function executar({ larguras = [], direta = [], consulta = false, comChrome = false }) {
  const navegador = await chromium.launch({ headless: true })
  for (const [largura, altura] of larguras) {
    console.log(`\n== janela da receita ${largura}`)
    try { await janelaDeReceita(navegador, largura, altura) } catch (e) { cobrar(false, `${largura}: ${e.message.split('\n').slice(0, 4).join(' ')}`) }
  }

  // 15: quem entra direto em Receitas não pode ser jogado para fora do Console pelo Voltar da janela.
  for (const [largura, altura] of direta) {
    const nome = `entrada direta ${largura}`
    console.log(`\n== ${nome}`)
    try {
      const s = await abrir(navegador, largura, altura, { direta: true })
      const emReceitas = async () => await s.hash() === '#/m/producao/receitas' && s.pagina.url().startsWith(origem)
      await s.abrirReceita(NHOQUE); await s.voltar()
      cobrar(await s.janelas() === 0 && await emReceitas(), `${nome}: Voltar com a janela limpa só fecha a janela`)
      // Digitar e fechar na mesma tarefa do navegador: o rascunho já precisa estar valendo.
      await s.abrirReceita(NHOQUE)
      await s.pagina.evaluate(() => {
        const janela = document.querySelector('dialog[open]'), campo = janela.querySelector('li[data-linha] input')
        Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(campo, '5')
        campo.dispatchEvent(new Event('input', { bubbles: true }))
        janela.dispatchEvent(new Event('cancel', { cancelable: true }))
      })
      await s.pausa()
      cobrar(await s.pergunta() && await s.janelas() === 1, `${nome}: fechar no mesmo instante da digitação já pergunta`)
      await s.botao('Sair').click(); await s.pausa(600)
      await s.abrirReceita(NHOQUE); await s.quantidade(0).fill('5'); await s.voltar()
      cobrar(await s.pergunta() && await s.janelas() === 1 && await emReceitas(), `${nome}: Voltar com rascunho pergunta`)
      await s.voltar(); await s.pausa(600)
      cobrar(await s.janelas() === 0 && await emReceitas(), `${nome}: segundo Voltar sai e fica em Receitas`)
      await s.abrirReceita(NHOQUE); await s.quantidade(0).fill('5')
      await s.voltar(); await s.botao('Sair').click(); await s.pausa(600)
      cobrar(await s.janelas() === 0 && await emReceitas(), `${nome}: descartar fica em Receitas`)
      await s.contexto.close()
    } catch (e) { cobrar(false, `${nome}: ${e.message.split('\n').slice(0, 4).join(' ')}`) }
  }

  if (consulta) {
    console.log('\n== só consulta')
    try {
      const s = await abrir(navegador, 1366, 768, { editar: false })
      await s.botao(`Ver receita de ${L500}`).click(); await s.pagina.getByText('Rende 2 porções').waitFor()
      const texto = await s.texto()
      cobrar(!texto.includes('Em estoque') && !texto.includes('Novo insumo') && await s.pagina.locator('dialog[open] section').evaluate((e) => ['left', 'start'].includes(getComputedStyle(e).textAlign)), 'consulta: sem saldo nem criação, à esquerda')
      await s.voltar()
      cobrar(await s.janelas() === 0 && await s.hash() === '#/m/producao/receitas', 'consulta: Voltar fecha a janela')
      await s.contexto.close()
    } catch (e) { cobrar(false, `consulta: ${e.message.split('\n').slice(0, 4).join(' ')}`) }
  }
  await navegador.close()

  if (comChrome) {
    // 13: a tecla do navegador. Só vale como medida da regra do Chrome se a tecla realmente navegar.
    console.log('\n== Alt+Seta esquerda no Chrome instalado')
    try {
      const chrome = await chromium.launch({ headless: true, channel: 'chrome' })
      const s = await abrir(chrome, 1366, 768)
      await s.abrirReceita(NHOQUE)
      await s.quantidade(0).fill('5')
      await s.pagina.keyboard.press('Alt+ArrowLeft'); await s.pausa(900)
      if (!(await s.pergunta())) console.log('AVISO Alt+Seta não navegou neste modo: regra do Chrome NÃO medida, só o goBack')
      else {
        await s.botao('Continuar').click(); await s.pagina.keyboard.press('Alt+ArrowLeft'); await s.pausa(900)
        cobrar(await s.pergunta(), 'chrome: segundo Alt+Seta pergunta de novo')
        await s.botao('Sair').click(); await s.pausa(900); await s.pagina.keyboard.press('Alt+ArrowLeft'); await s.pausa(900)
        cobrar(await s.hash() === '#/m/producao/insumos', 'chrome: depois de descartar, Alt+Seta mostra a tela anterior')
        console.log('MEDIDO com Alt+Seta no Chrome')
      }
      await chrome.close()
    } catch (e) { console.log(`AVISO Chrome não medido: ${e.message.split('\n')[0]}`) }
  }

  cobrar(erros.length === 0, `sem erro de página nem escrita inesperada (${erros.slice(0, 3).join(' | ')})`)
  await servidor?.close()
  console.log(falhas.length ? `\n${falhas.length} falha(s)` : '\nProva 3556 (navegador) verde')
  process.exit(falhas.length ? 1 : 0)
}
