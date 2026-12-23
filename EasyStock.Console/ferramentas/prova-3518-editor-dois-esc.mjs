// #3518: dois Esc seguidos não podem tirar uma janela montada do modo modal, e o editor do prato grava
// no prato que está na tela. Console real com HTTP controlado (sem chamada à loja).
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const CARDAPIO = '/api/atendimento/comanda/cardapio'
const pratos = [
  { id: 'prato-a', nome: 'Nhoque ao pesto', preco: 38 },
  { id: 'prato-b', nome: 'Caldo de abóbora', preco: 24 },
]
const daGestao = pratos.map((p, i) => ({ cardapioItemId: p.id, nome: p.nome, preco: p.preco, linha: 'ParaServir', porcao: '500 g', categoria: 'Massas', fotoUrl: null, visivel: true, disponivel: true, ordem: i + 1, controlaSaldo: false, arquivado: false, emValidacao: false, novidadeAte: null, secaoId: 'sec-1', pendencias: [], porcoes: 0 }))
const ficha = (p) => ({ ...p, cardapioItemId: p.id, produtoId: null, linha: 'ParaServir', porcao: '500 g', descricao: '', ingredientes: '', alergenos: '', fotoUrl: null, fotos: [], secaoId: 'sec-1', porcoes: [] })

const browser = await chromium.launch({ headless: true })
const erros = [], falhas = []

async function abrir(hash, { largura = 1440 } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: 1000 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const escritas = []
  // Segura a resposta das próximas gravações, para a janela ficar ocupada durante os dois Esc.
  let espera = Promise.resolve(), soltar = () => {}
  const prender = () => { espera = new Promise((ok) => { soltar = ok }) }
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true, editarCardapio: true, editarRespostas: true } })
    if (path === '/api/atendimento/conversas') return ok([{ id: 'conversa', contatoNome: 'Maria', contatoIdExterno: '5511987650000', clienteId: 'cliente', canal: 'WhatsApp', situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0 }])
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    const prato = pratos.find((p) => path === `${CARDAPIO}/${p.id}`)
    if (req.method() !== 'GET') { escritas.push({ metodo: req.method(), path, corpo: req.postDataJSON() }); await espera; return ok({ id: prato?.id }) }
    if (path === '/api/atendimento/mensagens-programadas') return ok([{ id: 'programada', conversaId: 'conversa', canal: 'WhatsApp', situacao: 'Agendada', finalidade: 'Atendimento', texto: 'Volto amanhã cedo', agendadaPara: new Date(Date.now() + 86400000).toISOString() }])
    if (prato) return ok(ficha(prato))
    if (path === CARDAPIO) return ok({ itens: pratos.map((p) => ({ id: p.id, nome: p.nome, pesoExibicao: '500 g', precoCentavos: p.preco * 100, disponivel: true, estoqueAtual: 10, categoria: 'Massas' })), porcoes: {} })
    if (path === `${CARDAPIO}/gestao`) return ok(daGestao)
    if (path === `${CARDAPIO}/secoes`) return ok([{ secaoId: 'sec-1', nome: 'Massas', ordem: 1, visivel: true, itens: 2 }])
    if (path === `${CARDAPIO}/secoes/migrar-categorias/previa`) return ok({ pratos: 0, categorias: [] })
    if (path.endsWith('/pedido')) return ok(null)
    if (path.endsWith('/estornos-manuais')) return ok({ pagamentos: [], estornos: [] })
    if (path.endsWith('/dossie')) return ok({ cliente: { id: 'cliente', nome: 'Maria', telefone: '+5511987650000' }, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(12000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/${hash}`)
  // Título direto da janela: na Gestão o editor fica dentro de outra janela.
  const editor = page.locator('dialog').filter({ has: page.locator(':scope > h2', { hasText: /^Editar prato$/ }) })
  const nome = editor.getByLabel('Nome do prato')
  const carregado = async (valor) => {
    await editor.getByRole('button', { name: 'Salvar prato' }).and(page.locator(':enabled')).waitFor()
    assert.equal(await nome.inputValue(), valor)
  }
  return { contexto, page, editor, nome, carregado, escritas, prender, soltar: () => soltar() }
}

// Sem nenhuma leitura da página entre os toques: avaliar a página conta como gesto da pessoa e o
// navegador volta a permitir segurar o Esc seguinte, o que esconde o defeito.
async function apertarEsc(page, vezes = 2) {
  for (let i = 0; i < vezes; i += 1) {
    await page.keyboard.press('Escape')
    await page.waitForTimeout(300)
  }
}
const modal = (janela) => janela.evaluate((d) => d.matches(':modal'))
// Depois de reabrir, o foco fica dentro da janela e não cai no X (#2857: o X focado abre a dica).
const focoDentro = (janela) => janela.evaluate((d) => d.contains(document.activeElement) && !document.activeElement.matches('[data-fechar-canto]'))
const editarA = (page) => page.getByRole('button', { name: 'Editar prato Nhoque ao pesto' }).click()
async function abrirPelaGestao() {
  const aberto = await abrir('#/m/atendimento', { largura: 1100 })
  const gestao = aberto.page.getByRole('button', { name: 'Gestão', exact: true })
  await gestao.click({ timeout: 60000 })
  await aberto.page.getByRole('button', { name: 'Todas as telas', exact: true }).click()
  await aberto.page.getByRole('button', { name: /^Itens do cardápio/ }).click()
  await editarA(aberto.page)
  await aberto.carregado('Nhoque ao pesto')
  return { ...aberto, gestao }
}

async function caso(nome, roda) {
  // O executor mostra só o fim da saída: cada falha cabe numa linha, com o passo que parou.
  try { await roda() } catch (e) { const [erro, , passo = ''] = String(e.message).split('\n'); falhas.push(`${nome}: ${erro.slice(0, 80)} ${passo.trim().slice(0, 110)}`) }
}

try {
  await caso('A suja', async () => {
    const { contexto, page, editor, nome, carregado, escritas } = await abrir('#/m/cardapio')
    await editarA(page)
    await carregado('Nhoque ao pesto')
    await nome.fill('Nhoque alterado')
    await apertarEsc(page)
    assert.equal(await modal(editor), true, 'A: o editor continua modal')
    assert.equal(await focoDentro(editor), true, 'A: o foco fica dentro do editor, fora do X')
    const pergunta = editor.getByText('Descartar as alterações deste prato?')
    await pergunta.waitFor()
    assert.equal(await pergunta.evaluate((el) => el.parentElement.contains(document.activeElement)), true, 'A: o foco volta para onde estava, na pergunta')
    await apertarEsc(page, 1)
    assert.equal(await modal(editor), true, 'A: o terceiro Esc também mantém')
    await editor.getByRole('button', { name: 'Continuar editando' }).click()
    assert.equal(await nome.inputValue(), 'Nhoque alterado', 'A: o que foi digitado continua')
    await apertarEsc(page)
    assert.equal(await modal(editor), true, 'A: segue modal na segunda vez')
    await editor.getByRole('button', { name: 'Descartar alterações' }).click()
    await editor.waitFor({ state: 'detached' })
    assert.equal(escritas.length, 0, 'A: nada foi gravado')
    await contexto.close()
  })

  await caso('B gravando', async () => {
    const { contexto, page, editor, nome, carregado, escritas, prender, soltar } = await abrir('#/m/cardapio')
    await editarA(page)
    await carregado('Nhoque ao pesto')
    await nome.fill('Nhoque alterado')
    prender()
    await editor.getByRole('button', { name: 'Salvar prato' }).click()
    await page.waitForTimeout(300)
    assert.equal(escritas.length, 1, 'B: a gravação está em curso')
    await apertarEsc(page)
    assert.equal(await modal(editor), true, 'B: gravando, o editor continua modal')
    soltar()
    await editor.waitFor({ state: 'detached' })
    assert.equal(escritas.length, 1)
    await contexto.close()
  })

  await caso('C gestão aninhada', async () => {
    const { contexto, page, editor, nome, escritas } = await abrirPelaGestao()
    await nome.fill('Nhoque alterado')
    await apertarEsc(page, 4)
    assert.equal(await editor.count(), 1, 'C: o editor continua depois de quatro Esc')
    assert.equal(await modal(editor), true, 'C: e continua modal')
    // O clique só passa se o editor estiver por cima da janela de gestão.
    await editor.getByRole('button', { name: 'Descartar alterações' }).click()
    await editor.waitFor({ state: 'detached' })
    assert.equal(escritas.length, 0)
    await contexto.close()
  })

  await caso('D janela sem trava', async () => {
    const { contexto, page, editor, gestao } = await abrirPelaGestao()
    await apertarEsc(page)
    await editor.waitFor({ state: 'detached' })
    await page.waitForFunction(() => document.querySelectorAll('dialog').length === 0)
    assert.equal(await gestao.evaluate((b) => b === document.activeElement), true, 'D: o foco volta ao botão que abriu')
    await contexto.close()
  })

  await caso('E programadas ocupada', async () => {
    const { contexto, page, escritas, prender, soltar } = await abrir('#/m/atendimento')
    await page.getByRole('button', { name: /^Todas/ }).click({ timeout: 60000 })
    await page.getByRole('button', { name: /^Maria/ }).first().click()
    await page.getByRole('button', { name: 'Anexar ou programar', exact: true }).click()
    await page.getByRole('menuitem', { name: /^Programa/ }).click()
    const janela = page.locator('dialog').filter({ has: page.getByRole('heading', { name: 'Programar mensagem', exact: true }) })
    await janela.locator('summary').click()
    prender()
    const antes = escritas.length
    await janela.getByRole('button', { name: 'Cancelar envio', exact: true }).click()
    await page.waitForTimeout(300)
    assert.equal(escritas.length, antes + 1, 'E: o cancelamento está em curso')
    await apertarEsc(page)
    assert.equal(await modal(janela), true, 'E: ocupada, a janela continua modal')
    soltar()
    await janela.getByText('Mensagem cancelada.').waitFor()
    await apertarEsc(page, 1)
    await janela.waitFor({ state: 'detached' })
    await contexto.close()
  })

  await caso('F limpa', async () => {
    const { contexto, page, editor, carregado } = await abrir('#/m/cardapio')
    await editarA(page)
    await carregado('Nhoque ao pesto')
    await apertarEsc(page, 1)
    await editor.waitFor({ state: 'detached' })
    await contexto.close()
  })

  await caso('G troca de prato', async () => {
    const { contexto, page, editor, carregado, escritas } = await abrir('#/m/cardapio')
    await editarA(page)
    await carregado('Nhoque ao pesto')
    // A janela modal impede o toque; o disparo direto simula qualquer troca do prato sem fechar o editor.
    await page.locator('[aria-label="Editar prato Caldo de abóbora"]').dispatchEvent('click')
    await carregado('Caldo de abóbora')
    await editor.getByRole('button', { name: 'Salvar prato' }).click()
    await editor.waitFor({ state: 'detached' })
    assert.equal(escritas.length, 1)
    assert.equal(escritas[0].path, `${CARDAPIO}/prato-b`, 'G: o PUT vai para o prato da tela')
    assert.equal(escritas[0].corpo.nome, 'Caldo de abóbora')
    await contexto.close()
  })

  await caso('H balcão', async () => {
    const { contexto, page, editor, nome, carregado, escritas } = await abrir('#/m/atendimento/balcao')
    await page.getByRole('button', { name: /^Todas/ }).click({ timeout: 30000 })
    await page.getByRole('button', { name: /^Maria/ }).first().click()
    await page.getByRole('button', { name: 'Adicionar itens', exact: true }).click()
    await page.locator('div, li, article').filter({ hasText: 'Nhoque ao pesto' })
      .filter({ has: page.getByRole('button', { name: /Ingredientes e detalhes/ }) }).last()
      .getByRole('button', { name: /Ingredientes e detalhes/ }).click()
    await page.getByRole('button', { name: 'Editar prato e fotos' }).click()
    await carregado('Nhoque ao pesto')
    await nome.fill('Nhoque alterado')
    await apertarEsc(page)
    assert.equal(await modal(editor), true, 'H: o editor continua modal')
    await editor.getByRole('button', { name: 'Descartar alterações' }).click()
    await editor.waitFor({ state: 'detached' })
    assert.deepEqual(escritas.filter((e) => e.path.startsWith(CARDAPIO)), [], 'H: nada foi gravado no cardápio')
    await contexto.close()
  })

  await caso('I balcão troca', async () => {
    const { contexto, page, editor, carregado, escritas } = await abrir('#/m/atendimento/balcao')
    await page.getByRole('button', { name: /^Todas/ }).click({ timeout: 30000 })
    await page.getByRole('button', { name: /^Maria/ }).first().click()
    await page.getByRole('button', { name: 'Adicionar itens', exact: true }).click()
    // Abre os detalhes dos dois pratos antes do editor, para os dois "Editar" existirem na tela.
    for (const [i, prato] of pratos.entries()) {
      await page.locator('div, li, article').filter({ hasText: prato.nome })
        .filter({ has: page.getByRole('button', { name: /Ingredientes e detalhes/ }) }).last()
        .getByRole('button', { name: /Ingredientes e detalhes/ }).click()
      await page.getByRole('button', { name: 'Editar prato e fotos' }).nth(i).waitFor()
    }
    await page.getByRole('button', { name: 'Editar prato e fotos' }).first().click()
    await carregado('Nhoque ao pesto')
    await page.locator('button', { hasText: 'Editar prato e fotos' }).nth(1).dispatchEvent('click')
    await carregado('Caldo de abóbora')
    await editor.getByRole('button', { name: 'Salvar prato' }).click()
    await editor.waitFor({ state: 'detached' })
    const gravados = escritas.filter((e) => e.path.startsWith(CARDAPIO))
    assert.deepEqual(gravados.map((e) => e.path), [`${CARDAPIO}/prato-b`], 'I: o PUT vai para o prato da tela')
    await contexto.close()
  })

  assert.deepEqual(erros, [], 'sem erro de página')
  assert.ok(falhas.length === 0, `casos que falharam:\n${falhas.join('\n')}`)
  console.log('ok  #3518: janela montada segue modal depois de dois Esc e o editor grava no prato da tela')
} finally {
  await browser.close()
}
