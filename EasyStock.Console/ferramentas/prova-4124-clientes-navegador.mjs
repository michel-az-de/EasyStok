// #4124: textos e saídas de erro da área Clientes. Chromium, Console real, HTTP controlado: nada sai para API ou WhatsApp reais.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4124-clientes-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4124')
mkdirSync(pasta, { recursive: true })

const agora = new Date().toISOString()
const pessoa = (id, nome, mais) => ({ id, revisao: 1, nome, email: '', documento: '', tipoPessoa: 'fisica', ativo: true, ...mais })
const ANA = pessoa('ana', 'Ana Paula', { telefone: '+5511999990000', orderCount: 3, ehCliente: true, gastoTotal: 100, compras: 3, ticketMedio: 120, criadoEm: '2026-03-10T15:00:00Z', ultimaCompraEm: agora, estagio: 'recorrente' })
const BRUNO = pessoa('bruno', 'Bruno Lima', { telefone: '1133334444', orderCount: 0, ehCliente: false, gastoTotal: 0, compras: 0, criadoEm: '2026-03-10T15:00:00Z', estagio: 'sem_pedido' })
const PEDIDO = { id: '11111111-2222-3333-4444-555555555555', numeroDoDia: 1, clienteId: 'ana', clienteNome: 'Ana Paula', status: 'entregue', total: 40, totalPago: 40, aReceber: 0, origem: 'whatsapp', criadoEm: agora, alteradoEm: agora, itensCount: 1 }
const ACOES = Object.fromEntries(['verPedidos', 'atenderConversas', 'editarAtendimento', 'verCadastrosClientes', 'editarCadastrosClientes', 'verCadastrosProdutos', 'editarCadastrosProdutos', 'verCadastrosFornecedores', 'editarCadastrosFornecedores', 'gerenciarCadastrosFinanceiros', 'verCadastrosFinanceiros', 'criarPedidos', 'verModelosNotificacao'].map((nome) => [nome, true]))
const INTERNO = { status: 500, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } } }
const MOTIVO = 'O limite deste cadastro acabou.'
const recusa = (status, message = MOTIVO) => ({ status, json: { error: { code: 'VALIDATION_ERROR', message } } })
const RECUSADO = recusa(400)
const NAO_EXISTE = { status: 404, json: { error: { code: 'NOT_FOUND', message: 'Recurso nao encontrado', detail: 'Pedido não encontrado.' } } }
const GENERICA = /Erro interno|Não deu certo|CorrelationId/
const CONTINUA = 'O que você digitou continua aqui.'
const VERSAO_NOVA = 'Este modelo possui uma versão mais recente. Atualize a lista antes de editar.'
const CONVERSA = { id: 'c-ana', canal: 'WhatsApp', contatoNome: ANA.nome, contatoIdExterno: '5511999990000', clienteId: 'ana', temPedido: null, situacao: 'Assumida', assumidaPorUsuarioId: 'dona', assumidaPorNome: 'Pessoa de teste', naoLidas: 0, dentroDaJanela: true, origem: null, aguardaResposta: true, ultimaMensagemEm: agora, ultimaMensagemEntradaEm: agora, iniciadaEm: agora, ultimaMensagemTexto: 'Oi', numeroComanda: 1 }
const MODELO = { id: 'M1', nome: 'Aviso', canal: 'Email', versao: 1, assuntoTemplate: 'Oi', corpoTemplate: 'Seu pedido saiu', aprovado: true }

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrir(largura, tela) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })))
  // `falha[chave]` é a resposta de erro da vez; sem ela, a rota responde bem. `escrita` vale para toda gravação.
  // `segura[chave]` deixa a leitura no ar até a prova soltar.
  const mock = { falha: {}, escrita: RECUSADO, lidos: {}, segura: {} }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const ler = async (chave, data, extra) => { mock.lidos[chave] = (mock.lidos[chave] ?? 0) + 1; await mock.segura[chave]; return mock.falha[chave] ? route.fulfill(mock.falha[chave]) : ok(data, extra) }
    if (metodo !== 'GET') return route.fulfill(typeof mock.escrita === 'function' ? mock.escrita(path) : mock.escrita)
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'cardapio', 'financeiro', 'pedidos'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path === '/api/clientes') return ler('clientes', [ANA, BRUNO], { meta: { total: 2, totalCount: 2, page: 1, limit: 20, gastoTotalDaCarteira: 10000 } })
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
  page.setDefaultTimeout(8000)
  page.on('pageerror', (e) => erros.push(e.message))
  const ir = async () => { await page.goto(`${URL_CONSOLE}/#/m/cadastros/${tela}`, { timeout: 60000 }) }
  return { contexto, page, mock, ir }
}
const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
// O teto do rodar-provas.mjs é de 180 s por arquivo: cada parte roda num processo próprio, e as prova-4124-clientes-<parte>-navegador.mjs só escolhem qual.
const PARTES = { lista: /^L0[269] /, ficha: /^(L0[378]|L1[0-2]|F17) /, gravacao: /^L04 /, releitura: /^L05 / }
const PARTE = process.env.PARTE_4124 ?? 'lista'
const caso = async (nome, largura, fn, { tela = 'clientes', antes } = {}) => {
  assert.equal(Object.values(PARTES).filter((parte) => parte.test(nome)).length, 1, `${nome}: cada caso roda em uma parte, e só uma`)
  if (!PARTES[PARTE].test(nome)) return
  if (process.env.SO && !new RegExp(process.env.SO).test(nome)) return
  const cena = await abrir(largura, tela)
  try {
    antes?.(cena.mock); await cena.ir()
    if (!antes) await cena.page.locator('tbody tr').first().waitFor({ timeout: 60000 })
    await fn(cena)
    assert.equal(await cena.page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'sem rolagem lateral')
    console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 420)
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${motivo}`)
    await cena.page.screenshot({ path: `${pasta}/clientes-${PARTE}-${falhas.length}.png` }).catch(() => {})
  } finally { await cena.contexto.close() }
}
// O alerta certo, uma vez só, e nenhuma frase genérica ao lado.
async function alerta(onde, texto) {
  // Expressão sensível a maiúsculas: 'dos produtos não carregaram' é outro aviso.
  const comeco = new RegExp(texto.slice(0, 25).replace(/[.?]/g, '\\$&'))
  const alvo = onde.getByRole('alert').filter({ hasText: comeco }).first()
  await alvo.waitFor()
  const lido = await alvo.evaluate((el) => (el.querySelector('p') ?? el).textContent.trim())
  assert.equal(lido, texto)
  const iguais = await onde.getByRole('alert').filter({ hasText: comeco }).allInnerTexts()
  assert.equal(iguais.length, 1, `um aviso só: ${iguais.join(' // ')}`)
  assert.doesNotMatch(await onde.locator('body, :scope').first().innerText(), GENERICA)
  return alvo
}
const ficha = async (page, nome = 'Ana Paula') => {
  await botao(page, `Abrir ficha de ${nome}`).click()
  const d = page.getByRole('dialog').first(); await d.waitFor()
  return d
}

for (const largura of [1440, 390]) {
  await caso('L02 a ficha que não abriu reabre a mesma ficha', largura, async ({ page, mock }) => {
    mock.falha.ficha = INTERNO
    await botao(page, 'Abrir ficha de Ana Paula').click()
    const a = await alerta(page, 'A ficha não abriu.')
    delete mock.falha.ficha
    await botao(a, 'Tentar de novo').click()
    await page.getByRole('dialog').getByText('Ana Paula').first().waitFor()
  })
  await caso('L06 a lista que não carregou', largura, async ({ page, mock }) => {
    const a = await alerta(page, 'Os clientes não carregaram.')
    delete mock.falha.clientes
    await botao(a, 'Tentar de novo').click()
    await page.locator('tbody tr').first().waitFor()
  }, { antes: (mock) => { mock.falha.clientes = INTERNO } })
}
for (const [tela, chave, frase] of [['produtos', 'produtos', 'Os produtos não carregaram.'], ['fornecedores', 'fornecedores', 'Os fornecedores não carregaram.'], ['bancos', 'contas-bancarias', 'As contas não carregaram.']]) {
  await caso(`L06 ${tela}`, 1440, async ({ page }) => { await alerta(page, `${frase} ${MOTIVO}`) }, { tela, antes: (mock) => { mock.falha[chave] = RECUSADO } })
}
await caso('L02 404 pede a lista nova', 1440, async ({ page, mock }) => {
  mock.falha.ficha = recusa(404, 'Cliente não encontrado.')
  await botao(page, 'Abrir ficha de Ana Paula').click()
  const a = await alerta(page, 'A ficha não abriu. Cliente não encontrado.')
  await botao(a, 'Atualizar a lista').click()
  await a.waitFor({ state: 'detached' })
})
await caso('L02 sem permissão, o aviso diz a quem pedir e fecha', 390, async ({ page, mock }) => {
  mock.falha.ficha = recusa(403, 'Seu perfil não abre a ficha.')
  await botao(page, 'Abrir ficha de Ana Paula').click()
  const a = await alerta(page, 'A ficha não abriu. Seu perfil não abre a ficha. Peça a quem administra a loja.')
  assert.equal(await botao(a, 'Tentar de novo').count(), 0)
  await botao(a, 'Entendi').click()
  await a.waitFor({ state: 'detached' })
})
for (const largura of [1440, 390]) {
  await caso('L03 sugestões, pedidos e notas não carregaram', largura, async ({ page, mock }) => {
    Object.assign(mock.falha, { pedidos: INTERNO, dossie: INTERNO })
    const d = await ficha(page)
    // #4133 (R12): o dossiê avisa uma vez; as notas só dizem, sem alerta nem botão.
    // #4168: as três leituras avisam numa faixa só, com um botão que busca todas; cada bloco só diz o que faltou.
    const faixa = await alerta(d, 'Parte da ficha não carregou: compras, sugestões e pedidos.')
    assert.equal(await d.getByRole('alert').count(), 1, 'uma faixa só')
    const notas = d.getByText('As notas e as tags não carregaram.', { exact: true })
    await notas.waitFor()
    const linhas = ['As compras não carregaram.', 'As sugestões não carregaram.', 'Os pedidos não carregaram.'].map((linha) => d.getByText(linha, { exact: true }))
    for (const linha of linhas) await linha.waitFor()
    assert.doesNotMatch(await d.innerText(), /Sem sugestão de pratos/)
    delete mock.falha.dossie; delete mock.falha.pedidos
    await botao(faixa, 'Tentar de novo').click()
    for (const some of [faixa, notas, ...linhas]) await some.waitFor({ state: 'detached' })
  })
  await caso('L09 o pedido da ficha que não abriu', largura, async ({ page, mock }) => {
    const d = await ficha(page)
    mock.falha.pedido = INTERNO
    await d.getByRole('list', { name: 'Últimos pedidos' }).getByRole('button').first().click()
    const a = await alerta(d, 'O pedido não abriu.')
    const antes = mock.lidos.pedido
    await botao(a, 'Tentar de novo').click()
    await page.waitForFunction(() => true); await alerta(d, 'O pedido não abriu.')
    assert.ok(mock.lidos.pedido > antes, 'repetiu a mesma leitura')
  })
}
await caso('L09 sem permissão para o pedido da ficha, o aviso diz a quem pedir e fecha', 1440, async ({ page, mock }) => {
  const d = await ficha(page)
  mock.falha.pedido = recusa(403, 'Acesso negado')
  await d.getByRole('list', { name: 'Últimos pedidos' }).getByRole('button').first().click()
  const a = await alerta(d, 'O pedido não abriu. Acesso negado. Peça a quem administra a loja.')
  assert.equal(await botao(a, 'Tentar de novo').count(), 0)
  await botao(a, 'Entendi').click()
  await a.waitFor({ state: 'detached' })
})
// A API recusa a edição de um modelo que já ganhou versão: repetir não cria outra.
await caso('L04 modelo sem resposta pode repetir', 1440, async ({ page, mock }) => {
  await page.getByRole('tab', { name: 'E-mail e SMS', exact: true }).click()
  await botao(page, 'Editar').click()
  const d = page.getByRole('dialog').last()
  await d.getByLabel(/^Mensagem/).fill('Seu pedido saiu agora')
  await botao(d, 'Salvar modelo').click()
  await alerta(d, 'Não deu para saber se o cadastro foi salvo. Pode tentar de novo: não vai duplicar.')
  // Se a primeira valeu, a segunda é recusada pela versão nova: fechar relê a lista.
  mock.escrita = recusa(409, VERSAO_NOVA)
  await botao(d, 'Salvar modelo').click()
  await alerta(d, `O cadastro não foi salvo. ${VERSAO_NOVA} ${CONTINUA}`)
  const relida = page.waitForRequest((r) => r.method() === 'GET' && new URL(r.url()).pathname === '/api/notificacoes/templates')
  await botao(d, 'Cancelar').click()
  await botao(page, 'Sair').click()
  await relida
}, { tela: 'modelos', antes: (mock) => { mock.escrita = INTERNO } })
// A recusa pela versão já diz que a lista envelheceu: fechar relê, mesmo sem dúvida antes.
await caso('L04 modelo recusado pela versão nova', 1440, async ({ page }) => {
  await page.getByRole('tab', { name: 'E-mail e SMS', exact: true }).click()
  await botao(page, 'Editar').click()
  const d = page.getByRole('dialog').last()
  await d.getByLabel(/^Mensagem/).fill('Seu pedido saiu agora')
  await botao(d, 'Salvar modelo').click()
  await alerta(d, `O cadastro não foi salvo. ${VERSAO_NOVA} ${CONTINUA}`)
  const relida = page.waitForRequest((r) => r.method() === 'GET' && new URL(r.url()).pathname === '/api/notificacoes/templates')
  await botao(d, 'Cancelar').click()
  await botao(page, 'Sair').click()
  await relida
}, { tela: 'modelos', antes: (mock) => { mock.escrita = recusa(409, VERSAO_NOVA) } })
await caso('L04 edição recusada e sem resposta', 1440, async ({ page, mock }) => {
  const d = await ficha(page)
  await botao(d, 'Editar dados').click()
  await d.getByLabel(/^Nome/).first().fill('Ana Paula Souza')
  await botao(d, 'Salvar cadastro').click()
  await alerta(d, `O cadastro não foi salvo. ${MOTIVO} ${CONTINUA}`)
  mock.escrita = INTERNO
  await botao(d, 'Salvar cadastro').click()
  // Repetir a edição grava o mesmo por cima.
  await alerta(d, 'Não deu para saber se o cadastro foi salvo. Pode tentar de novo: não vai duplicar.')
})
await caso('L04 cadastro novo repetido e sem resposta', 390, async ({ page, mock }) => {
  mock.escrita = { status: 409, json: { error: { code: 'DUPLICATE_RESOURCE', message: 'Já existe um registro com estes dados.' } } }
  await botao(page, 'Novo cliente').click()
  const d = page.getByRole('dialog').first()
  await d.getByLabel(/^Nome/).first().fill('Carla Teste')
  await botao(d, 'Salvar cadastro').click()
  // O índice único do cliente é o telefone: a tela diz o que repetiu.
  await alerta(d, `O cadastro não foi salvo. Já existe um cliente com este telefone. Confira o cadastro dele antes de salvar. ${CONTINUA}`)
  // Outro 409 não é repetição: fica o motivo da API.
  mock.escrita = recusa(409)
  await botao(d, 'Salvar cadastro').click()
  await alerta(d, `O cadastro não foi salvo. ${MOTIVO} ${CONTINUA}`)
  mock.escrita = INTERNO
  await botao(d, 'Salvar cadastro').click()
  await alerta(d, 'Não deu para saber se o cadastro foi salvo. Pode tentar de novo: não vai duplicar.')
})
// O endereço vai em outra chamada, sem chave de repetição: sem resposta, mandar adicionar de novo gravaria dois.
for (const [falha, largura, frase] of [
  [INTERNO, 390, 'Cadastro salvo. Não deu para saber se o endereço de entrega foi gravado. Confira em Endereços, na ficha.'],
  [RECUSADO, 1440, `Cadastro salvo. O endereço de entrega não foi gravado. ${MOTIVO} Adicione em Endereços, na ficha.`],
]) await caso(`L04 endereço de entrega ${falha === INTERNO ? 'sem resposta' : 'recusado'}`, largura, async ({ page, mock }) => {
  mock.escrita = (path) => (path.endsWith('/enderecos') ? falha : { json: { data: { id: 'carla', nome: 'Carla Teste', revisao: 1 } } })
  await botao(page, 'Novo cliente').click()
  const d = page.getByRole('dialog').first()
  await d.getByLabel(/^Nome/).first().fill('Carla Teste')
  await d.getByLabel(/^Endereço/).first().fill('Rua das Flores, 100, Pinheiros, 05422-010')
  await botao(d, 'Salvar cadastro').click()
  await alerta(page, frase)
})
await caso('L05 nota e tag', 1440, async ({ page, mock }) => {
  const d = await ficha(page)
  await botao(d, 'Adicionar nota').click()
  const modal = page.getByRole('dialog').last()
  await modal.getByLabel('Texto da nota').fill('Prefere sem cebola.')
  await botao(modal, 'Fixar nota').click()
  await alerta(modal, `A nota não foi salva. ${MOTIVO} ${CONTINUA}`)
  mock.escrita = INTERNO
  const lidas = mock.lidos.dossie
  await botao(modal, 'Fixar nota').click()
  await alerta(modal, 'Não deu para saber se a nota foi salva. Pode tentar de novo: não vai duplicar.')
  for (let i = 0; i < 40 && mock.lidos.dossie === lidas; i += 1) await page.waitForTimeout(50)
  assert.ok(mock.lidos.dossie > lidas, 'releu a ficha: conferir só vale com ela de agora')
  await botao(modal, 'Cancelar').click()
  await botao(page, 'Sair').click()
  mock.escrita = RECUSADO
  await d.getByRole('button', { name: /^Tirar tag vizinha/i }).click().catch(async (e) => { throw new Error(`${(await d.getByRole('button').evaluateAll((l) => l.map((b) => b.getAttribute('aria-label') ?? b.textContent))).join(' / ')} | ${e.message}`) })
  await botao(page.getByRole('dialog').last(), 'Tirar tag').click()
  await alerta(page.getByRole('dialog').last(), `A tag não foi removida. ${MOTIVO}`)
})
await caso('L05 telefone e inativar', 1440, async ({ page, mock }) => {
  const d = await ficha(page)
  await d.getByRole('tab', { name: /Telefones/ }).click()
  await botao(d, 'Adicionar telefone').click()
  const modal = page.getByRole('dialog').last()
  await modal.getByLabel(/^Telefone/).fill('11988887777')
  await botao(modal, 'Adicionar telefone').click()
  await alerta(modal, `O telefone não foi salvo. ${MOTIVO} ${CONTINUA}`)
  // "Confira na ficha" só vale com os telefones de agora.
  mock.escrita = INTERNO
  const releu = page.waitForRequest((r) => r.method() === 'GET' && new URL(r.url()).pathname === '/api/clientes/ana')
  await botao(modal, 'Adicionar telefone').click()
  await alerta(modal, 'Não deu para saber se o telefone foi salvo. Confira na ficha antes de repetir.')
  await releu
  mock.escrita = RECUSADO
  await botao(modal, 'Cancelar').click()
  await botao(page, 'Sair').click()
  await botao(d, 'Inativar').click()
  const confirma = page.getByRole('dialog').last()
  await botao(confirma, 'Inativar cliente').click()
  await alerta(confirma, `O cliente não foi inativado. ${MOTIVO}`)
})
// A dúvida só se desfaz com a ficha de agora: se a releitura também cai, a ficha diz e deixa ler de novo.
for (const largura of [1440, 390]) await caso('L05 a releitura que também cai', largura, async ({ page, mock }) => {
  const d = await ficha(page)
  mock.escrita = INTERNO; Object.assign(mock.falha, { dossie: INTERNO, ficha: INTERNO })
  const semResposta = async (abrirPor, campo, valor, gravar, aviso) => {
    await botao(d, abrirPor).click()
    const modal = page.getByRole('dialog').last()
    await modal.getByLabel(campo).fill(valor)
    await botao(modal, gravar).click()
    await alerta(modal, aviso)
    await botao(modal, 'Cancelar').click()
    await botao(page, 'Sair').click()
  }
  await semResposta('Adicionar nota', 'Texto da nota', 'Prefere sem cebola.', 'Fixar nota', 'Não deu para saber se a nota foi salva. Pode tentar de novo: não vai duplicar.')
  const notas = await alerta(d, 'Não deu para atualizar as notas e as tags.')
  delete mock.falha.dossie; mock.notas = [{ id: 'n1', texto: 'Prefere sem cebola.', autor: 'Pessoa de teste', criadoEm: agora }]
  await botao(notas, 'Tentar de novo').click()
  await d.getByText('Prefere sem cebola.', { exact: true }).waitFor()
  assert.equal(await d.getByRole('alert').count(), 0, 'com a ficha em dia, nenhum aviso sobra')
  await d.getByRole('tab', { name: /Telefones/ }).click()
  await semResposta('Adicionar telefone', /^Telefone/, '11988887777', 'Adicionar telefone', 'Não deu para saber se o telefone foi salvo. Confira na ficha antes de repetir.')
  const contatos = await alerta(d, 'Não deu para atualizar os endereços e os telefones.')
  delete mock.falha.ficha; mock.telefones = [{ id: 't2', numero: '+5511988887777', principal: false }]
  await botao(contatos, 'Tentar de novo').click()
  await d.getByText('(11) 98888-7777').first().waitFor()
  assert.equal(await d.getByRole('alert').count(), 0, 'com a ficha em dia, nenhum aviso sobra')
  // Gravação confirmada com releitura que cai: a lista já mostra o que entrou, sem aviso.
  const confirmada = async (leitura, id, abrirPor, campo, valor, gravar, naTela) => {
    mock.escrita = { status: 200, json: { data: { id, texto: valor, autor: 'Pessoa de teste', criadoEm: agora } } }; mock.falha[leitura] = INTERNO
    const lidas = mock.lidos[leitura]
    await botao(d, abrirPor).click()
    const modal = page.getByRole('dialog').last()
    await modal.getByLabel(campo).fill(valor)
    await botao(modal, gravar).click()
    await d.getByText(naTela, { exact: true }).waitFor()
    for (let i = 0; i < 40 && mock.lidos[leitura] === lidas; i += 1) await page.waitForTimeout(50)
    assert.ok(mock.lidos[leitura] > lidas, 'a ficha releu')
    await page.waitForTimeout(150)
    assert.equal(await d.getByRole('alert').count(), 0, 'gravação confirmada não vira alerta')
  }
  await confirmada('ficha', 't3', 'Adicionar telefone', /^Telefone/, '11977776666', 'Adicionar telefone', '(11) 97777-6666')
  await confirmada('dossie', 'n2', 'Adicionar nota', 'Texto da nota', 'Mora no fundo.', 'Fixar nota', 'Mora no fundo.')
})
// Enquanto a ficha confere, ela diz: sem isto a pessoa olhava a lista velha achando que era a de agora.
for (const largura of [1440, 390]) await caso('L05 a ficha diz que está conferindo', largura, async ({ page, mock }) => {
  const d = await ficha(page)
  mock.escrita = INTERNO
  const segurar = (leitura) => { let soltar; mock.segura[leitura] = new Promise((r) => { soltar = r }); return () => { delete mock.segura[leitura]; soltar() } }
  for (const { aba, leitura, abrirPor, campo, valor, gravar, conferindo, caiu, chegou, naTela } of [
    { leitura: 'dossie', abrirPor: 'Adicionar nota', campo: 'Texto da nota', valor: 'Prefere sem cebola.', gravar: 'Fixar nota', conferindo: 'Conferindo as notas e as tags…', caiu: 'Não deu para atualizar as notas e as tags.', chegou: () => { mock.notas = [{ id: 'n1', texto: 'Prefere sem cebola.', autor: 'Pessoa de teste', criadoEm: agora }] }, naTela: 'Prefere sem cebola.' },
    { aba: /Telefones/, leitura: 'ficha', abrirPor: 'Adicionar telefone', campo: /^Telefone/, valor: '11988887777', gravar: 'Adicionar telefone', conferindo: 'Conferindo os endereços e os telefones…', caiu: 'Não deu para atualizar os endereços e os telefones.', chegou: () => { mock.telefones = [{ id: 't2', numero: '+5511988887777', principal: false }] }, naTela: '(11) 98888-7777' },
  ]) {
    if (aba) await d.getByRole('tab', { name: aba }).click()
    const sinal = d.getByRole('status').getByText(conferindo, { exact: true })
    const atras = page.locator('[role=alert]').filter({ hasText: caiu })
    mock.falha[leitura] = INTERNO
    let soltar = segurar(leitura)
    await botao(d, abrirPor).click()
    const modal = page.getByRole('dialog').last()
    await modal.getByLabel(campo).fill(valor)
    await botao(modal, gravar).click()
    await modal.getByRole('alert').waitFor()
    // Com a janela aberta, o aviso da ficha espera: atrás dela ninguém o vê.
    const resposta = page.waitForResponse((r) => r.request().method() === 'GET' && r.status() === 500)
    soltar(); await resposta; await page.waitForTimeout(150)
    assert.equal(await atras.count(), 0, 'o aviso não entra atrás da janela')
    await botao(modal, 'Cancelar').click()
    await botao(page, 'Sair').click()
    await alerta(d, caiu)
    assert.equal(await sinal.count(), 0, 'com a resposta, ninguém está conferindo')
    soltar = segurar(leitura); delete mock.falha[leitura]; chegou()
    await botao(atras, 'Tentar de novo').click()
    await sinal.waitFor()
    assert.equal(await atras.count(), 0, 'o aviso antigo sai enquanto confere')
    soltar()
    await d.getByText(naTela, { exact: true }).first().waitFor()
    assert.equal(await sinal.count(), 0, 'conferido, o sinal sai')
  }
})
// A Ficha do Atendimento mostra a mesma pessoa: sem resposta, ela também relê, para ninguém repetir por lá.
await caso('L05 a Ficha do Atendimento relê na dúvida', 1440, async ({ page, mock }) => {
  await page.locator('tbody tr').first().waitFor({ timeout: 60000 })
  const d = await ficha(page)
  mock.escrita = INTERNO
  for (const [aba, abrirPor, campo, valor, gravar] of [[null, 'Adicionar nota', 'Texto da nota', 'Prefere sem cebola.', 'Fixar nota'], [/Telefones/, 'Adicionar telefone', /^Telefone/, '11988887777', 'Adicionar telefone']]) {
    if (aba) await d.getByRole('tab', { name: aba }).click()
    await botao(d, abrirPor).click()
    const modal = page.getByRole('dialog').last()
    await modal.getByLabel(campo).fill(valor)
    const relida = page.waitForRequest((r) => new URL(r.url()).pathname === `/api/atendimento/conversas/${CONVERSA.id}/dossie`)
    await botao(modal, gravar).click()
    await relida.catch(() => { throw new Error(`${gravar}: a Ficha do Atendimento não releu`) })
    await modal.getByRole('alert').waitFor()
    await botao(modal, 'Cancelar').click()
    await botao(page, 'Sair').click()
  }
}, { antes: (mock) => { mock.conversas = [CONVERSA] } })
await caso('L07 PDF e foto', 390, async ({ page }) => {
  const d = await ficha(page)
  await d.getByRole('button', { name: 'Baixar PDF' }).click()
  // O id fictício não é um GUID: o próprio Console recusa, e o motivo entra depois da frase.
  // #4168: quem pode repetir ganha o botão no lugar de "Tente de novo.".
  const pdf = await alerta(d, 'A ficha em PDF não foi baixada. Cliente inválido.')
  await botao(pdf, 'Tentar de novo').waitFor()
  await d.locator('input[type=file]').first().setInputFiles({ name: 'foto.png', mimeType: 'image/png', buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64') })
  await alerta(d, 'A foto não foi salva. Cliente inválido.')
  // No app nenhum arquivo é salvo: repetir não adianta.
  await page.evaluate(() => { window.EasyStokSession = { postMessage() {} } })
  await d.getByRole('button', { name: 'Baixar PDF' }).click()
  const noApp = await alerta(d, 'A ficha em PDF não foi baixada. Cliente inválido.')
  await botao(noApp, 'Tentar de novo').waitFor({ state: 'detached' })
})
await caso('L08 convite não registrado: Entendi', 1440, async ({ page }) => {
  await page.getByRole('tab', { name: /Recompra/ }).or(botao(page, 'Recompra')).first().click()
  const link = page.getByRole('link', { name: 'Chamar Ana Paula no WhatsApp' })
  await link.evaluate((a) => a.addEventListener('click', (e) => e.preventDefault()))
  await link.click()
  const a = await alerta(page, `O convite de Ana Paula não foi registrado. ${MOTIVO}`)
  await botao(a, 'Entendi').click()
  await a.waitFor({ state: 'detached' })
})
await caso('L08 desfazer que falha mantém o Desfazer', 1440, async ({ page, mock }) => {
  mock.escrita = { status: 200, json: { data: {} } }
  await page.getByRole('tab', { name: /Recompra/ }).or(botao(page, 'Recompra')).first().click()
  const link = page.getByRole('link', { name: 'Chamar Ana Paula no WhatsApp' })
  await link.evaluate((a) => a.addEventListener('click', (e) => e.preventDefault()))
  await link.click()
  const desfazer = botao(page, 'Desfazer o convite de Ana Paula'); await desfazer.waitFor()
  mock.escrita = RECUSADO
  await desfazer.click()
  const a = await alerta(page, `O convite de Ana Paula não foi desfeito. ${MOTIVO}`)
  await botao(a, 'Entendi').click()
  await a.waitFor({ state: 'detached' })
  assert.equal(await desfazer.count(), 1)
})
await caso('L10 como ler o estágio e o gasto', 1440, async ({ page }) => {
  await botao(page, 'Como ler o estágio e o gasto').click()
  const texto = await page.locator('body').innerText()
  for (const frase of ['Estágio é quantas vezes a pessoa comprou. Sem pedido: nenhuma. Primeira compra: 1. Recorrente: 2 a 4. Fiel: 5 ou mais. Em risco: 2 compras ou mais e 30 dias sem pedir.', 'A barra é a parte dela no gasto de todos os clientes. Valor médio é quanto ela costuma gastar por compra.', 'Sinais são notas, tags e reclamações.']) assert.ok(texto.includes(frase), frase)
})
for (const largura of [1440, 1180]) {
  await caso('L11 palavras das células sem a linha crescer', largura, async ({ page }) => {
    const linha = page.locator('tbody tr').first()
    const texto = await linha.innerText()
    assert.match(texto, /1% do total/)
    assert.match(texto, /valor médio R\$\s120/)
    assert.match(texto, /cadastro em 03\/2026/)
    const alturas = await page.locator('tbody tr').evaluateAll((l) => l.map((tr) => Math.round(tr.getBoundingClientRect().height)))
    console.log(`      altura das linhas em ${largura}: ${alturas.join(', ')}`)
    await page.screenshot({ path: `${pasta}/clientes-lista-${largura}.png` })
    // A linha não cresce: com os textos antigos no mesmo lugar, a altura é a mesma ou maior que a nova.
    await page.locator('tbody small').evaluateAll((l) => l.forEach((s) => { s.textContent = s.textContent.replace('do total', 'da carteira').replace('valor médio', 'ticket').replace('cadastro em 03/2026', 'desde março de 2026') }))
    const antigas = await page.locator('tbody tr').evaluateAll((l) => l.map((tr) => Math.round(tr.getBoundingClientRect().height)))
    console.log(`      com o texto antigo: ${antigas.join(', ')}`)
    assert.ok(alturas.every((h, i) => h <= antigas[i]), 'a linha não cresceu')
  })
}
await caso('L12 telefone que não abre pedido', 390, async ({ page }) => {
  await ficha(page, 'Bruno Lima').then(async (d) => {
    await d.getByText('Sem celular para pedido', { exact: true }).first().waitFor()
    await d.getByRole('tab', { name: /Telefones/ }).click()
    // #4168: o rodapé diz o que falta, e a legenda do cartão sai para não repetir.
    await d.getByText('Para abrir pedido, troque o telefone por um celular do Brasil em Editar dados.').waitFor()
    assert.equal(await d.locator('[data-resumo-do-cliente]').getByText(/O pedido vai pelo WhatsApp/).count(), 0)
    await d.getByRole('listitem').filter({ hasText: 'Principal' }).getByText('Sem celular para pedido', { exact: true }).waitFor() // o selo da lista, além do selo do resumo
    assert.doesNotMatch(await d.innerText(), /Sem Novo pedido|não recebe Novo pedido/)
  })
})
await caso('F17 valor médio na ficha e na planilha', 1440, async ({ page }) => {
  const d = await ficha(page)
  await d.getByText('Valor médio', { exact: true }).waitFor()
  assert.doesNotMatch(await d.innerText(), /ticket/i)
  const fonte = await page.evaluate(async () => (await (await fetch('/src/dominio/planilhaDeClientes.js')).text()))
  assert.match(fonte, /Valor médio/); assert.doesNotMatch(fonte, /Ticket médio/)
})

await browser.close()
if (erros.length) console.log(`erros de página: ${[...new Set(erros)].join(' | ')}`)
assert.deepEqual([falhas, erros], [[], []])
