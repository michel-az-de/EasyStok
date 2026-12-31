// #4174: a nota sem resposta se repete sem gravar duas vezes, nos três lugares. Chromium, Console real, HTTP simulado
// com Idempotency-Key como a API (chave + caminho, corpo inteiro). Nada sai para API ou WhatsApp reais.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4174-nota-navegador.mjs   (CASO=texto filtra)
// Uma parte por processo (teto de tempo por arquivo no CI): aqui a nota flutuante no computador; `-clientes`, `-historico` e o
// celular de cada uma (`-celular`) têm arquivo próprio.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5735'

const AGORA = new Date('2026-12-30T15:00:00Z')
const antes = (min) => new Date(AGORA.getTime() - min * 60000).toISOString()
const CLI = 'aaaaaaaa-1111-4222-8333-444444444444'
const PAULA = { id: CLI, revisao: 1, nome: 'Paula Exemplo', telefone: '+5511980000000', email: '', documento: '', tipoPessoa: 'fisica', ativo: true, criadoEm: antes(9000), orderCount: 0, ehCliente: false, gastoTotal: 0, compras: 0, estagio: 'sem_pedido' }
const OUTRA = 'bbbbbbbb-1111-4222-8333-444444444444'
// O nome no cartão diz de quem é a conversa: é por ele que a prova sabe que a troca chegou à tela.
const NOME = { [CLI]: PAULA.nome, [OUTRA]: 'Olga Exemplo' }
const OLGA = { ...PAULA, id: OUTRA, nome: NOME[OUTRA] }
const conversa = (clienteId) => ({ id: 'c-zap', canal: 'WhatsApp', contatoNome: NOME[clienteId] ?? 'Renata Exemplo', contatoIdExterno: '5511980000061', clienteId, temPedido: null,
  situacao: 'Assumida', assumidaPorUsuarioId: 'dona', assumidaPorNome: 'Pessoa de teste', naoLidas: 0, dentroDaJanela: true, origem: null, aguardaResposta: true,
  ultimaMensagemEm: antes(2), ultimaMensagemEntradaEm: antes(2), iniciadaEm: antes(5), ultimaMensagemTexto: 'Oi', numeroComanda: 61 })
const TANIA = { ...conversa(null), id: 'c-dois', contatoNome: 'Tânia Exemplo', contatoIdExterno: '5511980000062', numeroComanda: 62 }
const SEM_RESPOSTA = 'Não deu para saber se a nota foi salva. Pode tentar de novo: não vai duplicar.'
const CONFIRA = 'Não deu para saber se a nota foi salva. Confira na ficha antes de repetir.'
const RECUSA = 'A nota não foi salva. Use um texto menor. O que você digitou continua aqui.'
// Lido em outra tela, "aqui" não seria a nota.
const RECUSA_FORA = 'A nota não foi salva. Use um texto menor. O que você digitou continua na nota.'
const erroDaApi = (status, code, message) => ({ status, json: { error: { code, message } } })
const ACOES = Object.fromEntries(['editarAtendimento', 'atenderConversas', 'verPedidos', 'verCadastrosClientes', 'editarCadastrosClientes'].map((n) => [n, true]))

const browser = await chromium.launch({ headless: true })
async function abrir(largura) {
  const toque = largura < 700
  const contexto = await browser.newContext({ viewport: { width: largura, height: toque ? 844 : 900 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript((expiraEm) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Pessoa de teste' } })), AGORA.getTime() + 720000000)
  const mock = { notas: [], envios: [], falhas: [], guardadas: new Map(), clienteDaConversa: null, leituras: 0 }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (req.method() === 'POST' && path.endsWith('/notas')) {
      const chave = req.headers()['idempotency-key'], corpo = req.postData()
      mock.envios.push({ path, chave, texto: req.postDataJSON().texto })
      const falha = mock.falhas.shift()
      await mock.espera
      if (falha === 500) return route.fulfill(erroDaApi(500, 'INTERNAL_ERROR', 'Erro interno do servidor'))
      if (falha === 400) return route.fulfill(erroDaApi(400, 'VALIDATION_ERROR', 'Use um texto menor.'))
      if (falha === 'perdida-antes') return route.abort()
      const id = chave ? `${chave}|${path}` : null
      let guardada = mock.guardadas.get(id)
      if (guardada && guardada.corpo !== corpo) return route.fulfill(erroDaApi(422, 'IDEMPOTENCY_PAYLOAD_MISMATCH', 'Chave repetida com outro conteúdo.'))
      if (!guardada) {
        const nota = { id: `n${mock.notas.length + 1}`, texto: req.postDataJSON().texto, autor: 'Pessoa de teste', criadoEm: AGORA.toISOString() }
        mock.notas.unshift(nota)
        guardada = { corpo, nota }
        if (id) mock.guardadas.set(id, guardada)
      }
      // No F5 a página já largou este pedido.
      return falha === 'perdida-depois' ? route.abort().catch(() => {}) : ok(guardada.nota)
    }
    if (req.method() !== 'GET') return ok({})
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros', 'pedidos', 'entregas'].map((id) => ({ id, liberado: true })), acoes: ACOES })
    if (path === '/api/clientes') return ok([PAULA], { meta: { total: 1, totalCount: 1, page: 1, limit: 20 } })
    const dossie = (cliente) => ({ cliente, enderecos: [], tags: [], notas: mock.notas, ultimosPedidos: [], totalPedidos: 0, totalGasto: 0, bloqueado: false, conversasRecentes: [], pedidoEmAndamento: null, contatoInformado: null })
    for (const pessoa of [PAULA, OLGA]) {
      if (path === `/api/clientes/${pessoa.id}/dossie`) return mock.semDossie ? route.abort() : ok(dossie({ id: pessoa.id, nome: pessoa.nome, telefone: pessoa.telefone }))
      if (path === `/api/clientes/${pessoa.id}`) { await mock.esperaDaFicha; return ok({ cliente: pessoa, enderecos: [], telefones: [], documentos: [], alteracoes: [] }) }
    }
    if (path === '/api/atendimento/conversas') return ok(mock.semConversa ? [TANIA] : [conversa(mock.clienteDaConversa), TANIA])
    if (path.endsWith('/mensagens')) return ok([{ id: 'm1', direcao: 'Entrada', texto: 'Oi', enviadaEm: antes(2), tipoConteudo: 'Texto', autor: 'Cliente' }])
    if (path.endsWith('/pedido') || path.endsWith('/rascunho-assistente')) return ok(null)
    if (path.endsWith('/c-dois/dossie')) return ok({ ...dossie(null), notas: [] })
    if (path.endsWith('/c-zap/dossie')) {
      // A resposta é a de quando o pedido chegou, mesmo que saia depois.
      const foto = { ...dossie(mock.clienteDaConversa ? { id: mock.clienteDaConversa, nome: NOME[mock.clienteDaConversa] } : null), notas: [...mock.notas] }
      const espera = mock.esperaDoDossie
      mock.leituras++
      if (mock.semDossie) return route.abort()
      await espera
      return ok(foto)
    }
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([], { meta: { total: 0, totalCount: 0 } })
  })
  const page = await contexto.newPage()
  await page.clock.install({ time: AGORA })
  page.setDefaultTimeout(8000)
  page.setDefaultNavigationTimeout(60000)
  const erros = []
  page.on('pageerror', (e) => erros.push(e.message))
  return { contexto, page, mock, erros, largura }
}

const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
const alerta = (onde, texto) => onde.getByRole('alert').filter({ hasText: texto }).waitFor()
const ate = async (page, condicao, mensagem) => {
  for (let i = 0; i < 60 && !(await condicao()); i++) await page.waitForTimeout(100)
  assert.ok(await condicao(), mensagem)
}
// À vista até a borda de baixo: atrás do rodapé da ficha, o ponto devolve o rodapé.
const aVista = (alvo) => alvo.evaluate((el) => {
  const r = el.getBoundingClientRect()
  return el.contains(document.elementFromPoint(r.x + r.width / 2, r.bottom - 2))
})
// Segura a resposta do POST da nota, ou a da leitura da ficha, até `soltar()`.
const segurar = (mock, qual = 'espera') => { let soltar; mock[qual] = new Promise((pronto) => { soltar = pronto }); return soltar }
// A pessoa da conversa chega pela sincronização: ao voltar daqui o cartão já mostra a nova.
async function mudarPessoa({ page, mock }, id) {
  mock.clienteDaConversa = id
  const cartao = page.locator('button[data-conversa-id="c-zap"]')
  for (let i = 0; i < 5 && !(await cartao.textContent()).includes(NOME[id]); i++) {
    await page.clock.fastForward(5000)
    await page.waitForTimeout(300)
  }
  assert.ok((await cartao.textContent()).includes(NOME[id]), 'a pessoa nova não chegou à tela')
}
// O aviso da sessão, no pé da tela: diz de quem é a nota e vale em qualquer tela. A frase inteira: "aqui" seria outro lugar.
const literal = (texto) => texto.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
const avisoDaNota = ({ page }, frase, nome = 'Renata Exemplo') => page.getByRole('alert').locator('p')
  .filter({ hasText: new RegExp(`^Nota de ${literal(nome)}: (Sem conexão com o EasyStok\\. )?${literal(frase)}$`) })
const irPara = (page, hash) => page.evaluate((h) => { window.location.hash = h }, hash)
const saiu = (cena) => ate(cena.page, () => cena.mock.envios.length === 1, 'a nota não saiu')
async function atendimento(page, id = 'c-zap') {
  // No celular, a fila fica atrás da conversa aberta.
  const voltar = botao(page, 'Voltar para as conversas')
  if (await voltar.isVisible()) await voltar.click()
  await page.locator(`button[data-conversa-id="${id}"]`).click()
}

// Cada lugar: como abre, onde escreve, o botão de sempre e o sinal de que salvou.
const LUGARES = {
  clientes: {
    async abrir({ page }) {
      await page.goto(`${origem}/#/m/cadastros/clientes`, { timeout: 60000 })
      // Quem saiu com a ficha aberta volta com ela aberta.
      const adicionar = botao(page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }), 'Adicionar nota')
      const linha = botao(page, `Abrir ficha de ${PAULA.nome}`)
      await linha.waitFor({ timeout: 30000 })
      if (!await page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }).isVisible()) await linha.click()
      await adicionar.click()
      const onde = page.getByRole('dialog', { name: 'Nota interna', exact: true })
      return { onde, campo: onde.getByRole('textbox'), salvar: botao(onde, 'Fixar nota') }
    },
    async salvou({ page }) {
      await page.getByRole('dialog', { name: 'Nota interna', exact: true }).waitFor({ state: 'hidden' })
      await page.getByRole('status').filter({ hasText: 'Nota adicionada.' }).waitFor()
      const ficha = page.getByRole('dialog', { name: 'Ficha do cliente', exact: true })
      assert.equal(await ficha.locator('li p').filter({ hasText: 'massa' }).count(), 1, 'a lista mostra a nota uma vez')
    },
  },
  historico: {
    async abrirFicha(cena) {
      await cena.page.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 60000 })
      return this.daFila(cena)
    },
    async daFila({ page, largura }) {
      await page.locator('button[data-conversa-id]').first().waitFor({ timeout: 30000 })
      await abrirFilaInteira(page)
      await atendimento(page)
      if (largura < 700) await page.getByRole('tab', { name: /^Cliente/ }).or(page.getByText('Cliente', { exact: true })).last().click()
      await page.getByRole('button', { name: /^Abrir ficha de/ }).click()
      return page.getByRole('dialog', { name: 'Ficha do cliente', exact: true })
    },
    async abrir(cena) { return this.notas(await this.abrirFicha(cena)) },
    async notas(onde) {
      await onde.getByRole('tab', { name: /^Notas/ }).click()
      return { onde, campo: onde.getByRole('textbox', { name: 'Nova nota' }), salvar: botao(onde, 'Salvar nota') }
    },
    async salvou({ page }, { onde, campo }) {
      await onde.getByRole('status').filter({ hasText: 'Nota salva.' }).waitFor()
      assert.equal(await campo.inputValue(), '')
      await ate(page, async () => (await onde.locator('li').filter({ hasText: 'massa' }).count()) >= 1, 'a nota aparece na lista')
    },
  },
  flutuante: {
    async abrir({ page }) {
      await page.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 60000 })
      await page.locator('button[data-conversa-id]').first().waitFor({ timeout: 30000 })
      await abrirFilaInteira(page)
      return this.reabrir({ page })
    },
    async reabrir({ page }, id) {
      await atendimento(page, id)
      await page.getByRole('button', { name: /nota interna/i }).first().click()
      const onde = page.getByRole('dialog', { name: /Nota interna de/ })
      return { onde, campo: onde.getByRole('textbox'), salvar: botao(onde, 'Adicionar') }
    },
    async salvou({ page }) {
      await page.getByRole('dialog', { name: /Nota interna de/ }).waitFor({ state: 'hidden' })
    },
  },
}

async function escrever(cena, lugar, falha, texto = 'Prefere massa al dente.') {
  const tela = await lugar.abrir(cena)
  await tela.campo.fill(texto)
  cena.mock.falhas.push(falha)
  await tela.salvar.click()
  return tela
}
const umaNotaComAMesmaChave = (mock) => {
  assert.equal(mock.notas.length, 1, `ficou(aram) ${mock.notas.length} nota(s)`)
  assert.ok(mock.envios[0].chave, 'sem Idempotency-Key')
  assert.equal(new Set(mock.envios.map((e) => `${e.chave}|${e.path}`)).size, 1, `chave ou rota mudou: ${JSON.stringify(mock.envios)}`)
}

const casos = []
for (const [nome, lugar] of Object.entries(LUGARES)) {
  for (const [quando, falha] of [['com a nota gravada', 'perdida-depois'], ['sem a nota gravada', 'perdida-antes'], ['com 500', 500]]) {
    casos.push([`${nome}: resposta perdida ${quando}, "Tentar de novo" grava uma só`, async (cena) => {
      const tela = await escrever(cena, lugar, falha)
      await alerta(tela.onde, SEM_RESPOSTA)
      await ate(cena.page, () => aVista(tela.onde.getByRole('alert').filter({ hasText: SEM_RESPOSTA })), 'a faixa ficou fora da vista')
      assert.equal(await tela.campo.inputValue(), 'Prefere massa al dente.')
      await botao(tela.onde, 'Tentar de novo').click()
      await lugar.salvou(cena, tela)
      umaNotaComAMesmaChave(cena.mock)
    }])
  }
  casos.push([`${nome}: depois de 3 minutos, o botão de sempre usa a mesma chave`, async (cena) => {
    const tela = await escrever(cena, lugar, 'perdida-depois')
    await alerta(tela.onde, SEM_RESPOSTA)
    await cena.page.clock.fastForward('03:00')
    await tela.salvar.click()
    await lugar.salvou(cena, tela)
    umaNotaComAMesmaChave(cena.mock)
  }])
  casos.push([`${nome}: passado o prazo da chave, manda conferir; só o toque seguinte grava outra`, async (cena) => {
    const tela = await escrever(cena, lugar, 'perdida-depois')
    await alerta(tela.onde, SEM_RESPOSTA)
    await cena.page.clock.fastForward('24:00:00')
    await botao(tela.onde, 'Tentar de novo').click()
    await alerta(tela.onde, CONFIRA)
    assert.equal(cena.mock.envios.length, 1, 'enviou sem mandar conferir')
    assert.equal(await botao(tela.onde, 'Tentar de novo').count(), 0)
    await tela.salvar.click()
    await ate(cena.page, () => cena.mock.envios.length === 2, 'o toque seguinte não enviou')
    assert.notEqual(cena.mock.envios[0].chave, cena.mock.envios[1].chave)
  }])
  casos.push([`${nome}: mudar o texto grava a nova`, async (cena) => {
    const tela = await escrever(cena, lugar, 'perdida-depois')
    await alerta(tela.onde, SEM_RESPOSTA)
    await tela.campo.fill('Prefere massa sem cebola.')
    await tela.salvar.click()
    await ate(cena.page, () => cena.mock.envios.length === 2 && cena.mock.notas.length === 2, 'a nota nova não foi gravada')
    assert.equal(cena.mock.notas[0].texto, 'Prefere massa sem cebola.')
    assert.ok(cena.mock.envios[0].chave && cena.mock.envios[1].chave, 'sem Idempotency-Key')
    assert.notEqual(cena.mock.envios[0].chave, cena.mock.envios[1].chave)
  }])
  casos.push([`${nome}: com outro texto a faixa sai; de volta ao enviado, repete com a mesma chave`, async (cena) => {
    const tela = await escrever(cena, lugar, 'perdida-depois')
    await alerta(tela.onde, SEM_RESPOSTA)
    await tela.campo.fill('Prefere massa sem cebola.')
    await botao(tela.onde, 'Tentar de novo').waitFor({ state: 'hidden' })
    assert.equal(await tela.onde.getByText(SEM_RESPOSTA).count(), 0, 'a frase do envio anterior ficou na tela')
    await tela.campo.fill('Prefere massa al dente.')
    await botao(tela.onde, 'Tentar de novo').click()
    await lugar.salvou(cena, tela)
    umaNotaComAMesmaChave(cena.mock)
  }])
  casos.push([`${nome}: recusa diz o motivo, sem botão`, async (cena) => {
    const tela = await escrever(cena, lugar, 400)
    await alerta(tela.onde, RECUSA)
    assert.equal(await botao(tela.onde, 'Tentar de novo').count(), 0)
    assert.equal(await tela.campo.inputValue(), 'Prefere massa al dente.')
  }])
}
casos.push(['clientes: a releitura já trouxe a nota, e repetir não a mostra duas vezes', async (cena) => {
  const tela = await escrever(cena, LUGARES.clientes, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await ate(cena.page, async () => (await cena.page.locator('li p').filter({ hasText: 'massa' }).count()) === 1, 'a releitura não trouxe a nota')
  cena.mock.semDossie = true
  await botao(tela.onde, 'Tentar de novo').click()
  await LUGARES.clientes.salvou(cena, tela)
  umaNotaComAMesmaChave(cena.mock)
}])
const clientes = LUGARES.clientes
for (const [quando, aCaminho] of [['a caminho', true], ['já com a falha à vista', false]]) {
  casos.push([`clientes: quem sai com a nota ${quando} volta a ela e repete com a mesma chave`, async (cena) => {
    const soltar = aCaminho ? segurar(cena.mock) : null
    const tela = await escrever(cena, clientes, 'perdida-depois')
    if (aCaminho) await saiu(cena)
    else await alerta(tela.onde, SEM_RESPOSTA)
    await irPara(cena.page, '#/m/entregas/painel')
    await tela.onde.waitFor({ state: 'detached' })
    soltar?.()
    if (aCaminho) await avisoDaNota(cena, SEM_RESPOSTA, PAULA.nome).waitFor()
    const volta = await clientes.abrir(cena)
    assert.equal(await volta.campo.inputValue(), 'Prefere massa al dente.')
    await botao(volta.onde, 'Tentar de novo').click()
    await clientes.salvou(cena, volta)
    umaNotaComAMesmaChave(cena.mock)
    await botao(cena.page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }), 'Adicionar nota').click()
    assert.equal(await volta.campo.inputValue(), '', 'gravada, a nota voltou ao campo')
  }])
}
casos.push(['clientes: gravada depois da saída, a nota não volta ao campo', async (cena) => {
  const soltar = segurar(cena.mock)
  const tela = await escrever(cena, clientes, null)
  await saiu(cena)
  await irPara(cena.page, '#/m/entregas/painel')
  await tela.onde.waitFor({ state: 'detached' })
  soltar()
  await ate(cena.page, () => cena.mock.notas.length === 1, 'a nota não foi gravada')
  await cena.page.waitForTimeout(300)
  assert.equal(await (await clientes.abrir(cena)).campo.inputValue(), '')
}])
casos.push(['clientes: quem volta com a nota ainda a caminho espera, e a lista a mostra uma vez', async (cena) => {
  const soltar = segurar(cena.mock)
  const tela = await escrever(cena, clientes, null)
  await saiu(cena)
  await irPara(cena.page, '#/m/entregas/painel')
  await tela.onde.waitFor({ state: 'detached' })
  await irPara(cena.page, '#/m/cadastros/clientes')
  const ficha = cena.page.getByRole('dialog', { name: 'Ficha do cliente', exact: true })
  await ate(cena.page, () => botao(ficha, 'Adicionar nota').isDisabled().catch(() => false), 'outra nota podia sair com a primeira a caminho')
  await ficha.getByText('A nota anterior ainda está sendo salva.').first().waitFor({ state: 'attached' })
  soltar()
  await ate(cena.page, async () => (await ficha.locator('li p').filter({ hasText: 'massa' }).count()) === 1, 'a lista não mostrou a nota gravada')
  assert.equal(await botao(ficha, 'Adicionar nota').isEnabled(), true)
  assert.equal(cena.mock.envios.length, 1)
}])
casos.push(['clientes: descartada, a nota que falhou não volta', async (cena) => {
  const tela = await escrever(cena, clientes, 'perdida-antes')
  await alerta(tela.onde, SEM_RESPOSTA)
  await botao(tela.onde, 'Cancelar').click()
  await botao(tela.onde, 'Sair').click()
  await tela.onde.waitFor({ state: 'hidden' })
  await botao(cena.page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }), 'Adicionar nota').click()
  assert.equal(await tela.campo.inputValue(), '')
  assert.equal(await tela.onde.getByText(SEM_RESPOSTA).count(), 0)
}])
casos.push(['clientes: descartada e escrita de novo igual, a nota não duplica', async (cena) => {
  const tela = await escrever(cena, clientes, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await botao(tela.onde, 'Cancelar').click()
  await botao(tela.onde, 'Sair').click()
  await tela.onde.waitFor({ state: 'hidden' })
  await botao(cena.page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }), 'Adicionar nota').click()
  await tela.campo.fill('Prefere massa al dente.')
  await tela.salvar.click()
  await clientes.salvou(cena, tela)
  umaNotaComAMesmaChave(cena.mock)
}])
casos.push(['clientes: descartada e escrita de novo depois do prazo da chave, manda conferir uma vez só', async (cena) => {
  const tela = await escrever(cena, clientes, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await botao(tela.onde, 'Cancelar').click()
  await botao(tela.onde, 'Sair').click()
  await tela.onde.waitFor({ state: 'hidden' })
  await cena.page.clock.fastForward('24:00:00')
  await botao(cena.page.getByRole('dialog', { name: 'Ficha do cliente', exact: true }), 'Adicionar nota').click()
  await tela.campo.fill('Prefere massa al dente.')
  await tela.salvar.click()
  await alerta(tela.onde, CONFIRA)
  assert.equal(cena.mock.envios.length, 1, 'enviou sem mandar conferir')
  await tela.salvar.click()
  await ate(cena.page, () => cena.mock.envios.length === 2, 'o toque seguinte não enviou')
}])
const historico = LUGARES.historico
const naLista = (onde) => onde.locator('li').filter({ hasText: 'massa' }).count()
casos.push(['historico: sem resposta, a lista relida mostra a nota que entrou', async (cena) => {
  const tela = await escrever(cena, historico, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await ate(cena.page, async () => (await naLista(tela.onde)) === 1, 'a lista não mostra a nota que entrou')
}])
casos.push(['historico: a releitura que chega depois de repetir não tira a nota da lista', async (cena) => {
  const tela = await historico.abrir(cena)
  const lidas = cena.mock.leituras
  const soltar = segurar(cena.mock, 'esperaDoDossie')
  await tela.campo.fill('Prefere massa al dente.')
  cena.mock.falhas.push('perdida-antes')
  await tela.salvar.click()
  await ate(cena.page, () => cena.mock.leituras > lidas, 'a falha não releu a ficha')
  cena.mock.esperaDoDossie = null
  await botao(tela.onde, 'Tentar de novo').click()
  await historico.salvou(cena, tela)
  const chegou = cena.page.waitForResponse((r) => r.url().endsWith('/c-zap/dossie'))
  soltar()
  await chegou
  await cena.page.waitForTimeout(300)
  assert.equal(await naLista(tela.onde), 1, 'a nota sumiu da lista')
}])
// Sem resposta e sem a ficha reler, a nota é descartada: a lista não diz se ela entrou.
async function descartarSemReler(cena) {
  const tela = await historico.abrir(cena)
  await ate(cena.page, async () => (await naLista(tela.onde)) === cena.mock.notas.length, 'a lista não carregou')
  cena.mock.semDossie = true
  await escreverDeNovo(tela, cena, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await descartar(tela)
  return tela
}
async function escreverDeNovo(tela, cena, falha) {
  await tela.campo.fill('Prefere massa al dente.')
  if (falha) cena.mock.falhas.push(falha)
  await tela.salvar.click()
}
async function descartar({ onde }) {
  await botao(onde, 'Fechar').last().click()
  await botao(onde, 'Sair').click()
  await onde.waitFor({ state: 'detached' })
}
async function voltarAsNotas({ page }, tela) {
  await page.getByRole('button', { name: /^Abrir ficha de/ }).click()
  const volta = await historico.notas(tela.onde)
  assert.equal(await volta.campo.inputValue(), '', 'a nota descartada voltou ao campo')
  return volta
}
const ficouCom = (cena, quantas, mensagem) => ate(cena.page, () => cena.mock.notas.length === quantas, mensagem)
casos.push(['historico: descartada com a conexão fora e escrita de novo igual, a nota não duplica', async (cena) => {
  const tela = await descartarSemReler(cena)
  cena.mock.semDossie = false
  const volta = await voltarAsNotas(cena, tela)
  await escreverDeNovo(volta, cena)
  await historico.salvou(cena, volta)
  umaNotaComAMesmaChave(cena.mock)
}])
const IGUAL_DE_ANTES = { id: 'n0', texto: 'Prefere massa al dente.', autor: 'Pessoa de teste', criadoEm: antes(900) }
async function reescreverSemDuplicar(cena, tela) {
  const volta = await voltarAsNotas(cena, tela)
  assert.equal(await naLista(volta.onde), 1, 'a lista devia mostrar só a de antes')
  cena.mock.semDossie = false
  await escreverDeNovo(volta, cena)
  await ate(cena.page, () => cena.mock.envios.length === 2, 'a nota não saiu de novo')
  await historico.salvou(cena, volta)
  assert.equal(cena.mock.notas.length, 2, 'a nota duplicou')
}
casos.push(['historico: descartada com uma igual de antes na lista, a nota escrita de novo não duplica', async (cena) => {
  cena.mock.notas.push(IGUAL_DE_ANTES)
  await reescreverSemDuplicar(cena, await descartarSemReler(cena))
}])
casos.push(['historico: enviada antes de a ficha carregar, com uma igual de antes, a nota escrita de novo não duplica', async (cena) => {
  cena.mock.notas.push(IGUAL_DE_ANTES)
  const soltar = segurar(cena.mock, 'esperaDoDossie')
  const tela = await historico.abrir(cena)
  await ate(cena.page, () => cena.mock.leituras > 0, 'a ficha não foi pedida')
  cena.mock.semDossie = true
  await escreverDeNovo(tela, cena, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  soltar()
  await ate(cena.page, async () => (await naLista(tela.onde)) === 1, 'a leitura de antes não chegou')
  await descartar(tela)
  await reescreverSemDuplicar(cena, tela)
}])
for (const [como, largar] of [
  ['descartada', async (cena, tela) => { await descartar(tela); return voltarAsNotas(cena, tela) }],
  ['apagada com um espaço', async (_, tela) => { await tela.campo.fill(' '); return tela }],
]) casos.push([`historico: ${como} já à vista na lista, a mesma frase escrita depois é outra nota`, async (cena) => {
  const tela = await escrever(cena, historico, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await ate(cena.page, async () => (await naLista(tela.onde)) === 1, 'a lista não mostra a nota que entrou')
  // Repetir e ficar sem resposta outra vez não muda a conta: a nota já estava na lista.
  cena.mock.falhas.push('perdida-depois')
  await botao(tela.onde, 'Tentar de novo').click()
  await ate(cena.page, () => cena.mock.envios.length === 2, '"Tentar de novo" não enviou')
  await botao(tela.onde, 'Tentar de novo').waitFor()
  const volta = await largar(cena, tela)
  await escreverDeNovo(volta, cena)
  await ficouCom(cena, 2, 'a segunda nota não foi gravada')
  await ate(cena.page, async () => (await naLista(volta.onde)) === 2, 'a lista não mostra as duas')
}])
casos.push(['historico: à vista na lista e ainda no campo, a nota mexida e refeita igual não duplica', async (cena) => {
  const tela = await escrever(cena, historico, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await ate(cena.page, async () => (await naLista(tela.onde)) === 1, 'a lista não mostra a nota que entrou')
  await tela.campo.fill('Prefere massa')
  await escreverDeNovo(tela, cena)
  await historico.salvou(cena, tela)
  umaNotaComAMesmaChave(cena.mock)
}])
casos.push(['historico: salva, a mesma frase escrita de novo é outra nota, mesmo sem a ficha reler', async (cena) => {
  const tela = await historico.abrir(cena)
  cena.mock.semDossie = true
  for (const quantas of [1, 2]) {
    await escreverDeNovo(tela, cena)
    await ficouCom(cena, quantas, `só ${cena.mock.notas.length} de ${quantas} nota(s)`)
    await ate(cena.page, async () => (await tela.campo.inputValue()) === '', 'o campo não esvaziou')
  }
}])
casos.push(['historico: outra conta não herda a chave da nota descartada', async (cena) => {
  await descartarSemReler(cena)
  await trocarDeConta(cena)
  const volta = await historico.notas(await historico.daFila(cena))
  await escreverDeNovo(volta, cena)
  await ficouCom(cena, 2, 'a nota da outra conta não foi gravada')
}])
casos.push(['historico: desistir de cadastrar o cliente não apaga a nota que falhou', async (cena) => {
  const { page, largura } = cena
  const tela = await escrever(cena, historico, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await irPara(page, '#/m/entregas/painel')
  await tela.onde.waitFor({ state: 'detached' })
  await irPara(page, '#/m/atendimento/balcao')
  await page.locator('button[data-conversa-id]').first().waitFor({ state: 'attached' })
  await atendimento(page)
  if (largura < 700) await page.getByRole('tab', { name: /^Cliente/ }).or(page.getByText('Cliente', { exact: true })).last().click()
  await page.locator('[data-cadastrar-cliente]').click()
  const cadastro = page.getByRole('dialog', { name: 'Cadastrar cliente', exact: true })
  await botao(cadastro, 'Cancelar').click()
  await cadastro.waitFor({ state: 'hidden' })
  await page.getByRole('button', { name: /^Abrir ficha de/ }).click()
  const volta = await historico.notas(tela.onde)
  assert.equal(await volta.campo.inputValue(), 'Prefere massa al dente.')
  await volta.salvar.click()
  await historico.salvou(cena, volta)
  umaNotaComAMesmaChave(cena.mock)
}])
for (const [quando, aCaminho] of [['pendente', false], ['a caminho', true]]) {
  casos.push([`historico: a conversa ganha cadastro com a nota ${quando}, e a ficha espera a nota entrar`, async (cena) => {
    const soltar = aCaminho ? segurar(cena.mock) : null
    const tela = await escrever(cena, historico, 'perdida-depois')
    if (!aCaminho) await alerta(tela.onde, SEM_RESPOSTA)
    await mudarPessoa(cena, CLI)
    soltar?.()
    await alerta(tela.onde, SEM_RESPOSTA)
    assert.equal(await tela.campo.inputValue(), 'Prefere massa al dente.')
    await botao(tela.onde, 'Tentar de novo').click()
    // Gravada, a ficha do cadastro abre no lugar, já com a nota.
    await botao(tela.onde, 'Adicionar nota').waitFor()
    await ate(cena.page, async () => (await tela.onde.locator('li p').filter({ hasText: 'massa' }).count()) === 1, 'a ficha não mostra a nota uma vez')
    umaNotaComAMesmaChave(cena.mock)
  }])
}
casos.push(['historico: a resposta não rola a ficha de quem já foi para outro ponto', async (cena) => {
  const soltar = segurar(cena.mock)
  const tela = await escrever(cena, historico, 'perdida-depois')
  const rolagem = () => tela.onde.evaluate((el) => [el, ...el.querySelectorAll('*')].reduce((soma, no) => soma + no.scrollTop, 0))
  await tela.onde.evaluate((el) => { document.activeElement.blur(); for (const no of [el, ...el.querySelectorAll('*')]) no.scrollTop = 0 })
  soltar()
  await tela.onde.getByRole('alert').filter({ hasText: SEM_RESPOSTA }).waitFor({ state: 'attached' })
  await cena.page.waitForTimeout(300)
  assert.equal(await rolagem(), 0, 'a ficha rolou sozinha')
}])
casos.push(['historico: apagado o texto depois da falha, não resta alteração por salvar', async (cena) => {
  const perguntaAoSair = () => cena.page.evaluate(() => !window.dispatchEvent(new Event('beforeunload', { cancelable: true })))
  const tela = await escrever(cena, historico, 500)
  await alerta(tela.onde, SEM_RESPOSTA)
  assert.equal(await perguntaAoSair(), true, 'com a nota escrita, sair pergunta')
  await tela.campo.fill('')
  await ate(cena.page, async () => !(await perguntaAoSair()), 'o campo vazio ainda conta como alteração')
}])
casos.push(['historico: a conversa troca de pessoa com a ficha aberta, e a ficha não mostra a anterior', async (cena) => {
  cena.mock.clienteDaConversa = CLI
  const ficha = await historico.abrirFicha(cena)
  await ficha.getByText(PAULA.nome).first().waitFor()
  const soltar = segurar(cena.mock, 'esperaDaFicha')
  await mudarPessoa(cena, OUTRA)
  await ficha.getByText('Abrindo a ficha…').waitFor()
  assert.equal(await ficha.getByText(PAULA.nome).count(), 0)
  soltar()
  await ficha.getByText(OLGA.nome).first().waitFor()
}])
const flutuante = LUGARES.flutuante
casos.push(['flutuante: F5 com a nota a caminho guarda a chave', async (cena) => {
  const soltar = segurar(cena.mock)
  await escrever(cena, flutuante, 'perdida-depois')
  await saiu(cena)
  await cena.page.reload()
  soltar()
  await ate(cena.page, () => cena.mock.notas.length === 1, 'o servidor não gravou')
  await cena.page.locator('button[data-conversa-id]').first().waitFor({ timeout: 30000 })
  await abrirFilaInteira(cena.page)
  const depois = await flutuante.reabrir(cena)
  assert.equal(await depois.campo.inputValue(), 'Prefere massa al dente.')
  await depois.salvar.click()
  await flutuante.salvou(cena)
  umaNotaComAMesmaChave(cena.mock)
}])
casos.push(['flutuante: conversa que ganha cadastro repete na rota e chave da primeira', async (cena) => {
  const tela = await escrever(cena, flutuante, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await mudarPessoa(cena, CLI)
  await botao(tela.onde, 'Tentar de novo').click()
  await flutuante.salvou(cena)
  umaNotaComAMesmaChave(cena.mock)
  assert.match(cena.mock.envios[1].path, /\/conversas\/c-zap\/notas$/)
}])
casos.push(['flutuante: a conversa que troca de pessoa repete na ficha da pessoa certa, com outra chave', async (cena) => {
  cena.mock.clienteDaConversa = CLI
  const tela = await escrever(cena, flutuante, 'perdida-antes')
  await alerta(tela.onde, SEM_RESPOSTA)
  await mudarPessoa(cena, OUTRA)
  await botao(tela.onde, 'Tentar de novo').click()
  await flutuante.salvou(cena)
  assert.deepEqual(cena.mock.envios.map((e) => e.path), [`/api/clientes/${CLI}/notas`, `/api/clientes/${OUTRA}/notas`])
  assert.notEqual(cena.mock.envios[0].chave, cena.mock.envios[1].chave)
}])
casos.push(['flutuante: com outra conversa aberta, a falha é da nota da primeira', async (cena) => {
  const { page, mock, largura } = cena
  const soltar = segurar(mock)
  await escrever(cena, flutuante, 'perdida-depois')
  await saiu(cena)
  await atendimento(page, 'c-dois')
  soltar()
  // No computador a nota da primeira segue à vista, e a faixa dela basta; no celular ela sai com a conversa.
  if (largura < 700) {
    await avisoDaNota(cena, SEM_RESPOSTA).waitFor()
    await botao(page, 'Fechar aviso').click()
  } else {
    await alerta(page.getByRole('dialog', { name: 'Nota interna de Renata Exemplo' }), SEM_RESPOSTA)
    assert.equal(await avisoDaNota(cena, SEM_RESPOSTA).count(), 0, 'a falha à vista avisou duas vezes')
  }
  const outra = await flutuante.reabrir(cena, 'c-dois')
  assert.equal(await outra.campo.inputValue(), '')
  assert.equal(await outra.onde.getByText(SEM_RESPOSTA).count(), 0, 'a falha apareceu na nota de outra pessoa')
  await botao(outra.onde, 'Fechar a nota').click()
  const volta = await flutuante.reabrir(cena)
  assert.equal(await volta.campo.inputValue(), 'Prefere massa al dente.')
  await botao(volta.onde, 'Tentar de novo').click()
  await flutuante.salvou(cena)
  umaNotaComAMesmaChave(mock)
  assert.match(mock.envios[1].path, /\/conversas\/c-zap\/notas$/)
}])
// Com a de Tânia aberta, a conversa da nota some na sincronização, e a nota segue na tela.
async function semRenata({ page, mock }) {
  await atendimento(page, 'c-dois')
  mock.semConversa = true
  const cartao = page.locator('button[data-conversa-id="c-zap"]')
  for (let i = 0; i < 6 && await cartao.count(); i++) { await page.clock.fastForward(5000); await page.waitForTimeout(300) }
  assert.equal(await cartao.count(), 0, 'a conversa não saiu da lista')
}
casos.push(['flutuante: a conversa saiu da lista depois do envio, e repetir manda conferir', async (cena) => {
  const { page, mock, largura } = cena
  if (largura < 700) return // No celular a nota sai da tela junto com a conversa dela.
  const tela = await escrever(cena, flutuante, 'perdida-depois')
  await alerta(tela.onde, SEM_RESPOSTA)
  await semRenata(cena)
  await botao(tela.onde, 'Tentar de novo').click()
  await alerta(tela.onde, CONFIRA)
  assert.equal(mock.envios.length, 1)
}])
casos.push(['flutuante: a conversa saiu da lista antes do envio: nada sai, e repetir diz o mesmo', async (cena) => {
  const { page, mock, largura } = cena
  if (largura < 700) return // No celular a nota sai da tela junto com a conversa dela.
  const tela = await flutuante.abrir(cena)
  await tela.campo.fill('Prefere massa al dente.')
  await semRenata(cena)
  for (let i = 0; i < 2; i++) {
    await tela.salvar.click()
    await alerta(tela.onde, 'A nota não foi salva. O que você digitou continua aqui.')
  }
  assert.equal(mock.envios.length, 0)
}])
casos.push(['flutuante: com uma janela por cima, a falha também avisa com o nome', async (cena) => {
  const soltar = segurar(cena.mock)
  await escrever(cena, flutuante, 400)
  await saiu(cena)
  await cena.page.keyboard.press('Control+k')
  await cena.page.getByRole('dialog', { name: 'Buscar na Casa', exact: true }).waitFor()
  soltar()
  await avisoDaNota(cena, RECUSA_FORA).waitFor()
}])
// Fora da vista, a faixa não basta: a falha avisa com o nome, em qualquer tela.
const SAIDAS = {
  'fechada': async (cena, tela) => { await botao(tela.onde, 'Fechar a nota').click(); await tela.onde.waitFor({ state: 'hidden' }) },
  'atrás de outro painel': async ({ page, largura }, tela) => {
    if (largura < 700) await page.getByRole('tab', { name: /^Cliente/ }).or(page.getByText('Cliente', { exact: true })).last().click()
    else await botao(page, 'Adicionar itens').click()
    await tela.onde.waitFor({ state: 'hidden' })
  },
  'em outra tela': async ({ page }) => {
    await page.evaluate(() => { window.location.hash = '#/m/cadastros/clientes' })
    await botao(page, `Abrir ficha de ${PAULA.nome}`).waitFor()
  },
  // Entregas não tem o Atendimento por baixo, e o que ele guardava já saiu.
  'em Entregas': async ({ page }) => {
    await irPara(page, '#/m/entregas/painel')
    await page.locator('button[data-conversa-id]').first().waitFor({ state: 'detached' })
  },
}
// Com a nota a caminho, a ficha não fecha nem troca de aba: do histórico, só se sai para outra tela.
for (const [lugar, onde] of [...Object.keys(SAIDAS).map((saida) => ['flutuante', saida]), ['historico', 'em outra tela'], ['historico', 'em Entregas']]) {
  casos.push([`${lugar}: ${onde} quando a falha chega, avisa com o nome`, async (cena) => {
    const soltar = segurar(cena.mock)
    const tela = await escrever(cena, LUGARES[lugar], 400)
    await saiu(cena)
    await SAIDAS[onde](cena, tela)
    soltar()
    await avisoDaNota(cena, RECUSA_FORA).waitFor()
  }])
}
// O que o "Sair" faz com a sessão (`limparSessao`).
async function sairDaConta({ page }) {
  await page.evaluate(() => { sessionStorage.removeItem('easystok.sessao'); window.dispatchEvent(new Event('easystok:sessao-alterada')) })
  await page.getByRole('textbox', { name: /^E-mail/ }).waitFor()
}
async function trocarDeConta({ page }) {
  const recomecou = page.waitForRequest((r) => r.url().endsWith('/api/auth/me/modulos'))
  await page.evaluate(() => {
    const sessao = JSON.parse(sessionStorage.getItem('easystok.sessao'))
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ ...sessao, usuario: { id: 'outra', nome: 'Outra pessoa' } }))
    window.dispatchEvent(new Event('easystok:sessao-alterada'))
  })
  await recomecou
}
for (const [quando, aCaminho, deixarAConta] of [
  ['sai da conta com a nota a caminho', true, sairDaConta], ['sai da conta com o aviso na tela', false, sairDaConta],
  ['troca de conta com a nota a caminho', true, trocarDeConta],
]) {
  casos.push([`flutuante: quem ${quando} não deixa o nome do cliente para trás`, async (cena) => {
    const soltar = segurar(cena.mock)
    const tela = await escrever(cena, flutuante, 400)
    await saiu(cena)
    await SAIDAS.fechada(cena, tela)
    if (!aCaminho) { soltar(); await avisoDaNota(cena, RECUSA_FORA).waitFor() }
    await deixarAConta(cena)
    if (aCaminho) {
      const respondida = cena.page.waitForResponse((r) => r.url().endsWith('/notas'))
      soltar()
      await respondida
    }
    await cena.page.waitForTimeout(400)
    assert.equal(await cena.page.getByText(/^Nota de /).count(), 0, 'o nome do cliente ficou na tela')
  }])
}
casos.push(['flutuante: à vista, a falha fica só na faixa da nota', async (cena) => {
  const tela = await escrever(cena, flutuante, 400)
  await alerta(tela.onde, RECUSA)
  assert.equal(await cena.page.getByText(/^Nota de Renata Exemplo:/).count(), 0)
}])

const falhas = []
let total = 0
async function rodar([nome, fn], largura) {
  total++
  const cena = await abrir(largura)
  try {
    await fn(cena)
    assert.deepEqual(cena.erros, [])
    console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      envios ${cena.mock.envios.length}\n      ${e.message.split('\n').filter(Boolean).slice(0, 4).join(' | ').slice(0, 300)}`)
  } finally { await cena.contexto.close() }
}
const PARTE = process.env.PARTE_4174 ?? 'flutuante'
const escolhidos = casos.filter(([nome]) => nome.startsWith(`${PARTE}:`) && nome.includes(process.env.CASO ?? ''))
for (const largura of (process.env.LARGURAS ?? '1366').split(',').map(Number)) {
  for (let i = 0; i < escolhidos.length; i += 3) await Promise.all(escolhidos.slice(i, i + 3).map((c) => rodar(c, largura)))
}
await browser.close()
console.log(falhas.length ? `${falhas.length} de ${total} falharam` : `${total} casos ok`)
process.exit(falhas.length ? 1 : 0)
