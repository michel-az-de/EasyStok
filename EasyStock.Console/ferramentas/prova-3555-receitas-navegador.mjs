/* eslint-disable no-console */
// #3555: a lista de Receitas como tela de backoffice. Console real no modo API com HTTP controlado (sem chamada à
// loja): venda, custo e margem por prato, resumo, filtros, busca, ordem, falha do cardápio e a janela da receita.
// Uso: node ferramentas/rodar-provas.mjs 3555   (sozinha: node ferramentas/prova-3555-receitas-navegador.mjs)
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
const capturas = resolve(pastaConsole, '.build/3555')
mkdirSync(capturas, { recursive: true })

// nome, preço, tamanho, porções, receita (null = sem receita)
const casos = [
  ['Lasanha Bolonhesa Clássica 500 g', 48, '500 g', 0, { rendimentoBase: 6, rendimentoUnidade: 'Un', custoTotal: 72, custoPorRendimento: 12 }],
  ['Ragu de Costela 1,2 kg', 60, '1,2 kg', 0, { rendimentoBase: 3, rendimentoUnidade: 'Kg', custoTotal: 60, custoPorRendimento: 20 }],
  ['Molho Pomodoro 250 ml', 20, '250 ml', 0, { rendimentoBase: 1000, rendimentoUnidade: 'Ml', custoTotal: 20, custoPorRendimento: 0.02, baixaAutomatica: true }],
  ['Nhoque de Batata 500 g', 32, '500 g', 0, { rendimentoBase: 4, rendimentoUnidade: 'Un', custoTotal: null, custoPorRendimento: null }],
  ['Ravioli de Limão Siciliano e Mussarela 500 g', 42, '500 g', 0, null],
  ['Talharim Fresco', 18, '250 g', 3, { rendimentoBase: 8, rendimentoUnidade: 'Un', custoTotal: 80, custoPorRendimento: 10 }],
  ['Caldo de Legumes 500 ml', 22, '500 ml', 0, { rendimentoBase: 5, rendimentoUnidade: 'Kg', custoTotal: 30, custoPorRendimento: 6 }],
  ['Ravioli de Limão Siciliano e Mussarela 250 g', 24, '250 g', 0, null],
]
const pratos = casos.map(([nome, preco, porcao, porcoes], i) => ({ cardapioItemId: `prato-${i}`, nome, preco, porcao, porcoes, linha: 'PrepararEmCasa', categoria: 'Massas', visivel: true, disponivel: true, ordem: i + 1, controlaSaldo: false, arquivado: false, pendencias: [] }))
const receitas = casos.map(([nome, , , porcoes, r], i) => ({ cardapioItemId: `prato-${i}`, produtoId: r ? `produto-${i}` : null, nome, rendimentoBase: 1, rendimentoUnidade: 'Un', linhas: r ? 3 : 0, custoTotal: null, custoPorRendimento: null, baixaAutomatica: false, porcoes, ...r }))
// Por linha: o que precisa aparecer e o que não pode aparecer.
const ESPERADO = [
  [['3 insumos', '6 porções', 'R$ 48,00', 'R$ 96,00/kg', 'R$ 12,00', 'por porção', 'R$ 36,00', '75%'], ['pelo peso']],
  [['R$ 60,00', 'R$ 50,00/kg', 'R$ 24,00', 'pelo peso', 'R$ 36,00', '60%'], ['por porção']],
  [['R$ 20,00', 'R$ 80,00/L', 'R$ 5,00', 'pelo volume', 'R$ 15,00', '75%', 'Baixa insumos ao produzir'], ['pelo peso']],
  [['R$ 32,00', 'Custo incompleto'], ['%']],
  [['R$ 42,00', 'R$ 84,00/kg', 'Sem receita'], ['insumos', '%']],
  [['R$ 18,00', 'menor preço', 'R$ 10,00', 'por porção', 'vários tamanhos'], ['/kg', '%']],
  [['R$ 22,00', 'R$ 44,00/L', 'prato em ml, receita em peso'], ['%']],
  [['R$ 24,00', 'Sem receita'], ['%']],
]
const LINHAS = 'table[aria-label="Receitas por prato"] > tbody > tr'
const falhas = [], erros = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }
const navegador = await chromium.launch({ headless: true })

async function abrir(largura, altura, estado = { cardapioFalha: false }) {
  const contexto = await navegador.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', hasTouch: largura < 760 })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova', expiraEm: Date.now() + 3600000, empresa: { id: '11111111-1111-4111-8111-111111111111', nome: 'Loja de teste' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })))
  await contexto.route((u) => u.pathname.startsWith('/api/'), (r) => {
    const caminho = new URL(r.request().url()).pathname
    const ok = (data) => r.fulfill({ json: { data } })
    if (caminho === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio', 'producao'].map((id) => ({ id, liberado: true })), acoes: { editarCardapio: true, editarProducao: true } })
    if (r.request().method() !== 'GET') { erros.push(`escrita inesperada em ${caminho}`); return r.abort() }
    if (caminho.endsWith('/cardapio/gestao')) return estado.cardapioFalha ? r.fulfill({ status: 500, json: { error: { message: 'Falha de prova no cardápio.' } } }) : ok(pratos)
    if (caminho.endsWith('/producao/receitas')) return estado.receitasFalha ? r.fulfill({ status: 503, json: { error: { message: 'Falha de prova nas receitas.' } } }) : ok(receitas)
    const detalhe = receitas.find((x) => x.produtoId && caminho.endsWith(`/producao/receitas/${x.produtoId}`))
    if (detalhe) return ok({ ...detalhe, unidadeMedidaBase: 'Un', linhas: [] })
    return ok([])
  })
  const pagina = await contexto.newPage()
  pagina.setDefaultTimeout(15000)
  pagina.on('pageerror', (e) => erros.push(e.message))
  await pagina.goto(`${origem}/#/m/producao/receitas`, { timeout: 90000 })
  await pagina.locator(LINHAS).nth(receitas.length - 1).waitFor({ timeout: 60000 })
  await pagina.waitForTimeout(600)
  return { contexto, pagina, estado }
}

const limpo = (texto) => texto.replace(/\s+/g, ' ').trim()
const textos = async (pagina) => (await pagina.locator(LINHAS).allInnerTexts()).map(limpo)
const lateral = (pagina) => pagina.evaluate((seletor) => {
  const aba = document.querySelector(seletor).closest('[class*="_aba_"]')
  const fora = [...aba.querySelectorAll('*')].filter((e) => {
    const r = e.getBoundingClientRect(), s = getComputedStyle(e)
    return r.width > 1 && s.clipPath === 'none' && !e.closest('thead, dialog') && (r.right > innerWidth + 0.5 || r.left < -0.5)
  }).length
  return { fora, pagina: document.documentElement.scrollWidth - innerWidth, aba: aba.scrollWidth - aba.clientWidth }
}, LINHAS)

for (const [largura, altura] of [[390, 844], [1366, 768], [1912, 914]]) {
  const nome = `receitas ${largura}`
  console.log(`\n== ${nome}`)
  const { contexto, pagina } = await abrir(largura, altura)
  await pagina.screenshot({ path: resolve(capturas, `lista-${largura}.png`) })

  const colunas = (await pagina.locator('table[aria-label="Receitas por prato"] th').allTextContents()).map(limpo)
  cobrar(JSON.stringify(colunas) === JSON.stringify(['Prato', 'Venda', 'Custo', 'Margem (só insumos)', 'Ações']), `${nome}: as cinco colunas (${colunas.join(', ')})`)
  const linhas = await textos(pagina)
  ESPERADO.forEach(([tem, naoTem], i) => {
    const faltam = tem.filter((t) => !linhas[i].includes(t)), sobram = naoTem.filter((t) => linhas[i].includes(t))
    cobrar(faltam.length === 0 && sobram.length === 0, `${nome}: ${casos[i][0]}${faltam.length || sobram.length ? ` (falta ${faltam.join(', ')}; sobra ${sobram.join(', ')}; veio "${linhas[i]}")` : ''}`)
  })
  const resumo = limpo(await pagina.getByRole('region', { name: 'Resumo das receitas' }).textContent())
  for (const t of ['Com receita 6 de 8', 'Custo fechado 4', 'Incompletos 2', 'Margem média 70%', 'Menor margem 60% Ragu de Costela 1,2 kg']) cobrar(resumo.includes(t), `${nome}: resumo com "${t}"`)
  cobrar(limpo(await pagina.locator('[class*="_comContagem_"]').innerText()).includes('7 receitas-base cobrem os 8 pratos.'), `${nome}: receitas-base na descrição`)

  const alinhados = await pagina.locator(`${LINHAS} > td[class*="_numero_"]`).evaluateAll((tds) => tds.every((td) => getComputedStyle(td).fontVariantNumeric.includes('tabular-nums')))
  cobrar(alinhados, `${nome}: números com algarismos tabulares`)
  if (largura >= 760) cobrar(await pagina.locator(`${LINHAS} > td[class*="_numero_"]`).evaluateAll((tds) => tds.every((td) => getComputedStyle(td).textAlign === 'right')), `${nome}: números à direita`)
  const l = await lateral(pagina)
  cobrar(l.fora === 0 && l.pagina <= 0 && l.aba <= 0, `${nome}: sem rolagem horizontal (${JSON.stringify(l)})`)
  if (largura === 1912) cobrar(new Set(await pagina.locator(LINHAS).evaluateAll((trs) => trs.map((t) => Math.round(t.getBoundingClientRect().left)))).size === 2, `${nome}: duas colunas`)

  // Filtros com contagem, busca sem acento, vazio com saída e ordem.
  const grupo = pagina.getByRole('radiogroup', { name: 'Filtrar pratos' })
  const fichas = (await grupo.getByRole('radio').allTextContents()).map(limpo)
  cobrar(JSON.stringify(fichas) === JSON.stringify(['Todas 8', 'Sem receita 2', 'Custo incompleto 2', 'Com custo 4']), `${nome}: filtros com contagem (${fichas.join(' | ')})`)
  await grupo.getByRole('radio', { name: 'Sem receita 2' }).click()
  cobrar((await textos(pagina)).length === 2 && (await textos(pagina)).every((t) => t.includes('Sem receita')), `${nome}: filtro Sem receita`)
  await grupo.getByRole('radio', { name: 'Custo incompleto 2' }).click()
  cobrar((await textos(pagina)).length === 2, `${nome}: filtro Custo incompleto`)
  const busca = pagina.getByRole('searchbox', { name: 'Buscar prato' })
  await busca.fill('limao')
  cobrar((await pagina.locator(LINHAS).count()) === 0 && await pagina.getByText('Nenhum prato com essa busca ou filtro.').isVisible(), `${nome}: busca e filtro sem resultado avisam`)
  await pagina.getByRole('button', { name: 'Limpar busca e filtro' }).click()
  cobrar((await pagina.locator(LINHAS).count()) === 8 && (await busca.inputValue()) === '', `${nome}: limpar volta aos 8`)
  await busca.fill('limao')
  cobrar((await textos(pagina)).length === 2, `${nome}: busca sem acento acha os 2`)
  await pagina.getByRole('button', { name: /^Custo fechado/ }).click()
  cobrar((await textos(pagina)).length === 4 && (await busca.inputValue()) === '', `${nome}: o resumo aplica o filtro e limpa a busca`)
  const ordem = pagina.getByRole('combobox', { name: 'Ordenar por' })
  await grupo.getByRole('radio', { name: 'Todas 8' }).click()
  await ordem.selectOption('maiorPreco')
  cobrar((await textos(pagina))[0].startsWith('Ragu de Costela'), `${nome}: maior preço primeiro`)
  await ordem.selectOption('cardapio')
  await pagina.getByRole('button', { name: /^Menor margem/ }).click()
  cobrar((await ordem.inputValue()) === 'menorMargem' && (await textos(pagina))[0].startsWith('Ragu de Costela'), `${nome}: menor margem pelo resumo`)

  // Uma janela só, fora da tabela, com o texto à esquerda.
  const botao = pagina.getByRole('button', { name: `Editar receita de ${casos[0][0]}`, exact: true })
  cobrar((await botao.getAttribute('aria-haspopup')) === 'dialog', `${nome}: o botão anuncia a janela`)
  await botao.click()
  await pagina.getByRole('form', { name: `Receita de ${casos[0][0]}` }).waitFor()
  const janela = await pagina.locator('dialog[open]').evaluateAll((ds) => ds.map((d) => ({ naTabela: !!d.closest('table'), alinhamento: getComputedStyle(d.querySelector('form')).textAlign })))
  cobrar(janela.length === 1 && !janela[0].naTabela && ['left', 'start'].includes(janela[0].alinhamento), `${nome}: janela fora da tabela e à esquerda (${JSON.stringify(janela)})`)
  await pagina.screenshot({ path: resolve(capturas, `janela-${largura}.png`) })
  await contexto.close()
}

console.log('\n== cardápio fora do ar')
{
  const { contexto, pagina, estado } = await abrir(1366, 768, { cardapioFalha: true })
  const aviso = pagina.getByRole('alert').filter({ hasText: 'Preço e tamanho dos pratos não carregaram' })
  await aviso.waitFor()
  let linhas = await textos(pagina)
  cobrar(linhas.length === 8 && linhas.every((t) => !/\/(kg|L)\b/.test(t)) && linhas[4].includes('- Sem receita'), `falha: a lista segue com "-" na venda ("${linhas[4]}")`)
  cobrar(linhas[0].includes('R$ 12,00') && linhas[1].includes('sem os dados do cardápio'), 'falha: o custo por porção fica; o de peso explica')
  await pagina.screenshot({ path: resolve(capturas, 'falha-cardapio-1366.png') })
  estado.cardapioFalha = false
  await aviso.getByRole('button', { name: 'Tentar de novo' }).click()
  await aviso.waitFor({ state: 'detached' })
  linhas = await textos(pagina)
  cobrar(linhas[0].includes('R$ 48,00'), 'falha: tentar de novo traz o preço')
  await contexto.close()
}

console.log('\n== Atualizar')
{
  const { contexto, pagina, estado } = await abrir(1366, 768)
  const atualizar = pagina.getByRole('button', { name: 'Atualizar', exact: true })
  // O preço mudou em outra janela: Atualizar relê o cardápio junto das receitas.
  const antigo = pratos[0].preco
  pratos[0].preco = 50
  await atualizar.click()
  // Espera a releitura chegar à lista, e não um prazo fixo.
  let relida = ''
  for (const fim = Date.now() + 5000; !relida.includes('R$ 50,00') && Date.now() < fim; await pagina.waitForTimeout(50)) relida = (await textos(pagina))[0] ?? ''
  cobrar(relida.includes('R$ 50,00'), 'Atualizar em Receitas relê o preço do cardápio')
  pratos[0].preco = antigo

  await pagina.goto(`${origem}/#/m/producao/calculadora`)
  const quantidade = pagina.getByLabel('Quantidade desejada', { exact: true })
  await quantidade.fill('7')
  estado.receitasFalha = true
  await atualizar.click()
  const aviso = pagina.getByRole('alert').filter({ hasText: 'Falha de prova nas receitas.' })
  await aviso.waitFor()
  const digitado = await quantidade.inputValue({ timeout: 2000 }).catch(() => null)
  cobrar(digitado === '7', `calculadora: a falha no Atualizar não apaga o digitado (${digitado})`)
  if (digitado !== null) {
    estado.receitasFalha = false
    await aviso.getByRole('button', { name: 'Tentar de novo' }).click()
    await aviso.waitFor({ state: 'detached' })
    cobrar((await quantidade.inputValue()) === '7', 'calculadora: tentar de novo tira o aviso e mantém o digitado')
  }
  await contexto.close()
}

cobrar(erros.length === 0, `sem erro de página nem escrita (${erros.slice(0, 3).join(' | ')})`)
await navegador.close()
await servidor?.close()
console.log(falhas.length ? `\n${falhas.length} falha(s)` : '\nProva 3555 verde')
process.exit(falhas.length ? 1 : 0)
