// #4133: área Clientes (C1 a C8 e R7 a R12). C1 a C3 rodam aqui; C4 a C8 e R7 em prova-4133-clientes-ficha-navegador.mjs; R8 a R12 em prova-4133-clientes-conferencia-navegador.mjs.
// Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4133-clientes-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4133')
mkdirSync(pasta, { recursive: true })

const agora = new Date().toISOString()
const pessoa = (id, nome, mais) => ({ id, revisao: 1, nome, email: '', documento: '', tipoPessoa: 'fisica', ativo: true, ...mais })
const ANA = pessoa('ana', 'Ana Paula', { telefone: '+5511999990000', orderCount: 3, ehCliente: true, gastoTotal: 100, compras: 3, ticketMedio: 120, criadoEm: '2026-03-10T15:00:00Z', ultimaCompraEm: agora, estagio: 'recorrente' })
const BRUNO = pessoa('bruno', 'Bruno Lima', { telefone: '1133334444', orderCount: 0, ehCliente: false, gastoTotal: 0, compras: 0, criadoEm: '2026-03-10T15:00:00Z', estagio: 'sem_pedido' })
const DORA = pessoa('dora', 'Dora Teste', { documento: '11144477735' })
const EVA = pessoa('eva', 'Eva Teste', { telefone: '+5511977776666', documento: '52998224725' })
const PEDIDO = { id: '11111111-2222-3333-4444-555555555555', numeroDoDia: 1, clienteId: 'ana', clienteNome: 'Ana Paula', status: 'entregue', total: 40, totalPago: 40, aReceber: 0, origem: 'whatsapp', criadoEm: agora, alteradoEm: agora, itensCount: 1 }
const ACOES = Object.fromEntries(['verPedidos', 'atenderConversas', 'editarAtendimento', 'verCadastrosClientes', 'editarCadastrosClientes', 'verCadastrosProdutos', 'editarCadastrosProdutos', 'verCadastrosFornecedores', 'editarCadastrosFornecedores', 'gerenciarCadastrosFinanceiros', 'verCadastrosFinanceiros', 'criarPedidos', 'verModelosNotificacao'].map((nome) => [nome, true]))
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const MOTIVO = 'O limite deste cadastro acabou.'
const recusa = (status, message = MOTIVO) => ({ status, json: { error: { code: 'VALIDATION_ERROR', message } } })
const CONVERSA = { id: 'c-ana', canal: 'WhatsApp', contatoNome: ANA.nome, contatoIdExterno: '5511999990000', clienteId: 'ana', temPedido: null, situacao: 'Assumida', assumidaPorUsuarioId: 'dona', assumidaPorNome: 'Pessoa de teste', naoLidas: 0, dentroDaJanela: true, origem: null, aguardaResposta: true, ultimaMensagemEm: agora, ultimaMensagemEntradaEm: agora, iniciadaEm: agora, ultimaMensagemTexto: 'Oi', numeroComanda: 1 }
const MODELO = { id: 'M1', nome: 'Aviso', canal: 'Email', versao: 1, assuntoTemplate: 'Oi', corpoTemplate: 'Seu pedido saiu', aprovado: true }

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrir(largura) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  // `busca` responde a procura de repetidos: os donos do termo, um atraso em ms, 'queda', 'presa' ou 'ninguem'.
  const mock = { falha: {}, escrita: { json: { data: { id: 'carla', nome: 'Carla Teste', revisao: 1 } } }, lidos: {}, segura: {}, busca: {}, gravacoes: [], chaves: [] }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const ler = async (chave, data, extra) => { mock.lidos[chave] = (mock.lidos[chave] ?? 0) + 1; await mock.segura[chave]; return mock.falha[chave] ? route.fulfill(mock.falha[chave]) : ok(data, extra) }
    if (metodo !== 'GET') {
      mock.gravacoes.push(`${metodo} ${path}`)
      mock.chaves.push(req.headers()['idempotency-key'])
      await mock.segura.escrita
      const resposta = typeof mock.escrita === 'function' ? mock.escrita(path) : mock.escrita
      return resposta === 'queda' ? route.abort() : route.fulfill(resposta)
    }
    if (path === '/api/clientes' && url.searchParams.get('pageSize') === '10' && url.searchParams.get('search')) {
      const { atraso, modo } = mock.busca
      if (modo === 'presa') return
      if (atraso) await new Promise((r) => setTimeout(r, atraso))
      if (modo === 'queda') return route.abort()
      const termo = url.searchParams.get('search')
      return ok(modo === 'ninguem' ? [] : [ANA, BRUNO, DORA, EVA].filter((c) => `${c.telefone} ${c.documento}`.includes(termo)))
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'cardapio', 'financeiro', 'pedidos'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path === '/api/clientes') return ler('clientes', [ANA, BRUNO], { meta: { total: 2, totalCount: 2, page: 1, limit: 20, gastoTotalDaCarteira: 10000 } })
    if (mock.fornecedor && path === '/api/fornecedores') return ler('fornecedores', [mock.fornecedor], { meta: { total: 1, totalCount: 1 } })
    if (mock.fornecedor && path === `/api/fornecedores/${mock.fornecedor.id}`) return ok(mock.fornecedor)
    if (path === '/api/produtos' || path === '/api/fornecedores' || path === '/api/cadastros/contas-bancarias') return ler(path.split('/').at(-1), [], { meta: { total: 0, totalCount: 0 } })
    if (/^\/api\/clientes\/(ana|bruno)$/.test(path)) { const c = path.endsWith('ana') ? ANA : BRUNO; return ler('ficha', { cliente: c, enderecos: [], telefones: c === BRUNO ? [{ id: 'tel-bruno', numero: BRUNO.telefone, principal: true }] : mock.telefones ?? [], documentos: [], alteracoes: [] }) }
    if (path === `/api/atendimento/conversas/${CONVERSA.id}/dossie`) return ler('conversa', { cliente: { id: 'ana', nome: ANA.nome, telefone: ANA.telefone }, enderecos: [], tags: [], notas: [] })
    if (path.endsWith('/dossie')) {
      const c = path.includes('/ana/') ? ANA : BRUNO
      return ler('dossie', { cliente: { id: c.id, nome: c.nome, telefone: c.telefone, email: null, observacoes: null, motivoBloqueio: null, fotoUrl: null }, enderecos: [], tags: [{ tag: 'vizinha' }], notas: mock.notas ?? [], ultimosPedidos: [], itemFavorito: null, ultimaCompraEm: null, totalPedidos: 3, bloqueado: false, conversasRecentes: [], pedidoEmAndamento: null, contatoInformado: null, totalGasto: 300 })
    }
    if (path === `/api/pedidos/${PEDIDO.id}`) return ler('pedido', { pedido: PEDIDO, itens: [], eventos: [], pagamentos: [] })
    if (path === '/api/pedidos') return ler('pedidos', [PEDIDO], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/notificacoes/templates') return ok([MODELO], { meta: { totalCount: 1 } })
    if (path === `/api/notificacoes/templates/${MODELO.id}`) return ok(MODELO)
    if (path === '/api/atendimento/conversas') return ok(mock.conversas ?? [])
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([], { meta: { total: 0, totalCount: 0 } })
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  return { contexto, page, mock }
}
const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
const casos = []
const caso = (nome, largura, fn) => casos.push({ nome, largura, fn })
// Cada parte roda num processo próprio, para caber no tempo do CI; `SO` escolhe o caso em qualquer uma.
const PARTES = { cadastro: /^(segue: )?C[123] /, conferencia: /^(segue: )?R(8|9|10|12) /, ficha: /^(segue: )?(C[45678]|R7) / }
const PARTE = process.env.PARTE_4133 ?? 'cadastro'
async function rodar({ nome, largura, fn }, ordem) {
  assert.equal(Object.values(PARTES).filter((parte) => parte.test(nome)).length, 1, `${nome}: cada caso roda em uma parte, e só uma`)
  if (process.env.SO ? !new RegExp(process.env.SO).test(nome) : !PARTES[PARTE].test(nome)) return
  const cena = await abrir(largura)
  try {
    await cena.page.goto(`${URL_CONSOLE}/#/m/cadastros/clientes`, { timeout: 60000 })
    await cena.page.locator('tbody tr').first().waitFor({ timeout: 40000 })
    await fn(cena)
    assert.equal(await cena.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'sem rolagem lateral')
    console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 420)
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${motivo}`)
    await cena.page.screenshot({ path: `${pasta}/clientes-${PARTE}-${ordem}.png` }).catch(() => {})
  } finally { await cena.contexto.close() }
}

const posts = (mock) => mock.gravacoes.filter((g) => g === 'POST /api/clientes').length
const pedidosAbertos = (mock) => mock.gravacoes.filter((g) => g.endsWith('/do-cliente')).length
const ate = async (page, condicao, mensagem) => {
  for (let i = 0; i < 40 && !condicao(); i++) await page.waitForTimeout(100)
  assert.ok(condicao(), mensagem)
}
const focado = (alvo) => alvo.evaluate((el) => el === document.activeElement)
const irPara = (page, tela) => page.evaluate((h) => { window.location.hash = h }, `#/m/cadastros/${tela}`)
const CRIADA = { json: { data: { id: 'carla', nome: 'Carla Teste', revisao: 1 } } }
const novo = async (page, nome = 'Carla Teste') => {
  await botao(page, 'Novo cliente').click()
  const d = page.getByRole('dialog', { name: 'Novo cliente', exact: true }); await d.waitFor()
  await d.getByLabel(/^Nome/).first().fill(nome)
  return d
}
const campo = (d, nome) => d.getByRole('textbox', { name: nome })
const ficha = async (page, nome = 'Ana Paula') => {
  await botao(page, `Abrir ficha de ${nome}`).click()
  const d = page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }); await d.waitFor()
  return d
}
const editar = async (page, nome) => {
  const d = await ficha(page, nome)
  await botao(d, 'Editar dados').click()
  return d
}
const DA_ANA = '(11) 99999-0000'
const EXISTE = 'Já existe Ana Paula com este telefone.'
const perguntou = (d) => d.getByText('Nada foi salvo.', { exact: true })
const talvezSejaEste = (d) => d.getByText('Pode ser o que você acabou de enviar.', { exact: true })

for (const largura of [1440, 390]) caso('C1 aviso junto do telefone, e o CPF sem dono não o apaga', largura, async ({ page }) => {
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  const aviso = d.getByText(EXISTE, { exact: true }); await aviso.waitFor()
  const noLugar = () => aviso.evaluate((el) => {
    const campos = [...el.closest('dialog').querySelectorAll('input')]
    const de = (rotulo) => campos.find((c) => c.labels?.[0]?.textContent.startsWith(rotulo))
    return Boolean(de('Telefone').compareDocumentPosition(el) & Node.DOCUMENT_POSITION_FOLLOWING) && Boolean(el.compareDocumentPosition(de('E-mail')) & Node.DOCUMENT_POSITION_FOLLOWING)
  })
  assert.ok(await noLugar(), 'o aviso vem entre Telefone e E-mail')
  await campo(d, /^CPF/).fill('987.654.321-00'); await campo(d, /^CPF/).blur()
  await page.waitForTimeout(500)
  assert.equal(await aviso.isVisible(), true, 'o CPF sem dono não apaga o aviso do telefone')
})
for (const largura of [1440, 390]) caso('C1 salvar pergunta antes de gravar e "Cadastrar mesmo assim" grava uma vez', largura, async ({ page, mock }) => {
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await d.getByText(EXISTE, { exact: true }).waitFor()
  await botao(d, 'Salvar cadastro').click()
  await perguntou(d).waitFor()
  assert.equal(posts(mock), 0, 'nada gravado antes da resposta')
  assert.equal(await focado(botao(d, 'Abrir cadastro de Ana Paula')), true, 'o foco fica na saída segura')
  assert.equal(await d.getByText(/Já existe Ana Paula com este telefone/).count(), 1, 'a faixa amarela sai: um aviso só')
  assert.equal(await d.getByRole('status').filter({ hasText: EXISTE }).count(), 0)
  await botao(d, 'Cadastrar mesmo assim').click()
  await ate(page, () => posts(mock) === 1, 'gravou')
  await page.waitForTimeout(300)
  assert.equal(posts(mock), 1)
})
for (const largura of [1440, 390]) caso('C1 telefone de uma pessoa e documento de outra: a pergunta diz as duas', largura, async ({ page, mock }) => {
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await campo(d, /^CPF/).fill('111.444.777-35')
  await botao(d, 'Salvar cadastro').click()
  await botao(d, 'Cadastrar mesmo assim').waitFor()
  await d.getByRole('alert').filter({ hasText: EXISTE }).getByText('Já existe Dora Teste com este documento. Nada foi salvo.', { exact: true }).waitFor()
  await campo(d, /^CPF/).fill('987.654.321-00')
  await botao(d, 'Cadastrar mesmo assim').waitFor({ state: 'detached' })
  // Os dois da mesma pessoa: uma frase só.
  await campo(d, 'Telefone').fill('(11) 97777-6666')
  await campo(d, /^CPF/).fill('529.982.247-25')
  await botao(d, 'Salvar cadastro').click()
  await perguntou(d).waitFor()
  assert.equal(posts(mock), 0)
})
caso('C1 Esc volta ao formulário e mudar o telefone desfaz a pergunta', 1440, async ({ page, mock }) => {
  const d = await novo(page)
  await campo(d, 'E-mail').fill('carla@exemplo.test')
  await campo(d, 'Telefone').fill(DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  await perguntou(d).waitFor()
  await page.keyboard.press('Escape')
  await botao(d, 'Salvar cadastro').waitFor()
  assert.equal(await perguntou(d).count(), 0)
  assert.equal(await d.getByLabel(/^Nome/).first().inputValue(), 'Carla Teste')
  assert.equal(await campo(d, 'E-mail').inputValue(), 'carla@exemplo.test')
  assert.equal(await campo(d, 'Telefone').inputValue(), DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  await perguntou(d).waitFor()
  await campo(d, 'Telefone').fill('(11) 98888-1234')
  await perguntou(d).waitFor({ state: 'detached' })
  await botao(d, 'Salvar cadastro').click()
  await ate(page, () => posts(mock) === 1, 'sem dono, grava direto')
})
caso('C1 busca em voo: o salvar espera a resposta e pergunta', 1440, async ({ page, mock }) => {
  mock.busca.atraso = 1500
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  await page.waitForTimeout(500)
  assert.equal(posts(mock), 0, 'espera a busca')
  await perguntou(d).waitFor()
  assert.equal(posts(mock), 0)
})
caso('segue: C1 busca que falhou não segura o salvar', 1440, async ({ page, mock }) => {
  mock.busca.modo = 'queda'
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  await ate(page, () => posts(mock) === 1, 'gravou')
})
caso('segue: C1 busca sem resposta grava depois do prazo', 1440, async ({ page, mock }) => {
  mock.busca.modo = 'presa'
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  for (let i = 0; i < 70 && !posts(mock); i++) await page.waitForTimeout(100)
  assert.equal(posts(mock), 1, 'ninguém fica preso')
})
caso('C2 o erro de salvar recebe o foco e fica à vista', 390, async ({ page, mock }) => {
  mock.escrita = INTERNO
  const d = await novo(page)
  await campo(d, 'Observações').fill('Portão azul')
  await botao(d, 'Salvar cadastro').click()
  const a = d.getByRole('alert').filter({ hasText: /salvo/ }); await a.waitFor()
  await ate(page, () => posts(mock) === 1, 'tentou gravar')
  await page.waitForTimeout(400)
  assert.equal(await focado(a), true, 'o aviso recebe o foco')
  const caixa = await a.boundingBox()
  assert.ok(caixa.y >= 0 && caixa.y + caixa.height <= 844, `dentro da janela: ${caixa.y}`)
})
const REPETIDO = recusa(400, 'Já existe outro cliente com este telefone.')
for (const largura of [1440, 390]) caso('C3 editar com telefone de outro: um aviso só, com o nome', largura, async ({ page, mock }) => {
  mock.escrita = REPETIDO
  const d = await editar(page, 'Bruno Lima')
  // Documento de outra pessoa na mesma edição: o nome da recusa é o do dono do telefone.
  await campo(d, /^CPF/).fill('111.444.777-35'); await campo(d, /^CPF/).blur()
  await d.getByText('Já existe Dora Teste com este documento.', { exact: true }).waitFor()
  await campo(d, 'Telefone').fill(DA_ANA)
  await d.getByText(EXISTE, { exact: true }).waitFor()
  await botao(d, 'Salvar cadastro').click()
  const a = d.getByRole('alert').filter({ hasText: 'O cadastro não foi salvo' }); await a.waitFor()
  assert.equal(await a.locator('p').innerText(), 'O cadastro não foi salvo: este telefone já é de Ana Paula.')
  await botao(a, 'Abrir cadastro de Ana Paula').waitFor()
  assert.equal(await d.getByRole('alert').count(), 1)
  assert.equal(await d.getByText(EXISTE, { exact: true }).count(), 0, 'sem o segundo recado')
})
caso('segue: C3 sem saber o dono, fica a frase de hoje', 1440, async ({ page, mock }) => {
  mock.escrita = REPETIDO; mock.busca.modo = 'ninguem'
  const d = await editar(page, 'Bruno Lima')
  await campo(d, 'Telefone').fill(DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  await d.getByText('O cadastro não foi salvo. Já existe outro cliente com este telefone. O que você digitou continua aqui.', { exact: true }).waitFor()
  assert.equal(await d.getByRole('button', { name: /^Abrir cadastro de/ }).count(), 0)
})
caso('C4 compras que não carregam avisam e "Tentar de novo" relê', 1440, async ({ page, mock }) => {
  mock.falha.dossie = INTERNO
  const d = await ficha(page)
  const resumo = d.getByRole('alert').filter({ hasText: 'As compras não carregaram.' }); await resumo.waitFor()
  const antes = mock.lidos.dossie
  delete mock.falha.dossie
  await botao(resumo, 'Tentar de novo').click()
  await d.getByLabel('Números do cliente').getByText('total comprado').waitFor()
  assert.ok(mock.lidos.dossie > antes, 'releu')
  assert.equal(await resumo.count(), 0)
})
for (const largura of [1440, 390]) caso('C5 telefone fixo: ficha desliga o pedido e a lista abre a ficha', largura, async ({ page, mock }) => {
  await botao(page, 'Novo pedido de Bruno Lima').click()
  const d = page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }); await d.waitFor()
  assert.equal(pedidosAbertos(mock), 0, 'não chama a API de pedido')
  await d.getByText('Sem celular para pedido', { exact: true }).first().waitFor()
  assert.equal(await d.getByRole('button', { name: /^Novo pedido/ }).isDisabled(), true)
  await d.getByText('Para abrir pedido, troque o telefone por um celular do Brasil em Editar dados.').first().waitFor({ state: 'attached' })
  // #4168: o rodapé já diz o porquê (linha acima); a legenda do cartão repetiria.
  assert.equal(await d.locator('[data-resumo-do-cliente]').getByText(/O pedido vai pelo WhatsApp/).count(), 0)
})
caso('segue: C5 com celular o Novo pedido chama a API', 1440, async ({ page, mock }) => {
  mock.escrita = recusa(400)
  await botao(page, 'Novo pedido de Ana Paula').click()
  await ate(page, () => pedidosAbertos(mock) === 1, 'abriu o pedido')
})
for (const largura of [1440, 390]) caso('C6 rodapé da edição: uma frase só para os dois botões', largura, async ({ page }) => {
  const d = await editar(page)
  await d.getByLabel(/^Nome/).first().fill('Ana Paula Souza')
  const frase = d.getByText('Salve ou cancele para inativar ou abrir pedido.', { exact: true }); await frase.waitFor()
  const id = await frase.getAttribute('id')
  for (const nome of [/^Inativar/, /^Novo pedido/]) assert.equal(await d.getByRole('button', { name: nome }).getAttribute('aria-describedby'), id, String(nome))
  assert.doesNotMatch(await d.innerText(), /Salve ou descarte as alterações antes de/)
})
caso('C7 a ajuda da lista explica a Recompra', 1440, async ({ page }) => {
  await botao(page, 'Como ler o estágio e o gasto').click()
  await page.getByText('Recompra: quem comprou 2 vezes ou mais e está há 30 dias sem pedir. Compra cancelada, rascunho ou reserva sem pagamento não conta.', { exact: true }).waitFor()
})
caso('C8 pedido da ficha que caiu tem "Tentar de novo", que repete', 1440, async ({ page, mock }) => {
  mock.escrita = 'queda'
  const d = await ficha(page)
  await botao(d, 'Novo pedido').click()
  const a = d.getByRole('alert').filter({ hasText: 'não abriu' }); await a.waitFor()
  await botao(a, 'Tentar de novo').click()
  await ate(page, () => pedidosAbertos(mock) === 2, 'repetiu a abertura')
})
for (const [onde, abrirOutra] of [['da ficha de outro cliente', (page) => ficha(page, 'Bruno Lima')], ['de um cadastro novo', (page) => novo(page)]]) {
  caso(`C8 o pedido que ainda abria não aparece por cima ${onde}`, 1440, async ({ page, mock }) => {
    let soltar; mock.segura.escrita = new Promise((r) => { soltar = r })
    mock.escrita = { json: { data: CONVERSA } }
    await botao(page, 'Novo pedido de Ana Paula').click()
    await ate(page, () => pedidosAbertos(mock) === 1, 'começou a abrir')
    const d = await abrirOutra(page)
    const chegou = page.waitForResponse((r) => r.url().endsWith('/do-cliente'))
    soltar(); await chegou
    await page.waitForTimeout(600)
    assert.equal(await page.getByRole('region', { name: /^Novo pedido/ }).or(page.getByRole('dialog', { name: /^Novo pedido/ })).count(), 0, 'o pedido não abriu')
    assert.equal(await d.isVisible(), true, 'a janela que a pessoa abriu continua')
  })
}
caso('segue: C8 recusa do pedido não oferece "Tentar de novo"', 390, async ({ page, mock }) => {
  mock.escrita = recusa(400)
  const d = await ficha(page)
  await botao(d, 'Novo pedido').click()
  const a = d.getByRole('alert').filter({ hasText: 'não abriu' }); await a.waitFor()
  assert.equal(await botao(a, 'Tentar de novo').count(), 0)
})

const falhaDoPrimeiroEnvio = async ({ page, mock }, resposta) => {
  mock.busca.modo = 'ninguem'; mock.escrita = resposta
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  await d.getByRole('alert').filter({ hasText: /salvo/ }).waitFor()
  assert.equal(posts(mock), 1)
  // Agora a busca acha o número (o registro que o primeiro envio pode ter gravado): redigitar refaz a busca.
  mock.busca.modo = undefined; mock.escrita = CRIADA
  await campo(d, 'Telefone').fill('')
  await campo(d, 'Telefone').fill(DA_ANA)
  await d.getByText(EXISTE, { exact: true }).waitFor()
  await botao(d, 'Salvar cadastro').click()
  return d
}
caso('R8 envio sem resposta: a pergunta não diz que nada foi salvo, e o sim repete a mesma chave', 1440, async (cena) => {
  const d = await falhaDoPrimeiroEnvio(cena, 'queda')
  await talvezSejaEste(d).waitFor()
  assert.equal(await perguntou(d).count(), 0, '"Nada foi salvo." não aparece')
  assert.equal(posts(cena.mock), 1, 'nada enviado antes da resposta')
  await botao(d, 'Cadastrar mesmo assim').click()
  await ate(cena.page, () => posts(cena.mock) === 2, 'reenviou')
  assert.ok(cena.mock.chaves[0], 'o envio leva a chave')
  assert.equal(cena.mock.chaves[1], cena.mock.chaves[0], 'a mesma chave nos dois envios')
})
caso('R8 uma recusa no meio não apaga a dúvida do primeiro envio', 1440, async (cena) => {
  const d = await falhaDoPrimeiroEnvio(cena, 'queda')
  cena.mock.escrita = recusa(400)
  await botao(d, 'Cadastrar mesmo assim').click()
  await d.getByRole('alert').filter({ hasText: MOTIVO }).waitFor()
  await botao(d, 'Salvar cadastro').click()
  await talvezSejaEste(d).waitFor()
  assert.equal(posts(cena.mock), 2)
})
// O envio cai antes ou depois de ela sair da tela; nos dois, voltar ao rascunho não pode dizer que nada foi salvo.
for (const quando of ['antes', 'depois']) caso(`R8 o envio que cai ${quando} de sair da tela não é esquecido na volta`, 1440, async ({ page, mock }) => {
  let soltar
  mock.busca.modo = 'ninguem'; mock.escrita = 'queda'
  if (quando === 'depois') mock.segura.escrita = new Promise((r) => { soltar = r })
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  await ate(page, () => posts(mock) === 1, 'enviou')
  if (quando === 'antes') await d.getByRole('alert').filter({ hasText: /salvo/ }).waitFor()
  await irPara(page, 'fornecedores')
  await d.waitFor({ state: 'detached' })
  soltar?.()
  await page.waitForTimeout(400)
  mock.busca.modo = undefined
  await irPara(page, 'clientes')
  await botao(d, 'Salvar cadastro').click()
  await talvezSejaEste(d).waitFor()
  assert.equal(await perguntou(d).count(), 0, '"Nada foi salvo." não aparece')
  assert.equal(posts(mock), 1, 'nada enviado antes da resposta')
})
for (const quando of ['longe da tela', 'com ela de volta']) caso(`R8 o envio que dá certo ${quando} avisa e não fica por salvar`, 1440, async ({ page, mock }) => {
  let soltar
  mock.busca.modo = 'ninguem'; mock.escrita = CRIADA
  mock.segura.escrita = new Promise((r) => { soltar = r })
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await botao(d, 'Salvar cadastro').click()
  await ate(page, () => posts(mock) === 1, 'enviou')
  await irPara(page, 'fornecedores')
  await d.waitFor({ state: 'detached' })
  if (quando === 'com ela de volta') {
    await irPara(page, 'clientes')
    await d.waitFor()
    assert.equal(await campo(d, 'Nome').isDisabled(), true, 'ainda enviando')
    await page.waitForTimeout(400)
  }
  const lidas = mock.lidos.clientes
  soltar()
  await page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Cadastro de Carla Teste salvo.' }).waitFor()
  if (quando === 'com ela de volta') await ate(page, () => mock.lidos.clientes > lidas, 'releu a lista que está na tela')
  await irPara(page, 'clientes')
  await page.getByRole('button', { name: 'Novo cliente' }).first().waitFor()
  await page.waitForTimeout(400)
  assert.equal(await page.getByRole('dialog').count(), 0, 'o cadastro já foi salvo: nada fica por salvar')
  assert.equal(posts(mock), 1)
})
// A edição do fornecedor volta sem corpo (204): o nome é o que ela salvou.
caso('R8 fornecedor editado com ela em outra tela: o aviso diz de quem é', 1440, async ({ page, mock }) => {
  let soltar
  mock.fornecedor = { id: 'moinho', nome: 'Moinho Teste', ativo: true }; mock.escrita = { status: 204 }
  mock.segura.escrita = new Promise((r) => { soltar = r })
  await irPara(page, 'fornecedores')
  await page.getByRole('button', { name: /Moinho Teste/ }).first().click()
  const d = page.getByRole('dialog')
  await campo(d, 'Nome').fill('Moinho Novo')
  await botao(d, 'Salvar cadastro').click()
  await ate(page, () => mock.gravacoes.length === 1, 'enviou')
  await irPara(page, 'clientes')
  await d.waitFor({ state: 'detached' })
  soltar()
  await page.locator('[data-aviso="sucesso"]').filter({ hasText: 'Cadastro de Moinho Novo salvo.' }).waitFor()
})
for (const quando of ['longe da tela', 'com ela de volta']) caso(`R8 endereço que não entrou ${quando}: o rascunho fica e a pergunta não diz que nada foi salvo`, 1440, async ({ page, mock }) => {
  let soltar
  mock.busca.modo = 'ninguem'; mock.escrita = (path) => (path.endsWith('/enderecos') ? recusa(400) : CRIADA)
  mock.segura.escrita = new Promise((r) => { soltar = r })
  const d = await novo(page)
  await campo(d, 'Telefone').fill(DA_ANA)
  await d.getByLabel(/^Endereço/).first().fill('Rua das Flores, 100, Pinheiros, 05422-010')
  await botao(d, 'Salvar cadastro').click()
  await ate(page, () => posts(mock) === 1, 'enviou')
  await irPara(page, 'fornecedores')
  await d.waitFor({ state: 'detached' })
  if (quando === 'com ela de volta') {
    await irPara(page, 'clientes')
    await d.waitFor()
    await page.waitForTimeout(400)
  }
  const lidas = mock.lidos.clientes
  soltar()
  await ate(page, () => mock.gravacoes.some((g) => g.endsWith('/enderecos')), 'enviou o endereço')
  if (quando === 'com ela de volta') await ate(page, () => mock.lidos.clientes > lidas, 'releu a lista atrás do rascunho')
  await page.waitForTimeout(400)
  mock.busca.modo = undefined
  if (quando === 'longe da tela') await irPara(page, 'clientes')
  await botao(d, 'Salvar cadastro').click()
  await talvezSejaEste(d).waitFor()
  assert.equal(await perguntou(d).count(), 0, '"Nada foi salvo." não aparece')
})
// Na edição, o que já foi salvo também aparece na lista quando só o endereço é recusado.
caso('R8 endereço recusado na edição, com ela de volta: a lista relê', 1440, async ({ page, mock }) => {
  let soltar
  mock.escrita = (path) => (path.endsWith('/enderecos') ? recusa(400) : { json: { data: { ...ANA, revisao: 2 } } })
  mock.segura.escrita = new Promise((r) => { soltar = r })
  const d = await editar(page)
  await d.getByLabel(/^Endereço/).first().fill('Rua das Flores, 100, Pinheiros, 05422-010')
  await botao(d, 'Salvar cadastro').click()
  await ate(page, () => mock.gravacoes.length === 1, 'enviou')
  await irPara(page, 'fornecedores')
  await d.waitFor({ state: 'detached' })
  await irPara(page, 'clientes')
  await d.waitFor()
  await page.waitForTimeout(400)
  const lidas = mock.lidos.clientes
  soltar()
  await ate(page, () => mock.gravacoes.some((g) => g.endsWith('/enderecos')), 'enviou o endereço')
  await ate(page, () => mock.lidos.clientes > lidas, 'releu a lista atrás do rascunho')
})
caso('R8 recusa 400 no primeiro envio: o segundo pergunta de novo', 1440, async (cena) => {
  const d = await falhaDoPrimeiroEnvio(cena, recusa(400))
  await perguntou(d).waitFor()
  assert.equal(posts(cena.mock), 1, 'nada enviado antes da resposta')
})

// Troca o telefone da Ana na lista e na ficha e recarrega a tela.
const comTelefoneDaAna = async (page, telefone) => {
  await page.route(/\/api\/clientes(\?[^/]*)?$/, (route) => (route.request().method() !== 'GET' ? route.fallback()
    : route.fulfill({ json: { data: [{ ...ANA, telefone }, BRUNO], meta: { total: 2, totalCount: 2, page: 1, limit: 20 } } })))
  await page.route(/\/api\/clientes\/ana(\?.*)?$/, (route) => route.fulfill({ json: { data: { cliente: { ...ANA, telefone }, enderecos: [], telefones: [], documentos: [], alteracoes: [] } } }))
  await page.reload()
  await page.locator('tbody tr').first().waitFor({ timeout: 40000 })
}
for (const largura of [1440, 390]) caso('R7 zero antes do DDD: a lista abre o pedido', largura, async ({ page, mock }) => {
  mock.escrita = recusa(400)
  await comTelefoneDaAna(page, '011999990000')
  await botao(page, 'Novo pedido de Ana Paula').click()
  await ate(page, () => pedidosAbertos(mock) === 1, 'abriu o pedido')
  assert.equal(await page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }).count(), 0, 'não desviou para a ficha')
})
caso('R7 zero antes do DDD: a ficha deixa o Novo pedido ligado', 1440, async ({ page, mock }) => {
  mock.escrita = recusa(400)
  await comTelefoneDaAna(page, '011999990000')
  const d = await ficha(page)
  await d.getByLabel('Números do cliente').getByText('total comprado').waitFor()
  assert.equal(await botao(d, 'Novo pedido').isDisabled(), false)
  assert.equal(await d.getByText('Sem celular para pedido', { exact: true }).count(), 0)
  await botao(d, 'Novo pedido').click()
  await ate(page, () => pedidosAbertos(mock) === 1, 'abriu o pedido')
})
const falhaDaAna = async ({ page, mock }) => {
  mock.escrita = recusa(400)
  const d = await ficha(page)
  await botao(d, 'Novo pedido').click()
  await d.getByRole('alert').filter({ hasText: 'O pedido de Ana Paula não abriu.' }).waitFor()
  await page.keyboard.press('Escape')
  await d.waitFor({ state: 'detached' })
}
caso('R9 a falha do pedido da Ana não aparece na ficha do Bruno', 1440, async (cena) => {
  await falhaDaAna(cena)
  const d = await ficha(cena.page, 'Bruno Lima')
  await d.getByLabel('Números do cliente').getByText('total comprado').waitFor()
  assert.equal(await cena.page.getByText(/O pedido de Ana Paula não abriu/).count(), 0)
})
caso('R9 a falha do pedido da Ana não aparece no cadastro novo', 1440, async (cena) => {
  await falhaDaAna(cena)
  await novo(cena.page)
  assert.equal(await cena.page.getByText(/O pedido de Ana Paula não abriu/).count(), 0)
})
for (const largura of [1440, 390]) caso('R10 cliente sem telefone: Novo pedido desligado com o motivo', largura, async ({ page, mock }) => {
  await comTelefoneDaAna(page, '')
  const d = await ficha(page)
  await d.getByLabel('Números do cliente').getByText('total comprado').waitFor()
  assert.equal(await d.getByRole('button', { name: /^Novo pedido/ }).isDisabled(), true)
  await d.getByText('Para abrir pedido, cadastre um celular do Brasil em Editar dados.', { exact: true }).first().waitFor({ state: 'attached' })
  assert.equal(pedidosAbertos(mock), 0)
})
for (const largura of [1440, 390]) caso('R12 dossiê que falha mostra um aviso só', largura, async ({ page, mock }) => {
  mock.falha.dossie = INTERNO
  const d = await ficha(page)
  await d.getByRole('alert').filter({ hasText: 'As compras não carregaram.' }).waitFor()
  await d.getByText('As notas e as tags não carregaram.', { exact: true }).waitFor()
  assert.equal(await d.getByRole('alert').count(), 1)
})

let proximo = 0
await Promise.all([1, 2, 3, 4].map(async () => { while (proximo < casos.length) { const i = proximo++; await rodar(casos[i], i) } }))
await browser.close()
if (erros.length) console.log(`erros de página: ${[...new Set(erros)].join(' | ')}`)
assert.deepEqual([falhas, erros], [[], []])
