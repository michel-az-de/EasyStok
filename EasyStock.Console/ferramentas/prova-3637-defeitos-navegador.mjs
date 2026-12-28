// #3637: os defeitos pequenos que sobraram da onda 3, na tela de verdade, com a API simulada e dado de exemplo.
// Cada item faz o gesto da pessoa e confere o que ela lê e o que vai para o EasyStok. Um item que falha não esconde os outros.
// Roda também contra a produção, porque nada sai do navegador: CONSOLE_URL=https://… node ferramentas/prova-3637-defeitos-navegador.mjs
// EVIDENCIAS_UX=<pasta> guarda uma foto por item. SO=<trecho do nome> roda só os itens que casam.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const BASE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const ORIGEM = new URL(BASE).origin
const FOTOS = process.env.EVIDENCIAS_UX ?? null
if (FOTOS) mkdirSync(FOTOS, { recursive: true })

const MODULOS = ['cadastros', 'cardapio', 'producao', 'atendimento', 'cozinha', 'financeiro', 'campanhas', 'configuracoes', 'entregas']
const GERENCIA = {
  editarCardapio: true, editarProducao: true, ajustarEntrega: true, editarAtendimento: true, controlarLoja: true, gerenciarCaixa: true,
  visualizarContasPagar: true, visualizarContasReceber: true, verPedidos: true, verCadastrosProdutos: true, verCadastrosFinanceiros: true,
}
// Operador: usa os módulos, mas não tem o que a API reserva à gerência e à administração.
const OPERADOR = { ...GERENCIA, editarCardapio: false, ajustarEntrega: false, editarAtendimento: false, controlarLoja: false }
const VAZIO = { totalCount: 0, total: 0, page: 1, limit: 100 }
const E = '/api/minha-vitrine/entrega'
const C = '/api/atendimento/comanda/cardapio'
const P = '/api/atendimento/producao'

const navegador = await chromium.launch({ headless: true })

// `rotas`: 'GET /api/x' → dado, ou função (pedido) que devolve { status, json }. Leitura que não está aqui volta lista vazia;
// gravação que não está aqui não sai do navegador e derruba o item.
async function abrir(hash, { acoes = GERENCIA, rotas = {}, agora = null, largura = 1366, altura = 820 } = {}) {
  const contexto = await navegador.newContext({
    viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', serviceWorkers: 'block',
  })
  if (agora) await contexto.clock.setFixedTime(agora)
  await contexto.addInitScript(() => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({
      token: 'prova-controlada', expiraEm: Date.now() + 7 * 86400000, persistente: false,
      empresa: { id: 'empresa-exemplo', nome: 'Loja de exemplo' }, usuario: { id: 'pessoa-exemplo', nome: 'Pessoa de teste' },
    }))
  })
  const pedidos = []
  const quebras = []
  await contexto.route((url) => url.origin !== ORIGEM, (rota) => rota.abort())
  await contexto.route('**/api/**', async (rota) => {
    const pedido = rota.request()
    const url = new URL(pedido.url())
    if (!url.pathname.startsWith('/api/')) return rota.continue()
    const chamada = { metodo: pedido.method(), caminho: url.pathname, busca: url.searchParams, corpo: pedido.postDataJSON?.() ?? null }
    pedidos.push(chamada)
    const ok = (data, meta = VAZIO) => rota.fulfill({ json: { data, meta } })
    const resposta = rotas[`${chamada.metodo} ${chamada.caminho}`]
    if (typeof resposta === 'function') {
      const { status = 200, json } = await resposta(chamada)
      return rota.fulfill({ status, json })
    }
    if (resposta !== undefined) return ok(resposta, { ...VAZIO, total: resposta?.length ?? 0, totalCount: resposta?.length ?? 0 })
    if (chamada.caminho === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map((id) => ({ id, liberado: true })), acoes })
    if (chamada.caminho === '/api/notificacoes/badge') return ok({ count: 0 })
    if (chamada.caminho === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (chamada.caminho === '/api/mobile/devices') return rota.fulfill({ json: [] })
    if (chamada.caminho.endsWith('/eventos')) return rota.abort()
    if (chamada.metodo !== 'GET') {
      quebras.push(`gravação não simulada: ${chamada.metodo} ${chamada.caminho}`)
      return rota.abort()
    }
    return ok([])
  })
  const pagina = await contexto.newPage()
  pagina.setDefaultTimeout(15000)
  pagina.on('pageerror', (erro) => quebras.push(erro.message))
  await pagina.goto(`${BASE}/${hash}`, { waitUntil: 'domcontentloaded', timeout: 60000 })
  return { contexto, pagina, pedidos, quebras }
}
const recusa = (status, message) => () => ({ status, json: { error: { code: 'RECUSADO', message } } })
const gravacoes = (pedidos) => pedidos.filter((p) => p.metodo !== 'GET')
const texto = async (local) => (await local.innerText()).replace(/\s+/g, ' ').trim()
const temFoco = (local) => local.evaluate((no) => no === document.activeElement)

const itens = []
const item = (nome, corpo) => itens.push({ nome, corpo })

// --- Hall ------------------------------------------------------------------------------------------------------------
item('hall: Enter na busca abre o primeiro resultado', async ({ abrir, foto }) => {
  const { pagina } = await abrir('#/')
  const busca = pagina.getByRole('searchbox', { name: 'Buscar módulo ou tela' })
  await busca.fill('zzzz')
  await busca.press('Enter')
  assert.equal(new URL(pagina.url()).hash, '#/', 'sem resultado, Enter não sai do Início')
  await busca.fill('extrato')
  const primeiro = await pagina.getByRole('region', { name: 'Resultados da busca' }).getByRole('link').first().getAttribute('href')
  // Acento em composição: o Enter fecha a composição e não pode abrir a tela. O Safari avisa só pelo código 229.
  for (const sinal of [{ isComposing: true }, { keyCode: 229 }]) {
    await busca.evaluate((campo, extra) => campo.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true, ...extra })), sinal)
  }
  assert.equal(new URL(pagina.url()).hash, '#/', 'Enter durante a composição do acento não abre nada')
  await foto(pagina)
  await busca.press('Enter')
  await pagina.waitForFunction((alvo) => location.hash === alvo, primeiro, { timeout: 4000 })
    .catch(() => assert.fail(`Enter não abriu ${primeiro}: a tela seguiu em ${new URL(pagina.url()).hash}`))
})

// --- Cardápio --------------------------------------------------------------------------------------------------------
const PRATOS = [{ cardapioItemId: 'prato-1', nome: 'Lasanha de exemplo', linha: 'PrepararEmCasa', porcao: '800 g', preco: 64, visivel: true, disponivel: true, ordem: 1, porcoes: 0 }]
item('cardápio: Banco de imagens some do menu de quem não pode abrir', async ({ abrir, foto }) => {
  const rotas = { [`GET ${C}/gestao`]: PRATOS }
  const menuDe = async (acoes) => {
    const { pagina } = await abrir('#/m/cardapio/itens', { acoes, rotas })
    await pagina.getByRole('heading', { level: 1 }).first().waitFor()
    await pagina.getByRole('link', { name: 'Categorias' }).first().waitFor()
    return { pagina, imagens: await pagina.getByRole('link', { name: 'Banco de imagens' }).count() }
  }
  const gerencia = await menuDe(GERENCIA)
  assert.ok(gerencia.imagens > 0, 'a gerência segue com o Banco de imagens no menu')
  const operador = await menuDe(OPERADOR)
  await foto(operador.pagina)
  assert.equal(operador.imagens, 0, 'quem não edita o cardápio não vê o Banco de imagens no menu')
  const direto = await abrir('#/m/cardapio/imagens', { acoes: OPERADOR, rotas })
  await direto.pagina.waitForFunction(() => location.hash === '#/m/cardapio/itens', null, { timeout: 5000 })
    .catch(() => assert.fail('o endereço direto do Banco de imagens não volta para a primeira tela que o perfil abre'))
  assert.equal(direto.pedidos.some((p) => p.caminho.startsWith('/api/acervo')), false, 'nenhum pedido ao acervo, que voltaria 403')
})

item('cardápio: excluir categoria pede confirmação', async ({ abrir, foto }) => {
  let falhar = true
  const secoes = [
    { secaoId: 's1', nome: 'Massas', ordem: 1, visivel: true, itens: 2 }, { secaoId: 's2', nome: 'Doces', ordem: 2, visivel: true, itens: 0 },
    { secaoId: 's3', nome: 'Sopas', ordem: 3, visivel: true, itens: 0 },
  ]
  const { pagina, pedidos } = await abrir('#/m/cardapio/categorias', { rotas: {
    [`GET ${C}/secoes`]: () => ({ json: { data: secoes, meta: {} } }),
    [`GET ${C}/secoes/migrar-categorias/previa`]: { pratos: 0, categorias: [] },
    [`DELETE ${C}/secoes/s2`]: () => {
      if (falhar) return { status: 422, json: { error: { code: 'RECUSADO', message: 'O EasyStok não conseguiu excluir agora.' } } }
      secoes.splice(1, 1)
      return { json: { data: null } }
    },
    // Outro aparelho pôs um prato em Sopas com a pergunta aberta: o EasyStok recusa e a lista relida traz o prato.
    [`DELETE ${C}/secoes/s3`]: () => {
      secoes.find((s) => s.secaoId === 's3').itens = 1
      return { status: 422, json: { error: { code: 'RECUSADO', message: 'A categoria "Sopas" tem 1 prato(s). Mude os pratos de categoria antes de excluir.' } } }
    },
  } })
  const apagou = () => pedidos.filter((p) => p.metodo === 'DELETE').length
  const pedirParaExcluir = async (nome = 'Doces') => {
    await pagina.getByRole('button', { name: `Mais opções de ${nome}` }).click()
    await pagina.getByRole('menuitem', { name: `Excluir ${nome}` }).click()
  }
  await pedirParaExcluir()
  const janela = pagina.getByRole('dialog', { name: 'Excluir Doces?' })
  await janela.waitFor({ timeout: 4000 }).catch(() => assert.fail(`um toque apagou sem perguntar (${apagou()} exclusão enviada)`))
  await foto(pagina)
  assert.equal(apagou(), 0, 'abrir a pergunta não apaga')
  await janela.getByRole('button', { name: 'Cancelar' }).click()
  await janela.waitFor({ state: 'detached' })
  assert.equal(apagou(), 0, 'Cancelar não apaga')
  assert.equal(await temFoco(pagina.getByRole('button', { name: 'Mais opções de Doces' })), true, 'Cancelar devolve o foco ao menu da categoria')
  await pedirParaExcluir()
  await janela.getByRole('button', { name: 'Excluir', exact: true }).click()
  await janela.getByRole('alert').waitFor()
  assert.match(await texto(janela.getByRole('alert')), /não conseguiu excluir/, 'a falha aparece na própria janela, que segue aberta')
  falhar = false
  await janela.getByRole('button', { name: 'Excluir', exact: true }).click()
  await janela.waitFor({ state: 'detached' })
  assert.equal(await pagina.getByRole('heading', { name: 'Doces' }).count(), 0, 'depois de confirmar, a categoria sai da lista')
  assert.equal(await pagina.getByText(/não conseguiu excluir/).count(), 0, 'e a falha de antes não fica na tela')
  await pedirParaExcluir('Sopas')
  const comPrato = pagina.getByRole('dialog', { name: 'Excluir Sopas?' })
  assert.match(await texto(comPrato), /Nenhum prato está nela/)
  await comPrato.getByRole('button', { name: 'Excluir', exact: true }).click()
  await comPrato.getByRole('alert').waitFor()
  await pagina.getByText('1 prato', { exact: true }).waitFor()
  assert.doesNotMatch(await texto(comPrato), /Nenhum prato está nela/, 'com o prato que entrou, a janela não diz mais que a categoria está vazia')
  assert.equal(await comPrato.getByRole('button', { name: 'Excluir', exact: true }).isDisabled(), true, 'e não oferece excluir de novo')
})

const DETALHE = { nome: 'Lasanha de exemplo', linha: 'PrepararEmCasa', porcao: '800 g', preco: 64, fotoUrl: null, fotos: [], produtoId: 'produto-1', descricao: '', ingredientes: '', alergenos: '', secaoId: null, porcoes: [] }
const abrirPrato = async (abrir, detalhe = DETALHE) => {
  const tela = await abrir('#/m/cardapio/itens', { rotas: {
    [`GET ${C}/gestao`]: PRATOS, [`GET ${C}/prato-1`]: detalhe, [`PUT ${C}/prato-1`]: () => ({ json: { data: detalhe } }),
  } })
  await tela.pagina.getByRole('button', { name: /Editar.*Lasanha de exemplo/ }).first().click()
  await tela.pagina.getByRole('form', { name: 'Ficha do prato' }).waitFor()
  await tela.pagina.getByRole('button', { name: 'Adicionar porção' }).waitFor()
  return tela
}
item('cardápio: Adicionar porção mantém a porção que o prato já tinha', async ({ abrir, foto }) => {
  const { pagina, pedidos } = await abrirPrato(abrir)
  assert.equal(await pagina.getByLabel('Porção', { exact: true }).inputValue(), '800 g', 'o prato de um tamanho só mostra a porção')
  await pagina.getByRole('button', { name: 'Adicionar porção' }).click()
  await foto(pagina)
  const nomes = await pagina.getByLabel('Nome da porção').evaluateAll((campos) => campos.map((c) => c.value))
  assert.deepEqual(nomes, ['800 g', ''], 'a porção que já existia vira a primeira linha e a nova vem em branco')
  assert.equal(await pagina.getByRole('textbox', { name: 'Preço de 800 g' }).inputValue(), '64,00', 'com o preço que ela já tinha')
  assert.equal(await pagina.getByRole('radio', { name: 'Padrão' }).first().isChecked(), true, 'e segue como a padrão')
  await pagina.getByLabel('Nome da porção').nth(1).fill('400 g')
  await pagina.getByRole('textbox', { name: 'Preço de 400 g' }).fill('36')
  await pagina.getByRole('button', { name: /^Salvar/ }).click()
  await pagina.getByRole('form', { name: 'Ficha do prato' }).waitFor({ state: 'detached' })
  const enviado = pedidos.find((p) => p.metodo === 'PUT').corpo
  assert.deepEqual(enviado.porcoes.map((p) => [p.rotulo, p.preco, p.padrao]), [['800 g', 64, true], ['400 g', 36, false]], 'as duas porções vão para o EasyStok')
})
item('cardápio: desistir da porção nova volta ao tamanho único', async ({ abrir }) => {
  const { pagina } = await abrirPrato(abrir)
  const unica = pagina.getByLabel('Porção', { exact: true })
  const adicionar = pagina.getByRole('button', { name: 'Adicionar porção' })
  const desistir = () => pagina.getByRole('button', { name: 'Remover porção sem nome' }).click()
  await adicionar.click()
  await desistir()
  assert.equal(await unica.count(), 1, 'sem a porção nova, o prato volta a ter um tamanho só')
  assert.equal(await unica.inputValue(), '800 g')
  // O que ela corrigiu na linha não se perde ao desistir da outra.
  await adicionar.click()
  const nomes = pagina.getByLabel('Nome da porção')
  assert.equal(await nomes.count(), 2, 'a porção única aparece como a primeira linha')
  await nomes.first().fill('850 g')
  await pagina.getByRole('textbox', { name: 'Preço de 850 g' }).fill('66')
  await desistir()
  assert.equal(await unica.inputValue(), '850 g', 'o nome corrigido volta para o campo')
  assert.equal(await pagina.getByRole('textbox', { name: 'Preço' }).first().inputValue(), '66,00', 'e o preço corrigido também')
  // Peso para mostrar não cabe no prato de um tamanho só: com ele, a linha fica.
  await adicionar.click()
  await pagina.getByLabel('Peso para mostrar').first().fill('850 g')
  await desistir()
  assert.equal(await nomes.count(), 1, 'a linha com peso não some, para não perder o que ela escreveu')
})
// O estoque é ligado pelo nome da porção: "300 g" no lugar de "Individual" nasceria sem saldo.
item('cardápio: quem remove as porções gravadas recomeça de uma linha em branco', async ({ abrir }) => {
  const { pagina } = await abrirPrato(abrir, { ...DETALHE, porcao: '300 g', preco: 32, porcoes: [
    { id: 'v-1', rotulo: 'Individual', peso: '300 g', preco: 32, disponivel: true, padrao: true },
  ] })
  const adicionar = pagina.getByRole('button', { name: 'Adicionar porção' })
  const nomes = () => pagina.getByLabel('Nome da porção').evaluateAll((campos) => campos.map((c) => c.value))
  await pagina.getByRole('button', { name: 'Remover porção Individual' }).click()
  await adicionar.click()
  assert.deepEqual(await nomes(), [''], 'o peso da porção removida não vira nome de porção')
  // O que ela escreve no tamanho único conta e vira a primeira linha, como em qualquer prato.
  for (const [tamanho, preco, linhas] of [['500 g', '32', ['500 g', '']], ['300 g', '45', ['300 g', '']], ['300 g', '32', ['']]]) {
    await pagina.getByRole('button', { name: 'Remover porção sem nome' }).click()
    await pagina.getByLabel('Porção', { exact: true }).fill(tamanho)
    await pagina.getByRole('textbox', { name: 'Preço' }).first().fill(preco)
    await adicionar.click()
    assert.deepEqual(await nomes(), linhas, `com ${tamanho} a R$ ${preco} no tamanho único`)
    if (linhas.length > 1) assert.equal(await pagina.getByRole('textbox', { name: `Preço de ${tamanho}` }).inputValue(), `${preco},00`)
  }
})
item('cardápio: prato sem porção nem preço abre só a linha nova', async ({ abrir }) => {
  const { pagina } = await abrirPrato(abrir, { ...DETALHE, porcao: '', preco: 0 })
  await pagina.getByRole('button', { name: 'Adicionar porção' }).click()
  assert.deepEqual(await pagina.getByLabel('Nome da porção').evaluateAll((campos) => campos.map((c) => c.value)), [''], 'não há porção para manter')
})
item('cardápio: preço negativo de porção é recusado', async ({ abrir, foto }) => {
  const { pagina, pedidos } = await abrirPrato(abrir)
  await pagina.getByRole('button', { name: 'Adicionar porção' }).click()
  const nomes = pagina.getByLabel('Nome da porção')
  for (let i = await nomes.count() - 1; i >= 0; i--) {
    await nomes.nth(i).fill(`Tamanho ${i + 1}`)
    await pagina.getByRole('textbox', { name: `Preço de Tamanho ${i + 1}` }).fill(i === 0 ? '64' : '-20')
  }
  if (await nomes.count() === 1) await pagina.getByRole('textbox', { name: 'Preço de Tamanho 1' }).fill('-20')
  await pagina.getByRole('button', { name: /^Salvar/ }).click()
  const alerta = pagina.getByRole('alert').filter({ hasText: 'preço' }).first()
  await alerta.waitFor()
  await foto(pagina)
  assert.match(await texto(alerta), /Cada porção precisa de preço/)
  assert.equal(gravacoes(pedidos).length, 0, 'nada foi gravado')
})
item('cardápio: o campo de preço lê reais, não centavos', async ({ abrir, foto }) => {
  const { pagina } = await abrirPrato(abrir)
  const preco = pagina.getByRole('textbox', { name: 'Preço' }).first()
  await preco.fill('15000')
  await preco.blur()
  await foto(pagina)
  assert.equal(await preco.inputValue(), '15.000,00', '15000 é quinze mil reais: a dica "Digite os centavos" mandaria errar por cem vezes')
  assert.equal(await pagina.getByText(/digite os centavos/i).count(), 0)
})

// --- Produção --------------------------------------------------------------------------------------------------------
const RECEITAS = [
  { cardapioItemId: 'prato-1', produtoId: 'produto-1', nome: 'Lasanha de exemplo', rendimentoBase: 4, rendimentoUnidade: 'Un', linhas: 1, custoTotal: 10, custoPorRendimento: 2.5, porcoes: 0 },
  { cardapioItemId: 'prato-2', produtoId: 'produto-2', nome: 'Molho de exemplo', rendimentoBase: 2, rendimentoUnidade: 'Kg', linhas: 1, custoTotal: 10, custoPorRendimento: 5, porcoes: 0 },
  { cardapioItemId: 'prato-3', produtoId: 'produto-3', nome: 'Caldo de exemplo', rendimentoBase: 500, rendimentoUnidade: 'Ml', linhas: 1, custoTotal: 10, custoPorRendimento: 0.02, porcoes: 0 },
]
item('calculadora: só as unidades que combinam com o rendimento', async ({ abrir, foto }) => {
  const calculo = ({ corpo }) => ({ json: { data: { produtoFinalNome: 'Molho de exemplo', quantidadeDesejada: corpo.quantidade, unidadeDesejada: corpo.unidade,
    fatorMultiplicador: 1.5, custoEstimadoTotal: 15, tudoDisponivel: true, insumos: [] }, meta: {} } })
  const { pagina, pedidos } = await abrir('#/m/producao/calculadora', { rotas: { [`GET ${P}/receitas`]: RECEITAS, [`POST ${P}/calcular`]: calculo } })
  const receita = pagina.getByLabel('Receita', { exact: true })
  const unidade = pagina.getByLabel('Unidade desejada')
  const oferecidas = () => unidade.locator('option').evaluateAll((os) => os.map((o) => o.textContent))
  await unidade.waitFor()
  assert.equal((await oferecidas()).length, 5, 'sem receita escolhida, a lista vem inteira')
  await receita.selectOption({ label: 'Molho de exemplo' })
  await foto(pagina)
  assert.deepEqual(await oferecidas(), ['gramas', 'quilos'], 'receita que rende em quilo não oferece porções nem litros')
  assert.equal(await unidade.inputValue(), 'Kg', 'e abre na unidade da receita')
  await pagina.getByLabel('Quantidade desejada').fill('3')
  await pagina.getByRole('button', { name: 'Calcular insumos e custo' }).click()
  const calculado = pagina.getByRole('dialog', { name: 'Cálculo de Molho de exemplo' })
  await calculado.waitFor()
  assert.deepEqual(gravacoes(pedidos).map((p) => [p.corpo.produtoId, p.corpo.unidade]), [['produto-2', 'Kg']], 'a unidade que a tela mostra é a que vai para o cálculo')
  await calculado.getByRole('button', { name: 'Fechar cálculo' }).click()
  await calculado.waitFor({ state: 'detached' })
  await unidade.selectOption({ label: 'gramas' })
  assert.equal(await unidade.inputValue(), 'G', 'dentro da família, a escolha é dela')
  await receita.selectOption({ label: 'Lasanha de exemplo' })
  assert.deepEqual(await oferecidas(), ['unidades (porções)'], 'receita que rende em porções só conta porções')
  assert.equal(await unidade.inputValue(), 'Un')
  await receita.selectOption({ label: 'Caldo de exemplo' })
  assert.deepEqual(await oferecidas(), ['mililitros', 'litros'])
})
item('receita: rendimento acima de 1.000.000 recebe a frase certa', async ({ abrir, foto }) => {
  const { pagina, pedidos } = await abrir('#/m/producao/receitas', { rotas: {
    [`GET ${P}/receitas`]: RECEITAS, [`GET ${C}/gestao`]: PRATOS,
    [`GET ${P}/receitas/produto-1`]: { produtoId: 'produto-1', nome: 'Lasanha de exemplo', rendimentoBase: 4, rendimentoUnidade: 'Un', unidadeMedidaBase: 'Un', linhas: [{ insumoId: 'insumo-1', insumo: 'Farinha', quantidade: 1, unidade: 'Kg', custo: 5 }], custoTotal: 5, custoPorRendimento: 1.25 },
    [`GET ${P}/insumos`]: [{ produtoId: 'insumo-1', nome: 'Farinha', unidade: 'Kg', saldo: 10, minimo: 0, custo: 5, receitas: 1 }],
  } })
  await pagina.getByRole('button', { name: 'Editar receita de Lasanha de exemplo', exact: true }).click()
  const ficha = pagina.getByRole('form', { name: 'Receita de Lasanha de exemplo' })
  await ficha.waitFor()
  const alerta = ficha.getByRole('alert').filter({ hasText: 'Não foi possível salvar a receita.' })
  const fraseDe = async (rendimento) => {
    await ficha.getByLabel('Rendimento', { exact: true }).fill(rendimento)
    await ficha.getByRole('button', { name: 'Salvar receita' }).click()
    await alerta.waitFor()
    if (rendimento === '1000001') await foto(pagina)
    const lida = await texto(alerta)
    await alerta.getByRole('button', { name: 'Fechar aviso' }).click()
    await alerta.waitFor({ state: 'detached' })
    return lida
  }
  for (const alto of ['1000001', '2.000.000']) assert.match(await fraseDe(alto), /passa de 1\.000\.000/, `${alto}: a frase diz que o número é alto demais, não que falta ser maior que zero`)
  assert.match(await fraseDe('0'), /maior que zero/, 'o zero segue com a frase dele')
  assert.equal(gravacoes(pedidos).length, 0, 'nada foi gravado')
})

const porcaoGuardada = (variacaoId, rotulo, fisico) => ({ variacaoId, rotulo, saldo: fisico, descoberto: 0, fisico, temLote: true })
const pratoGuardado = (n, nome, saldo, fisico, porcoes = []) => ({ cardapioItemId: `prato-${n}`, produtoId: `produto-${n}`, nome, porcao: '800 g', saldo, descoberto: 0, fisico, porcoes, lotes: [] })
// A Lasanha tem 3 guardadas; o Escondidinho tem 12, todas vencidas (saldo 0); o Nhoque tem duas porções.
const ESTOQUE = { alertas: [], pratos: [
  pratoGuardado(1, 'Lasanha de exemplo', 3, 3), pratoGuardado(2, 'Escondidinho de exemplo', 0, 12),
  pratoGuardado(3, 'Nhoque de exemplo', 22, 22, [porcaoGuardada('v-300', '300 g', 2), porcaoGuardada('v-800', '800 g', 20)]),
] }
item('estoque do dia: contagem absurda pede confirmação', async ({ abrir, foto }) => {
  const gravou = () => ({ json: { data: {} } })
  const { pagina, pedidos } = await abrir('#/m/producao/estoque', { rotas: {
    [`GET ${P}/estoque-do-dia`]: ESTOQUE, [`POST ${C}/prato-1/saldo`]: gravou, [`POST ${C}/prato-2/saldo`]: gravou, [`POST ${C}/prato-3/saldo`]: gravou,
  } })
  const abrirAjuste = async (contagem, prato = 'Lasanha de exemplo', porcao = null) => {
    await pagina.getByRole('button', { name: `Ajustar contagem de ${prato}` }).click()
    if (porcao) await pagina.getByLabel('O que você contou').selectOption(porcao)
    await pagina.getByLabel(`Quantas porções de ${prato} você contou`).fill(contagem)
    await pagina.getByLabel('Motivo do ajuste').fill('Contei o congelador')
    await pagina.getByRole('button', { name: 'Salvar contagem' }).click()
  }
  const gravadas = () => gravacoes(pedidos).map((p) => p.corpo.quantidadeContada)
  await abrirAjuste('30')
  const pergunta = pagina.getByRole('group', { name: /Confirmar a contagem de Lasanha de exemplo/ })
  await pergunta.waitFor({ timeout: 4000 }).catch(() => assert.fail(`o saldo é 3 e a contagem 30 foi gravada sem perguntar (${JSON.stringify(gravadas())})`))
  await foto(pagina)
  const lida = await texto(pergunta)
  assert.ok(/\b30\b/.test(lida) && /\b3\b/.test(lida), `a pergunta mostra os dois números: ${lida}`)
  assert.deepEqual(gravadas(), [], 'perguntar não grava')
  const campo = pagina.getByLabel('Quantas porções de Lasanha de exemplo você contou')
  // O dedo que repete o Enter não responde a pergunta: o foco cai em "Corrigir", e no campo o Enter só pergunta de novo.
  assert.equal(await temFoco(pergunta.getByRole('button', { name: 'Corrigir o número' })), true, 'a pergunta abre com o foco em Corrigir')
  for (let vez = 0; vez < 5; vez++) await pagina.keyboard.press('Enter')
  await campo.press('Enter')
  await campo.press('Enter')
  await pagina.waitForTimeout(200)
  assert.deepEqual(gravadas(), [], 'repetir o Enter não confirma a contagem')
  if (await pergunta.count() === 0) await pagina.getByRole('button', { name: 'Salvar contagem' }).click()
  await pergunta.getByRole('button', { name: 'Corrigir o número' }).click()
  await pergunta.waitFor({ state: 'detached' })
  assert.equal(await temFoco(campo), true, 'Corrigir devolve o foco ao número')
  await pagina.getByRole('button', { name: 'Salvar contagem' }).click()
  await pergunta.waitFor()
  await campo.fill('4')
  assert.equal(await pergunta.count(), 0, 'mudar o número desfaz a pergunta')
  await pagina.getByRole('button', { name: 'Salvar contagem' }).click()
  await campo.waitFor({ state: 'detached' })
  assert.deepEqual(gravadas(), [4], 'a contagem plausível grava direto, sem pergunta')
  await abrirAjuste('30')
  const confirmar = pergunta.getByRole('button', { name: 'Confirmar contagem' })
  for (const [motivo, falta] of [['', /Informe o motivo do ajuste/], ['a'.repeat(501), /Encurte o motivo do ajuste/]]) {
    await pagina.getByLabel('Motivo do ajuste').fill(motivo)
    assert.equal(await confirmar.isDisabled(), true, `com ${motivo.length} letras no motivo, a pergunta não deixa confirmar`)
    assert.match(await texto(pergunta), falta)
  }
  await pagina.getByLabel('Motivo do ajuste').fill('Contei de novo')
  await confirmar.click()
  await campo.waitFor({ state: 'detached' })
  assert.deepEqual(gravadas(), [4, 30], 'confirmar grava o que ela contou')
  assert.equal(gravacoes(pedidos).at(-1).corpo.motivo, 'Contei de novo', 'com o motivo corrigido')
  // Vencida guardada também se conta: 12 guardadas e 12 contadas não é absurdo, embora o saldo seja zero.
  await abrirAjuste('12', 'Escondidinho de exemplo')
  await pagina.getByLabel('Quantas porções de Escondidinho de exemplo você contou').waitFor({ state: 'detached' })
  assert.deepEqual(gravadas(), [4, 30, 12], 'a conta é contra o que está guardado, não contra o saldo')
  // Com porções, a pergunta é sobre a porção escolhida; trocar de porção desfaz.
  await abrirAjuste('30', 'Nhoque de exemplo', 'v-300')
  const doNhoque = pagina.getByRole('group', { name: /Confirmar a contagem de Nhoque de exemplo/ })
  await doNhoque.waitFor()
  await pagina.getByLabel('O que você contou').selectOption('v-800')
  assert.equal(await doNhoque.count(), 0, 'trocar de porção desfaz a pergunta')
  await pagina.getByRole('button', { name: 'Salvar contagem' }).click()
  await pagina.getByLabel('Quantas porções de Nhoque de exemplo você contou').waitFor({ state: 'detached' })
  assert.deepEqual(gravadas(), [4, 30, 12, 30], '30 onde havia 20 não é absurdo')
})

// --- Cozinha ---------------------------------------------------------------------------------------------------------
item('cozinha: Amanhã continua escolhido depois de recarregar', async ({ abrir, foto }) => {
  const { contexto, pagina, pedidos } = await abrir('#/m/cozinha', { agora: new Date('2026-12-28T15:00:00-03:00'), rotas: {
    'GET /api/pedidos/pedido-exemplo': recusa(404, 'Pedido não encontrado.'),
  } })
  const dia = (nome) => pagina.getByRole('radiogroup', { name: 'Dia da fila' }).getByRole('radio', { name: nome })
  await dia('Hoje').waitFor()
  assert.equal(await dia('Hoje').getAttribute('aria-checked'), 'true', 'a Cozinha abre em Hoje')
  await dia('Amanhã').click()
  assert.equal(await dia('Amanhã').getAttribute('aria-checked'), 'true')
  await pagina.reload({ waitUntil: 'domcontentloaded' })
  await dia('Hoje').waitFor()
  await foto(pagina)
  assert.equal(await dia('Amanhã').getAttribute('aria-checked'), 'true', 'recarregar não pode voltar para Hoje')
  pedidos.length = 0
  await pagina.reload({ waitUntil: 'domcontentloaded' })
  await dia('Hoje').waitFor()
  await pagina.waitForTimeout(300)
  const lidas = pedidos.filter((p) => p.caminho === '/api/kds/pedidos').map((p) => p.busca.get('data'))
  assert.ok(lidas.length > 0 && lidas.every((data) => data === '2026-12-29'), `a fila lida é a de amanhã, desde o primeiro pedido: ${JSON.stringify(lidas)}`)
  // Virou o dia: o amanhã de ontem é hoje.
  await contexto.clock.setFixedTime(new Date('2026-12-29T08:00:00-03:00'))
  await pagina.reload({ waitUntil: 'domcontentloaded' })
  await dia('Hoje').waitFor()
  assert.equal(await dia('Hoje').getAttribute('aria-checked'), 'true', 'no dia seguinte a fila volta para Hoje')
  await dia('Amanhã').click()
  await dia('Hoje').click()
  await pagina.reload({ waitUntil: 'domcontentloaded' })
  await dia('Hoje').waitFor()
  assert.equal(await dia('Hoje').getAttribute('aria-checked'), 'true', 'Hoje escolhido também vale depois de recarregar')
  // Sair da Cozinha e voltar começa em Hoje, como sempre foi: só o recarregar lembra.
  await dia('Amanhã').click()
  await pagina.evaluate(() => { location.hash = '#/' })
  await dia('Hoje').waitFor({ state: 'detached' })
  await pagina.evaluate(() => { location.hash = '#/m/cozinha' })
  await dia('Hoje').waitFor()
  assert.equal(await dia('Hoje').getAttribute('aria-checked'), 'true', 'quem sai e volta encontra a fila de hoje')
  // O link de um pedido abre na fila de hoje, mesmo com Amanhã lembrado: é nela que o aviso procura o pedido.
  // A leitura de amanhã termina antes da troca: atrasada, ela contaria como pedido da página nova.
  const amanhaLido = pagina.waitForResponse((r) => r.url().includes('/api/kds/pedidos?data=2026-12-30'))
  await dia('Amanhã').click()
  await amanhaLido
  await pagina.evaluate(() => { location.hash = '#/cozinha/pedido/pedido-exemplo' })
  pedidos.length = 0
  await pagina.reload({ waitUntil: 'domcontentloaded' })
  await pagina.getByRole('dialog').waitFor()
  const pelaLigacao = pedidos.filter((p) => p.caminho === '/api/kds/pedidos').map((p) => p.busca.get('data'))
  assert.ok(pelaLigacao.length > 0 && pelaLigacao.every((data) => data === null), `pelo link a fila lida é a de hoje: ${JSON.stringify(pelaLigacao)}`)
})

// --- Entregas --------------------------------------------------------------------------------------------------------
item('entregas: quem não lê o cadastro não vê "Cadastrar janelas e frete"', async ({ abrir, foto }) => {
  const operador = await abrir('#/m/entregas', { acoes: OPERADOR })
  await operador.pagina.getByRole('heading', { level: 1 }).first().waitFor()
  await operador.pagina.getByText('Carregando o dia…').waitFor({ state: 'detached' })
  await operador.pagina.waitForTimeout(500)
  await foto(operador.pagina)
  assert.equal(await operador.pagina.getByRole('button', { name: 'Cadastrar janelas e frete' }).count(), 0)
  assert.equal(operador.pedidos.some((p) => p.caminho.startsWith(E)), false, 'e a tela não pede o cadastro, que voltaria 403')
  const gerencia = await abrir('#/m/entregas')
  await gerencia.pagina.getByRole('button', { name: 'Cadastrar janelas e frete' }).first().waitFor()
  // Sem o perfil na resposta, o endereço direto do cadastro também não pede nada: volta para o painel.
  const semPerfil = await abrir('#/m/entregas/janelas', { acoes: null })
  await semPerfil.pagina.waitForFunction(() => location.hash === '#/m/entregas/painel')
    .catch(() => assert.fail(`sem o perfil, a tela ficou em ${new URL(semPerfil.pagina.url()).hash}`))
  assert.equal(semPerfil.pedidos.some((p) => p.caminho.startsWith(E)), false, 'sem o perfil, nenhum pedido ao cadastro')
})
item('entregas: 403 no cadastro vira mensagem de permissão', async ({ abrir, foto }) => {
  const negado = recusa(403, 'Seu usuário não tem permissão para isso.')
  const { pagina } = await abrir('#/m/entregas/janelas', { rotas: {
    [`GET ${E}/janelas`]: negado, [`GET ${E}/zonas`]: negado, [`GET ${E}/bloqueios`]: negado, [`GET ${E}/raio`]: negado,
  } })
  const conteudo = pagina.getByRole('main')
  await conteudo.getByText(/não carregou|não abre o cadastro/).first().waitFor()
  await foto(pagina)
  const lido = await texto(conteudo)
  assert.doesNotMatch(lido, /não carregou/, 'falta de permissão não é falha de carga')
  assert.match(lido, /Seu perfil não abre o cadastro de entregas/)
  assert.equal(await conteudo.getByRole('button', { name: /Atualizar cadastro|Tentar de novo/ }).count(), 0, 'não oferece tentar de novo')
})
item('entregas: falha de verdade no cadastro segue com o botão de atualizar', async ({ abrir }) => {
  const caiu = recusa(503, 'O serviço está fora do ar.')
  const { pagina } = await abrir('#/m/entregas/janelas', { rotas: { [`GET ${E}/janelas`]: caiu, [`GET ${E}/zonas`]: caiu, [`GET ${E}/bloqueios`]: caiu, [`GET ${E}/raio`]: caiu } })
  await pagina.getByRole('main').getByRole('alert').getByRole('button', { name: 'Atualizar cadastro' }).waitFor()
})

// --- Financeiro ------------------------------------------------------------------------------------------------------
item('extrato: suprimento e sangria não entram nos totais', async ({ abrir, foto }) => {
  const em = '2026-12-28T10:00:00-03:00'
  const mov = (id, tipo, categoria, valor) => ({ id, tipo, categoria, descricao: categoria, valor, dataMovimento: em, metodo: 'dinheiro', estornadoEm: null })
  const movimentos = [mov('m1', 'entrada', 'Suprimento', 100), mov('m2', 'saida', 'Sangria', 350), mov('m3', 'saida', 'Gás', 40)]
  const { pagina } = await abrir('#/m/financeiro/extrato', { agora: new Date('2026-12-28T15:00:00-03:00'), rotas: {
    'GET /api/caixa/movimentos': movimentos,
    'GET /api/caixa/linhas': [{ hora: em, tipo: 'pagamento', valor: 300, metodo: 'pix', origem: 'Pedido', pedidoNumeroDoDia: 5 }],
  } })
  await pagina.getByRole('heading', { name: 'Hoje' }).waitFor()
  await foto(pagina)
  const lido = await texto(pagina.getByRole('main'))
  const total = (nome) => lido.match(new RegExp(`${nome} ([+−-]? ?R\\$ [\\d.,]+)`))?.[1]?.replace(/\s/g, '')
  assert.deepEqual({ entradas: total('Entradas'), saidas: total('Saídas'), resultado: total('Resultado') }, { entradas: 'R$300,00', saidas: 'R$40,00', resultado: '+R$260,00' },
    'o dinheiro que só trocou de lugar não é entrada nem saída')
  assert.equal(total('Resultado do dia'), '+R$260,00', 'o resultado do dia segue a mesma conta')
  for (const nome of ['Suprimento', 'Sangria']) {
    const linha = pagina.getByRole('listitem').filter({ hasText: nome })
    assert.equal(await linha.count(), 1, `${nome} continua na lista`)
    assert.match(await texto(linha), /Não conta nos totais/, `${nome} diz por que não soma`)
  }
  assert.doesNotMatch(await texto(pagina.getByRole('listitem').filter({ hasText: 'Gás' })), /Não conta/)
})
item('financeiro: Visão geral e Relatórios dizem que ainda somam suprimento e sangria', async ({ abrir, foto }) => {
  const em = '2026-12-01T03:00:00Z'
  const rotas = {
    'GET /api/financeiro/dashboard': { totalAVencer30dPagar: 0, totalAVencer30dReceber: 0, totalVencidoPagar: 0, totalVencidoReceber: 0, totalPagoMes: 390, totalRecebidoMes: 400, qtdContasPagarAVencer30d: 0, qtdContasReceberAVencer30d: 0 },
    'GET /api/financeiro/fluxo-caixa': [{ inicioBucket: em, fimBucket: em, rotulo: 'dez/2026', previstoPagar: 0, previstoReceber: 0, realizadoPagar: 390, realizadoReceber: 400 }],
  }
  for (const [tela, espera] of [['visao-geral', 'R$ 400,00'], ['relatorios', 'dez/2026']]) {
    const { pagina } = await abrir(`#/m/financeiro/${tela}`, { agora: new Date('2026-12-28T15:00:00-03:00'), rotas })
    await pagina.getByRole('main').getByText(espera).first().waitFor()
    if (tela === 'visao-geral') await foto(pagina)
    assert.match(await texto(pagina.getByRole('main')), /suprimento e sangria/i, `${tela}: o número difere do Extrato e a tela diz por quê`)
  }
})

// ---------------------------------------------------------------------------------------------------------------------
const escolhidos = itens.filter(({ nome }) => !process.env.SO || nome.includes(process.env.SO))
const falhas = []
const fila = [...escolhidos.entries()]
await Promise.all(Array.from({ length: 3 }, async () => {
  for (let v; (v = fila.shift());) {
    const [i, { nome, corpo }] = v
    const abertas = []
    const abrirNoItem = async (...args) => { const tela = await abrir(...args); abertas.push(tela); return tela }
    const foto = (pagina) => (FOTOS ? pagina.screenshot({ path: join(FOTOS, `${String(i + 1).padStart(2, '0')}-${nome.replace(/[^\p{L}\d]+/gu, '-').slice(0, 60)}.png`) }) : null)
    try {
      await corpo({ abrir: abrirNoItem, foto })
      const quebras = abertas.flatMap((t) => t.quebras)
      assert.deepEqual(quebras, [], 'a tela não pode quebrar')
      console.log(`ok     ${nome}`)
    } catch (erro) {
      falhas.push(nome)
      console.log(`FALHA  ${nome}\n         ${erro.message.split('\n').slice(0, 6).join('\n         ')}`)
      if (FOTOS && abertas.length) await abertas.at(-1).pagina.screenshot({ path: join(FOTOS, `FALHA-${String(i + 1).padStart(2, '0')}.png`) }).catch(() => {})
    } finally { await Promise.all(abertas.map((t) => t.contexto.close())) }
  }
}))
await navegador.close()
console.log(`\n${escolhidos.length - falhas.length} de ${escolhidos.length} itens certos.`)
process.exitCode = falhas.length > 0 ? 1 : 0
