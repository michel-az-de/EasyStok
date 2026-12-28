// #2871: "Novo pedido" do cliente que pediu por outro canal, pelas quatro entradas (lista de Clientes, Ficha, Pedidos e
// busca do Balcão). Cada uma abre a conversa do WhatsApp da loja pela API, leva ao Balcão com ela selecionada e abre o
// cardápio da comanda. Sem acesso ao Atendimento o botão não aparece. App real no Chromium, HTTP controlado.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const pasta = resolve(import.meta.dirname, '../.build/2871/novo-pedido')
mkdirSync(pasta, { recursive: true })
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'

const pessoas = ['Ana Paula', 'Bruno Lima', 'Carla Souza'].map((nome, i) => ({ id: `cli-${i}`, revisao: 1, nome, telefone: `+551199999000${i}`, email: '', ativo: true, orderCount: i }))
const conversaDe = (p) => ({
  id: `conv-${p.id}`, contatoNome: p.nome, contatoIdExterno: p.telefone.slice(1), clienteId: p.id, vinculoRevisao: 1, canal: 'WhatsApp',
  situacao: 'Assumida', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null,
})

const browser = await chromium.launch({ headless: true })
const erros = []
async function preparar({ hash = '#/', modulos = ['atendimento', 'cadastros'], atende = true, largura = 1440, altura = 900 } = {}) {
  const abertas = []
  const buscas = []
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja do novo pedido' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (req.method() === 'POST' && path === '/api/atendimento/conversas/do-cliente') {
      const { clienteId } = JSON.parse(req.postData() ?? '{}')
      const pessoa = pessoas.find((p) => p.id === clienteId)
      assert.ok(pessoa, `cliente desconhecido: ${clienteId}`)
      abertas.push(clienteId)
      return ok(conversaDe(pessoa))
    }
    assert.ok(req.method() === 'GET' || path.endsWith('/marcar-lida'), `Escrita inesperada: ${req.method()} ${path}`)
    if (path === '/api/auth/me/modulos') return ok({ modulos: modulos.map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: atende } })
    if (path === '/api/clientes') return ok(pessoas, { meta: { total: pessoas.length, totalCount: pessoas.length } })
    if (path === '/api/clientes/buscar') {
      const termo = (url.searchParams.get('termo') ?? '').toLowerCase()
      buscas.push(termo)
      return ok(pessoas.filter((p) => p.nome.toLowerCase().includes(termo)))
    }
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    const ficha = path.match(/^\/api\/clientes\/(cli-\d)$/)
    if (ficha) return ok({ cliente: pessoas.find((p) => p.id === ficha[1]), alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok(abertas.map((id) => conversaDe(pessoas.find((p) => p.id === id))))
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) return ok(null)
    const dossie = path.match(/conversas\/conv-(cli-\d)\/dossie$/)
    if (dossie) return ok({ cliente: pessoas.find((p) => p.id === dossie[1]), enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok({ itens: [], porcoes: {} })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(12000)
  page.on('pageerror', (e) => erros.push(e.message))
  page.on('console', (m) => { if (m.type() === 'error' && !m.text().startsWith('Failed to load resource')) erros.push('console: ' + m.text()) })
  await page.goto(`${URL_CONSOLE}/${hash}`)
  return { contexto, page, abertas, buscas }
}
async function cardapioAbertoPara(page, nome, hashDeOrigem) {
  // #2921: o Novo pedido abre numa janela SOBRE a tela de origem; a hash não muda e não há campo de mensagem.
  // #3537 F10: em Pedidos e Clientes o formulário é a região dentro do Console; no Balcão segue a janela (Modal).
  const janela = page.getByRole(hashDeOrigem.includes('/atendimento/') ? 'dialog' : 'region', { name: `Novo pedido de ${nome}` })
  await janela.waitFor()
  assert.equal(await page.evaluate(() => window.location.hash), hashDeOrigem, 'a hash não muda')
  assert.equal(await janela.getByRole('textbox', { name: /mensagem/i }).count(), 0, 'sem campo de mensagem na janela')
}

try {
  // 1. Lista de Clientes: "Novo pedido" na linha.
  {
    const { contexto, page, abertas } = await preparar({ hash: '#/m/cadastros/clientes' })
    await page.getByRole('row').filter({ hasText: 'Ana Paula' }).waitFor()
    await page.screenshot({ path: `${pasta}/clientes-1440.png` })
    await page.getByRole('button', { name: 'Novo pedido de Ana Paula', exact: true }).click()
    await cardapioAbertoPara(page, 'Ana Paula', '#/m/cadastros/clientes')
    assert.deepEqual(abertas, ['cli-0'])
    await page.screenshot({ path: `${pasta}/balcao-cardapio-1440.png` })
    await contexto.close()
  }

  // 2. Ficha do cliente: "Novo pedido" no rodapé.
  {
    const { contexto, page, abertas } = await preparar({ hash: '#/m/cadastros/clientes' })
    await page.getByRole('button', { name: 'Abrir ficha de Carla Souza', exact: true }).click()
    const ficha = page.getByRole('dialog', { name: 'Ficha do cliente' })
    await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).waitFor()
    await page.screenshot({ path: `${pasta}/ficha-1440.png` })
    await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
    await cardapioAbertoPara(page, 'Carla Souza', '#/m/cadastros/clientes')
    assert.deepEqual(abertas, ['cli-2'])
    await contexto.close()
  }

  // 3. Pedidos: "Novo pedido" no cabeçalho escolhe o cliente pela busca. #3537: a escolha é o combo da tela cheia.
  {
    const { contexto, page, abertas, buscas } = await preparar({ hash: '#/m/cadastros/pedidos' })
    await page.getByRole('button', { name: 'Novo pedido', exact: true }).click()
    const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
    await escolha.getByText('Digite ao menos 3 letras').waitFor()
    const combo = escolha.getByRole('combobox', { name: 'Buscar cliente' })
    await combo.fill('br')
    await page.waitForTimeout(700) // passa da espera da digitação (300 ms)
    await escolha.getByText('Digite ao menos 3 letras').waitFor()
    assert.equal(await escolha.getByRole('listbox').count(), 0, 'com 2 letras não abre lista')
    assert.deepEqual(buscas, [], 'com menos de 3 letras nada é consultado')
    await combo.fill('zzz')
    await escolha.getByText('Nenhum cliente ativo com esta busca.').waitFor()
    await combo.fill('bru')
    await escolha.getByRole('option', { name: /Bruno Lima/ }).waitFor()
    assert.deepEqual(buscas, ['zzz', 'bru'])
    await page.screenshot({ path: `${pasta}/pedidos-escolher-1440.png` })
    await escolha.getByRole('option', { name: /Bruno Lima/ }).click()
    await cardapioAbertoPara(page, 'Bruno Lima', '#/m/cadastros/pedidos')
    assert.equal(await page.getByRole('region', { name: 'Novo pedido', exact: true }).count(), 0, 'a escolha sem cliente deu lugar ao formulário do cliente')
    assert.deepEqual(abertas, ['cli-1'])
    await contexto.close()
  }

  // 4. Busca do Balcão: cliente sem conversa aberta ganha "Novo pedido" ao lado de "Chamar no WhatsApp".
  {
    const { contexto, page, abertas } = await preparar({ hash: '#/m/atendimento/balcao' })
    await page.getByPlaceholder('Buscar conversa').fill('ana')
    await page.getByRole('button', { name: 'Novo pedido de Ana Paula', exact: true }).waitFor()
    await page.getByRole('button', { name: 'Chamar no WhatsApp', exact: true }).waitFor()
    await page.screenshot({ path: `${pasta}/balcao-busca-1440.png` })
    await page.getByRole('button', { name: 'Novo pedido de Ana Paula', exact: true }).click()
    await cardapioAbertoPara(page, 'Ana Paula', '#/m/atendimento/balcao')
    assert.deepEqual(abertas, ['cli-0'])
    await contexto.close()
  }

  // 5. Celular: a escolha de Pedidos cabe na tela.
  {
    const { contexto, page } = await preparar({ hash: '#/m/cadastros/pedidos', largura: 390, altura: 844 })
    await page.getByRole('button', { name: 'Novo pedido', exact: true }).click()
    const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
    await escolha.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
    await escolha.getByRole('option', { name: /Ana Paula/ }).waitFor()
    const larguraDaPagina = await page.evaluate(() => document.documentElement.scrollWidth)
    assert.ok(larguraDaPagina <= 390, `sem rolagem lateral: ${larguraDaPagina}`)
    await page.screenshot({ path: `${pasta}/pedidos-escolher-390.png` })
    await contexto.close()
  }

  // 6. Sem o Atendimento o botão não aparece (a conversa não abriria).
  {
    const { contexto, page } = await preparar({ hash: '#/m/cadastros/clientes', modulos: ['cadastros'] })
    await page.getByRole('row').filter({ hasText: 'Ana Paula' }).waitFor()
    assert.equal(await page.getByRole('button', { name: /^Novo pedido/ }).count(), 0)
    await page.evaluate(() => { window.location.hash = '#/m/cadastros/pedidos' })
    await page.getByRole('heading', { name: 'Pedidos', exact: true, level: 1 }).waitFor() // o título da tela é o h1 da barra
    assert.equal(await page.getByRole('button', { name: /^Novo pedido/ }).count(), 0)
    await contexto.close()
  }

  // 7. Revisão da #2874: com o Atendimento mas sem a permissão de atender, a rota responderia 403; o botão não aparece.
  {
    const { contexto, page } = await preparar({ hash: '#/m/cadastros/clientes', atende: false })
    await page.getByRole('row').filter({ hasText: 'Ana Paula' }).waitFor()
    assert.equal(await page.getByRole('button', { name: /^Novo pedido/ }).count(), 0)
    await contexto.close()
  }

  assert.deepEqual(erros, [])
  console.log('ok prova-2871: Novo pedido pela lista, Ficha, Pedidos e Balcão abre a comanda na conversa da loja')
} finally {
  await browser.close()
}
