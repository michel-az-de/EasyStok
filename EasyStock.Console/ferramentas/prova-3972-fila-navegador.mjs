// #3972: a fila do Atendimento no console real (HTTP controlado, sem chamada à loja): o cliente novo no topo, em dois estados
// (não visto pisca em âmbar, visto fica verde e parado), com uma linha só de estado e origem; nenhuma palavra "Lead".
// O cabeçalho da conversa e a Ficha ficam com a sessão de UX (#4003).
// A captura da fila vai para EVIDENCIAS_3972 (padrão .build/3972). PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner.
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const pasta = resolve(process.env.EVIDENCIAS_3972 ?? join(import.meta.dirname, '../.build/3972'))
mkdirSync(pasta, { recursive: true })
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'

const agora = Date.now()
const antes = (min) => new Date(agora - min * 60000).toISOString()
const base = { situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', naoLidas: 0, slaRespostaMinutos: 5, dentroDaJanela: true, origem: null }
const resumo = (id, c) => ({ ...base, id, ultimaMensagemEntradaEm: c.espera != null ? antes(c.espera) : null, aguardaResposta: c.espera != null,
  ultimaMensagemEm: antes(c.espera ?? c.ha ?? 60), ultimaMensagemTexto: c.texto, iniciadaEm: antes(c.inicio ?? c.espera ?? c.ha ?? 60), ...c })
const sem = (texto) => ({ texto })
const ORIGEM_INSTAGRAM = { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false }
// Caso de exemplo (tudo inventado): a pessoa entrou pelo chat do site (Instagram) e passou para o WhatsApp; as duas conversas esperam.
const conversas = [
  resumo('c-tres', { canal: 'WhatsApp', contatoNome: 'Cliente Tres', contatoIdExterno: '5511990000001', clienteId: '33333333-3333-4333-8333-333333333301', temPedido: false, ha: 20 * 24 * 60, texto: 'Tem opção sem glúten?', numeroComanda: 54 }),
  resumo('c-quatro', { canal: 'WhatsApp', contatoNome: 'Cliente Quatro', contatoIdExterno: '5511990000002', clienteId: '33333333-3333-4333-8333-333333333302', temPedido: true, ha: 15, texto: 'Chegou tudo certo, valeu', numeroComanda: 55,
    origem: { plataforma: 'google', via: 'site', fonte: 'google', meio: 'cpc', campanha: 'Verão', tituloAnuncio: null, temIdClique: true } }),
  resumo('c-ana-w', { canal: 'WhatsApp', contatoNome: 'Ana', contatoIdExterno: '5511990000003', clienteId: '33333333-3333-4333-8333-333333333303', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 6, inicio: 7, naoLidas: 0, texto: 'Prefiro continuar por aqui, pode ser?', numeroComanda: 57 }),
  resumo('c-ana-s', { canal: 'ChatSite', contatoNome: 'Ana', contatoIdExterno: 'visitante-1', clienteId: '33333333-3333-4333-8333-333333333303', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 8, inicio: 8, naoLidas: 1, texto: 'Oi, vi o anúncio e queria ver o cardápio', numeroComanda: 56, origem: ORIGEM_INSTAGRAM }),
  resumo('c-bia', { canal: 'WhatsApp', contatoNome: 'Bia', contatoIdExterno: '5511990000004', clienteId: '33333333-3333-4333-8333-333333333304', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 1, inicio: 1, naoLidas: 2, texto: 'Bom dia, tem cardápio da semana?', numeroComanda: 58 }),
  resumo('c-vis-3', { canal: 'ChatSite', contatoNome: 'Visitante', contatoIdExterno: 'visitante-4', clienteId: null, temPedido: null, ha: 30, texto: 'Posso retirar na loja?', numeroComanda: 59 }),
  resumo('c-vis-1', { canal: 'ChatSite', contatoNome: null, contatoIdExterno: 'visitante-2', clienteId: null, temPedido: null, ha: 40, texto: 'Aceitam pagamento na entrega?', numeroComanda: 53,
    origem: { plataforma: 'outra', via: 'site_chat', fonte: 'direto', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false } }),
  resumo('c-vis-2', { canal: 'ChatSite', contatoNome: null, contatoIdExterno: 'visitante-3', clienteId: null, temPedido: null, ha: 60 * 24 * 15, texto: 'Vocês têm cardápio para festa?', numeroComanda: 52 }),
]
// Só as da Ana esperam resposta; nas outras a última fala é da loja, senão todas contariam como "esperando".
const mensagens = (c) => c.aguardaResposta
  ? [{ id: `${c.id}-m`, direcao: 'Entrada', texto: c.ultimaMensagemTexto, enviadaEm: c.ultimaMensagemEm, tipoConteudo: 'Texto', autor: 'Cliente', status: 'Entregue' }]
  : [{ id: `${c.id}-m`, direcao: 'Saida', texto: c.ultimaMensagemTexto, enviadaEm: c.ultimaMensagemEm, tipoConteudo: 'Texto', autor: 'Humano', status: 'Entregue', enviadaPorUsuarioId: usuario }]

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []
async function abrir(largura = 1440, { movimento = false } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: movimento ? 'no-preference' : 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  // O servidor de mentira guarda o estado de leitura: o POST marcar-lida zera o naoLidas daquela conversa no que o GET devolve.
  const lidas = new Set(), falaNova = new Set()
  const mock = { posts: 0, getsDepoisDoPost: 0, falar: (id) => { lidas.delete(id); falaNova.add(id) } }
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true } })
    const [, idLido] = path.match(/\/conversas\/([^/]+)\/marcar-lida$/) ?? []
    if (idLido && route.request().method() === 'POST') { lidas.add(idLido); mock.posts += 1; return ok({}) }
    if (path === '/api/atendimento/conversas') {
      const depois = mock.posts > 0 // decidido ANTES de montar e entregar a resposta: só conta a leitura que já nasce depois do POST
      await ok(conversas.map((c) => (falaNova.has(c.id) ? { ...c, naoLidas: 1 } : lidas.has(c.id) ? { ...c, naoLidas: 0 } : c)))
      if (depois) mock.getsDepoisDoPost += 1
      return
    }
    const [, id] = path.match(/\/conversas\/([^/]+)\/mensagens$/) ?? []
    if (id) return ok(mensagens(conversas.find((c) => c.id === id) ?? conversas[0]))
    if (path.endsWith('/pedido')) return ok(null)
    if (path.endsWith('/dossie') && !path.includes('c-ana')) return ok({ cliente: null, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path.endsWith('/dossie')) return ok({ cliente: { id: '33333333-3333-4333-8333-333333333303', nome: 'Ana', telefone: '+5511990000003' }, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' }) // loja aberta: o prazo conta o relógio inteiro
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (route.request().method() !== 'GET') return ok({})
    return ok([])
  })
  const page = await contexto.newPage()
  page.mock = mock
  page.setDefaultTimeout(10000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`)
  await page.locator('button[data-conversa-id]').first().waitFor({ timeout: 30000 })
  return page
}
async function caso(nome, rodar) {
  try { await rodar(); console.log(`ok  ${nome}`) } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0]}`) }
  for (const contexto of browser.contexts()) await contexto.close()
}
const cartao = (page, id) => page.locator(`button[data-conversa-id="${id}"]`)

try {
  await caso('a fila: cliente novo no topo, com selo, espera e chip de origem; sem a palavra "Lead"', async () => {
    const page = await abrir(1440, { movimento: true }) // sem o movimento reduzido, para medir a animação de verdade
    await page.getByRole('button', { name: /^Todas/ }).click()
    await page.locator('button[data-conversa-id]').first().waitFor()
    const ordem = await page.locator('button[data-conversa-id]').evaluateAll((els) => els.map((el) => el.dataset.conversaId))
    assert.deepEqual(ordem.slice(0, 3), ['c-ana-s', 'c-bia', 'c-ana-w'], `os novos abrem a fila, os não vistos antes do visto (#4040), quem espera há mais tempo primeiro em cada grupo: ${ordem}`)
    // Estado e origem juntos, numa linha só: "Novo · Instagram" (não visto) ou "Visto · WhatsApp direto" (alguém abriu).
    const linhaDeEstado = { 'c-ana-s': 'Novo · Instagram', 'c-ana-w': 'Visto · WhatsApp direto', 'c-bia': 'Novo · WhatsApp direto' }
    for (const [id, linha] of Object.entries(linhaDeEstado)) {
      const texto = await cartao(page, id).innerText()
      assert.match(texto, /espera \d+ min/, `${id}: tempo de espera no lugar da hora`)
      assert.match(await cartao(page, id).getAttribute('aria-label'), /espera \d+ min/, `${id}: o nome acessível diz a espera que a tela mostra`)
      const chips = await cartao(page, id).locator('[class*="contextoLinha"] > *').allInnerTexts()
      assert.deepEqual(chips.map((t) => t.trim()), [linha], `${id}: uma linha só de estado e origem`)
      assert.doesNotMatch(texto, /sem pedido/i, `${id}: o cartão não repete "sem pedido"`)
    }
    // O tempo só fica vermelho depois do prazo de resposta (5 min): 1 min não tem a classe; 6 e 8 min têm.
    const vermelho = (id) => cartao(page, id).locator('time').evaluate((el) => /esperaDoNovo/.test(el.className))
    assert.equal(await vermelho('c-bia'), false, 'com 1 min de espera o tempo não é vermelho')
    assert.match(await cartao(page, 'c-bia').locator('time').innerText(), /^espera 1 min$/)
    assert.equal(await vermelho('c-ana-w'), true, 'com 6 min, depois do prazo, é vermelho')
    assert.equal(await vermelho('c-ana-s'), true)
    // Primeira linha sem pílula espremida ao lado do tempo de espera.
    assert.equal(await cartao(page, 'c-bia').locator('strong [class*="capsula"], strong [class*="pilula"]').count(), 0, 'sem pílula espremida ao lado do nome')
    assert.match(await cartao(page, 'c-quatro').innerText(), /Google \(anúncio Verão\)/)
    // Fora do cliente novo a origem só aparece quando informa algo; "Origem não informada", "Site direto" e "WhatsApp direto" ficam na conversa e na Ficha.
    for (const id of ['c-vis-1', 'c-vis-2', 'c-tres']) assert.doesNotMatch(await cartao(page, id).innerText(), /Origem não informada|Site direto|WhatsApp direto/, `${id}: sem pílula de origem vazia`)
    assert.equal(await page.getByText('Origem não informada').count(), 0, 'nenhuma pílula "Origem não informada" na fila')
    const tha = await cartao(page, 'c-tres').innerText()
    assert.match(tha, /Sem pedido/)
    assert.doesNotMatch(tha, /Novo|Visto/, 'quem tem cadastro e não espera não ganha o destaque')
    assert.equal(await page.getByText(/\bLead\b/).count(), 0, 'a palavra Lead não aparece na tela')
    // O aviso "Completar nome" não fica espremido ao lado do nome: desce para a linha de baixo.
    assert.equal(await cartao(page, 'c-vis-2').locator('strong').getByText(/Completar/).count(), 0, 'sem pílula ao lado do nome')
    assert.doesNotMatch(await cartao(page, 'c-quatro').innerText(), /Novo|Visto/)
    assert.match(await page.getByText(/^Novos sem pedido · 3$/).innerText(), /3/, 'título do grupo dos clientes novos')
    // ADR-0063 D4 (exceção do Felipe, 22/12/2026): só o cartão do novo NÃO visto pisca, sem parar; visto e os demais ficam parados.
    const anima = (id) => cartao(page, id).evaluate((el) => { const c = getComputedStyle(el); return { nome: c.animationName, vezes: c.animationIterationCount, duracao: c.animationDuration } })
    const naoVisto = await anima('c-ana-s')
    assert.match(naoVisto.nome, /piscaDoNovo/, 'não visto pisca')
    assert.equal(naoVisto.vezes, 'infinite')
    assert.ok(Math.abs(parseFloat(naoVisto.duracao) - 1.28) < 0.1, `ciclo perto de 1,2 s: ${naoVisto.duracao}`)
    assert.equal((await anima('c-bia')).vezes, 'infinite', 'o outro não visto também pisca')
    for (const id of ['c-ana-w', 'c-quatro', 'c-tres']) assert.equal((await anima(id)).nome.includes('piscaDoNovo'), false, `${id}: parado`)
    // O texto não pisca: o relógio da animação só mexe no fundo e no contorno.
    assert.equal(await cartao(page, 'c-ana-s').locator('time').evaluate((el) => getComputedStyle(el).animationName), 'none')
    // Visto: fundo e contorno verdes (tokens de sucesso); não visto: âmbar da marca. Sem traço lateral.
    const cor = (id) => cartao(page, id).evaluate((el) => { const c = getComputedStyle(el); return { contorno: c.outlineStyle, bordaEsquerda: c.borderLeftWidth, fundo: c.backgroundColor } })
    const visto = await cor('c-ana-w'), nao = await cor('c-ana-s')
    assert.equal(visto.contorno, 'solid')
    assert.equal(visto.bordaEsquerda, '0px')
    assert.notEqual(visto.fundo, nao.fundo, 'verde e âmbar são cores diferentes')
    const ponto = await cartao(page, 'c-ana-w').locator('[class*="pontoNaoVisto"]').count()
    assert.equal(ponto, 0, 'o verde do visto não é o ponto de pagamento não visto')
    await page.evaluate(() => document.fonts.ready)
    await page.screenshot({ path: join(pasta, 'fila-cliente-novo.png') })
    // Com movimento reduzido o não visto segue piscando no mesmo ciclo (#4034); o visto segue parado.
    const reduzido = await abrir(1440)
    await reduzido.getByRole('button', { name: /^Todas/ }).click()
    const animacao = (id) => cartao(reduzido, id).evaluate((el) => { const c = getComputedStyle(el); return { nome: c.animationName, iteracoes: c.animationIterationCount, duracao: c.animationDuration } })
    const piscando = await animacao('c-ana-s')
    assert.match(piscando.nome, /piscaDoNovo/, 'o novo não visto pisca com movimento reduzido')
    assert.equal(piscando.iteracoes, 'infinite', 'o pisca com movimento reduzido segue em laço')
    assert.equal(piscando.duracao, '1.28s', 'o pisca com movimento reduzido mantém o ciclo de 1,28 s')
    assert.equal((await animacao('c-ana-w')).nome, 'none', 'o visto fica parado com movimento reduzido')
    // Com foco de teclado e movimento reduzido o pisca segue, com o keyframe que não apaga o anel.
    await cartao(reduzido, 'c-ana-s').focus()
    await reduzido.keyboard.press('Shift+Tab'); await reduzido.keyboard.press('Tab')
    const comFocoReduzido = await animacao('c-ana-s')
    assert.match(comFocoReduzido.nome, /piscaDoNovoComFoco/, `com foco e movimento reduzido o pisca não apaga o anel (leu "${comFocoReduzido.nome}")`)
    assert.equal(comFocoReduzido.iteracoes, 'infinite', 'com foco e movimento reduzido o pisca segue em laço')
    // Aba "Precisa de você": o novo entra desde o primeiro minuto, no topo, e o contador bate com a lista.
    await page.getByRole('button', { name: /^Precisa de você/ }).click()
    await page.waitForTimeout(300)
    const daAba = await page.locator('button[data-conversa-id]').evaluateAll((els) => els.map((el) => el.dataset.conversaId))
    assert.deepEqual(daAba, ['c-ana-s', 'c-bia', 'c-ana-w'], `aba Precisa de você: ${daAba}`)
    assert.match(await page.getByRole('button', { name: /^Precisa de você/ }).innerText(), /\b3\b/, 'o contador da aba bate com a lista')
  })

  await caso('fala nova de quem já estava visto: o cartão volta a ser "Novo" e a piscar', async () => {
    const page = await abrir(1440, { movimento: true })
    await page.getByRole('button', { name: /^Todas/ }).click()
    assert.match(await cartao(page, 'c-ana-w').innerText(), /Visto · WhatsApp direto/)
    assert.equal(await cartao(page, 'c-ana-w').evaluate((el) => getComputedStyle(el).animationName), 'none')
    page.mock.falar('c-ana-w') // a cliente escreve de novo: o servidor devolve naoLidas 1
    await cartao(page, 'c-ana-w').getByText(/^Novo · WhatsApp direto$/).waitFor({ timeout: 20000 })
    assert.match(await cartao(page, 'c-ana-w').evaluate((el) => getComputedStyle(el).animationName), /piscaDoNovo/, 'volta a piscar')
  })

  await caso('foco de teclado: o anel padrão aparece no cartão do novo, visto, não visto e aberto, e o pisca não o apaga', async () => {
    const page = await abrir(1440, { movimento: true })
    await page.getByRole('button', { name: /^Todas/ }).click()
    const leitura = (id) => cartao(page, id).evaluate((el) => { const c = getComputedStyle(el); return { largura: c.outlineWidth, cor: c.outlineColor, estilo: c.outlineStyle, animacao: c.animationName } })
    const focarPorTeclado = async (id) => {
      await cartao(page, id).focus()
      await page.keyboard.press('Shift+Tab'); await page.keyboard.press('Tab') // foco por teclado: ativa :focus-visible
    }
    // O não visto com foco usa o keyframe SEM contorno (piscaDoNovoComFoco), não o piscaDoNovo que apaga o anel.
    // O módulo CSS põe hash no nome, então a conferência é pelo sufixo: "ComFoco" só existe no keyframe do foco, e o nome do outro termina em piscaDoNovo.
    const nomeDe = async (id) => (await leitura(id)).animacao
    assert.match(await nomeDe('c-bia'), /piscaDoNovo(?!ComFoco)/, 'sem foco o não visto usa o piscaDoNovo')
    assert.doesNotMatch(await nomeDe('c-bia'), /ComFoco/, 'sem foco não usa o keyframe do foco')
    await focarPorTeclado('c-ana-s')
    const comFoco = await nomeDe('c-ana-s')
    assert.match(comFoco, /piscaDoNovoComFoco/, `não visto com foco anima só o fundo (leu "${comFoco}")`)
    for (const id of ['c-ana-s', 'c-ana-w']) {
      await focarPorTeclado(id)
      const um = await leitura(id)
      await page.waitForTimeout(640) // meio ciclo (--dur-respiro 1,28 s): o pisca em foco não pode mexer no anel
      const dois = await leitura(id)
      assert.equal(um.largura, '3px', `${id}: anel de 3 px com o foco de teclado`)
      assert.notEqual(um.cor, 'rgba(0, 0, 0, 0)', `${id}: o anel não é transparente`)
      assert.equal(dois.cor, um.cor, `${id}: a cor do anel é a mesma meio ciclo depois`)
      assert.equal(dois.largura, '3px', `${id}: o anel segue de 3 px meio ciclo depois`)
    }
    // Cartão aberto (aria-current) com foco: o anel também aparece.
    await cartao(page, 'c-ana-w').click()
    await page.waitForTimeout(300)
    await focarPorTeclado('c-ana-w')
    assert.equal(await cartao(page, 'c-ana-w').getAttribute('aria-current'), 'true', 'c-ana-w está aberto')
    const aberto = await leitura('c-ana-w')
    assert.equal(aberto.largura, '3px', 'cartão aberto: anel de 3 px com o foco de teclado')
    assert.notEqual(aberto.cor, 'rgba(0, 0, 0, 0)', 'cartão aberto: o anel não é transparente')
  })

  await caso('abrir a conversa é vê-la: o cartão fica verde na hora e para de piscar', async () => {
    const page = await abrir(1440, { movimento: true })
    await page.getByRole('button', { name: /^Todas/ }).click()
    assert.match(await cartao(page, 'c-bia').evaluate((el) => getComputedStyle(el).animationName), /piscaDoNovo/)
    await cartao(page, 'c-bia').click()
    await cartao(page, 'c-bia').getByText(/^Visto · WhatsApp direto$/).waitFor()
    assert.equal(await cartao(page, 'c-bia').evaluate((el) => getComputedStyle(el).animationName), 'none', 'visto fica parado')
    // Espera uma leitura da lista POSTERIOR ao marcar-lida: o servidor já devolve naoLidas 0 e o cartão tem de seguir verde.
    const limite = Date.now() + 15000
    while (page.mock.getsDepoisDoPost < 1 && Date.now() < limite) await page.waitForTimeout(250)
    await page.waitForTimeout(700) // o React aplica a releitura
    assert.ok(page.mock.posts >= 1 && page.mock.getsDepoisDoPost >= 1, `o polling não releu a lista depois do marcar-lida (posts ${page.mock.posts})`)
    assert.equal(await cartao(page, 'c-bia').evaluate((el) => getComputedStyle(el).animationName), 'none', 'depois da releitura segue parado')
    // O cartão aberto segue verde (o visto vence o "selecionado" e o hover), no mesmo fundo do cartão visto que não está aberto.
    const fundo = (id) => cartao(page, id).evaluate((el) => getComputedStyle(el).backgroundColor)
    assert.equal(await fundo('c-bia'), await fundo('c-ana-w'), 'aberto e visto: verde, não o âmbar do selecionado')
    await cartao(page, 'c-bia').hover()
    assert.equal(await fundo('c-bia'), await fundo('c-ana-w'), 'com o mouse em cima continua verde')
    assert.match(await cartao(page, 'c-bia').innerText(), /Visto/)
  })

  await caso('chat do site: o cabeçalho não repete o número do atendimento e mostra a hora do 1º contato', async () => {
    const page = await abrir()
    await page.getByRole('button', { name: /^Todas/ }).click() // a aba escolhida no caso anterior fica guardada
    await cartao(page, 'c-vis-3').click()
    const cabecalho = page.locator('[data-cabecalho-conversa]')
    // #4003: com caminho, a hora do 1º contato é a do primeiro canal, na linha de apoio; o rótulo "1º contato" fica para a conversa sem caminho.
    await cabecalho.locator('h2 small [data-veio-de]').getByText(/chat do site \d{2}:\d{2}/).waitFor()
    const texto = (await cabecalho.innerText()).replace(/\s+/g, ' ')
    assert.doesNotMatch(texto, /Atendimento 59/, `o número já está no nome: ${texto}`)
    assert.match(texto, /#59/, 'o número segue no nome do visitante')
  })

  await caso('a conversa: "Atendimento 57" com o caminho na linha de apoio e o bloco "De onde veio" na Ficha', async () => {
    const page = await abrir()
    await cartao(page, 'c-ana-w').click()
    const cabecalho = page.locator('[data-cabecalho-conversa]')
    await cabecalho.locator('h2').getByText('Novo · sem pedido').waitFor()
    const linha = cabecalho.locator('h2 small')
    await linha.locator('[data-veio-de]').waitFor()
    const texto = (await linha.innerText()).replace(/\s+/g, ' ')
    assert.match(texto, /Atendimento 57 · (?:[^·]+ · )?Veio de\s*Instagram\s*,\s*depois\s*chat do site \d{2}:\d{2}\s*,\s*depois\s*WhatsApp \d{2}:\d{2}/, `linha de apoio: ${texto}`)
    const bloco = page.locator('[data-de-onde-veio]')
    await bloco.waitFor()
    assert.match((await bloco.innerText()).replace(/\s+/g, ' '), /De onde veio\s*Instagram\s*,\s*depois\s*chat do site \d{2}:\d{2}\s*,\s*depois\s*WhatsApp \d{2}:\d{2}/i)
    assert.equal(await page.getByText(/\bLead\b/).count(), 0)
    await page.evaluate(() => document.fonts.ready)
    await page.screenshot({ path: join(pasta, 'conversa-veio-de.png') })
  })
} finally {
  await browser.close()
}
assert.deepEqual(erros, [], `erros de página: ${erros.join(' | ')}`)
assert.deepEqual(falhas, [], falhas.join('\n'))
console.log('prova-3972-fila-navegador ok')
