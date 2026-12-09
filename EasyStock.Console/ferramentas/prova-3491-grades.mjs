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
  const css = async (caminho) => (await import(/* @vite-ignore */ `/src/${caminho}.module.css`)).default
  const g = 'features/gestao'
  const hall = await css('features/hall/hall'), mesa = await css('features/hall/mesaDoDia')
  const av = await css(`${g}/avisos/abaAvisos`), re = await css(`${g}/respostas/abaRespostas`), at = await css(`${g}/atendimento/abaAtendimento`)
  const ja = await css(`${g}/janelas/janelas`), ac = await css(`${g}/acervo/acervo`), pd = await css(`${g}/producao/producaoDoDia`)
  const us = await css(`${g}/usuarios/usuarios`), card = await css(`${g}/cardapio/abaCardapio`), cad = await css(`${g}/cadastros/cadastros`)
  const ent = await css('features/entregas/entregasApi')
  const botao = await css('componentes/Botao'), campo = await css('componentes/Campo')
  const pa = await css(`${g}/atendimento/painelAssistente`)
  const vezes = (n, f) => Array.from({ length: n }, (_, i) => f(i)).join('')
  const btn = (t, extra = '') => `<button type="button" class="${botao.botao} ${extra}">${t}</button>`
  const texto = (r, v = '') => `<div class="${campo.campo}"><label class="${campo.rotulo}">${r}</label><input class="${campo.controle}" value="${v}"></div>`
  const indicador = (valor, rotulo, aviso) => `<li><a class="${hall.indicador}" href="#x" ${aviso ? 'data-severidade="alerta"' : ''}><strong class="${hall.valor}">${valor}</strong><span class="${hall.cabecaIndicador}">${rotulo}</span>${aviso ? `<span class="${hall.frescor}">Caixa de outro dia ainda aberto. Confira o fechamento.</span><span class="${hall.acaoIndicador}">Fechar caixa</span>` : ''}</a></li>`
  const modulo = (nome, i) => `<li class="${hall.cartao}" data-item><span class="${hall.iconeCartao}"></span><a class="${hall.abrir}" href="#x"><span class="${hall.nome}">${nome}</span></a><span class="${hall.pendencia}" data-atencao><strong class="${hall.numero}">42</strong> conversas precisam de você</span>${i === 0 ? `<div class="${hall.rostos}"><span class="${hall.grupoRostos}"><span class="${hall.pilhaRostos}"><span class="${hall.maisRostos}">+38</span></span><span class="${hall.rotuloRostos}">Precisa de você</span></span><span class="${hall.leads}">40 leads sem cadastro e mais gente na fila</span></div>` : ''}${i > 6 ? `<span class="${hall.apoioAtalho}">29 sem pedido · 1 recompra</span>` : ''}</li>`
  const telas = {
    inicio: () => `<div class="${hall.hall}" style="height:100vh"><header class="${hall.topo}"><div class="${hall.acoes}">${btn('Buscar')}${btn('Avisos')}</div></header><main class="${hall.conteudo}"><div class="${hall.abertura}"><div class="${hall.cabeca}"><h1 class="${hall.titulo}">Domingo, 29 de novembro</h1><p class="${hall.resumoDoDia}">Hoje · 42 precisam de você</p></div><div class="${hall.busca}">${texto('Buscar módulo ou tela')}</div></div>
      <section class="${hall.pulso}"><ul class="${hall.indicadores}" data-total="4">${indicador('42', 'Precisa de você')}${indicador('0', 'Em preparo ou na fila')}${indicador('0', 'Prontos para sair')}${indicador('R$ 164,00', 'Na gaveta (dinheiro)', true)}</ul></section>
      <ul class="${hall.grade}" data-colunas="3">${['Atendimento', 'Cozinha', 'Entregas', 'Cardápio', 'Produção', 'Financeiro', 'Cadastros', 'Clientes', 'Pedidos'].map(modulo).join('')}</ul>
      <section class="${mesa.mesa}" data-colunas="2"><div class="${mesa.coluna}"><h2 class="${mesa.titulo}">O que merece atenção</h2><ul class="${mesa.radar}"><li><a class="${mesa.linha}" href="#x"><span class="${mesa.selo}"></span><span class="${mesa.texto}"><span class="${mesa.frase}"><span class="${mesa.numero}">21</span> pedidos abertos</span><span class="${mesa.apoio}">O mais antigo é de 16/10.</span><span class="${mesa.acao}">Ver na lista</span></span></a></li></ul></div><div class="${mesa.coluna}"><div class="${mesa.cabecaAssistente}"><div class="${mesa.texto}"><h2 class="${mesa.titulo}">Assistente da casa</h2><span class="${mesa.apoio}">Lê os números desta tela e sugere o próximo passo.</span></div></div>${btn('Perguntar à casa', mesa.abrir)}<p class="${mesa.rodape}">Usa os números desta tela. Nada é enviado a clientes.</p></div></section>
      <div class="${hall.rodapeHall}">${btn('Ajustar tela inicial')}${btn('Configurações')}</div></main></div>`,
    avisos: () => `<form class="${av.formulario}"><fieldset class="${av.grupo}"><legend class="${av.tituloGrupo}">Pedidos e cozinha</legend><ul class="${av.lista}">${vezes(6, () => `<li class="${av.linha}" data-item><label class="${av.interruptor}"><input type="checkbox" checked><span class="${av.rotulo}">Pedido pronto sem entregador</span></label><p class="${av.dica}">Avisa quando o pedido fica pronto esse tempo sem ninguém para levar.</p></li>`)}</ul></fieldset></form>`,
    respostas: () => `<div class="${re.aba}"><ul class="${re.lista}">${vezes(6, () => `<li class="${re.linha}" data-item><div class="${re.resumo}"><span class="${re.titulo}">Primeira resposta</span><span class="${re.quando}">Primeira mensagem de uma conversa nova, com a loja aberta no horário.</span></div><div class="${re.acoesLinha}">${btn('Editar texto')}</div></li>`)}</ul></div>`,
    horarios: () => `<div class="${at.aba}"><section class="${at.secao}"><h3>Loja agora</h3><div class="${at.acoes}">${btn('Fechar loja agora', at.toque)}</div></section><section class="${pa.painel}" data-contexto="pagina"><h3>Painel do Assistente</h3><div class="${pa.conteudo}" data-painel><div class="${pa.fluxo}"><ol class="${pa.mapa}"><li class="${pa.no}"><button type="button" class="${pa.noBotao}">Saudação</button></li></ol><aside class="${pa.detalhe}">Toque num nó para ajustar</aside></div></div></section><form class="${at.secao}"><fieldset class="${at.campos}"><div class="${at.topo}"><h3>Como o Assistente atende</h3></div>${vezes(8, () => `<div class="${campo.campo}" data-item><label class="${campo.rotulo}">Saudação</label><textarea class="${campo.controle}" rows="3">Oi!</textarea></div>`)}<div class="${at.acoes}">${btn('Salvar configuração', at.toque)}</div></fieldset></form><div class="${at.secao}" role="alert"><p class="${at.erro}">A configuração não carregou.</p></div></div>`,
    janelas: () => `<section class="${ent.secao}"><h3>Horários da semana</h3>${vezes(6, () => `<div class="${ent.diaDaSemana}" data-item><h4>Terça</h4><ul class="${ent.lista}">${vezes(2, () => `<li class="${ent.linha}"><span><strong>9h00 às 12h00</strong><br>Manhã</span><span>3 vagas · Ativa</span>${btn('Editar')}${btn('Pausar')}${btn('Excluir')}</li>`)}</ul></div>`)}</section>`,
    // #3530: um recolhível por produto; o primeiro vai aberto para o botão e as fontes do cartão seguirem medidos.
    imagens: () => `<section class="${ac.raiz}"><section class="${ac.producao}"><div class="${ac.produtos}">${vezes(24, (i) => `<details class="${ac.produto}" data-item ${i ? '' : 'open'}><summary><strong>Pesto de Manjericão 500 ml</strong><span>Falta: Instagram, WhatsApp</span></summary><div class="${ac.canais}"><article class="${ac.cobertura}"><h4>Pesto de Manjericão 500 ml</h4><strong>Instagram</strong><small>Adequação à medida cadastrada e 300 dpi.</small><p>0 com uso confirmado · 0 candidatos com formato e resolução</p><p>0 fotos reais · 0 imagens IA · 0 peças de comunicação. 0 versões vinculadas.</p><p>Falta confirmar: 4:5, 9:16</p>${btn('Preparar briefing')}</article></div></details>`)}</div></section></section>`,
    producao: () => `<ul class="${pd.grade}">${vezes(24, () => `<li class="${pd.cartao}" data-item><button type="button" class="${pd.tocar}"></button><span class="${pd.linhaDoNome}"><strong class="${pd.nomeDoPrato}">Ravioli de limão</strong></span><span class="${pd.tamanho}">500 g</span><span class="${pd.saldo}">Ainda sem estoque</span></li>`)}</ul>`,
    usuarios: () => `<div class="${us.aba}"><ul class="${us.pessoas}">${vezes(4, () => `<li class="${us.pessoa}" data-item><div class="${us.quem}"><strong class="${us.nome}">Pessoa Fictícia da Silva</strong><span class="${us.email}">pessoa.ficticia@exemplo.test</span></div><div class="${us.perfil}"><select><option>Operador</option></select></div><div class="${us.situacao}"><span class="${us.acesso}">Último acesso há 14 d</span></div><div class="${us.acoes}">${btn('Desativar')}${btn('Reativar')}${btn('Gerar código de acesso')}</div></li>`)}</ul></div>`,
    auditoria: () => `<div class="${us.aba}"><ul class="${us.historico}">${vezes(8, () => `<li class="${us.linha}" data-item><time class="${us.hora}">09:30</time><span class="${us.fato}"><strong>Pessoa Fictícia</strong> entrou no sistema</span></li>`)}</ul></div>`,
    categorias: () => `<div class="${card.aba}"><ol class="${card.lista}">${vezes(6, () => `<li class="${card.linha} ${card.linhaCategoria}" data-item><div class="${card.resumo}"><span class="${card.nome}" data-nome>Massas recheadas</span><span class="${card.detalhe}">8 pratos</span></div><div class="${card.estados}"></div><div class="${card.acoes}">${btn('Renomear')}${btn('Ocultar no site')}<span class="${card.detalhe}">Mude os pratos de categoria antes de excluir</span>${btn('Excluir')}${btn('Subir')}${btn('Descer')}</div></li>`)}</ol></div>`,
    cadastros: () => `<ul class="${cad.cartoes} ${cad.cartoesDeCategoria ?? ''}">${vezes(8, (i) => `<li data-item><div><h3>Massas</h3><span>Sem subcategorias</span></div>${i ? '' : `<ul class="${cad.subcategorias}">${vezes(3, () => `<li><span>Recheadas</span>${btn('⋮')}</li>`)}</ul>`}${btn('⋮')}</li>`)}</ul>`,
  }
  // Largura útil de cada módulo: trilho (76 px) e, nos que têm menu lateral, o menu (216 px).
  const W = window.innerWidth, comMenu = ['imagens', 'producao', 'usuarios', 'auditoria', 'categorias', 'cadastros'].includes(tela)
  const esquerda = tela === 'inicio' ? (W >= 1180 ? 76 : 0) : W > 759 ? (comMenu ? 312 : 96) : 21
  const direita = tela === 'inicio' ? 0 : W > 759 ? 20 : 21
  document.body.innerHTML = `<main style="position:absolute;top:0;left:${esquerda}px;width:${W - esquerda - direita}px">${telas[tela]()}</main>`
}

function medir() {
  const main = document.querySelector('main')
  const caixa = (e) => e.getBoundingClientRect()
  const itens = [...main.querySelectorAll('[data-item]')]
  const alvos = [...main.querySelectorAll('button[class*="botao"], input:not([type="checkbox"]), [class*="acaoIndicador"], a[class*="abrir"]')].filter((e) => caixa(e).height > 0)
  const textos = [...main.querySelectorAll('*')].filter((e) => caixa(e).height > 0 && [...e.childNodes].some((n) => n.nodeType === 3 && n.textContent.trim()))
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
    painel: main.querySelector('[data-painel] > div') && getComputedStyle(main.querySelector('[data-painel] > div')).gridTemplateColumns.split(' ').length,
    nome: main.querySelector('[data-nome]') && Math.round(caixa(main.querySelector('[data-nome]')).width),
    alerta: main.querySelector('[role="alert"]') && Math.round(caixa(main.querySelector('[role="alert"]')).width),
  }
}

// Itens montados e mínimo de colunas na mesa de 1912 px.
// Larguras do meio: o Painel do Assistente e a lista de pessoas mudam de arranjo entre as quatro principais.
const DO_MEIO = { horarios: [1280, 1440, 1600, 1700], usuarios: [1280, 1440] }
const TELAS = { inicio: [9, 3], avisos: [6, 3], respostas: [6, 3], horarios: [8, 3], janelas: [6, 3], imagens: [24, 7], producao: [24, 9], usuarios: [4, 2], auditoria: [8, 2], categorias: [6, 3], cadastros: [8, 5] }
try {
  for (const largura of [1912, 1700, 1600, 1440, 1366, 1280, 1024, 390]) {
    // Uma página por largura: abrir o app a cada tela estourava o teto de 180 s do rodar-provas.
    const p = await navegador.newPage({ viewport: { width: largura, height: 700 } })
    await p.goto(`${origem}/#/`, { timeout: 90000 })
    await p.locator('#conteudo-principal').waitFor({ timeout: 30000 })
    for (const [tela, [itens, colunas]] of Object.entries(TELAS)) {
      if (![1912, 1366, 1024, 390].includes(largura) && !DO_MEIO[tela]?.includes(largura)) continue
      await p.waitForTimeout(300)
      await p.evaluate(montar, tela)
      await p.waitForTimeout(300)
      const m = await p.evaluate(medir)
      const onde = `${tela} a ${largura}`
      cobrar(m.sobra <= 0, `${onde}: sem rolagem de lado (sobra ${m.sobra} px)`)
      cobrar(m.n === itens, `${onde}: os ${itens} itens na tela (${m.n})`)
      cobrar(m.alvo >= (largura <= 759 ? 48 : 36), `${onde}: menor alvo ${m.alvo} px`)
      cobrar(m.fonte >= m.micro - 0.01, `${onde}: menor fonte ${m.fonte} px (mínimo ${m.micro})`)
      // #3491: com 920 px de aba o ajuste do nó fica ao lado do desenho, como antes das colunas.
      if (tela === 'horarios' && m.disponivel >= 920) cobrar(m.painel === 2, `${onde}: ajuste do Assistente ao lado do desenho (${m.painel} coluna)`)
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
cobrar(fonte('gestao/cadastros/CategoriasCadastro.jsx').includes('css.cartoesDeCategoria'), 'Cadastros: categorias na grade própria')
cobrar(fonte('gestao/cardapio/AbaCategoriasApi.jsx').includes('css.linhaCategoria'), 'Cardápio: linhas de categoria com a classe medida')
cobrar(fonte('entregas/JanelasDaLoja.jsx').includes('className={css.diaDaSemana}'), 'Janelas: um bloco por dia com a classe medida')
cobrar(fonte('hall/PulsoDoHall.jsx').includes('className={css.acaoIndicador}'), 'Início: ação do indicador com a classe medida')
if (falhas.length) { console.log(`\n${falhas.length} falha(s)`); process.exit(1) }
console.log('\nprova-3491 verde')
