// #4165 e #4166: a "/" e a resposta por salvar no campo de escrever, no Console real (modo API, HTTP controlado), a 1440 e a 390 px.
//
// "/pix" com um espaço no fim ainda é a busca da mensagem pronta e não sai para o cliente. Com uma resposta por salvar na lista, a
// camada aberta por cima dela (o emoji, o menu do "+") é quem responde ao Esc e ao toque: o formulário só sai pelo pedido dele.
//
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner (rodar-provas.mjs). FOTOS=<pasta> guarda as telas; CASO=<texto> filtra as cenas.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222', cliente = '33333333-3333-4333-8333-333333333301'
const PIX = 'A chave Pix da loja é o CNPJ.'
const pronta = (id, titulo, atalho, texto) => ({ id, titulo, atalho, texto, categoria: null, arquivada: false, alteradaEm: '2026-10-07T12:00:00' })
const prontas = [pronta('r1', 'Pix', 'pix', PIX), pronta('r2', 'Horário de entrega', 'entrega', 'Entregamos das 11h às 20h.')]
const erros = [], falhas = []
const browser = await chromium.launch({ headless: true })

async function abrir(largura) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: largura < 700 ? 844 : 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 36000000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const enviadas = [], ha = (min) => new Date(Date.now() - min * 60000).toISOString()
  await contexto.route('**/api/**', async (route) => {
    const pedido = route.request(), path = new URL(pedido.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true, editarRespostas: true } })
    if (path === '/api/atendimento/conversas') return ok([{ id: 'c1', contatoNome: 'Cliente Um', contatoIdExterno: '5511990000001', clienteId: cliente, canal: 'WhatsApp', situacao: 'Assumida',
      assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', iniciadaEm: ha(30), ultimaMensagemEm: ha(1), naoLidas: 0, dentroDaJanela: true, temPedido: false, ultimaMensagemTexto: 'Oi, tudo bem?' }])
    if (path.endsWith('/mensagens')) {
      if (pedido.method() !== 'POST') return ok([{ id: 'm1', direcao: 'Entrada', texto: 'Oi, tudo bem?', enviadaEm: ha(1), tipoConteudo: 'Texto', autor: 'Cliente', status: 'Entregue' }])
      const { texto } = pedido.postDataJSON()
      enviadas.push(texto)
      return ok({ id: `s${enviadas.length}`, direcao: 'Saida', texto, enviadaEm: new Date().toISOString(), tipoConteudo: 'Texto', autor: 'Dona de teste', status: 'Enviada' })
    }
    if (path === '/api/atendimento/respostas-prontas') return ok(prontas)
    if (path.endsWith('/pedido') || path.endsWith('/rascunho-assistente')) return ok(null)
    if (path.endsWith('/dossie')) return ok({ cliente: { id: cliente, nome: 'Cliente Um', telefone: '+5511990000001' }, enderecos: [], totalPedidos: 1, notas: [], tags: [] })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.on('pageerror', (erro) => erros.push(erro.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 60000 })
  await page.locator('button[data-conversa-id="c1"]').click({ timeout: 30000 })
  const botao = (nome, exact = true) => page.getByRole('button', { name: nome, exact })
  const t = {
    contexto, page, enviadas, botao,
    campo: page.getByRole('textbox', { name: 'Mensagem para o cliente' }),
    // A cópia que sai fica 150 ms na tela sem papel nem foco: o papel conta só a camada aberta.
    lista: page.getByRole('group', { name: 'Mensagens', exact: true }),
    emoji: page.getByRole('dialog', { name: 'Emoji' }),
    mais: page.getByRole('menu', { name: 'Anexar ou programar' }),
    titulo: page.getByLabel('Título', { exact: true }),
    pergunta: page.getByText('Sair sem salvar?', { exact: true }),
  }
  await t.campo.waitFor()
  return t
}

const sumiu = (alvo) => alvo.waitFor({ state: 'detached' })
// O envio é otimista: a mensagem indevida sai logo depois da tecla, e meio segundo basta para ela aparecer no servidor de mentira.
const nadaFoi = async (t) => { await t.page.waitForTimeout(500); assert.deepEqual(t.enviadas, [], 'nada vai ao cliente') }
async function porSalvar(t, por) {
  if (por === 'pela "/"') await t.campo.pressSequentially('/'); else await t.botao('Mensagens').click()
  await t.lista.getByRole('button', { name: 'Nova resposta' }).click()
  await t.titulo.fill('Resposta comprida')
  await t.page.getByLabel('Texto', { exact: true }).fill('Texto que levou tempo')
}
async function formularioInteiro(t) {
  await t.page.waitForTimeout(300)
  assert.equal(await t.titulo.count(), 1, 'a resposta por salvar saiu da tela')
  assert.equal(await t.titulo.inputValue(), 'Resposta comprida')
  assert.equal(await t.page.getByLabel('Texto', { exact: true }).inputValue(), 'Texto que levou tempo')
}

const cenas = []
const cena = (nome, fn) => { for (const largura of [1440, 390]) cenas.push([`${largura} px, ${nome}`, largura, fn]) }

for (const [rotulo, texto] of [['"/pix" e um espaço', '/pix '], ['"/pix" e dois espaços', '/pix  ']]) {
  cena(`${rotulo}: a lista segue no termo, e o Enter põe a mensagem pronta no campo sem mandar nada`, async (t) => {
    await t.campo.pressSequentially(texto)
    await t.lista.getByText('Pix', { exact: true }).first().waitFor()
    assert.equal(await t.lista.getByText('Horário de entrega').count(), 0, 'o termo da busca é "pix"')
    await t.campo.press('Enter')
    await nadaFoi(t)
    assert.equal(await t.campo.inputValue(), PIX)
  })
}
cena('"/pix" e uma linha nova: o Enter não manda nada', async (t) => {
  await t.campo.fill('/pix')
  await t.campo.press('Shift+Enter')
  await t.campo.press('Enter')
  await nadaFoi(t)
  assert.equal(await t.campo.inputValue(), PIX)
})
cena('"/" e um espaço: o Enter não manda nada', async (t) => {
  await t.campo.pressSequentially('/ ')
  await t.campo.press('Enter')
  await nadaFoi(t)
  const valor = await t.campo.inputValue()
  assert.ok(prontas.some(({ texto }) => texto === valor), `a primeira da lista entra no campo, e entrou "${valor}"`)
})
cena('"/pix" e um espaço, no Enviar: nada sai', async (t) => {
  await t.campo.pressSequentially('/pix ')
  await t.botao('Enviar mensagem').click()
  await nadaFoi(t)
})
cena('"/cardapio de sábado" continua saindo como mensagem', async (t) => {
  await t.campo.pressSequentially('/cardapio de sábado')
  await sumiu(t.lista)
  await t.campo.press('Enter')
  await t.page.waitForTimeout(500)
  assert.deepEqual(t.enviadas, ['/cardapio de sábado'])
})

for (const por of ['pela "/"', 'por "Mensagens"']) {
  cena(`resposta por salvar ${por}: um Esc fecha o emoji, e só ele`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Emoji').click()
    await t.emoji.waitFor()
    await t.page.keyboard.press('Escape')
    await sumiu(t.emoji)
    await formularioInteiro(t)
    // No campo da mensagem, o Enter trocaria o formulário pela primeira mensagem da lista.
    await t.page.keyboard.press('Enter')
    await formularioInteiro(t)
    await t.emoji.waitFor() // o foco ficou no botão Emoji
    await t.page.keyboard.press('Escape')
    await sumiu(t.emoji)
    // Com o emoji fora, o Esc volta a ser do formulário, que já perguntou no toque em Emoji.
    await t.page.keyboard.press('Escape')
    await sumiu(t.titulo)
  })
  cena(`resposta por salvar ${por}: tocar de novo em Emoji fecha só o emoji`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Emoji').click()
    await t.emoji.waitFor()
    await t.botao('Emoji').click()
    await sumiu(t.emoji)
    await formularioInteiro(t)
  })
  cena(`resposta por salvar ${por}: com o emoji aberto, tocar no título volta a escrever nele`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Emoji').click()
    await t.emoji.waitFor()
    await t.titulo.click()
    await sumiu(t.emoji)
    await t.page.keyboard.press('End')
    await t.page.keyboard.type(' e mais')
    assert.equal(await t.titulo.inputValue(), 'Resposta comprida e mais')
  })
  cena(`resposta por salvar ${por}: a janela aberta pelo "+" fica por cima dela, e os toques são da janela`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Anexar ou programar').click()
    await t.mais.getByRole('menuitem', { name: 'Programar mensagem' }).click()
    const janela = t.page.getByRole('dialog', { name: 'Programar mensagem' })
    for (let toque = 0; toque < 3; toque++) await janela.getByRole('heading').first().click()
    await janela.getByRole('button', { name: 'Fechar' }).first().click()
    await sumiu(janela)
    await formularioInteiro(t)
  })
  cena(`resposta por salvar ${por}: escolher o emoji não leva o formulário`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Emoji').click()
    await t.emoji.getByRole('button').first().click()
    await formularioInteiro(t)
    assert.match(await t.campo.inputValue(), /\p{Extended_Pictographic}/u, 'o emoji entrou no campo')
  })
  cena(`resposta por salvar ${por}: um Esc fecha o menu do "+", e só ele`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Anexar ou programar').click()
    await t.mais.waitFor()
    await t.page.keyboard.press('Escape')
    await sumiu(t.mais)
    await formularioInteiro(t)
  })
  cena(`resposta por salvar ${por}, sem nada por cima: o primeiro Esc pergunta, o segundo descarta`, async (t) => {
    await porSalvar(t, por)
    await t.page.keyboard.press('Escape')
    await t.pergunta.waitFor()
    await formularioInteiro(t)
    await t.page.keyboard.press('Escape')
    await sumiu(t.titulo)
  })
}
cena('"/pix" e um espaço, com a resposta por salvar: o emoji escolhido não leva o formulário', async (t) => {
  await porSalvar(t, 'pela "/"')
  await t.campo.pressSequentially('pix ')
  await t.botao('Emoji').click()
  await t.emoji.getByRole('button').first().click()
  await formularioInteiro(t)
  assert.match(await t.campo.inputValue(), /^\/pix\p{Extended_Pictographic}/u, 'o emoji segue a busca')
})
cena('aberta por "Mensagens" e com "/" no campo: depois do Sair, a nota fecha a lista', async (t) => {
  await t.botao('Mensagens').click()
  await t.lista.getByRole('button', { name: 'Nova resposta' }).click()
  await t.titulo.fill('Título')
  await t.campo.click() // o primeiro toque fora pergunta
  await t.campo.pressSequentially('/')
  await t.botao('Sair').click()
  await sumiu(t.titulo)
  await t.botao('Nota interna').click()
  await t.page.getByRole('dialog', { name: /Nota interna de/ }).waitFor()
  // No celular a nota é modal e esconde a lista de quem procura pelo papel: aqui vale o que está na página.
  await sumiu(t.page.locator('[role="group"][aria-label="Mensagens"]'))
})

const fila = cenas.filter(([nome]) => nome.includes(process.env.CASO ?? '')), total = fila.length
assert.ok(total, 'sem cenas')
async function rodar([nome, largura, fn]) {
  let t
  try {
    t = await abrir(largura)
    await fn(t)
    console.log(`ok    ${nome}`)
  } catch (erro) { falhas.push(nome); console.log(`FALHA ${nome}\n      ${String(erro.message).split('\n').slice(0, 3).join(' ')}`) }
  if (process.env.FOTOS) await t?.page.screenshot({ path: `${process.env.FOTOS}/${nome.replace(/[^\p{L}\d]+/gu, '-')}.png` })
  await t?.contexto.close()
}
try {
  await Promise.all(Array.from({ length: 4 }, async () => { for (let proxima = fila.shift(); proxima; proxima = fila.shift()) await rodar(proxima) }))
} finally { await browser.close() }
if (erros.length) console.log(`FALHA erro na página: ${[...new Set(erros)].join(' | ')}`)
console.log(`\nprova-4166-emoji-navegador: ${total - falhas.length} ok, ${falhas.length + (erros.length ? 1 : 0)} falha(s)`)
process.exit(falhas.length || erros.length ? 1 : 0)
