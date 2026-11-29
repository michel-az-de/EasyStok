// #3508: selos de alérgeno no editor do prato, no Console real com HTTP controlado (sem chamada à loja).
// Selo, clique e campo; nada é gravado sem Salvar. EVIDENCIAS_3508 muda a pasta das capturas.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const pasta = resolve(process.env.EVIDENCIAS_3508 ?? join(import.meta.dirname, '../.build/3508'))
mkdirSync(pasta, { recursive: true })
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const produtoId = '33333333-3333-4333-8333-333333333333'
// Pratos fictícios: um ligado a produto (com ficha) e um avulso.
const pratos = {
  ligado: { id: 'prato-ligado', nome: 'Nhoque ao pesto', produtoId, ingredientes: 'batata, farinha de arroz, leite de coco, molho pesto', alergenos: 'Contém trigo' },
  avulso: { id: 'prato-avulso', nome: 'Frango empanado', produtoId: null, ingredientes: 'peito de frango empanado, molho branco', alergenos: '' },
}
const browser = await chromium.launch({ headless: true })
const erros = [], escritas = [], leiturasDeProduto = []

async function abrir(prato) {
  const contexto = await browser.newContext({ viewport: { width: 1440, height: 1000 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const detalhe = { ...prato, linha: 'ParaServir', porcao: '500 g', preco: 38, porcoes: [] }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true, editarCardapio: true } })
    if (path === '/api/atendimento/conversas') return ok([{ id: 'conversa', contatoNome: 'Maria', contatoIdExterno: '5511987650000', clienteId: 'cliente', canal: 'WhatsApp', situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0 }])
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === `/api/produtos/${produtoId}`) {
      leiturasDeProduto.push(url.searchParams.get('empresaId'))
      return ok({ produtoId, atributosJson: '{"alergenos":["lactose","castanhas"]}' })
    }
    if (path === '/api/atendimento/comanda/cardapio' && req.method() === 'GET') return ok({ itens: [{ id: prato.id, nome: prato.nome, pesoExibicao: '500 g', precoCentavos: 3800, disponivel: true, estoqueAtual: 10, categoria: 'Massas' }], porcoes: {} })
    // Só o prato: categorias e demais rotas abaixo do cardápio respondem lista vazia.
    if (path === `/api/atendimento/comanda/cardapio/${prato.id}`) {
      if (req.method() !== 'GET') { const corpo = req.postDataJSON(); escritas.push({ path, corpo }); Object.assign(detalhe, corpo); return ok({ id: prato.id }) }
      return ok(detalhe)
    }
    if (path.endsWith('/pedido')) return ok(null)
    if (path.endsWith('/estornos-manuais')) return ok({ pagamentos: [], estornos: [] })
    if (path.endsWith('/dossie')) return ok({ cliente: { id: 'cliente', nome: 'Maria', telefone: '+5511987650000' }, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(12000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`)
  await page.getByRole('button', { name: /^Todas/ }).click({ timeout: 30000 })
  await page.getByRole('button', { name: /^Maria/ }).first().click()
  await page.getByRole('button', { name: 'Adicionar itens', exact: true }).click()
  await page.getByRole('heading', { name: 'Cardápio de hoje', exact: true }).waitFor()
  await page.getByRole('button', { name: /detalhes|Ingredientes/i }).first().click()
  await page.getByRole('button', { name: 'Editar prato e fotos' }).click()
  const editor = page.getByRole('dialog', { name: 'Editar prato' })
  await editor.getByText('Pode faltar alérgeno. Confira o rótulo.').waitFor()
  const grupo = editor.getByRole('group', { name: 'Sugestões de alérgenos' })
  const campo = editor.getByRole('textbox', { name: 'Alérgenos', exact: true })
  // Enquadra o campo e os selos juntos.
  const capturar = async (nome) => {
    await campo.evaluate((el) => el.scrollIntoView({ block: 'center' }))
    await page.evaluate(() => document.fonts.ready)
    await page.screenshot({ path: join(pasta, `${nome}.png`) })
  }
  return { contexto, page, editor, grupo, campo, capturar }
}

try {
  {
    const { contexto, page, editor, grupo, campo, capturar } = await abrir(pratos.ligado)
    const leite = grupo.getByRole('button', { name: /^leite, da ficha/ })
    await leite.waitFor()
    assert.deepEqual(leiturasDeProduto, [empresa], 'a ficha é lida uma vez, na empresa da sessão')
    const nomes = await grupo.getByRole('button').evaluateAll((botoes) => botoes.map((b) => b.getAttribute('aria-label').split(':')[0]))
    assert.deepEqual(nomes, ['leite, da ficha', 'castanhas, da ficha'], 'a ficha primeiro; leite de coco e farinha de arroz não sugerem nada')
    await grupo.getByText('Está na ficha e falta no texto: leite, castanhas.').waitFor()
    await grupo.getByText('Está no texto e falta na ficha: trigo.').waitFor()
    await grupo.getByText(/Pesto costuma levar/).waitFor()
    assert.equal(await campo.inputValue(), 'Contém trigo')
    await capturar('1-selo')
    // Teclado: Enter no selo acrescenta e o foco continua nele.
    await leite.focus()
    await page.keyboard.press('Enter')
    assert.equal(await campo.inputValue(), 'Contém trigo, leite')
    const noCampo = grupo.getByRole('button', { name: /^leite, da ficha: já está no campo/ })
    assert.equal(await noCampo.getAttribute('aria-disabled'), 'true')
    assert.equal(await noCampo.evaluate((el) => el === document.activeElement), true, 'o foco fica no selo')
    await page.keyboard.press('Enter')
    assert.equal(await campo.inputValue(), 'Contém trigo, leite', 'o segundo clique não repete')
    await grupo.getByText('Está na ficha e falta no texto: castanhas.').waitFor()
    await editor.getByText('Alterações ainda não salvas').waitFor()
    assert.equal(escritas.length, 0, 'clique no selo não grava')
    await capturar('2-clique-campo')
    await page.evaluate(() => document.documentElement.setAttribute('data-theme', 'dark'))
    await capturar('3-tema-escuro')
    await editor.getByRole('button', { name: 'Salvar prato' }).click()
    await editor.waitFor({ state: 'hidden' })
    assert.equal(escritas.length, 1, 'só o Salvar grava')
    assert.equal(escritas[0].corpo.alergenos, 'Contém trigo, leite')
    await contexto.close()
    console.log('ok  prato ligado: selo da ficha, divergência, teclado, campo e gravação só no Salvar')
  }
  {
    const { contexto, grupo, campo, capturar } = await abrir(pratos.avulso)
    await grupo.getByRole('button', { name: /^trigo, provável/ }).waitFor()
    await grupo.getByText(/Empanado costuma levar/).waitFor()
    await grupo.getByText(/Molho branco costuma levar/).waitFor()
    assert.equal(await campo.inputValue(), '', 'sugestão não preenche sozinha')
    await capturar('4-avulso-selo')
    await grupo.getByRole('button', { name: /^trigo, provável/ }).click()
    await grupo.getByRole('button', { name: /^leite, provável/ }).click()
    assert.equal(await campo.inputValue(), 'Trigo, leite')
    assert.equal(leiturasDeProduto.length, 1, 'prato avulso não lê produto')
    assert.equal(escritas.length, 1, 'avulso: nada gravado sem salvar')
    await capturar('5-avulso-campo')
    await contexto.close()
    console.log('ok  prato avulso: sugestões prováveis, avisos e campo')
  }
  assert.deepEqual(erros, [], 'sem erro de página')
  console.log(`Alérgenos no editor aprovados. Capturas em ${pasta}`)
} finally { await browser.close() }
