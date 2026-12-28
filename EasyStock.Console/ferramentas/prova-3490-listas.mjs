/* eslint-disable no-console */
// #3490 (densidade, listas): Pedidos, Leads e clientes, Itens do cardápio, Receitas e Perdas com linha de até 52 px na
// mesa larga e primeiro dado até y=260 em 1366 x 700, sem rolagem de lado, sem encolher alvo de toque nem fonte.
// Esses painéis só montam no modo API: aqui o CSS real (os módulos servidos pelo Vite) veste uma réplica da marcação,
// com dados fictícios; as asserções de texto no fim cobram que as telas seguem usando as classes medidas.
// Uso: node ferramentas/prova-3490-listas.mjs
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
process.env.VITE_FONTE_DADOS = 'demonstracao'
const { createServer } = await import('vite')
const raiz = fileURLToPath(new URL('..', import.meta.url))
// A faixa de Pedidos é o componente de verdade: este módulo virtual a monta na réplica, com o mesmo React da página.
const FAIXA = 'virtual:faixa-3490'
const faixaReal = {
  name: 'faixa-3490',
  resolveId: (id) => (id.endsWith(FAIXA) ? `\0${FAIXA}` : null),
  load: (id) => (id === `\0${FAIXA}` ? `import { createElement } from 'react'
import { createRoot } from 'react-dom/client'
import { FaixaDePedidos } from '/src/features/gestao/cadastros/FaixaDePedidos.jsx'
export const montarFaixa = (no, props) => createRoot(no).render(createElement(FaixaDePedidos, props))` : null),
}
// Cache de dependências próprio (mesmo padrão da prova-3265): o padrão node_modules/.vite é dividido com as provas vizinhas e o otimizador corre.
const servidor = await createServer({ root: raiz, logLevel: 'error', cacheDir: resolve(raiz, '.build/prova-3490-listas/.cache-vite'), plugins: [faixaReal], server: { host: '127.0.0.1', port: 5890, strictPort: false } })
await servidor.listen()
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const navegador = await chromium.launch({ headless: true })
const falhas = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }

async function montar(tela) {
  // Os módulos da tela entram antes dos da base: a regra tem de valer em qualquer ordem de carga.
  const css = async (caminho) => (await import(/* @vite-ignore */ `/src/${caminho}.module.css`)).default
  const g = 'features/gestao'
  const ped = await css(`${g}/cadastros/pedidos`), cad = await css(`${g}/cadastros/cadastros`)
  const card = await css(`${g}/cardapio/gestaoCardapio`), barra = await css('componentes/BarraDeFiltros'), aba = await css(`${g}/cardapio/abaCardapio`)
  const tab = await css(`${g}/producao/tabelaProducao`), prod = await css(`${g}/producao/producao`), passos = await css(`${g}/producao/checklistConfiguracao`)
  const botao = await css('componentes/Botao'), campo = await css('componentes/Campo'), combo = await css('componentes/Combobox'), abas = await css('componentes/BarraDeAbas'), soIcone = await css('componentes/BotaoIcone')
  const vezes = (n, f) => Array.from({ length: n }, (_, i) => f(i)).join('')
  const btn = (t, extra = '') => `<button type="button" class="${botao.botao} ${extra}">${t}</button>`
  const texto = (r, v) => `<div class="${campo.campo}"><label class="${campo.rotulo}">${r}</label><input class="${campo.controle}" value="${v}"></div>`
  const busca = (r) => `<div class="${campo.campo}"><label class="${campo.rotulo}">${r}</label><input class="${campo.controle}" data-lupa placeholder="Nº, nome ou telefone"></div>`
  const icone = (s) => `<button type="button" class="${soIcone.botaoIcone}" style="min-width:var(--toque);min-height:var(--toque)">${s}</button>`
  const lista = (r, v) => `<div class="${combo.campo}"><label class="${combo.rotulo}">${r}</label><div class="${combo.controle}"><input value="${v}"></div></div>`
  const topo = (t, d, b) => `<header class="${cad.cabecalho}"><div><h2>${t}</h2><p>${d}</p></div>${btn(b, botao.primario)}</header>`
  // Como na tela: só o passo ativo aparece.
  const checklist = `<nav class="${passos.checklist}"><p class="${passos.titulo}">Configuração inicial</p><ol class="${passos.passos}">${vezes(2, (i) => `<li class="${passos.passo} ${i ? '' : passos.ativo}"><span class="${passos.marca}">${i + 1}</span><span class="${passos.texto}"><a href="#x" class="${passos.link}">Montar receitas</a><span class="${passos.detalhe}">1 de 43 pratos com receita</span></span></li>`)}</ol></nav>`
  const telas = {
    // Polimento: o título subiu para a barra da moldura, os filtros são a BarraDeFiltros e Atualizar virou ícone do topo.
    pedidos: () => `<section class="${cad.painel}"><div class="${cad.superficie} ${ped.superficie}">
      <div class="${barra.barra}" data-filtros>${busca('Buscar pedido')}${lista('Feito em', 'Qualquer data')}${lista('Entrega', 'Qualquer dia')}${lista('Situação', 'Todas')}${lista('Ordem', 'Mais recentes')}</div>
      <div id="faixa-real"></div>
      <div class="${cad.lista} ${ped.tabela}"><table><thead><tr>${['Pedido', 'Cliente', 'Itens', 'Situação', 'Entrega', 'Total', ''].map((t) => `<th>${t}</th>`).join('')}</tr></thead><tbody>${vezes(12, () => {
        const primeira = `<span class="${ped.primeiraCompra}">1ª compra</span>`, situacao = '<span>Aguardando pagamento</span><span>Atrasado</span><small>há 40 dias</small>'
        return `<tr class="${cad.clicavel}"><td><strong>Nº 001 de 17/11</strong><small>12:23 · Site</small><span class="${ped.soCelular}"><small class="${ped.cliente}">Pessoa Fictícia${primeira}</small><small class="${ped.situacao}">${situacao}</small><small>Entrega: 17/11, 14h00</small></span></td><td><span class="${ped.cliente}"><span>Pessoa Fictícia</span>${primeira}</span><small>(11) 90000-0000</small></td><td><span class="${ped.itensDaLinha}"><span>2× Lasanha 600 g</span></span></td><td><span class="${ped.situacao}">${situacao}</span></td><td class="${ped.entrega}">17/11, 14h00</td><td class="${ped.valor}"><span>R$ 88,00</span><small class="${ped.falta}">Falta R$ 88,00</small></td><td><div class="${ped.acoes}">${icone('⋮')}${icone('›')}</div></td></tr>`
      })}</tbody></table></div></div></section>`,
    clientes: () => `<section class="${cad.painel}"><div class="${cad.superficie}">
      <div class="${cad.topoDasAbas}"><nav class="${abas.barra} ${cad.abasDaTela}"><div class="${abas.trilho}" role="tablist">${['Todos', 'Sem pedido', 'Clientes', 'Recompra', 'Sem cadastro'].map((t) => `<button role="tab" class="${abas.aba}"><span>${t}</span></button>`).join('')}</div></nav></div>
      <div class="${cad.conteudo}"><div class="${barra.barra}" data-filtros>${busca('Buscar')}${lista('Situação', 'Todas')}${lista('Ordem', 'Nome (A a Z)')}</div>
      <div class="${cad.lista}"><table class="${cad.fichas} ${cad.comRelacao}"><thead><tr>${['Nome', 'Estágio', 'Gasto', 'Última compra', 'Sinais', ''].map((t, i) => `<th>${i ? t : `<button class="${cad.ordenar}">Nome</button>`}</th>`).join('')}</tr></thead><tbody>${vezes(12, () => `<tr class="${cad.clicavel}"><td><div class="${cad.identidade}"><span class="${cad.fotoDaLinha}"><i style="display:block;width:40px;height:40px"></i></span><div><span class="${cad.nomeDaLinha}"><button class="${cad.nomeFicha}">Pessoa Fictícia</button></span><span class="${cad.corridos}"><small>1 compra</small><small class="${cad.contatoMovel}">(11) 90000-0000</small></span></div></div></td><td><div class="${cad.estagio}"><strong>Primeira compra</strong><span class="${cad.passos}"><i></i><i></i><i></i><i></i></span></div></td><td><div class="${cad.gasto}"><strong>R$ 65</strong><span class="${cad.trilhoGasto}"><i></i></span><span class="${cad.corridos}"><small>6% da carteira</small><small>ticket R$ 65</small></span></div></td><td><div class="${cad.gasto}"><strong>há 44 dias</strong></div></td><td><div class="${cad.sinais}"><span class="${cad.traco}"></span></div></td><td><div class="${cad.acoes}"><button type="button" class="${botao.botao}"><i style="display:block;width:20px;height:20px"></i><span class="${cad.rotuloDoPedido}">Novo pedido</span></button></div></td></tr>`)}</tbody></table></div></div></div></section>`,
    cardapio: () => `<div class="${card.aba}">${/* Polimento: busca e categoria na BarraDeFiltros; Novo prato e ajuda subiram para o topo. */''}<div class="${barra.barra} ${card.barraItens}" data-filtros><div class="${campo.campo}"><label class="${campo.rotulo}">Buscar prato</label><input class="${campo.controle}" data-lupa placeholder="Buscar prato, categoria ou porção"></div><div class="${campo.campo}"><label class="${campo.rotulo}">Categoria</label><select class="${campo.controle}"><option>Todas (43)</option></select></div>
      <div class="${card.linhaFiltros}"><fieldset class="${card.filtros}" style="flex-wrap:wrap">${/* os filtros quebram linha na tela real; a 3540 mede no navegador */''}${['Todos 43', 'Disponíveis hoje 43', 'Fora de hoje 0', 'Sem foto 43'].map((t) => `<button class="${card.filtro}">${t}</button>`).join('')}</fieldset><div class="${card.contador}"><output>43 de 43 pratos</output></div></div></div>
      <div class="${card.tabela}"><div class="${card.colunas}"><span class="${card.colunaPrato}">Prato</span><span>Preço</span><span>Hoje</span><span>No site</span><span>Pendência</span><span>Ações</span></div><ol class="${card.lista}">${vezes(12, () => `<li class="${card.prato}"><div class="${card.cabecalhoPrato}"><button class="${card.abrirFoto}"></button><div class="${card.resumo}"><h3 class="${card.nome}">Ravioli de limão 500 g</h3><p class="${card.detalhe}">Massas recheadas · Preparar em casa</p></div><div class="${card.valor}"><span class="${card.preco}">R$ 42,00</span><div class="${card.interruptores}"><label class="${card.hoje} ${card.chaveHoje}"><input type="checkbox" checked><span class="${card.rotuloChave}">Hoje</span></label><label class="${card.hoje} ${card.chaveSite}"><input type="checkbox" checked><span class="${card.rotuloChave}">No site</span></label></div></div></div><div class="${card.pendencia}"><span class="${card.rotuloPendencia}">Sem foto</span></div><div class="${card.rodapePrato}">${btn('✎')}${btn('⋮')}</div></li>`)}</ol></div></div>`,
    receitas: () => {
      const resumo = [['Com receita', '41 de 43'], ['Custo fechado', '40'], ['Incompletos', '1'], ['Margem média', '70%'], ['Menor margem', '60%']]
        .map(([r, v]) => `<button type="button"><span class="${tab.resumoRotulo}">${r}</span> <span class="${tab.resumoValor}">${v}</span> <span class="${tab.resumoDica}">Ravioli de limão</span></button>`).join('')
      const filtros = `<div class="${tab.filtros}"><div class="${barra.barra} ${tab.campos}" data-filtros>${busca('Buscar prato')}<div class="${campo.campo}"><label class="${campo.rotulo}">Ordenar por</label><select class="${campo.controle}"><option>Cardápio</option></select></div></div><div class="${tab.escolhas}" role="radiogroup">${['Todas 43', 'Sem receita 2', 'Custo incompleto 1', 'Com custo 40'].map((t) => btn(t)).join('')}</div></div>`
      const numero = (classe, v) => `<td class="${tab.numero} ${tab.metrica} ${classe}"><span><span class="${tab.valor}">${v}</span><span class="${tab.porBase}">por porção</span></span></td>`
      const linhas = vezes(12, () => `<tr><td class="${tab.prato}"><span class="${tab.nome}">Ravioli de limão 500 g</span><span class="${tab.apoio} ${tab.detalhe}">3 insumos</span><span class="${tab.apoio} ${tab.detalhe} ${tab.rende}">4 porções</span></td>${numero(tab.venda, 'R$ 42,00')}${numero(tab.custo, 'R$ 12,00')}${numero('', 'R$ 30,00')}<td class="${tab.colunaAcoes}"><div class="${tab.acoes}">${icone('✎')}${icone('⋮')}</div></td></tr>`)
      return `${checklist}<div class="${aba.aba}"><div class="${tab.painel}"><div class="${tab.faixaDoResumo}"><section class="${tab.resumo}" aria-label="Resumo das receitas">${resumo}</section><p class="${aba.descricao} ${aba.comContagem} ${tab.soLeitor}"><strong class="${tab.soLeitor}">41 de 43 pratos com receita. </strong></p></div>${filtros}<div class="${tab.moldura} ${tab.solta} ${tab.receitas}"><table class="${tab.tabela} ${tab.cabecaDiscreta}"><thead><tr><th>Prato</th><th class="${tab.numero}">Venda</th><th class="${tab.numero}">Custo</th><th class="${tab.numero}">Margem <span class="${tab.soInsumos}">(só insumos)</span></th><th class="${tab.colunaAcoes}">Ações</th></tr></thead><tbody>${linhas}</tbody></table></div></div></div>`
    },
    perdas: () => `${checklist}<div class="${aba.aba}"><ul class="${aba.lista} ${prod.listaDasPerdas}">${vezes(12, () => `<li class="${aba.linha}"><div class="${aba.resumo}"><span class="${aba.nome}">Molho pesto 200 ml</span><span class="${aba.detalhe}">LOT-0001 · 6 · venceu em 19/10 · R$ 31,80</span></div><div class="${aba.acoes}">${btn('Lançar perda do lote')}</div></li>`)}</ul></div>`,
  }
  const W = window.innerWidth, esquerda = W > 759 ? 312 : 12, direita = W > 759 ? 20 : 12
  // 52 px é a barra da moldura, com o título da tela, acima do painel.
  document.body.innerHTML = `<main style="position:absolute;top:52px;left:${esquerda}px;width:${W - esquerda - direita}px">${telas[tela]()}</main>`
  if (tela !== 'pedidos') return
  const { montarFaixa } = await import(/* @vite-ignore */ '/@id/__x00__virtual:faixa-3490')
  const resumo = { pedidos: 42, vendido: 1180, vendas: 21, ticketMedio: 56.19, aReceber: { valor: 556.8, pedidos: 17 }, cancelados: { valor: 848.8, pedidos: 17 }, aguardandoPagamento: 4, aguardandoAprovacao: 1, atrasados: 19, emAndamento: 16, primeiraCompra: 19, recompra: 1, maisVendidos: [{ nome: 'lasanha bolonhesa 600 g', quantidade: 13 }, { nome: 'talharim fresco 500 g', quantidade: 3 }] }
  montarFaixa(document.getElementById('faixa-real'), { resumo, recorte: 'Em todo o período', periodo: 'tudo', situacao: '', aoFiltrar() {}, aoTentar() {} })
}

function lerFaixa() {
  const faixa = document.querySelector('[aria-label="Indicadores dos pedidos"]')
  const resumo = faixa.querySelector('summary')
  const visivel = (e) => e.getBoundingClientRect().height > 0
  return {
    aberta: faixa.querySelector('details').open,
    soltas: [...faixa.querySelectorAll(':scope > :not(details)')].filter(visivel).length,
    dica: [...faixa.querySelectorAll('button[aria-label="Como estes números são contados"]')].filter(visivel).length === 1,
    texto: resumo.textContent.replace(/\s+/g, ' '),
    altura: Math.round(resumo.getBoundingClientRect().height),
    grupos: [...faixa.querySelectorAll('h3')].filter((e) => e.checkVisibility()).length,
  }
}

function medir() {
  const main = document.querySelector('main')
  const caixa = (e) => e.getBoundingClientRect()
  const linhas = [...main.querySelectorAll(main.querySelector('tbody tr') ? 'tbody tr' : 'ol[class*="lista"] > li, ul[class*="lista"] > li')].map((e) => Math.round(caixa(e).height)).sort((a, b) => a - b)
  const alvos = [...main.querySelectorAll('button[class*="botao"], input:not([type="checkbox"]), select, button[class*="aba"], button[class*="abrirFoto"], label[class*="hoje"], a[class*="link"]')].filter((e) => caixa(e).height > 0)
  const textos = [...main.querySelectorAll('*')].filter((e) => caixa(e).height > 0 && [...e.childNodes].some((n) => n.nodeType === 3 && n.textContent.trim()))
  const sonda = main.appendChild(document.createElement('span')); sonda.style.fontSize = 'var(--t-micro)'
  const micro = parseFloat(getComputedStyle(sonda).fontSize); sonda.remove()
  return {
    linha: linhas[linhas.length >> 1], n: linhas.length,
    primeiro: Math.round(caixa(main.querySelector('tbody tr') ?? main.querySelector('li:not([class*="passo"]), article')).top),
    sobra: Math.max(main.scrollWidth - main.clientWidth, document.documentElement.scrollWidth - document.documentElement.clientWidth),
    // Na barra de filtros o alvo é a casca inteira: o rótulo de dentro também abre o campo.
    alvo: Math.round(Math.min(...alvos.map((e) => caixa(e.closest('[data-filtros] [class*="_campo_"]') ?? e).height))),
    fonte: Math.min(...textos.map((e) => parseFloat(getComputedStyle(e).fontSize))), micro,
    nome: Math.round(main.querySelector('button[class*="nomeFicha"]')?.getBoundingClientRect().height ?? 0),
  }
}

async function abrir(largura, altura, tela) {
  const p = await navegador.newPage({ viewport: { width: largura, height: altura } })
  const ruins = []
  p.on('response', (r) => { if (r.status() >= 400) ruins.push(`${r.status()} ${r.url().split('?')[0]}`) })
  await p.goto(`${origem}/#/`, { timeout: 120000 })
  try {
    await p.locator('#conteudo-principal').waitFor({ timeout: 90000 })
  } catch (e) {
    // No console, e não em e.message: o Node imprime o stack, que guarda a mensagem do instante em que o erro nasceu.
    console.error(`respostas >= 400 (${ruins.length}): ${ruins.slice(0, 12).join(' | ') || 'nenhuma'}`)
    throw e
  }
  await p.waitForTimeout(500)
  await p.evaluate(montar, tela)
  await p.waitForTimeout(500)
  return p
}

// Tela baixa (até 760 px): recolhida numa linha com os números e o recorte; um clique abre os quatro grupos.
async function cobrarRecolhida(p, largura) {
  const onde = `pedidos a ${largura}x700`
  const f = await p.evaluate(lerFaixa)
  cobrar(!f.aberta && f.grupos === 0, `${onde}: faixa recolhida por padrão`)
  cobrar(f.soltas === 0, `${onde}: recolhida, sem linha própria para o recorte (${f.soltas} solta(s))`)
  cobrar(/vendido.*a receber.*19 atrasados.*Em todo o período · 42 pedidos.*Ver tudo/.test(f.texto), `${onde}: números e recorte na linha do resumo`)
  cobrar(f.altura >= (largura <= 759 ? 48 : 36), `${onde}: linha do resumo com ${f.altura} px de alvo`)
  if (largura >= 1366) cobrar(f.altura <= 48, `${onde}: resumo numa linha só (${f.altura} px)`)
  if (f.altura === 0) return cobrar(false, `${onde}: sem linha do resumo para abrir a faixa`)
  await p.locator('summary', { hasText: 'Indicadores' }).click()
  await p.waitForTimeout(200)
  const depois = await p.evaluate(lerFaixa)
  cobrar(depois.aberta && depois.grupos === 4 && depois.soltas === 1 && depois.dica, `${onde}: um clique abre os grupos, o recorte e a dica da conta`)
}

try {
  for (const largura of [1912, 1366, 1024, 390]) {
    for (const tela of ['pedidos', 'clientes', 'cardapio', 'receitas', 'perdas']) {
      const p = await abrir(largura, 700, tela)
      const m = await p.evaluate(medir)
      const onde = `${tela} a ${largura}`
      cobrar(m.sobra <= 0, `${onde}: sem rolagem de lado (sobra ${m.sobra} px)`)
      cobrar(m.n === 12, `${onde}: as 12 linhas na tela (${m.n})`)
      cobrar(m.alvo >= (largura <= 759 ? 48 : 36), `${onde}: menor alvo ${m.alvo} px`)
      cobrar(m.fonte >= m.micro - 0.01, `${onde}: menor fonte ${m.fonte} px (mínimo ${m.micro})`)
      if (largura === 1912) cobrar(m.linha <= 53, `${onde}: linha mediana de ${m.linha} px (teto 53; era 52 com --toque 40)`)
      if (largura === 1366) cobrar(m.primeiro <= 266, `${onde}x700: primeiro dado em y=${m.primeiro} (teto 266; era 260 com --toque 40)`)
      if (tela === 'clientes') cobrar(m.nome >= 20, `${onde}: o nome (botão da ficha) não encolhe: ${m.nome} px (antes 20)`)
      if (tela === 'pedidos') await cobrarRecolhida(p, largura)
      await p.close()
    }
  }
  // Com folga, aberta na mesa; no celular, recolhida com o recorte na própria linha.
  for (const [largura, altura, aberta, soltas] of [[1912, 914, true, 1], [1366, 761, true, 1], [390, 844, false, 0]]) {
    const p = await abrir(largura, altura, 'pedidos')
    const f = await p.evaluate(lerFaixa)
    cobrar(f.aberta === aberta && f.soltas === soltas && f.dica === aberta, `pedidos a ${largura}x${altura}: ${aberta ? 'aberta, com o recorte e a dica numa linha' : 'recolhida, com o recorte no resumo'} (${f.soltas} linha(s) solta(s))`)
    await p.close()
  }
  // Os botões do cabeçalho (Categorias) mantêm o respiro próprio quando quebram: a regra do título não os alcança.
  const p = await abrir(390, 844, 'perdas')
  const vao = await p.evaluate(async () => {
    const css = (await import('/src/features/gestao/cadastros/cadastros.module.css')).default
    document.body.innerHTML = `<header class="${css.cabecalho}"><div><h2>Título</h2></div><div class="${css.acoes}"><button>Nova</button></div></header>`
    return getComputedStyle(document.querySelector('header > div + div')).rowGap
  })
  cobrar(vao === '8px', `cabeçalho: ações com vão vertical de ${vao}`)
  await p.close()
} finally {
  await navegador.close()
  await servidor.close()
}
const fonte = (caminho) => readFileSync(new URL(`../src/features/gestao/${caminho}`, import.meta.url), 'utf8')
cobrar(fonte('cadastros/PainelPedidos.jsx').includes('<span className={css.cliente}><span>{nome}</span>{seloDaCompra}</span>'), 'Pedidos: selo da compra na linha do nome')
cobrar(fonte('cardapio/AbaCardapioApi.jsx').includes('className={css.linhaFiltros}'), 'Itens do cardápio: filtros, contagem e ajuda na mesma linha')
cobrar(fonte('producao/AbaPerdasApi.jsx').split('producao.listaDasPerdas').length === 3, 'Perdas: as duas listas na versão compacta')
cobrar(/\{comRelacao && <Explicacao rotulo="Como ler o estágio e o gasto">/.test(fonte('cadastros/PainelCadastros.jsx')), 'Clientes: a legenda do estágio mora na dica do topo, sem gastar linha da lista')
const receitas = fonte('producao/AbaReceitasApi.jsx')
cobrar(receitas.includes('{progresso.total > 0 && <strong className={tabela.soLeitor} aria-live="polite">{textoDoProgresso(progresso)} </strong>}'), 'Receitas: o andamento segue anunciado')
cobrar(/<Explicacao rotulo="Para que serve a receita">\s*Monte a receita de cada prato do cardápio/.test(receitas), 'Receitas: a explicação mora na dica do topo, com "de cada prato do cardápio"')
// A medida de cima usa uma cópia da marcação de Receitas: a tela precisa seguir com as mesmas classes.
const usa = (codigo, classes) => classes.every((c) => codigo.includes(`tabela.${c}`))
cobrar(usa(receitas, ['solta', 'receitas']) && usa(fonte('producao/PainelDasReceitas.jsx'), ['metrica', 'escolhas', 'campos']), 'Receitas: a tela usa as classes medidas aqui')
if (falhas.length) { console.log(`\n${falhas.length} falha(s)`); process.exit(1) }
console.log('\nprova-3490 verde')
