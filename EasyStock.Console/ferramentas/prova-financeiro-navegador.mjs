// UI real do Console com API controlada. Não usa nem altera dados da loja.
// PLAYWRIGHT_MODULE aponta uma instalação existente; CONSOLE_URL aponta o Vite em modo API.
import assert from 'node:assert/strict'
import { createRequire, registerHooks } from 'node:module'
import { mkdirSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
const require = createRequire(import.meta.url)
registerHooks({ resolve(spec, contexto, proximo) {
  if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
    try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
  }
  return proximo(spec, contexto)
} })
const { MODULOS, hashDoModulo, telasDoMenu } = await import('../src/dominio/modulos.js')
const { telaCongelada, moduloCongelado } = await import('../src/dominio/congelados.js')
const { HASH_HALL } = await import('../src/dominio/rota.js')
const { itensDoTrilho } = await import('../src/dominio/trilhoDoConsole.js')
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5186'
const evidencias = process.env.EVIDENCIAS_UX ?? 'builds/prova-financeiro'
mkdirSync(evidencias, { recursive: true })
const capturas = []
// #2258: o tema mora atrás do avatar da conta; abre o menu, escolhe e fecha.
async function escolherTema(page, nome) {
  // No celular a conta fica no pé do Menu do módulo: abre o Menu antes e fecha depois.
  const noCelular = page.viewportSize().width <= 640
  if (noCelular) await page.getByRole('button', { name: /^Menu de / }).click()
  await page.getByRole('button', { name: /^Conta de / }).locator('visible=true').first().click()
  await page.getByRole('group', { name: 'Conta', exact: true }).getByRole('radio', { name: nome, exact: true }).click()
  await page.keyboard.press('Escape')
  await page.getByRole('group', { name: 'Conta', exact: true }).waitFor({ state: 'hidden' })
  if (noCelular) {
    await page.keyboard.press('Escape')
    await page.getByRole('dialog', { name: /^Menu de / }).waitFor({ state: 'hidden' })
  }
}

// #2258 (F4): com algo digitado, o Esc pergunta antes de descartar.
async function descartarDigitado(page, modal) {
  await page.keyboard.press('Escape')
  await modal.getByRole('button', { name: 'Sair', exact: true }).click()
  await modal.waitFor({ state: 'hidden' })
}

// Chip das contas pelo nome exato; o "✓" do ativo é decorativo e fica fora do nome (#2272).
function chip(page, nome, pressionado) {
  const grupo = page.getByRole('group', { name: 'Mostrar contas', exact: true })
  return grupo.getByRole('button', { name: nome, exact: true, ...(pressionado ? { pressed: true } : {}) })
}

function moduloAtivoNoTrilho(page, modulo) {
  return page.getByRole('navigation', { name: 'Módulos da loja', exact: true }).locator(`a[href="${hashDoModulo(modulo.id)}"][aria-current="page"]`)
}

async function capturarTela(page, modulo, tela, tema) {
  if (tela.indisponivelNaApi) {
    const principal = page.getByRole('main')
    await principal.getByText('Em preparação', { exact: true }).waitFor()
    assert.equal(await principal.locator('input, select, textarea, button').count(), 0, `${modulo.id}/${tela.id}: sem controles de demonstração`)
    assert.doesNotMatch(await principal.innerText(), /BEMVINDA10|BABA15|Cadastrar credencial|Desativar|Registre a primeira produção pela tabela/)
    const destino = modulo.id === 'cozinha' ? hashDoModulo('producao', 'producao') : HASH_HALL
    assert.equal(await principal.locator(`a[href="${destino}"]`).count(), 1)
  }
  await page.evaluate(async () => {
    await document.fonts.ready
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))
  })
  const viewport = page.viewportSize()
  const arquivo = `tela-${modulo.id}-${tela.id}-${viewport.width}-${tema}.png`
  await page.screenshot({ path: join(evidencias, arquivo), fullPage: true })
  capturas.push({ modulo: modulo.id, tela: tela.id, rota: hashDoModulo(modulo.id, tela.id), arquivo, viewport, tema, tipoProva: 'HTTP controlado' })
  writeFileSync(join(evidencias, 'indice-telas.json'), JSON.stringify(capturas, null, 2))
}
// #1871: o Sair e quem está logado moram atrás do avatar; a prova abre o menu da conta e confere os dois.
async function conferirSessao(page) {
  // #2433: logo após o reload, "Carregando seus módulos" tem o próprio Sair. Conta só com a moldura pronta (avatar à vista).
  const avatar = page.getByRole('button', { name: /^Conta de / }).locator('visible=true').first()
  // No celular a conta fica no pé do Menu do módulo.
  const noCelular = page.viewportSize().width <= 640
  if (noCelular) await page.getByRole('button', { name: /^Menu de / }).click()
  await avatar.waitFor()
  // #2258 (A9): em qualquer largura não há Sair solto; ele e a conta moram atrás do avatar à vista.
  assert.equal(await page.getByRole('button', { name: 'Sair', exact: true }).count(), 0)
  await avatar.click()
  const camada = page.getByRole('group', { name: 'Conta', exact: true })
  assert.equal(await camada.getByRole('button', { name: 'Sair', exact: true }).count(), 1)
  await camada.getByText('Dona de teste', { exact: true }).waitFor()
  await camada.getByText('Empresa de teste', { exact: true }).waitFor()
  await avatar.click()
  await camada.waitFor({ state: 'hidden' })
  if (noCelular) {
    await page.keyboard.press('Escape')
    await page.getByRole('dialog', { name: /^Menu de / }).waitFor({ state: 'hidden' })
  }
}
const empresaId = '11111111-1111-4111-8111-111111111111'
const categoriaId = '33333333-3333-4333-8333-333333333333'
const contaId = '44444444-4444-4444-8444-444444444444'
const parcelaId = '55555555-5555-4555-8555-555555555555'
const pagamentoId = '66666666-6666-4666-8666-666666666666'
const hoje = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' }).format(new Date())
const instante = `${hoje}T12:00:00-03:00`
// #3389: o rótulo do fluxo é o do mês corrente (antes, "Outubro" fixo em novembro) e os dias anteriores do Caixa variam.
const mesDoRotulo = new Intl.DateTimeFormat('pt-BR', { month: 'long', timeZone: 'UTC' }).format(new Date(`${hoje}T12:00:00Z`)).replace(/^./, (letra) => letra.toUpperCase())
const diasAtras = (dia) => Math.round((Date.parse(`${hoje}T12:00:00Z`) - Date.parse(`${dia}T12:00:00Z`)) / 86400000)
const conta = { id: contaId, empresaId, descricao: 'Compra de embalagens', categoriaFinanceiraId: categoriaId, centroCustoId: null, valorTotal: 100, totalPago: 0, totalRecebido: 0, pendente: 100, status: 'Aberta', dataEmissao: instante, observacoes: 'Conferir comprovante', parcelas: [{ id: parcelaId, numero: 1, valor: 100, valorPago: 0, saldo: 100, status: 'Pendente', dataVencimento: instante, pagamentos: [] }] }
const contaReceber = structuredClone(conta)
contaReceber.id = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'
contaReceber.descricao = 'Venda de encomenda'
contaReceber.parcelas[0].id = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
// #2395: a Dona da navegação recebe as leituras de Cadastros expostas por /auth/me/modulos.
// #2813: e `verFechamentosLegados`, que o servidor manda a quem é Gerente ou acima (AuthController.GetModulos). Sem ela o
// menu do Financeiro perde "Fechamentos do aparelho" e o DOM fica com uma tela a menos que o catálogo.
const acoes = Object.fromEntries(['visualizarContasPagar', 'visualizarContasReceber', 'gerenciarContasPagar', 'gerenciarContasReceber', 'gerenciarCategoriasFinanceiras', 'gerenciarCentrosCusto', 'gerenciarCaixa', 'editarProducao', 'editarCardapio', 'editarAtendimento', 'verCadastrosProdutos', 'verCadastrosFornecedores', 'verCadastrosFinanceiros', 'verPedidos', 'verFechamentosLegados', 'verAparelhos'].map((nome) => [nome, true]))
// #2813: fechamento do aparelho antigo como a API manda (chaves reais de `totals`), com valores inventados.
const fechamentoDoAparelho = { id: 'fch-prova-1', importId: '00000000-0000-0000-0000-000000000001', dateKey: '2026-03-02', closedAt: '2026-03-02T21:30:00Z', closedBy: 'Operadora de teste', notes: null, origem: 'aparelho-legado', totals: { sold: 1234.5, in: 200, out: 50.25, balance: 1384.25, conferredBalance: null, entriesCount: 12, ordersCount: 9 } }
let leiturasDosFechamentos = 0
const linksDoTrilho = (moduloId, telaId) => itensDoTrilho({ permite: (id) => modulosPermitidos.has(id), acoes, fonteApi: true, onde: { moduloId, telaId } }).filter((item) => item.href).length
let modulosPermitidos = new Set(MODULOS.map(modulo => modulo.id))
const escritas = []
const erros = []
let falhaDeGravacao = false
let falhaDoPagamento = false
let falhaDeConversas = false
// #2433: atrasa a carga dos módulos para a prova ver a tela "Carregando seus módulos", que tem um Sair próprio.
let atrasoDosModulos = 0
let shaDoDocumento, versaoPublicada, respostaInvalida = false
const browser = await chromium.launch({ headless: true })
let paginaProva
try {
  const context = await browser.newContext({ viewport: { width: 1440, height: 960 }, reducedMotion: 'reduce' })
  await context.grantPermissions(['local-network-access'], { origin: origem })
  await context.addInitScript(({ empresaId }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'teste-ui-controlado', expiraEm: Date.now() + 3600000, empresa: { id: empresaId, nome: 'Empresa de teste' }, usuario: { id: '22222222-2222-4222-8222-222222222222', nome: 'Dona de teste' } })), { empresaId })
  // Emula somente a troca de versão, mantendo o JS/CSS reais do pacote servido.
  await context.route(origem + '/**', async route => {
    const request = route.request(), caminho = new URL(request.url()).pathname
    if (caminho === '/versao.json') return route.fulfill(respostaInvalida ? { contentType: 'application/json', body: 'indisponível' } : { json: { sha: versaoPublicada } })
    if (request.resourceType() !== 'document') return route.continue()
    const resposta = await route.fetch()
    let html = await resposta.text()
    shaDoDocumento ??= html.match(/easystok-console-sha" content="([a-f0-9]{40})"/)?.[1] ?? 'a'.repeat(40)
    versaoPublicada ??= shaDoDocumento
    html = html.includes('<meta name="easystok-console-sha"')
      ? html.replace(/(easystok-console-sha" content=")[a-f0-9]{40}/, '$1' + shaDoDocumento)
      : html.replace('<head>', `<head><meta name="easystok-console-sha" content="${shaDoDocumento}">`)
    return route.fulfill({ response: resposta, body: html })
  })
  await context.route('**/api/**', async (route) => {
    const request = route.request(), url = new URL(request.url()), caminho = url.pathname, metodo = request.method()
    if (!caminho.startsWith('/api/')) return route.continue()
    const ok = (data, meta = {}) => route.fulfill({ json: { data, meta } })
    const aReceber = caminho.startsWith('/api/contas-a-receber')
    const contaAtual = aReceber ? contaReceber : conta
    if (falhaDeConversas && caminho === '/api/atendimento/conversas') return route.fulfill({ status: 400, json: { error: { message: 'Consulta de conversas indisponível na prova' } } })
    if (metodo !== 'GET') {
      const corpo = request.postDataJSON()
      escritas.push({ caminho, metodo, corpo })
      if (falhaDoPagamento && caminho.endsWith('/pagamentos')) return route.fulfill({ status: 400, json: { error: { message: 'Rede indisponível na prova' } } })
      if (falhaDeGravacao && caminho === '/api/contas-a-pagar') return route.fulfill({ status: 400, json: { error: { message: 'Categoria de teste indisponível' } } })
      if (caminho.startsWith('/api/contas-a-') || caminho.startsWith('/api/financeiro/')) {
        if (corpo) assert.equal(corpo.empresaId, empresaId)
        if (caminho.endsWith('/pagamentos')) {
          assert.equal(corpo.valor, 100); assert.ok(corpo.gatewayTransactionId)
          contaAtual.parcelas[0].saldo = 0; contaAtual.parcelas[0].valorPago = 100
          contaAtual.parcelas[0].pagamentos = [{ id: aReceber ? 'cccccccc-cccc-4ccc-8ccc-cccccccccccc' : pagamentoId, valor: 100, metodo: corpo.metodo, status: 'Confirmado', dataPagamento: corpo.dataPagamento, movimentoCaixaId: aReceber ? 'dddddddd-dddd-4ddd-8ddd-dddddddddddd' : '77777777-7777-4777-8777-777777777777' }]
          contaAtual.totalPago = 100; contaAtual.totalRecebido = 100; contaAtual.pendente = 0; contaAtual.status = 'Paga'
        }
        if (caminho.endsWith('/estornar')) { contaAtual.parcelas[0].pagamentos[0].status = 'Estornado'; contaAtual.parcelas[0].saldo = 100; contaAtual.pendente = 100; contaAtual.totalPago = 0; contaAtual.totalRecebido = 0; contaAtual.status = 'Aberta' }
        if (caminho.endsWith('/cancelar')) contaAtual.status = 'Cancelada'
        if (caminho.endsWith('/emitir')) contaAtual.status = 'Aberta'
        if (metodo === 'PATCH') contaAtual.descricao = corpo.descricao ?? contaAtual.descricao
      }
      return ok(contaAtual)
    }
    if (caminho === '/api/auth/me/modulos' && atrasoDosModulos) await new Promise(resolve => setTimeout(resolve, atrasoDosModulos))
    if (caminho === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map(({ id }) => ({ id, liberado: modulosPermitidos.has(id) })), acoes })
    if (caminho === '/api/financeiro/categorias') return ok([{ id: categoriaId, nome: 'Operação', tipo: 'Ambas', ativa: true }])
    if (caminho === '/api/financeiro/centros-custo') return ok([])
    if (caminho === '/api/financeiro/dashboard') return ok({ totalAVencer30dPagar: 100, totalAVencer30dReceber: 100, totalVencidoPagar: 0, totalVencidoReceber: 0, totalPagoMes: 100, totalRecebidoMes: 200, qtdContasPagarAVencer30d: 1, qtdContasReceberAVencer30d: 1 })
    if (caminho === '/api/financeiro/fluxo-caixa') return ok([{ inicioBucket: instante, fimBucket: instante, rotulo: mesDoRotulo, previstoPagar: 100, previstoReceber: 200, realizadoPagar: 50, realizadoReceber: 200 }])
    if (/^\/api\/contas-a-(pagar|receber)$/.test(caminho)) return ok([contaAtual], { total: 1, page: 1, limit: 20 })
    if (/^\/api\/contas-a-(pagar|receber)\//.test(caminho)) return ok(contaAtual)
    if (caminho === '/api/caixa/movimentos') return ok([{ id: '88888888-8888-4888-8888-888888888888', tipo: 'saida', descricao: 'Despesa avulsa', valor: 30, dataMovimento: instante, metodo: 'dinheiro' }], { total: 1, page: 1, limit: 100 })
    // #2262: o Pix do pedido pago pelo Mercado Pago chega pelas linhas do Caixa, fora dos movimentos.
    if (caminho === '/api/caixa/linhas') return ok([{ hora: instante, tipo: 'pagamento', valor: 19, metodo: 'pix', origem: 'Pedido', pedidoNumeroDoDia: 5 }])
    if (caminho === '/api/caixa/dia') {
      const data = url.searchParams.get('data') ?? hoje
      // #3389: hoje segue aberto; os anteriores alternam fechado, sem movimento e aberto (o aberto sem lançamento é o caso do "dia com movimento").
      const situacao = ['aberto', 'fechado', 'sem-movimento'][Math.max(0, diasAtras(data)) % 3]
      if (situacao === 'fechado') return ok({ data, aberto: false, fechado: true, saldoInicial: 100, saldoEsperado: 220, totalVendas: 120, movimentos: [], linhasExtras: [] })
      if (situacao === 'sem-movimento') return ok({ data, aberto: false, fechado: false, saldoInicial: 0, saldoEsperado: 0, movimentos: [], linhasExtras: [] })
      return ok({ data, aberto: true, fechado: false, saldoInicial: 100, saldoEsperado: 100, movimentos: [], linhasExtras: [] })
    }
    // #2813: a API do aparelho antigo responde `{ itens, ignorados }` cru, fora do envelope `{ data }`.
    if (caminho === '/api/mobile/legacy-import/fechamentos') { leiturasDosFechamentos++; return route.fulfill({ json: { itens: [fechamentoDoAparelho], ignorados: 1 } }) }
    if (caminho === '/api/atendimento/configuracao') return ok({})
    if (caminho === '/api/atendimento/agenda') return ok({ lojaDisponivel: false, dias: [] })
    if (caminho === '/api/atendimento/producao/insumos') return ok([{ produtoId: 'insumo', nome: 'Molho sugo', unidade: 'G', saldo: 1000, minimo: 500, custo: 0.02, receitas: 1 }])
    if (caminho === '/api/atendimento/producao/perdas') return ok({ de: hoje, ate: hoje, valor: 0, porMotivo: [], porProduto: [], lancamentos: [] })
    if (caminho === '/api/atendimento/comanda/cardapio/secoes') return ok([{ secaoId: 'secao', nome: 'Massas', ordem: 1, visivel: true, itens: 0 }])
    if (caminho === '/api/notificacoes/badge') return ok({ count: 0 })
    if (/nao-lidas|não-lidas|count/.test(caminho)) return ok({ total: 0 })
    return ok([])
  })
  const page = await context.newPage()
  paginaProva = page
  page.on('pageerror', (erro) => erros.push(erro.message))
  page.on('console', (mensagem) => {
    if (mensagem.type() === 'error' && !/Failed to load resource: the server responded with a status of 400/.test(mensagem.text())) erros.push(mensagem.text())
  })
  let telasVerificadas = 0
  for (const modulo of MODULOS) {
    const telas = telasDoMenu(modulo, { fonteApi: true })
    // Módulo congelado (#1891) não tem menu nem rota; a prova-congelados cobre que ele cai no hall.
    if (!telas.length) continue
    for (const telaId of [undefined, ...telas.map(tela => tela.id)]) {
      await page.goto(origem + '/' + hashDoModulo(modulo.id, telaId))
      // O Balcão é a referência aprovada e conserva seu próprio painel lateral.
      if (modulo.id === 'atendimento' && (telaId === undefined || telaId === 'balcao')) {
        await page.getByRole('navigation', { name: 'Navegação', exact: true }).waitFor()
        if (telaId) await capturarTela(page, modulo, telas.find(tela => tela.id === telaId), 'light')
        telasVerificadas++
        continue
      }
      // #2258 (K2): módulo de uma tela só não tem menu de telas; o trilho marca o módulo ativo.
      if (telas.length > 1) {
        const navegacao = page.getByRole('navigation', { name: `Telas de ${modulo.nome}`, exact: true })
        await navegacao.waitFor()
        await navegacao.locator(`a[href="${hashDoModulo(modulo.id, telaId ?? telas[0].id)}"][aria-current="page"]`).waitFor()
        assert.equal(await navegacao.getByRole('link').count(), telas.length, `${modulo.id}/${telaId ?? '(entrada)'}`)
        const ativa = navegacao.locator('[aria-current="page"]')
        assert.equal(await ativa.getAttribute('href'), hashDoModulo(modulo.id, telaId ?? telas[0].id))
      } else {
        await moduloAtivoNoTrilho(page, modulo).waitFor()
        assert.equal(await page.getByRole('navigation', { name: `Telas de ${modulo.nome}`, exact: true }).count(), 0)
      }
      assert.equal(await page.getByRole('navigation', { name: 'Módulos da loja', exact: true }).getByRole('link').count(), linksDoTrilho(modulo.id, telaId))
      // #3004: os links vêm da mesma fonte do trilho (`itensDoTrilho`): Início, áreas, atalhos e os itens que só existem no Balcão (que fora dele viram link para ele).
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
      if (modulo.id === MODULOS[0].id && telaId === undefined) await escolherTema(page, 'Claro')
      if (telaId) await capturarTela(page, modulo, telas.find(tela => tela.id === telaId), 'light')
      telasVerificadas++
    }
    await page.goto(origem + '/' + hashDoModulo(modulo.id))
    if (modulo.id === 'atendimento') await page.getByRole('navigation', { name: 'Navegação', exact: true }).waitFor()
    else if (telas.length <= 1) await moduloAtivoNoTrilho(page, modulo).waitFor()
    else await page.getByRole('navigation', { name: `Telas de ${modulo.nome}`, exact: true }).locator(`a[href="${hashDoModulo(modulo.id, telas[0].id)}"][aria-current="page"]`).waitFor()
    if (modulo.id === 'cardapio') await page.getByRole('button', { name: 'Novo prato', exact: true }).first().waitFor()
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))))
    await page.screenshot({ path: join(evidencias, `navegacao-${modulo.id}.png`) })
    if (modulo.id === 'cardapio') {
      await page.getByRole('button', { name: 'Novo prato', exact: true }).first().waitFor()
      const botoes = await page.getByRole('button', { name: 'Novo prato', exact: true }).evaluateAll(nos => nos.map(no => {
        const r = no.getBoundingClientRect()
        const faixa = document.createRange()
        faixa.selectNodeContents(no)
        const conteudo = faixa.getBoundingClientRect()
        return { esquerda: r.left, direita: r.right, conteudoDireita: conteudo.right, viewport: innerWidth }
      }))
      assert.ok(botoes.length > 0 && botoes.every(b => b.esquerda >= 0 && b.direita <= b.viewport && b.conteudoDireita <= b.direita), JSON.stringify(botoes))
    }
  }
  await page.setViewportSize({ width: 390, height: 844 })
  await escolherTema(page, 'Escuro')
  for (const modulo of MODULOS) {
    for (const tela of telasDoMenu(modulo, { fonteApi: true })) {
      await page.goto(origem + '/' + hashDoModulo(modulo.id, tela.id))
      await page.locator('[data-inicio-tela]').waitFor()
      await capturarTela(page, modulo, tela, 'dark')
    }
  }
  await page.setViewportSize({ width: 1440, height: 960 })
  await escolherTema(page, 'Claro')
  // #1891: o financeiro gerencial (contas, extrato, relatórios, categorias) está congelado em
  // dominio/congelados.js. O percurso abaixo só vale quando as telas voltarem à lista viva.
  if (telaCongelada('financeiro', 'pagar')) {
    assert.deepEqual(erros, [], 'sem erros de página ou console nas rotas vivas')
    console.log(`OK (parcial): ${telasVerificadas} rotas dos módulos vivos e navegação lateral conferidas; financeiro gerencial CONGELADO (#1891), percurso das contas, relatórios e categorias pulado.`)
    await browser.close()
    process.exit(0)
  }
  // #2813: Fechamentos do aparelho. A Dona tem `verFechamentosLegados` e a aba lê a API falsa, só para consulta. Sem a ação
  // a aba some do menu, a rota direta cai na primeira tela viva e a leitura de gerência nem sai do navegador.
  const moduloFinanceiro = MODULOS.find(({ id }) => id === 'financeiro')
  const rotaDosFechamentos = hashDoModulo('financeiro', 'fechamentos-legados')
  await page.goto(origem + '/' + rotaDosFechamentos)
  const principalDosFechamentos = page.getByRole('main', { name: 'Fechamentos do aparelho', exact: true })
  await principalDosFechamentos.getByRole('heading', { name: '2 de março de 2026', exact: true }).waitFor()
  await principalDosFechamentos.getByText(/Fechado em 02\/03\/2026.*18:30 por Operadora de teste/).waitFor()
  await principalDosFechamentos.getByText('Não conferida', { exact: true }).waitFor()
  await principalDosFechamentos.getByText('1 fechamento do aparelho não pôde ser lido e ficou fora desta lista.', { exact: true }).waitFor()
  assert.equal(await principalDosFechamentos.locator('input, select, textarea, button').count(), 0, 'Fechamentos do aparelho: só consulta, sem controle que grave')
  assert.ok(leiturasDosFechamentos > 0, 'a aba leu a API do aparelho antigo')
  assert.deepEqual(escritas.filter((item) => item.caminho.includes('/legacy-import/')), [], 'nenhuma escrita na API do aparelho antigo')
  await page.screenshot({ path: join(evidencias, 'financeiro-fechamentos-do-aparelho.png') })
  acoes.verFechamentosLegados = false
  const semAcao = telasDoMenu(moduloFinanceiro, { fonteApi: true, acoes })
  assert.equal(semAcao.length, 8, 'sem a ação, o Financeiro volta às oito telas de antes da #2813')
  const leiturasAntes = leiturasDosFechamentos
  await page.reload()
  await page.waitForFunction((destino) => location.hash === destino, hashDoModulo('financeiro', semAcao[0].id))
  const menuSemAcao = page.getByRole('navigation', { name: 'Telas de Financeiro', exact: true })
  await menuSemAcao.waitFor()
  assert.equal(await menuSemAcao.getByRole('link').count(), semAcao.length, 'o menu mostra o que o catálogo filtra pela mesma ação')
  assert.equal(await menuSemAcao.locator(`a[href="${rotaDosFechamentos}"]`).count(), 0)
  assert.equal(leiturasDosFechamentos, leiturasAntes, 'sem a ação, a rota direta não chama a API de gerência')
  acoes.verFechamentosLegados = true
  await page.goto(origem + '/#/m/financeiro/pagar')
  await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).waitFor()
  await page.getByRole('main', { name: 'Contas a pagar', exact: true }).waitFor()
  await conferirSessao(page)
  await page.getByText('Conversas ao vivo do EasyStok', { exact: true }).waitFor({ state: 'hidden' })
  // Resíduo da #1891: aqui havia a checagem do aviso "Em preparação" de Cozinha/Produção, tela congelada
  // que não abre mais (a prova-congelados cobre a rota). Removida por ser código morto.
  modulosPermitidos = new Set(MODULOS.map(modulo => modulo.id))
  await page.goto(origem + '/#/m/financeiro/pagar')
  await page.reload()
  await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).waitFor()
  assert.equal(await page.getByRole('navigation', { name: 'Telas de Financeiro', exact: true }).getByRole('link').count(), 9, 'a Dona vê as nove telas do Financeiro (a nona é Fechamentos do aparelho, #2813)')
  await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).click()
  let modal = page.getByRole('dialog', { name: 'Nova conta a pagar', exact: true })
  await modal.getByRole('textbox', { name: 'Descrição', exact: true }).fill('Conta criada pela prova')
  await modal.getByRole('combobox', { name: 'Categoria financeira', exact: true }).selectOption(categoriaId)
  await modal.getByRole('textbox', { name: 'Valor total', exact: true }).fill('100')
  await page.screenshot({ path: join(evidencias, 'financeiro-modal-nova-conta.png') })
  await modal.getByRole('button', { name: 'Salvar', exact: true }).click()
  await modal.waitFor({ state: 'hidden' })
  assert.equal(escritas.find((item) => item.caminho === '/api/contas-a-pagar').corpo.parcelas[0].valor, 100)
  // #2095 (C7): depois de salvar, a conta criada abre sozinha (o mock devolve a Compra de embalagens).
  modal = page.getByRole('dialog', { name: 'Compra de embalagens', exact: true })
  await modal.waitFor()
  await page.keyboard.press('Escape')
  await modal.waitFor({ state: 'hidden' })
  await page.getByRole('button', { name: 'Abrir conta Compra de embalagens' }).click()
  await modal.getByRole('button', { name: 'Registrar pagamento', exact: true }).click()
  const pagamento = page.getByRole('dialog', { name: 'Registrar pagamento', exact: true })
  // #3389: a forma de pagamento nasce vazia e obrigatória; o botão traz o valor e fica desligado até escolher a forma.
  const formaDoPagamento = pagamento.getByRole('combobox', { name: 'Forma de pagamento', exact: true })
  assert.equal(await formaDoPagamento.inputValue(), '', '#3389: forma sem valor inicial')
  assert.equal(await pagamento.getByRole('button', { name: /^Pagar R\$\s100,00$/ }).isDisabled(), true, '#3389: sem a forma o botão fica desligado')
  await formaDoPagamento.selectOption('pix')
  await pagamento.getByRole('button', { name: /^Pagar R\$\s100,00$/ }).click()
  await pagamento.waitFor({ state: 'hidden' })
  assert.equal(await modal.getByRole('button', { name: 'Registrar pagamento', exact: true }).count(), 0)
  await modal.getByRole('button', { name: 'Estornar', exact: true }).click()
  const estorno = page.getByRole('dialog', { name: 'Estornar registro', exact: true })
  await estorno.getByRole('textbox', { name: 'Motivo', exact: true }).fill('Registro de teste incorreto')
  // #3389: estornar é ação destrutiva: o botão que confirma leva a variante perigo.
  assert.match(await estorno.getByRole('button', { name: 'Confirmar', exact: true }).getAttribute('class'), /perigo/, '#3389: confirmar estorno em perigo')
  await estorno.getByRole('button', { name: 'Confirmar', exact: true }).click()
  await estorno.waitFor({ state: 'hidden' })
  await modal.getByRole('button', { name: 'Registrar pagamento', exact: true }).waitFor()
  await page.keyboard.press('Escape')
  await modal.waitFor({ state: 'hidden' })
  assert.equal(await page.getByRole('button', { name: 'Abrir conta Compra de embalagens' }).evaluate((no) => no === document.activeElement), true)
  // #3331 (impeccable): com a conta escolhida, o resumo ao lado não repete o primário da linha.
  assert.equal(await page.locator('[class*="primario"]:visible').filter({ hasText: 'Pagar a próxima parcela' }).count(), 0, '#3331: "Pagar a próxima parcela" não é primário')
  assert.equal(await page.getByRole('button', { name: 'Pagar a próxima parcela', exact: true }).count(), 1, '#3331: o botão do resumo continua lá')
  await page.screenshot({ path: join(evidencias, 'financeiro-contas-desktop.png') })
  // #2095: "Pagar" na linha abre o registro da próxima parcela direto (2 cliques em vez de 3).
  await page.getByRole('button', { name: 'Pagar Compra de embalagens', exact: true }).click()
  const pagamentoDireto = page.getByRole('dialog', { name: 'Registrar pagamento', exact: true })
  // #3389: a forma de pagamento nasce vazia e obrigatória; o botão traz o valor e fica desligado até escolher a forma.
  const formaDireta = pagamentoDireto.getByRole('combobox', { name: 'Forma de pagamento', exact: true })
  assert.equal(await formaDireta.inputValue(), '', '#3389: forma sem valor inicial')
  assert.equal(await pagamentoDireto.getByRole('button', { name: /^Pagar R\$\s100,00$/ }).isDisabled(), true, '#3389: sem a forma o botão fica desligado')
  await formaDireta.selectOption('pix')
  await pagamentoDireto.getByRole('button', { name: /^Pagar R\$\s100,00$/ }).click()
  await pagamentoDireto.waitFor({ state: 'hidden' })
  assert.equal(escritas.filter((item) => item.caminho === `/api/contas-a-pagar/${contaId}/parcelas/${parcelaId}/pagamentos`).length, 2)
  // Revisão #2105 (2): a conta selecionada não fica presa na lista ao trocar de chip.
  await chip(page, 'Todas').click()
  await page.getByRole('button', { name: /^Compra de embalagens/ }).first().click()
  await chip(page, 'Em aberto').click()
  await chip(page, 'Em aberto', true).waitFor()
  await page.getByText(/^0 contas/).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Abrir conta Compra de embalagens' }).count(), 0, 'conta paga selecionada em Todas não aparece em Em aberto')
  Object.assign(conta, { status: 'Aberta', pendente: 100, totalPago: 0 }); Object.assign(conta.parcelas[0], { saldo: 100, valorPago: 0, pagamentos: [] })
  // Chips de vencimento: o filtro vai como instante (a API recusa data pura, F4).
  const pedidoHoje = page.waitForRequest((pedido) => new URL(pedido.url()).pathname === '/api/contas-a-pagar' && new URL(pedido.url()).searchParams.has('vencimentoDe'))
  await chip(page, 'Vencem hoje').click()
  assert.match(new URL((await pedidoHoje).url()).searchParams.get('vencimentoDe'), /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/)
  await page.getByRole('button', { name: 'Abrir conta Compra de embalagens' }).waitFor()
  assert.equal(await chip(page, 'Vencem hoje').getAttribute('aria-pressed'), 'true')
  // Parcela 1 vencida e 2 para hoje: o "Pagar" da linha abre a 2 (a do chip) e o do painel abre a 1.
  const umaParcela = conta.parcelas
  const ontem = `${new Date(Date.parse(`${hoje}T12:00:00Z`) - 86400000).toISOString().slice(0, 10)}T12:00:00-03:00`
  const parte = (numero, valor, dataVencimento) => ({ ...umaParcela[0], id: numero === 1 ? parcelaId : `${numero}${parcelaId.slice(1)}`, numero, valor, saldo: valor, dataVencimento })
  conta.parcelas = [parte(1, 40, ontem), parte(2, 60, instante)]
  await page.getByRole('button', { name: 'Atualizar', exact: true }).click()
  const pagarDaLinha = page.getByRole('button', { name: 'Pagar Compra de embalagens, parcela 2 de 2', exact: true })
  await pagarDaLinha.waitFor()
  assert.equal(await page.locator('li').filter({ has: pagarDaLinha }).getByText('Vencida', { exact: true }).count(), 1, 'a linha de hoje avisa que há parcela vencida')
  const dialogo = page.getByRole('dialog', { name: 'Registrar pagamento', exact: true })
  await pagarDaLinha.click()
  await dialogo.getByRole('button', { name: /^Pagar R\$\s60,00$/ }).waitFor()
  await page.keyboard.press('Escape')
  await dialogo.waitFor({ state: 'hidden' })
  await page.getByRole('button', { name: /^Compra de embalagens/ }).first().click()
  await page.getByRole('button', { name: 'Pagar a parcela 1 de 2', exact: true }).click()
  await dialogo.getByRole('button', { name: /^Pagar R\$\s40,00$/ }).waitFor()
  await page.keyboard.press('Escape')
  await dialogo.waitFor({ state: 'hidden' })
  conta.parcelas = umaParcela
  await page.getByRole('button', { name: 'Atualizar', exact: true }).click()
  await page.getByRole('button', { name: 'Pagar Compra de embalagens', exact: true }).waitFor()
  await page.goto(origem + '/#/m/financeiro/receber')
  await page.getByRole('button', { name: 'Abrir conta Venda de encomenda' }).click()
  modal = page.getByRole('dialog', { name: 'Venda de encomenda', exact: true })
  await modal.getByRole('button', { name: 'Registrar recebimento', exact: true }).click()
  const recebimento = page.getByRole('dialog', { name: 'Registrar recebimento', exact: true })
  // #3389: a forma de pagamento nasce vazia e obrigatória; o botão traz o valor e fica desligado até escolher a forma.
  const formaDoRecebimento = recebimento.getByRole('combobox', { name: 'Forma de recebimento', exact: true })
  assert.equal(await formaDoRecebimento.inputValue(), '', '#3389: forma sem valor inicial')
  assert.equal(await recebimento.getByRole('button', { name: /^Receber R\$\s100,00$/ }).isDisabled(), true, '#3389: sem a forma o botão fica desligado')
  await formaDoRecebimento.selectOption('pix')
  await recebimento.getByRole('button', { name: /^Receber R\$\s100,00$/ }).click()
  await recebimento.waitFor({ state: 'hidden' })
  assert.ok(escritas.some((item) => item.caminho === `/api/contas-a-receber/${contaReceber.id}/parcelas/${contaReceber.parcelas[0].id}/pagamentos`))
  assert.equal(await modal.getByRole('button', { name: 'Registrar recebimento', exact: true }).count(), 0)
  await modal.getByRole('button', { name: 'Estornar', exact: true }).click()
  const estornoRecebimento = page.getByRole('dialog', { name: 'Estornar registro', exact: true })
  await estornoRecebimento.getByRole('textbox', { name: 'Motivo', exact: true }).fill('Recebimento de teste incorreto')
  // #3389: estornar é ação destrutiva: o botão que confirma leva a variante perigo.
  assert.match(await estornoRecebimento.getByRole('button', { name: 'Confirmar', exact: true }).getAttribute('class'), /perigo/, '#3389: confirmar estorno em perigo')
  await estornoRecebimento.getByRole('button', { name: 'Confirmar', exact: true }).click()
  await estornoRecebimento.waitFor({ state: 'hidden' })
  await modal.getByRole('button', { name: 'Registrar recebimento', exact: true }).waitFor()
  await page.keyboard.press('Escape')
  await modal.waitFor({ state: 'hidden' })
  await page.getByRole('navigation', { name: 'Telas de Financeiro', exact: true }).getByRole('link', { name: 'Extrato', exact: true }).click()
  await page.getByRole('button', { name: 'Detalhes de Despesa avulsa' }).waitFor()
  await page.getByRole('button', { name: 'Detalhes de Despesa avulsa' }).click()
  await page.getByRole('dialog', { name: 'Movimento financeiro', exact: true }).waitFor()
  await page.keyboard.press('Escape')
  await page.getByRole('button', { name: 'Detalhes de Pagamento do pedido nº 005' }).click()
  const recebimentoDoPedido = page.getByRole('dialog', { name: 'Movimento financeiro', exact: true })
  await recebimentoDoPedido.getByText('R$ 19,00').waitFor()
  assert.equal(await recebimentoDoPedido.getByRole('link').count(), 0, '#2262: recebimento de pedido não tem conta para consultar')
  await page.keyboard.press('Escape')
  // #3331 (impeccable): resultado negativo no extrato leva a cor de saída, como o valor da saída na lista.
  const cores = await page.evaluate(() => {
    const cor = (no) => getComputedStyle(no).color
    // Polimento: os totais viraram Numeros (dt e dd) com rótulos curtos; a cor está no valor.
    const valorDe = (rotulo) => [...document.querySelectorAll('main dt')].find((no) => no.textContent.trim() === rotulo).parentElement.querySelector('dd strong > span')
    // #3393: a linha leva o sinal ("− R$ 30,00" na saída, "+ R$ 19,00" na entrada), não só a cor.
    const saida = [...document.querySelectorAll('main span')].find((no) => /^−\sR\$\s30,00$/.test(no.textContent.trim()))
    const entrada = [...document.querySelectorAll('main span')].find((no) => /^\+\sR\$\s19,00$/.test(no.textContent.trim()))
    return { resultado: cor(valorDe('Resultado')), saida: cor(saida), entradas: cor(valorDe('Entradas')), entrada: cor(entrada) }
  })
  assert.notEqual(cores.entrada, cores.saida, '#3393: entrada e saída com cores diferentes, além do sinal')
  assert.notEqual(cores.resultado, cores.entradas, '#3331: resultado negativo não usa a tinta neutra')
  assert.equal(cores.resultado, cores.saida, '#3331: resultado negativo em cor de saída')
  await page.getByRole('navigation', { name: 'Telas de Financeiro', exact: true }).getByRole('link', { name: 'Relatórios', exact: true }).click()
  await page.getByRole('button', { name: 'Ampliar relatório', exact: true }).click()
  await page.getByRole('dialog', { name: 'Relatório de fluxo de caixa', exact: true }).waitFor()
  await page.keyboard.press('Escape')
  const downloadPromise = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Exportar planilha', exact: true }).click()
  assert.match((await downloadPromise).suggestedFilename(), /^financeiro-.*\.csv$/)
  // #3331 (impeccable): cada relatório tem o seu título à vista e só o "Gerar relatório" é primário na tela.
  assert.equal(await page.getByRole('heading', { name: 'Fluxo de caixa', exact: true }).count(), 1, '#3331: o fluxo de caixa tem título visível')
  assert.deepEqual(await page.locator('main [class*="primario"]:visible').allTextContents(), ['Gerar relatório'], '#3331: um primário só em Relatórios')
  await page.screenshot({ path: join(evidencias, 'financeiro-relatorios-desktop.png') })
  await page.setViewportSize({ width: 390, height: 844 })
  await page.getByRole('button', { name: 'Menu de Financeiro', exact: true }).click()
  const menu = page.getByRole('dialog', { name: 'Menu de Financeiro', exact: true })
  await menu.getByRole('link', { name: 'Contas a receber', exact: true }).click()
  await menu.waitFor({ state: 'hidden' })
  // O título da tela agora é o h1 da barra.
  await page.getByRole('heading', { level: 1, name: 'Contas a receber', exact: true }).waitFor()
  await page.getByRole('button', { name: 'Nova conta a receber', exact: true }).click()
  await page.getByRole('dialog', { name: 'Nova conta a receber', exact: true }).waitFor()
  await page.screenshot({ path: join(evidencias, 'financeiro-modal-celular.png') })
  await page.keyboard.press('Escape')
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  // Duas modais abertas: Escape fecha a filha e o foco volta ao botão da conta.
  await page.setViewportSize({ width: 1440, height: 960 })
  // #2095 (C5): a API só edita rascunho; "Editar conta" aparece só nele.
  conta.status = 'Rascunho'
  await page.goto(origem + '/#/m/financeiro/pagar/todas')
  await page.getByRole('button', { name: 'Abrir conta Compra de embalagens' }).click()
  modal = page.getByRole('dialog', { name: 'Compra de embalagens', exact: true })
  await modal.getByRole('button', { name: 'Editar conta', exact: true }).click()
  await page.getByRole('dialog', { name: 'Editar conta', exact: true }).waitFor()
  await page.keyboard.press('Escape')
  assert.equal(await modal.isVisible(), true)
  assert.equal(await modal.getByRole('button', { name: 'Editar conta', exact: true }).evaluate((no) => no === document.activeElement), true)
  await page.keyboard.press('Escape')
  conta.status = 'Aberta'
  falhaDeGravacao = true
  // #3389: com a janela baixa, o erro da API precisa estar à vista sem rolar o modal.
  await page.setViewportSize({ width: 1440, height: 600 })
  await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).click()
  modal = page.getByRole('dialog', { name: 'Nova conta a pagar', exact: true })
  await modal.getByRole('textbox', { name: 'Descrição', exact: true }).fill('Conta recusada')
  await modal.getByRole('combobox', { name: 'Categoria financeira', exact: true }).selectOption(categoriaId)
  await modal.getByRole('textbox', { name: 'Valor total', exact: true }).fill('100')
  await modal.getByRole('button', { name: 'Salvar', exact: true }).click()
  await modal.getByRole('alert').filter({ hasText: 'Categoria de teste indisponível' }).waitFor()
  assert.equal(await modal.getByRole('alert').filter({ hasText: 'Categoria de teste indisponível' }).isVisible(), true)
  const erroAVista = await modal.getByRole('alert').filter({ hasText: 'Categoria de teste indisponível' }).evaluate((no) => { const r = no.getBoundingClientRect(); const topo = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2); return r.top >= 0 && r.bottom <= innerHeight && no.contains(topo) })
  assert.equal(erroAVista, true, '#3389: o erro da API aparece sem rolar o modal')
  await page.screenshot({ path: join(evidencias, 'financeiro-erro-preservado.png') })
  assert.equal(await modal.getByRole('textbox', { name: 'Descrição', exact: true }).inputValue(), 'Conta recusada')
  await descartarDigitado(page, modal)
  await page.setViewportSize({ width: 1440, height: 960 })
  falhaDeGravacao = false
  // Revisão #2105 (3): "Já foi paga" com falha no registro: a lista recarrega, a conta trava e, ao fechar, abre.
  falhaDoPagamento = true
  await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).click()
  modal = page.getByRole('dialog', { name: 'Nova conta a pagar', exact: true })
  await modal.getByRole('textbox', { name: 'Descrição', exact: true }).fill('Conta paga sem rede')
  await modal.getByRole('combobox', { name: 'Categoria financeira', exact: true }).selectOption(categoriaId)
  await modal.getByRole('textbox', { name: 'Valor total', exact: true }).fill('100')
  await modal.getByLabel('Já foi paga', { exact: true }).check()
  // #3389: a forma de pagamento também nasce vazia e obrigatória aqui; sem ela o Salvar fica desligado.
  assert.equal(await modal.getByRole('combobox', { name: 'Forma de pagamento', exact: true }).inputValue(), '', '#3389: forma sem valor inicial em Já foi paga')
  assert.equal(await modal.getByRole('button', { name: 'Salvar', exact: true }).isDisabled(), true, '#3389: sem a forma o Salvar fica desligado')
  await modal.getByRole('combobox', { name: 'Forma de pagamento', exact: true }).selectOption('pix')
  const criacoesAntes = escritas.filter((item) => item.caminho === '/api/contas-a-pagar').length
  const recarga = page.waitForRequest((pedido) => pedido.method() === 'GET' && new URL(pedido.url()).pathname === '/api/contas-a-pagar')
  await modal.getByRole('button', { name: 'Salvar', exact: true }).click()
  await modal.getByRole('alert').filter({ hasText: 'A conta foi salva' }).waitFor()
  await recarga
  assert.equal(await modal.getByRole('textbox', { name: 'Descrição', exact: true }).isDisabled(), true, 'campos da conta criada travados')
  await modal.getByRole('button', { name: 'Registrar pagamento', exact: true }).click()
  await modal.getByRole('alert').filter({ hasText: 'A conta foi salva' }).waitFor()
  assert.equal(escritas.filter((item) => item.caminho === '/api/contas-a-pagar').length, criacoesAntes + 1, 'a nova tentativa não cria outra conta')
  falhaDoPagamento = false
  await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
  await modal.waitFor({ state: 'hidden' })
  await page.getByRole('dialog', { name: 'Compra de embalagens', exact: true }).waitFor()
  await page.keyboard.press('Escape')
  await page.getByRole('dialog', { name: 'Compra de embalagens', exact: true }).waitFor({ state: 'hidden' })
  for (const [rota, botao, titulo] of [
    ['producao/insumos', 'Cadastrar insumo', 'Cadastrar insumo'],
    ['producao/insumos', 'Ajustar Molho sugo', 'Ajustar Molho sugo'],
    ['producao/perdas', 'Lançar perda', 'Lançar perda'],
    ['cardapio/categorias', 'Nova categoria', 'Nova categoria do cardápio'],
    ['cardapio/categorias', 'Renomear Massas', 'Renomear Massas'],
    ['financeiro/categorias', 'Nova categoria', 'Novo cadastro de categoria financeira'],
    ['financeiro/centros-custo', 'Novo centro de custo', 'Novo cadastro de centro de custo'],
  ]) {
    await page.goto(origem + '/#/m/' + rota)
    const abrir = page.getByRole('button', { name: botao, exact: true })
    await abrir.click()
    const janela = page.getByRole('dialog', { name: titulo, exact: true })
    await janela.waitFor()
    await page.keyboard.press('Escape')
    await janela.waitFor({ state: 'hidden' })
    assert.equal(await abrir.evaluate((no) => no === document.activeElement), true, `foco de ${titulo}`)
  }
  await page.goto(origem + '/#/m/financeiro/visao-geral')
  await page.getByText('Pago no mês', { exact: true }).waitFor()
  // #2095 (C1): a visão geral responde o que vence hoje, com o atalho para a lista filtrada.
  await page.getByRole('heading', { name: /^Vence hoje/ }).first().waitFor()
  assert.equal(await page.getByRole('button', { name: 'Pagar Compra de embalagens', exact: true }).isVisible(), true)
  assert.equal(await page.locator('a[href="#/m/financeiro/pagar/hoje"]').count(), 1)
  // #3389: Pagar e Receber da visão geral são secundários; a tela não tem laranja cheio.
  assert.deepEqual(await page.locator('main [class*="primario"]:visible').allTextContents(), [], '#3389: visão geral sem botão primário')
  // #3331 (impeccable): o título de cada lado pesa mais que o do bloco, e a frase de lista vazia não ganha respiro extra.
  // Polimento: o título de cada lado passou a ser "O que pagar", para não repetir "A pagar" dos totais.
  const hierarquia = await page.evaluate(() => {
    const por = (tag, texto) => [...document.querySelectorAll(tag)].find((no) => no.textContent.trim().startsWith(texto))
    const vazio = [...document.querySelectorAll('p')].find((no) => no.textContent.startsWith('Nada a pagar nos'))
    return { lado: parseFloat(getComputedStyle(por('h2', 'O que pagar')).fontSize), bloco: parseFloat(getComputedStyle(por('h3', 'Próximos 7 dias')).fontSize), margemDoVazio: parseFloat(getComputedStyle(vazio).marginTop) }
  })
  assert.ok(hierarquia.lado >= hierarquia.bloco + 4, `#3331: "A pagar" (${hierarquia.lado}px) deve ser ao menos 4px maior que "Próximos 7 dias" (${hierarquia.bloco}px)`)
  assert.equal(hierarquia.margemDoVazio, 0, '#3331: a frase de lista vazia não leva margem de parágrafo')
  await escolherTema(page, 'Escuro')
  await page.screenshot({ path: join(evidencias, 'financeiro-visao-geral-escuro.png') })
  await page.goto(origem + '/#/m/atendimento/balcao')
  await page.getByRole('button', { name: 'Gestão', exact: true }).click()
  const gestao = page.getByRole('dialog', { name: 'Gestão da loja', exact: true })
  // #2832: no modo API a Gestão abre no painel Agora; a busca das telas fica em Todas as telas.
  await gestao.getByRole('button', { name: 'Todas as telas', exact: true }).click()
  // #2143: a Gestão abre na busca de tarefas; a escolha da tela leva às abas.
  await gestao.getByRole('region', { name: 'Financeiro', exact: true }).getByRole('button', { name: 'Contas a pagar', exact: true }).click()
  await gestao.getByRole('tab', { name: 'Financeiro', exact: true, selected: true }).waitFor()
  await gestao.getByRole('tab', { name: 'Contas a pagar', exact: true, selected: true }).waitFor()
  await gestao.getByRole('button', { name: 'Nova conta a pagar', exact: true }).click()
  await page.getByRole('dialog', { name: 'Nova conta a pagar', exact: true }).waitFor()
  await page.keyboard.press('Escape')
  assert.equal(await gestao.isVisible(), true)
  await page.screenshot({ path: join(evidencias, 'financeiro-na-gestao-atendimento.png') })
  await page.keyboard.press('Escape')
  acoes.gerenciarContasPagar = false
  await page.goto(origem + '/#/m/financeiro/pagar')
  await page.reload()
  await page.getByRole('button', { name: 'Abrir conta Compra de embalagens' }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Pagar Compra de embalagens', exact: true }).count(), 0, '#476: quem só consulta não registra pagamento')
  acoes.visualizarContasPagar = false
  await page.reload()
  // #2095 (F17): sem visualizar, a tela sai do menu do Financeiro e a rota digitada cai no Caixa do dia (#1921).
  await page.waitForURL((url) => url.hash === '#/m/financeiro/caixa')
  assert.equal(await page.getByRole('navigation', { name: 'Telas de Financeiro', exact: true }).locator('a[href="#/m/financeiro/pagar"]').count(), 0)
  acoes.visualizarContasPagar = true
  acoes.gerenciarContasPagar = true
  // Recarrega a matriz antes de pedir a tela: com a matriz velha a moldura devolveria ao Caixa.
  await page.reload()
  await page.getByRole('navigation', { name: 'Telas de Financeiro', exact: true }).locator('a[href="#/m/financeiro/pagar"]').waitFor()
  await page.goto(origem + '/#/m/financeiro/pagar')
  await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Atualizar sistema', exact: true }).count(), 0)
  await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).click()
  modal = page.getByRole('dialog', { name: 'Nova conta a pagar', exact: true })
  await modal.getByRole('textbox', { name: 'Descrição', exact: true }).fill('Rascunho preservado durante publicação')
  const consultarVersao = async () => {
    await page.waitForTimeout(5100)
    const consulta = page.waitForResponse(resposta => new URL(resposta.url()).pathname === '/versao.json')
    await page.evaluate(() => window.dispatchEvent(new Event('focus')))
    await consulta
  }
  respostaInvalida = true
  await consultarVersao()
  assert.equal(await page.getByRole('button', { name: 'Atualizar sistema', exact: true }).count(), 0)
  respostaInvalida = false
  versaoPublicada = shaDoDocumento === 'b'.repeat(40) ? 'c'.repeat(40) : 'b'.repeat(40)
  await consultarVersao()
  await page.getByRole('button', { name: 'Atualizar sistema', exact: true }).waitFor({ state: 'attached' })
  assert.equal(await modal.getByRole('textbox', { name: 'Descrição', exact: true }).inputValue(), 'Rascunho preservado durante publicação')
  assert.equal(new URL(page.url()).searchParams.has('versao'), false)
  await descartarDigitado(page, modal)
  await page.setViewportSize({ width: 390, height: 844 })
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  await page.screenshot({ path: join(evidencias, 'aviso-atualizacao-celular.png') })
  shaDoDocumento = versaoPublicada
  await page.getByRole('button', { name: 'Atualizar sistema', exact: true }).click()
  await page.waitForURL(url => url.searchParams.get('versao') === versaoPublicada)
  await page.getByRole('button', { name: 'Nova conta a pagar', exact: true }).waitFor()
  assert.equal(new URL(page.url()).hash, '#/m/financeiro/pagar')
  assert.equal(await page.getByRole('button', { name: 'Atualizar sistema', exact: true }).count(), 0)
  assert.equal(await page.evaluate(() => JSON.parse(sessionStorage.getItem('easystok.sessao')).token), 'teste-ui-controlado')
  falhaDeConversas = true
  await page.reload()
  await page.getByText(/Conversas sem atualização:.*Consulta de conversas indisponível na prova/).waitFor()
  await conferirSessao(page)
  await page.screenshot({ path: join(evidencias, 'financeiro-aviso-global-preservado.png') })
  falhaDeConversas = false
  atrasoDosModulos = 1500
  await page.reload()
  await page.getByText(/Conversas sem atualização:/).waitFor({ state: 'hidden' })
  await page.getByText('Conversas ao vivo do EasyStok', { exact: true }).waitFor({ state: 'hidden' })
  await conferirSessao(page)
  atrasoDosModulos = 0
  assert.deepEqual(erros, [])
  const demonstracao = await browser.newContext({ viewport: { width: 1440, height: 960 }, reducedMotion: 'reduce' })
  await demonstracao.grantPermissions(['local-network-access'], { origin: origem })
  // Mesmo Console servido, com a escolha da fonte controlada para conferir o modo demonstração.
  await demonstracao.route('**/src/infra/fonteDados.js*', route => route.fulfill({ contentType: 'text/javascript', body: "export const FONTE_API = false; export const API_BASE = '';" }))
  const paginaDemo = await demonstracao.newPage()
  const errosDemo = []
  paginaDemo.on('pageerror', erro => errosDemo.push(erro.message))
  for (const [modulo, tela, texto] of [
    ['cozinha', 'producao', 'Saldo por item, a partir dos lotes'],
    ['campanhas', 'fidelidade', 'BEMVINDA10'],
    ['configuracoes', 'integracoes', 'Entregador próprio'],
  ].filter(([modulo, tela]) => !moduloCongelado(modulo) && !telaCongelada(modulo, tela))) {
    await paginaDemo.goto(origem + '/' + hashDoModulo(modulo, tela))
    await paginaDemo.getByText(texto, { exact: true }).first().waitFor()
    assert.equal(await paginaDemo.getByRole('main').getByText('Em preparação', { exact: true }).count(), 0)
    if (modulo === 'campanhas') assert.equal(await paginaDemo.getByRole('button', { name: 'Novo cupom', exact: true }).isEnabled(), true)
    if (modulo === 'configuracoes') assert.ok(await paginaDemo.getByRole('button', { name: 'Cadastrar credencial', exact: true }).count() > 0)
    await paginaDemo.screenshot({ path: join(evidencias, `demonstracao-${modulo}-${tela}.png`) })
  }
  assert.deepEqual(errosDemo, [])
  await demonstracao.close()
  console.log(`OK: ${telasVerificadas} rotas dos oito módulos, navegação lateral, operações financeiras, modais, permissões, atualização por clique sem perder rascunho, manifesto inválido, sessão/rota preservadas e celular; ${escritas.length} escritas controladas; sem erros de página ou console.`)
} catch (erro) {
  console.error('Erros de página:', erros.filter(erro => !erro.startsWith('Failed to send error')).map(erro => erro.split('\n')[0]))
  if (paginaProva) {
    console.error((await paginaProva.locator('body').innerText()).slice(0, 1500))
    await paginaProva.screenshot({ path: join(evidencias, 'falha.png') })
  }
  throw erro
} finally { await browser.close() }
