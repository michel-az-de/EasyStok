// #4165 e #4166: a "/" e a resposta por salvar no campo de escrever, no Console real (modo API, HTTP controlado), a 1440 e a 390 px.
//
// "/pix" com um espaço no fim ainda é a busca da mensagem pronta e não sai para o cliente. Com uma resposta por salvar na lista, a
// camada aberta por cima dela (o emoji, o menu do "+") é quem responde ao Esc e ao toque: o formulário só sai pelo pedido dele, e o que
// for escrito no campo da mensagem não mexe nele.
//
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner (rodar-provas.mjs). FOTOS=<pasta> guarda as telas; CASO=<texto> filtra as cenas.
// Aqui vão as cenas a 1440 px com a lista aberta pela "/". As que abrem por "Mensagens" e as de 390 px ficam nas outras
// prova-4166-emoji-*-navegador.mjs, cada uma num processo, para caberem no teto do CI.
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

async function abrir(largura, { movimento = false, semFocoNoToque = false, comPedido = false, dentroDaJanela = true, canal = 'WhatsApp' } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: largura < 700 ? 844 : 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: movimento ? 'no-preference' : 'reduce' })
  // O Safari do iPhone não dá foco ao botão tocado: o foco que havia se perde, e o clique vale.
  if (semFocoNoToque) await contexto.addInitScript(() => document.addEventListener('mousedown', (evento) => {
    if (evento.target.closest?.('button')) { evento.preventDefault(); document.activeElement?.blur() }
  }, true))
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 36000000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const enviadas = [], calada = dentroDaJanela ? 1 : 30 * 60, ha = (min) => new Date(Date.now() - min * 60000).toISOString()
  await contexto.route('**/api/**', async (route) => {
    const pedido = route.request(), path = new URL(pedido.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true, editarRespostas: true, reabrirConversa: !dentroDaJanela } })
    // Duas conversas: o J e o K têm para onde ir.
    if (path === '/api/atendimento/conversas') return ok([['c1', 'Cliente Um'], ['c2', 'Cliente Dois']].map(([id, contatoNome], i) => ({ id, contatoNome, contatoIdExterno: `551199000000${i + 1}`, clienteId: i ? null : cliente,
      canal, situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', iniciadaEm: ha(calada + 30 + i), ultimaMensagemEm: ha(calada + i), naoLidas: 0, dentroDaJanela, ...(comPedido && !i ? { temPedido: true, pedidoEmAndamentoId: 'p1', pedidoStatus: 'aguardando' } : { temPedido: false }),
      ultimaMensagemTexto: 'Oi, tudo bem?' })))
    if (path.endsWith('/mensagens')) {
      if (pedido.method() !== 'POST') return ok([{ id: 'm1', direcao: 'Entrada', texto: 'Oi, tudo bem?', enviadaEm: ha(calada), tipoConteudo: 'Texto', autor: 'Cliente', status: 'Entregue' }])
      const { texto } = pedido.postDataJSON()
      enviadas.push(texto)
      return ok({ id: `s${enviadas.length}`, direcao: 'Saida', texto, enviadaEm: new Date().toISOString(), tipoConteudo: 'Texto', autor: 'Dona de teste', status: 'Enviada' })
    }
    if (path === '/api/atendimento/respostas-prontas') return ok(prontas)
    if (comPedido && path.endsWith('/c1/pedido')) return ok({ pedidoId: 'p1', numeroComanda: 72, status: 'aguardando', total: 100, totalPago: 0, aReceber: 100, frete: 0, requerAprovacao: false, pagamentos: [], cobranca: null,
      itens: [{ cardapioItemId: 'i1', quantidade: 1, nome: 'Prato 1', precoUnitario: 100 }] })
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
  if (!dentroDaJanela) await page.getByRole('button', { name: /Vencidos e encerrados/ }).click({ timeout: 30000 })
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
    texto: page.getByLabel('Texto', { exact: true }),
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
  await t.texto.fill('Texto que levou tempo')
}
// No celular o emoji cobre o campo e o menu do "+" tem um véu: o dia da conversa fica livre nas duas larguras.
async function tocarFora(t) {
  const { x, y } = await t.page.getByText('Hoje', { exact: true }).boundingBox()
  await t.page.mouse.click(x + 2, y + 2)
}
async function formularioInteiro(t, texto = 'Texto que levou tempo') {
  await t.page.waitForTimeout(300)
  assert.equal(await t.titulo.count(), 1, 'a resposta por salvar saiu da tela')
  assert.equal(await t.titulo.inputValue(), 'Resposta comprida')
  assert.equal(await t.texto.inputValue(), texto)
}

const cenas = []
const [APARELHO, ABERTURA] = (process.env.PARTE_4166 ?? 'computador-barra').split('-')
const LARGURA = APARELHO === 'celular' ? 390 : 1440, PELA_BARRA = ABERTURA === 'barra'
const cena = (nome, fn, aparelho) => { cenas.push([`${LARGURA} px, ${nome}`, fn, aparelho]) }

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
  cena(`resposta por salvar ${por}: um Esc fecha só o emoji, e a escrita segue na resposta`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Emoji').click()
    await t.emoji.waitFor()
    await t.page.keyboard.press('Escape')
    await sumiu(t.emoji)
    await t.page.keyboard.type(' hoje') // no botão, o J trocaria de conversa
    await formularioInteiro(t, 'Texto que levou tempo hoje')
    // Com o emoji fora, o Esc volta a ser do formulário: pergunta, e depois descarta.
    await t.page.keyboard.press('Escape')
    await t.pergunta.waitFor()
    await formularioInteiro(t, 'Texto que levou tempo hoje')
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
  cena(`resposta por salvar ${por}, no iPhone: tocar de novo em Emoji fecha só o emoji`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Emoji').click()
    await t.emoji.waitFor()
    await t.botao('Emoji').click()
    await sumiu(t.emoji)
    await formularioInteiro(t)
  }, { semFocoNoToque: true })
  cena(`resposta por salvar ${por}, com animação: o Esc dado enquanto o emoji sai já é do formulário`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Emoji').click()
    await t.emoji.waitFor()
    await t.page.keyboard.press('Escape')
    await t.page.evaluate(() => new Promise((pronto) => requestAnimationFrame(() => requestAnimationFrame(pronto))))
    await t.page.keyboard.press('Escape')
    await t.pergunta.waitFor()
    await formularioInteiro(t)
  }, { movimento: true })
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
  cena(`resposta por salvar ${por}: com a janela aberta pelo "+" e o foco solto, o Esc é da janela`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Anexar ou programar').click()
    await t.mais.getByRole('menuitem', { name: 'Programar mensagem' }).click()
    const janela = t.page.getByRole('dialog', { name: 'Programar mensagem' })
    await janela.waitFor()
    // Como fica quando o botão em foco é desligado ("Cancelar envio").
    await t.page.evaluate(() => document.activeElement.blur())
    await t.page.keyboard.press('Escape')
    await sumiu(janela)
    await formularioInteiro(t)
  })
  cena(`resposta por salvar ${por}: "Perguntar" vai ao campo e ao cliente, e o formulário fica`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Anexar ou programar').click()
    await t.mais.getByRole('menuitem').last().click()
    await formularioInteiro(t)
    const pergunta = await t.campo.inputValue()
    assert.match(pergunta, /^[^/].*\?/, 'a pergunta está no campo')
    await t.campo.press('Enter')
    await t.page.waitForTimeout(500)
    assert.deepEqual(t.enviadas, [pergunta], 'só a pergunta vai ao cliente')
    await formularioInteiro(t)
  })
  cena(`resposta por salvar ${por}: o emoji escolhido entra depois do que está no campo, e o formulário fica`, async (t) => {
    const pelaBarra = por === 'pela "/"'
    if (!pelaBarra) await t.campo.fill('Oi ')
    await porSalvar(t, por)
    await t.botao('Emoji').click()
    await t.emoji.getByRole('button').first().click()
    await formularioInteiro(t)
    assert.match(await t.campo.inputValue(), pelaBarra ? /^\/\p{Extended_Pictographic}/u : /^Oi \p{Extended_Pictographic}/u)
  })
  cena(`resposta por salvar ${por}: um Esc fecha o menu do "+", e só ele`, async (t) => {
    await porSalvar(t, por)
    await t.botao('Anexar ou programar').click()
    await t.mais.waitFor()
    await t.page.keyboard.press('Escape')
    await sumiu(t.mais)
    await t.page.keyboard.type('jk') // o foco ficou no botão, onde o J e o K trocam de conversa
    await formularioInteiro(t)
  })
  for (const nome of ['Mensagens', 'Gravar áudio', 'Nota interna']) {
    cena(`resposta por salvar ${por}: um toque em "${nome}" pergunta, e não descarta`, async (t) => {
      await porSalvar(t, por)
      await t.botao(nome).click()
      await t.pergunta.waitFor()
      await formularioInteiro(t)
    })
  }
  for (const [quem, rotulo, camada] of [['o emoji', 'Emoji', (t) => t.emoji], ['o menu do "+"', 'Anexar ou programar', (t) => t.mais]]) {
    cena(`resposta por salvar ${por}: abrir ${quem} não é sair dela, e o toque fora fecha só ele`, async (t) => {
      await porSalvar(t, por)
      await t.botao(rotulo).click()
      await camada(t).waitFor()
      await formularioInteiro(t)
      assert.equal(await t.pergunta.count(), 0, 'a pergunta nasceu escondida atrás dele')
      await tocarFora(t)
      await sumiu(camada(t))
      await formularioInteiro(t)
      assert.equal(await t.pergunta.count(), 0, 'o toque que fechou a camada de cima também pediu para sair')
      await tocarFora(t)
      await t.pergunta.waitFor()
      await formularioInteiro(t)
    })
    cena(`resposta por salvar ${por}, com a pergunta na tela: abrir ${quem} e tocar fora não a responde`, async (t) => {
      await porSalvar(t, por)
      await tocarFora(t)
      await t.pergunta.waitFor()
      await t.botao(rotulo).click()
      await camada(t).waitFor()
      await tocarFora(t)
      await sumiu(camada(t))
      await formularioInteiro(t)
      assert.equal(await t.pergunta.count(), 1, 'a pergunta saiu sem ninguém responder')
    })
    // No celular as duas camadas cobrem a pergunta.
    if (LARGURA > 700) cena(`resposta por salvar ${por}, com a pergunta na tela e ${quem} aberto: um toque só em "Continuar" continua, e em "Sair" sai`, async (t) => {
      await porSalvar(t, por)
      for (const escolha of ['Continuar', 'Sair']) {
        await tocarFora(t)
        await t.pergunta.waitFor()
        await t.botao(rotulo).click()
        await camada(t).waitFor()
        await t.botao(escolha).click()
        await sumiu(camada(t))
        await sumiu(t.pergunta)
        if (escolha === 'Continuar') await formularioInteiro(t)
      }
      await sumiu(t.titulo)
    })
    // O menu do "+" cobre também a fileira.
    if (LARGURA > 700 || rotulo === 'Emoji') cena(`resposta por salvar ${por}, com ${quem} aberto: um toque em cada botão da fileira fecha ele e pergunta`, async (t) => {
      await porSalvar(t, por)
      for (const nome of ['Mensagens', 'Gravar áudio', 'Nota interna']) {
        await t.botao(rotulo).click()
        await camada(t).waitFor()
        await t.botao(nome).click()
        await sumiu(camada(t))
        await t.pergunta.waitFor()
        await formularioInteiro(t)
        await t.botao('Continuar').click()
        await sumiu(t.pergunta)
      }
    })
  }
  cena(`resposta por salvar ${por}, sem nada por cima: o primeiro Esc pergunta, o segundo descarta`, async (t) => {
    await porSalvar(t, por)
    await t.page.keyboard.press('Escape')
    await t.pergunta.waitFor()
    await formularioInteiro(t)
    await t.page.keyboard.press('Escape')
    await sumiu(t.titulo)
  })
}
for (const rotulo of ['Emoji', 'Anexar ou programar']) {
  cena(`sem resposta por salvar: tocar em "${rotulo}" fecha a lista, como sempre`, async (t) => {
    await t.botao('Mensagens').click()
    await t.lista.waitFor()
    await t.botao(rotulo).click()
    await (rotulo === 'Emoji' ? t.emoji : t.mais).waitFor()
    await sumiu(t.lista)
  })
}
cena('sem resposta por salvar: um Esc fecha o emoji, e a escrita segue na mensagem', async (t) => {
  await t.campo.pressSequentially('Oi')
  await t.botao('Emoji').click()
  await t.emoji.waitFor()
  await t.page.keyboard.press('Escape')
  await sumiu(t.emoji)
  await t.page.waitForFunction((campo) => document.activeElement === campo, await t.campo.elementHandle()) // volta um quadro depois
  await t.page.keyboard.type(', tudo bem?')
  assert.equal(await t.campo.inputValue(), 'Oi, tudo bem?')
})
// No celular a Ficha é outra aba: o emoji e o "Ver etapas" não ficam juntos na tela.
if (LARGURA > 1180) cena('com o emoji aberto, o toque em outro botão aberto da tela é fora dele', async (t) => {
  await t.botao('Ver etapas', false).click()
  await t.botao('Emoji').click()
  await t.emoji.waitFor()
  await t.botao('Recolher', false).click()
  await sumiu(t.emoji)
}, { comPedido: true })
cena('com as 24 horas vencidas: tocar de novo em "Mensagens" fecha as mensagens padrão', async (t) => {
  const padrao = t.page.getByRole('group', { name: 'Mensagens padrão do WhatsApp' })
  await t.botao('Mensagens').click()
  await padrao.waitFor()
  await t.botao('Mensagens').click()
  await t.page.waitForTimeout(300)
  assert.equal(await padrao.count(), 0, 'o toque fechou e abriu de novo')
}, { dentroDaJanela: false })
cena('"/pix" e um espaço, com a resposta por salvar: o emoji escolhido não leva o formulário', async (t) => {
  await porSalvar(t, 'pela "/"')
  await t.campo.pressSequentially('pix ')
  await t.botao('Emoji').click()
  await t.emoji.getByRole('button').first().click()
  await formularioInteiro(t)
  assert.match(await t.campo.inputValue(), /^\/pix\p{Extended_Pictographic}/u, 'o emoji segue a busca')
})
cena('texto corrido no campo, com a resposta por salvar: o formulário fica, e o Enter não o troca pela primeira da lista', async (t) => {
  await porSalvar(t, 'pela "/"')
  await t.campo.click() // o primeiro toque fora pergunta
  await t.campo.pressSequentially('pix')
  await t.campo.press('Enter')
  await nadaFoi(t)
  await formularioInteiro(t)
  await t.campo.pressSequentially(' de hoje')
  await formularioInteiro(t)
  await t.botao('Sair').click()
  await sumiu(t.titulo)
  assert.equal(await t.campo.inputValue(), '/pix de hoje')
})
cena('resposta aberta pela "/", texto corrido no campo e nada mais digitado nela: ela fica, a tecla é dela, e um Esc a fecha', async (t) => {
  await porSalvar(t, 'pela "/"')
  await t.campo.click() // o primeiro toque fora pergunta
  await t.campo.pressSequentially('cardapio de hoje')
  await t.texto.fill('')
  await t.titulo.fill('')
  await t.page.waitForTimeout(300)
  await t.page.keyboard.type('jantar') // solto na página, o J troca de conversa
  assert.equal(await t.titulo.count(), 1, 'o formulário saiu da tela')
  assert.equal(await t.titulo.inputValue(), 'jantar')
  await t.titulo.fill('')
  await t.page.keyboard.press('Escape')
  await sumiu(t.titulo)
  assert.equal(await t.campo.inputValue(), '/cardapio de hoje')
  await nadaFoi(t)
})
cena('resposta aberta pela "/" e ainda em branco: o Enter no campo não o troca pela primeira da lista, e a nota recolhe tudo', async (t) => {
  await t.campo.pressSequentially('/')
  await t.lista.getByRole('button', { name: 'Nova resposta' }).click()
  await t.titulo.waitFor()
  await t.campo.focus()
  await t.page.keyboard.press('Enter')
  await nadaFoi(t)
  assert.equal(await t.campo.inputValue(), '/')
  assert.equal(await t.titulo.count(), 1, 'o formulário saiu da tela')
  await t.botao('Nota interna').click()
  await t.page.getByRole('dialog', { name: /Nota interna de/ }).waitFor()
  await sumiu(t.titulo)
})
cena('no Instagram, com o microfone desligado: o toque nele fecha a lista, como sempre', async (t) => {
  await t.campo.pressSequentially('/')
  await t.lista.waitFor()
  assert.equal(await t.botao('Gravar áudio').isDisabled(), true)
  const { x, y, width, height } = await t.botao('Gravar áudio').boundingBox()
  await t.page.mouse.click(x + width / 2, y + height / 2)
  await sumiu(t.lista)
}, { canal: 'Instagram' })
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

const daParte = (nome) => nome.includes('resposta por salvar por "Mensagens"') !== PELA_BARRA
const fila = cenas.filter(([nome]) => daParte(nome) && nome.includes(process.env.CASO ?? '')), total = fila.length
assert.ok(total, 'sem cenas')
async function rodar([nome, fn, aparelho]) {
  let t
  try {
    t = await abrir(LARGURA, aparelho)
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
console.log(`\nprova-4166-emoji-navegador (${LARGURA} px, ${ABERTURA}): ${total - falhas.length} ok, ${falhas.length + (erros.length ? 1 : 0)} falha(s)`)
process.exit(falhas.length || erros.length ? 1 : 0)
