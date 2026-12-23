// #3972: a fila do Atendimento no console real (HTTP controlado, sem chamada à loja): o cliente novo no topo, com
// selo, chip de origem e tempo de espera; a faixa "Veio de" e o bloco "De onde veio" na conversa; nenhuma palavra "Lead".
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
  resumo('c-ana-w', { canal: 'WhatsApp', contatoNome: 'Ana', contatoIdExterno: '5511990000003', clienteId: '33333333-3333-4333-8333-333333333303', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 6, inicio: 7, texto: 'Prefiro continuar por aqui, pode ser?', numeroComanda: 57 }),
  resumo('c-ana-s', { canal: 'ChatSite', contatoNome: 'Ana', contatoIdExterno: 'visitante-1', clienteId: '33333333-3333-4333-8333-333333333303', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 8, inicio: 8, texto: 'Oi, vi o anúncio e queria ver o cardápio', numeroComanda: 56, origem: ORIGEM_INSTAGRAM }),
  resumo('c-bia', { canal: 'WhatsApp', contatoNome: 'Bia', contatoIdExterno: '5511990000004', clienteId: '33333333-3333-4333-8333-333333333304', temPedido: false, situacao: 'Aberta', assumidaPorUsuarioId: null, assumidaPorNome: null, espera: 1, inicio: 1, texto: 'Bom dia, tem cardápio da semana?', numeroComanda: 58 }),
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
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true } })
    if (path === '/api/atendimento/conversas') return ok(conversas)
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
    assert.deepEqual(ordem.slice(0, 3), ['c-ana-s', 'c-ana-w', 'c-bia'], `os novos abrem a fila, quem espera há mais tempo primeiro: ${ordem}`)
    for (const id of ['c-ana-s', 'c-ana-w', 'c-bia']) {
      const texto = await cartao(page, id).innerText()
      assert.match(texto, /Novo · sem pedido/, `${id}: selo`)
      assert.match(texto, /espera \d+ min/, `${id}: tempo de espera no lugar da hora`)
      assert.match(await cartao(page, id).getAttribute('aria-label'), /espera \d+ min/, `${id}: o nome acessível diz a espera que a tela mostra`)
    }
    // O tempo só fica vermelho depois do prazo de resposta (5 min): 1 min não tem a classe; 6 e 8 min têm.
    const vermelho = (id) => cartao(page, id).locator('time').evaluate((el) => /esperaDoNovo/.test(el.className))
    assert.equal(await vermelho('c-bia'), false, 'com 1 min de espera o tempo não é vermelho')
    assert.match(await cartao(page, 'c-bia').locator('time').innerText(), /^espera 1 min$/)
    assert.equal(await vermelho('c-ana-w'), true, 'com 6 min, depois do prazo, é vermelho')
    assert.equal(await vermelho('c-ana-s'), true)
    assert.match(await cartao(page, 'c-ana-s').innerText(), /Instagram/)
    assert.match(await cartao(page, 'c-ana-w').innerText(), /WhatsApp direto/)
    assert.match(await cartao(page, 'c-quatro').innerText(), /Google \(anúncio Verão\)/)
    assert.match(await cartao(page, 'c-vis-1').innerText(), /Site direto/)
    assert.match(await cartao(page, 'c-vis-2').innerText(), /Origem não informada/)
    const tha = await cartao(page, 'c-tres').innerText()
    assert.match(tha, /Sem pedido/)
    assert.doesNotMatch(tha, /Novo · sem pedido/, 'quem tem cadastro e não espera não ganha o destaque')
    assert.equal(await page.getByText(/\bLead\b/).count(), 0, 'a palavra Lead não aparece na tela')
    assert.doesNotMatch(await cartao(page, 'c-quatro').innerText(), /Novo · sem pedido/)
    // ADR-0063 D4: o ponto pulsa uma vez e para; nada de animação infinita.
    const animacao = await cartao(page, 'c-ana-w').locator('[class*="pontoNovo"]').evaluate((el) => { const c = getComputedStyle(el); return { nome: c.animationName, vezes: c.animationIterationCount } })
    assert.notEqual(animacao.nome, 'none', 'o ponto pulsa ao chegar')
    assert.equal(animacao.vezes, '1', 'e pulsa uma vez só')
    // O cartão leva fundo e contorno da marca, sem traço lateral.
    const estilo = await cartao(page, 'c-ana-w').evaluate((el) => { const c = getComputedStyle(el); return { contorno: c.outlineStyle, bordaEsquerda: c.borderLeftWidth } })
    assert.equal(estilo.contorno, 'solid')
    assert.equal(estilo.bordaEsquerda, '0px')
    await page.waitForTimeout(1500) // o pulso termina (1,28 s) antes da captura
    await page.evaluate(() => document.fonts.ready)
    await page.screenshot({ path: join(pasta, 'fila-cliente-novo.png') })
    // Aba "Precisa de você": o novo entra desde o primeiro minuto, no topo, e o contador bate com a lista.
    await page.getByRole('button', { name: /^Precisa de você/ }).click()
    await page.waitForTimeout(300)
    const daAba = await page.locator('button[data-conversa-id]').evaluateAll((els) => els.map((el) => el.dataset.conversaId))
    assert.deepEqual(daAba, ['c-ana-s', 'c-ana-w', 'c-bia'], `aba Precisa de você: ${daAba}`)
    assert.match(await page.getByRole('button', { name: /^Precisa de você/ }).innerText(), /3/, 'o contador da aba bate com a lista')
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
