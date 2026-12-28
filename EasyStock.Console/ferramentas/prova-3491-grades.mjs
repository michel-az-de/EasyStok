/* eslint-disable no-console */
// #3491 (densidade, telas de ajuste): Início em pouco mais de uma tela e, na mesa larga, cartões e linhas em duas ou
// mais colunas, sem rolagem de lado, sem encolher alvo de toque nem fonte.
// Esses painéis só montam no modo API: aqui o CSS real (os módulos servidos pelo Vite) veste uma réplica da marcação,
// com dados fictícios; as asserções de texto no fim cobram que as telas seguem usando as classes medidas.
// Uso: node ferramentas/prova-3491-grades.mjs
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
process.env.VITE_FONTE_DADOS = 'demonstracao'
const { createServer } = await import('vite')
const raiz = fileURLToPath(new URL('..', import.meta.url))
const servidor = await createServer({ root: raiz, logLevel: 'error', server: { host: '127.0.0.1', port: 5891, strictPort: false } })
await servidor.listen()
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const navegador = await chromium.launch({ headless: true })
const falhas = []
const cobrar = (ok, msg) => { console.log(ok ? 'ok···' : 'FALHA', msg); if (!ok) falhas.push(msg) }

async function montar(tela) {
  // Classe que saiu do CSS vira class="undefined" e a cópia mede uma tela que não existe: anota cada uma para a prova falhar.
  const faltam = new Set()
  const css = async (caminho) => new Proxy((await import(/* @vite-ignore */ `/src/${caminho}.module.css`)).default, {
    get: (mapa, nome) => {
      // O `then` é o await perguntando se o módulo é uma promessa.
      if (typeof nome === 'string' && nome !== 'then' && !(nome in mapa)) faltam.add(`${caminho.split('/').pop()}.${nome}`)
      return mapa[nome]
    },
  })
  // As peças comuns entram antes das telas, na ordem dos componentes: no empate, o CSS da tela vence o da peça.
  const linhas = await css('componentes/Linhas'), secao = await css('componentes/Secao'), barra = await css('componentes/BarraDeFiltros')
  const botao = await css('componentes/Botao'), campo = await css('componentes/Campo'), soIcone = await css('componentes/BotaoIcone')
  const pilula = await css('componentes/Pilula'), avatar = await css('componentes/Avatar'), explica = await css('componentes/Explicacao'), marca = await css('componentes/Marca')
  const g = 'features/gestao'
  const hall = await css('features/hall/hall'), mesa = await css('features/hall/mesaDoDia')
  const av = await css(`${g}/avisos/abaAvisos`), re = await css(`${g}/respostas/abaRespostas`), at = await css(`${g}/atendimento/abaAtendimento`)
  const ja = await css(`${g}/janelas/janelas`), ac = await css(`${g}/acervo/acervo`), pd = await css(`${g}/producao/producaoDoDia`)
  const us = await css(`${g}/usuarios/usuarios`), card = await css(`${g}/cardapio/abaCardapio`), chave = await css(`${g}/cardapio/gestaoCardapio`), cad = await css(`${g}/cadastros/cadastros`)
  const ent = await css('features/entregas/entregasApi'), atalhos = await css('features/hall/atalhosCelular')
  const W = window.innerWidth
  const vezes = (n, f) => Array.from({ length: n }, (_, i) => f(i)).join('')
  const btn = (t, extra = '') => `<button type="button" class="${botao.botao} ${extra}">${t}</button>`
  const icone = (t) => `<button type="button" class="${soIcone.botaoIcone}" style="min-width:var(--toque);min-height:var(--toque)">${t}</button>`
  const texto = (r, v = '') => `<div class="${campo.campo}"><label class="${campo.rotulo}">${r}</label><input class="${campo.controle}" value="${v}"></div>`
  const indicador = (valor, rotulo, aviso) => `<li><a class="${hall.indicador}" href="#x" ${aviso ? 'data-severidade="alerta"' : ''}><strong class="${hall.valor}">${valor}</strong><span class="${hall.cabecaIndicador}">${rotulo}</span>${aviso ? `<span class="${hall.frescor}">Caixa de outro dia ainda aberto. Confira o fechamento.</span><span class="${hall.acaoIndicador}">Fechar caixa</span>` : `<span class="${hall.oculto}">Ver lista</span>`}</a></li>`
  const modulo = (nome, i) => `<li class="${hall.cartao}" data-item><span class="${hall.iconeCartao}"></span><a class="${hall.abrir}" href="#x"><span class="${hall.nome}">${nome}</span></a><span class="${hall.pendencia}" data-atencao><strong class="${hall.numero}">42</strong> conversas precisam de você</span>${i === 0 ? `<div class="${hall.rostos}"><span class="${hall.pilhaRostos}">${vezes(3, () => `<span class="${avatar.envelope} ${avatar.pequeno}"><span class="${avatar.inicial}">PF</span></span>`)}<span class="${hall.maisRostos}">+38</span></span></div>` : ''}${i > 6 ? `<span class="${hall.apoioAtalho}">29 sem pedido · 1 recompra</span>` : ''}</li>`
  const telas = {
    inicio: () => `<div class="${hall.hall}" style="height:100vh"><header class="${hall.topo}"><div class="${hall.inicioDoTopo}">${icone('☰')}<span class="${marca.marca} ${marca.compacta}">Casa da Baba</span></div>
      <div class="${hall.cabeca}"><h1 class="${hall.titulo}">Domingo, 29 de novembro</h1><p class="${hall.resumoDoDia}">Hoje · 42 pedidos · R$ 1.640,00</p></div>
      <div class="${hall.acoes}">${icone('?')}<div class="${hall.avisos}">${icone('!')}</div><div class="${hall.contaNoTopo}">${icone('P')}</div></div></header><main class="${hall.conteudo}">
      <div class="${hall.campoBusca}"><div class="${campo.campo}"><label class="sr">Buscar módulo ou tela</label><input type="search" class="${campo.controle} ${hall.entradaBusca}" placeholder="Buscar módulo ou tela"></div><svg class="${hall.lupa}" width="20" height="20"></svg></div>
      <nav class="${atalhos.faixa}"><ul class="${atalhos.lista}">${['Atendimento', 'Cozinha', 'Entregas'].map((nome) => `<li class="${atalhos.item}"><a class="${atalhos.atalho}" href="#x"><span class="${atalhos.icone}"></span><span class="${atalhos.nome}">${nome}</span><span class="${atalhos.estado}" data-atencao>42 precisam de você</span></a></li>`).join('')}</ul></nav>
      <section class="${hall.pulso}"><h2 class="${hall.oculto}">Agora na casa</h2><ul class="${hall.indicadores}" data-total="4">${indicador('42', 'Aguardando atendimento')}${indicador('0', 'Em preparo ou na fila')}${indicador('0', 'Prontos para sair')}${indicador('R$ 164,00', 'Na gaveta (dinheiro)', true)}</ul></section>
      <section class="${mesa.mesa}" data-colunas="1"><div class="${mesa.coluna}"><h2 class="${mesa.titulo}">O que merece atenção</h2><ul class="${mesa.radar}"><li><a class="${mesa.linha}" href="#x"><span class="${mesa.selo}"></span><span class="${mesa.texto}"><span class="${mesa.frase}"><span class="${mesa.numero}">21</span> pedidos abertos</span><span class="${mesa.apoio}">O mais antigo é de 16/10.</span><span class="${mesa.acao}">Ver na lista</span></span></a></li></ul></div></section>
      <ul class="${hall.grade}" data-colunas="3">${['Atendimento', 'Cozinha', 'Entregas', 'Cardápio', 'Produção', 'Financeiro', 'Cadastros', 'Clientes', 'Pedidos'].map(modulo).join('')}</ul>
      <div class="${hall.rodapeHall}">${btn('Ajustar tela inicial')}<a class="${hall.linkRodape}" href="#x">Configurações</a></div></main></div>`,
    // Cada grupo de avisos é a peça Secao; a dica virou Explicação e o interruptor foi para o fim da linha.
    avisos: () => `<form class="${av.formulario}"><section class="${secao.secao} ${av.grupo}" role="group"><header class="${secao.topo}"><div class="${secao.nomes}"><h3>Pedidos e cozinha</h3></div></header><ul class="${av.lista}">${vezes(6, (i) => `<li class="${av.linha}" data-item><label class="${av.interruptor}"><span class="${av.rotulo}">Pedido pronto sem entregador</span></label><span class="${explica.ancora}">${icone('?')}</span><span class="${av.chave}"><input type="checkbox" role="switch" checked></span>${i ? '' : `<div class="${av.prazo}"><label class="${av.rotuloPrazo}">Depois de</label><div class="${av.numeroComUnidade}"><input class="${av.numero}" type="number" value="15"><span class="${av.unidade}">min</span></div><p class="${av.dica}">De 5 a 120 minutos.</p></div>`}</li>`)}</ul></section></form>`,
    // Respostas: barra de filtros e a peça Linhas, com o texto embaixo do nome.
    respostas: () => `<section class="${re.secao}"><div class="${barra.barra}" data-filtros><div class="${campo.campo}"><label class="${campo.rotulo}">Buscar resposta pronta</label><input type="search" data-lupa class="${campo.controle}" placeholder="Título, atalho ou trecho"></div><label class="${re.chave}"><input type="checkbox">Mostrar arquivadas</label><span class="${re.contagem}">6 respostas ativas</span></div><p class="${re.retorno}"></p><ul class="${linhas.linhas} ${re.lista}">${vezes(6, () => `<li class="${linhas.linha} ${re.linha}" data-item><div class="${linhas.nomes}"><h3>Primeira resposta</h3><span>/oi · Saudação</span></div><div class="${linhas.acoes}">${icone('✎')}${icone('⌫')}</div><div class="${linhas.dentro}"><p class="${re.texto}">Primeira mensagem de uma conversa nova, com a loja aberta no horário. Já vamos responder por aqui.</p></div></li>`)}</ul></section>`,
    horarios: () => `<div class="${at.aba}"><section class="${at.secao}"><h3>Loja agora</h3><div class="${at.acoes}">${btn('Fechar loja agora', at.toque)}</div></section><form class="${at.secao}"><fieldset class="${at.campos}"><div class="${at.topo}"><h3>Operação do atendimento</h3></div>${vezes(8, () => `<div class="${campo.campo}" data-item><label class="${campo.rotulo}">Saudação</label><textarea class="${campo.controle}" rows="3">Oi!</textarea></div>`)}<div class="${at.acoes}">${btn('Salvar configuração', at.toque)}</div></fieldset></form><div class="${at.secao}" role="alert"><p class="${at.erro}">A configuração não carregou.</p></div></div>`,
    janelas: () => `<section class="${ent.secao}"><h3>Horários da semana</h3>${vezes(6, () => `<div class="${ent.diaDaSemana}" data-item><h4>Terça</h4><ul class="${ent.lista}">${vezes(2, () => `<li class="${ent.linha}"><span><strong>9h00 às 12h00</strong><br>Manhã</span><span>3 vagas · Ativa</span>${btn('Editar')}${btn('Pausar')}${btn('Excluir')}</li>`)}</ul></div>`)}</section>`,
    // #3530: um recolhível por produto; o primeiro vai aberto para o botão e as fontes do cartão seguirem medidos.
    imagens: () => `<section class="${ac.raiz}"><section class="${ac.producao}"><div class="${ac.produtos}">${vezes(24, (i) => `<details class="${ac.produto}" data-item ${i ? '' : 'open'}><summary><strong>Pesto de Manjericão 500 ml</strong><span>Falta: Instagram, WhatsApp</span></summary><div class="${ac.canais}"><article class="${ac.cobertura}"><h4>Pesto de Manjericão 500 ml</h4><strong>Instagram</strong><small>Adequação à medida cadastrada e 300 dpi.</small><p>0 com uso confirmado · 0 candidatos com formato e resolução</p><p>0 fotos reais · 0 imagens IA · 0 peças de comunicação. 0 versões vinculadas.</p><p>Falta confirmar: 4:5, 9:16</p>${btn('Preparar briefing')}</article></div></details>`)}</div></section></section>`,
    producao: () => `<ul class="${pd.grade}">${vezes(24, () => `<li class="${pd.cartao}" data-item><button type="button" class="${pd.tocar}"></button><span class="${pd.linhaDoNome}"><strong class="${pd.nomeDoPrato}">Ravioli de limão</strong></span><span class="${pd.tamanho}">500 g</span><span class="${pd.saldo}">Ainda sem estoque</span></li>`)}</ul>`,
    // Usuários é a peça Linhas em colunas: e-mail comprido de propósito e, no celular, o código desce para baixo do nome.
    usuarios: () => {
      const codigo = btn('Gerar código', botao.secundario)
      return `<div class="${us.aba}"><section class="${us.secao}"><h3 class="${us.tituloDaLista}">Quem tem acesso</h3><ul class="${linhas.linhas} ${linhas.colunas} ${us.pessoas}">${vezes(4, () => `<li class="${linhas.linha} ${us.pessoa}" data-item><div class="${linhas.nomes}"><h4>Pessoa Fictícia da Silva</h4><span><span class="${us.dados}"><span>Operador</span><span class="${us.email}">pessoa.ficticia.com.um.nome.bem.comprido.de.exemplo@exemplo.test</span><span class="${us.acesso}">Último acesso há 14 d</span><span class="${pilula.pilula} ${pilula.fina} ${pilula.ponto}">Convite pendente</span></span></span></div><div class="${linhas.acoes}">${W > 640 ? codigo : ''}${icone('✎')}${icone('⋮')}</div>${W > 640 ? '' : `<div class="${linhas.dentro}">${codigo}</div>`}</li>`)}</ul></section></div>`
    },
    auditoria: () => `<div class="${us.aba}"><ul class="${us.historico}">${vezes(8, () => `<li class="${us.linha}" data-item><time class="${us.hora}">09:30</time><span class="${us.fato}"><strong>Pessoa Fictícia</strong> entrou no sistema</span></li>`)}</ul></div>`,
    // Polimento: a mesma peça Linhas de Cadastros, com coluna maior: ordem, lápis, "No site" e menu na mesma linha.
    categorias: () => `<ul class="${linhas.linhas} ${linhas.colunas} ${card.categorias}">${vezes(6, () => `<li class="${linhas.linha}" data-item><div class="${linhas.nomes}" data-nome><h3>Massas recheadas</h3><span>8 pratos</span></div><div class="${linhas.acoes}">${W > 759 ? icone('↑') + icone('↓') : ''}${icone('✎')}<label class="${chave.hoje}"><input type="checkbox" checked><span>No site</span></label>${icone('⋮')}</div></li>`)}</ul>`,
    // Polimento: o cartão de nome e botão virou a linha da peça comum Linhas; a que tem subcategorias cresce sozinha.
    cadastros: () => `<ul class="${linhas.linhas} ${linhas.colunas}">${vezes(8, (i) => `<li class="${linhas.linha}" data-item><div class="${linhas.nomes}"><h2>Massas</h2></div><div class="${linhas.acoes}">${icone('+')}${icone('⋮')}</div>${i ? '' : `<div class="${linhas.dentro}"><ul class="${cad.subcategorias}">${vezes(3, () => `<li><span>Recheadas</span>${icone('⋮')}</li>`)}</ul></div>`}</li>`)}</ul>`,
  }
  // Largura útil de cada módulo: trilho (76 px) e, nos que têm menu lateral, o menu (216 px).
  const comMenu = ['imagens', 'producao', 'usuarios', 'auditoria', 'categorias', 'cadastros'].includes(tela)
  const esquerda = tela === 'inicio' ? (W >= 1180 ? 76 : 0) : W > 759 ? (comMenu ? 312 : 96) : 21
  const direita = tela === 'inicio' ? 0 : W > 759 ? 20 : 21
  document.body.innerHTML = `<main style="position:absolute;top:0;left:${esquerda}px;width:${W - esquerda - direita}px">${telas[tela]()}</main>`
  return [...faltam]
}

function medir() {
  const main = document.querySelector('main')
  const caixa = (e) => e.getBoundingClientRect()
  const itens = [...main.querySelectorAll('[data-item]')]
  // Na barra de filtros a caixa de 1 px de borda é o campo que se toca: o alvo é ela, não o input de dentro.
  const alvos = [...main.querySelectorAll('button[class*="botao"], input:not([type="checkbox"]), [class*="acaoIndicador"], a[class*="abrir"]')].map((e) => e.matches('[data-filtros] input') ? e.parentElement : e).filter((e) => caixa(e).height > 0)
  const textos = [...main.querySelectorAll('*')].filter((e) => caixa(e).height > 0 && [...e.childNodes].some((n) => n.nodeType === 3 && n.textContent.trim()))
  // A área de toque invisível do interruptor (::after, base.css) passa 3 px da linha e cai na margem da página, que a
  // réplica não tem. Só ela sai da conta: o que se vê continua medido.
  main.appendChild(document.createElement('style')).textContent = 'input[role="switch"]::after { inset-inline: 0 !important }'
  const sonda = main.appendChild(document.createElement('span')); sonda.style.fontSize = 'var(--t-micro)'
  const micro = parseFloat(getComputedStyle(sonda).fontSize); sonda.remove()
  const rolo = main.querySelector('[class*="_hall_"]')
  return {
    colunas: new Set(itens.map((e) => Math.round(caixa(e).left))).size, n: itens.length,
    largura: Math.round(caixa(main.firstElementChild).width), disponivel: Math.round(caixa(main).width),
    alturas: itens.map((e) => Math.round(caixa(e).height)),
    telas: rolo ? Math.round(rolo.scrollHeight / rolo.clientHeight * 100) / 100 : 0,
    sobra: Math.max(main.scrollWidth - main.clientWidth, document.documentElement.scrollWidth - document.documentElement.clientWidth),
    alvo: Math.round(Math.min(48, ...alvos.map((e) => caixa(e).height))),
    fonte: Math.min(...textos.map((e) => parseFloat(getComputedStyle(e).fontSize))), micro,
    nome: main.querySelector('[data-nome]') && Math.round(caixa(main.querySelector('[data-nome]')).width),
    alerta: main.querySelector('[role="alert"]') && Math.round(caixa(main.querySelector('[role="alert"]')).width),
  }
}

// Itens montados e mínimo de colunas na mesa de 1912 px.
// Larguras do meio: a aba de horários e a lista de pessoas mudam de arranjo entre as quatro principais.
const DO_MEIO = { horarios: [1280, 1440, 1600, 1700], usuarios: [1280, 1440] }
// Cadastros: o cartão de 260 px (5 colunas) virou linha de 340 px, a mesma das outras listas (4 colunas).
const TELAS = { inicio: [9, 3], avisos: [6, 3], respostas: [6, 3], horarios: [8, 2], janelas: [6, 3], imagens: [24, 7], producao: [24, 9], usuarios: [4, 2], auditoria: [8, 2], categorias: [6, 3], cadastros: [8, 4] }
try {
  for (const largura of [1912, 1700, 1600, 1440, 1366, 1280, 1024, 390]) {
    // Uma página por largura: abrir o app a cada tela estourava o teto de 180 s do rodar-provas.
    const p = await navegador.newPage({ viewport: { width: largura, height: 700 } })
    await p.goto(`${origem}/#/`, { timeout: 90000 })
    await p.locator('#conteudo-principal').waitFor({ timeout: 30000 })
    for (const [tela, [itens, colunas]] of Object.entries(TELAS)) {
      if (![1912, 1366, 1024, 390].includes(largura) && !DO_MEIO[tela]?.includes(largura)) continue
      await p.waitForTimeout(300)
      const faltam = await p.evaluate(montar, tela)
      await p.waitForTimeout(300)
      const m = await p.evaluate(medir)
      const onde = `${tela} a ${largura}`
      cobrar(faltam.length === 0, `${onde}: a cópia só usa classes que existem${faltam.length ? ` (faltam ${faltam.join(', ')})` : ''}`)
      cobrar(m.sobra <= 0, `${onde}: sem rolagem de lado (sobra ${m.sobra} px)`)
      cobrar(m.n === itens, `${onde}: os ${itens} itens na tela (${m.n})`)
      cobrar(m.alvo >= (largura <= 759 ? 48 : 36), `${onde}: menor alvo ${m.alvo} px`)
      cobrar(m.fonte >= m.micro - 0.01, `${onde}: menor fonte ${m.fonte} px (mínimo ${m.micro})`)
      // #3569: com as ações reais o nome da categoria não pode virar coluna de 1 caractere.
      if (tela === 'categorias') cobrar(m.nome >= 100, `${onde}: nome da categoria legível (${m.nome} px)`)
      if (tela === 'horarios') cobrar(m.alerta >= m.largura - 1, `${onde}: falha de carga na linha inteira (${m.alerta} de ${m.largura} px)`)
      if (tela === 'usuarios' && largura < 1600) cobrar(m.largura <= 1080, `${onde}: pessoas até 1080 px (${m.largura})`)
      if (largura === 1912) cobrar(m.colunas >= colunas, `${onde}: ${m.colunas} coluna(s) (mínimo ${colunas})`)
      if (largura === 1912 && tela === 'usuarios') cobrar(m.largura >= m.disponivel - 1, `${onde}: usa a largura (${m.largura} de ${m.disponivel} px)`)
      if (largura === 1912 && tela === 'cadastros') cobrar(m.alturas[0] > m.alturas[1] + 40, `${onde}: cartão baixo não estica (${m.alturas[0]} e ${m.alturas[1]} px)`)
      if (largura === 1366 && tela === 'inicio') cobrar(m.telas <= 1.15, `${onde}x700: Início em ${m.telas} tela (teto 1,15)`)
    }
    await p.close()
  }
} finally {
  await navegador.close()
  await servidor.close()
}
const fonte = (caminho) => readFileSync(new URL(`../src/features/${caminho}`, import.meta.url), 'utf8')
cobrar(fonte('gestao/acervo/ProducaoAcervo.jsx').includes('className={css.produtos}'), 'Banco de imagens: cobertura na grade por produto')
cobrar(fonte('gestao/usuarios/AbaUsuarios.jsx').includes('<Linhas colunas className={css.pessoas}>'), 'Usuários: pessoas na peça Linhas em colunas')
cobrar(fonte('gestao/respostas/AbaRespostas.jsx').includes('<Linhas className={css.lista}'), 'Respostas: lista na peça Linhas')
cobrar(/<Secao [^>]*className=\{css\.grupo\}/.test(fonte('gestao/avisos/AbaAvisos.jsx')), 'Avisos: cada grupo na peça Secao')
cobrar(fonte('hall/HallDeModulos.jsx').includes('<div className={css.campoBusca}>'), 'Início: busca com a classe medida')
cobrar(fonte('gestao/cadastros/CategoriasCadastro.jsx').includes('<Linhas colunas>'), 'Cadastros: categorias em colunas')
cobrar(fonte('gestao/cardapio/AbaCategoriasApi.jsx').includes('<Linhas colunas className={css.categorias}'), 'Cardápio: categorias em colunas')
// Polimento: a linha própria deu lugar à peça comum Linhas/Linha.
cobrar(/<Linhas[\s>]/.test(fonte('gestao/cardapio/AbaCategoriasApi.jsx')) && /<Linha\s/.test(fonte('gestao/cardapio/AbaCategoriasApi.jsx')), 'Cardápio: linhas de categoria com a classe medida')
cobrar(fonte('entregas/JanelasDaLoja.jsx').includes('className={css.diaDaSemana}'), 'Janelas: um bloco por dia com a classe medida')
cobrar(fonte('hall/PulsoDoHall.jsx').includes('className={css.acaoIndicador}'), 'Início: ação do indicador com a classe medida')
if (falhas.length) { console.log(`\n${falhas.length} falha(s)`); process.exit(1) }
console.log('\nprova-3491 verde')
