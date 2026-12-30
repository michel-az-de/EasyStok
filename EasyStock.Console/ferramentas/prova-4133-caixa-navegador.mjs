// #4133, Caixa do dia e "Abrir a loja": diferença grande pergunta antes de fechar, o contado fica no alto da janela e
// o "?" explica a gaveta. Chromium, Console real, HTTP controlado: nada sai para API real.
//   CONSOLE_URL=http://127.0.0.1:5735 node ferramentas/prova-4133-caixa-navegador.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://127.0.0.1:5735'
const pasta = resolve(import.meta.dirname, '../.build/4133')
const PARTE = process.env.PARTE_4133 ?? 'pergunta'
mkdirSync(pasta, { recursive: true })

const fuso = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo' })
const hoje = fuso.format(new Date())
const ontem = fuso.format(new Date(Date.parse(`${hoje}T12:00:00-03:00`) - 2 * 86400000))
const diaMes = (d) => `${d.slice(8)}/${d.slice(5, 7)}`
const acoes = { gerenciarCaixa: true, controlarLoja: true, editarAtendimento: true }

const base = { saldoInicial: 0, saldoEsperado: 0, aberto: false, fechado: false, fechamento: null, movimentos: [], linhasExtras: [] }
const linha = (valor, metodo) => ({ hora: `${hoje}T11:00:00-03:00`, tipo: 'venda', valor, descricao: 'Venda no balcão', metodo, origem: 'Venda' })
// R$ 100,00 na gaveta; com `vendas`, Pix, cartão e uma venda sem forma de pagamento (nenhum deles entra na gaveta).
const aberto = ({ vendas } = {}) => ({ ...base, data: hoje, saldoInicial: 100, saldoEsperado: vendas ? 192 : 100, totalVendas: vendas ? 92 : 0, aberto: true, abertoDesde: hoje,
  linhasExtras: vendas ? [linha(30, 'pix'), linha(20, 'credito'), linha(42, null)] : [] })
const esquecido = { ...base, data: hoje, saldoInicial: 100, saldoEsperado: 130, totalVendas: 30, aberto: true, aberturaPendenteCrossDay: true, abertoDesde: ontem, dinheiroEsperadoNoFechamento: 100, dinheiroEntrouDepois: 30, linhasExtras: [linha(30, 'dinheiro')] }
// Mais R$ 45,00 num dia do meio: estão na gaveta, mas a API não os põe no fechamento de lá nem no caixa de hoje.
const comMeio = { ...esquecido, saldoEsperado: 175, totalVendas: 75, linhasExtras: [...esquecido.linhasExtras, { ...linha(45, 'dinheiro'), hora: `${fuso.format(new Date(Date.parse(`${hoje}T12:00:00-03:00`) - 86400000))}T11:00:00-03:00` }] }

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
async function abrir({ largura = 1440, altura, dia = aberto(), hash = '#/m/financeiro/caixa', semGerencia = false, preso = false, comMedia = false }) {
  const toque = largura < 700
  let soltar
  const chegou = preso ? new Promise((r) => { soltar = r }) : Promise.resolve()
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura ?? (toque ? 844 : 900) }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3 * 86400000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { nome: 'Pessoa de teste', papel: 'Owner' } })))
  const posts = []
  let atual = dia
  await contexto.route((url) => url.pathname.startsWith('/api/'), (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    const ok = (data) => route.fulfill({ json: { data, meta: {} } })
    if (req.method() !== 'GET') {
      if (path !== '/api/caixa/fechar') return ok({})
      const corpo = req.postDataJSON()
      posts.push(corpo)
      return ok({ id: 'f1', data: dia.abertoDesde, valorContado: corpo.valorContado, fechadoPorNome: 'Pessoa de teste', fechadoEm: `${hoje}T17:40:00-03:00` })
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['financeiro', 'atendimento'].map((id) => ({ id, liberado: true })), acoes: semGerencia ? { ...acoes, gerenciarCaixa: false } : acoes })
    if (path === '/api/atendimento/expediente') return ok({ horarios: [{ diaDaSemana: 1, abre: '08:00:00', fecha: '18:00:00' }], controleManual: 'ForcarFechada', mensagemLojaFechada: '' })
    if (path === '/api/caixa/dia') return chegou.then(() => ok((url.searchParams.get('data') ?? hoje) === hoje ? atual : { ...base, data: url.searchParams.get('data'), ...(comMedia && { totalVendas: 92, linhasExtras: atual.linhasExtras.map((l) => ({ ...l, hora: l.hora.replace(hoje, url.searchParams.get('data')) })) }) }))
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(10000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.clock.setFixedTime(new Date(`${hoje}T17:40:00-03:00`))
  await page.goto(`${URL_CONSOLE}/${hash}`, { timeout: 60000 })
  // O caixa mudou em outro lugar, e a tela se relê sozinha ao voltar o foco.
  const reler = async (novo) => {
    atual = novo
    const lido = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/caixa/dia')
    await page.evaluate(() => window.dispatchEvent(new Event('focus')))
    await lido
    await respiro(page)
  }
  return { contexto, page, posts, reler, soltar }
}
let feitos = 0
const caso = async (nome, fn, ajuste = {}) => {
  const cena = await abrir(ajuste)
  const largura = ajuste.largura ?? 1440
  try {
    await fn(cena)
    // O main rola por dentro: o que sobra nele não aparece na largura do documento.
    assert.deepEqual(await cena.page.evaluate(() => [document.documentElement.scrollWidth - innerWidth, document.querySelector('main').scrollWidth - document.querySelector('main').clientWidth].map((sobra) => Math.max(0, sobra))), [0, 0], 'sem rolagem lateral')
    await cena.page.screenshot({ path: `${pasta}/caixa-${PARTE}-${largura}-${++feitos}.png` })
    console.log(`ok    ${largura} ${nome}`)
  } catch (e) {
    const motivo = e.message.split('\n').filter(Boolean).slice(0, 5).join(' | ').slice(0, 420)
    falhas.push(nome); console.log(`FALHA ${largura} ${nome}\n      ${motivo}`)
    await cena.page.screenshot({ path: `${pasta}/caixa-falha-${PARTE}-${largura}-${falhas.length}.png` }).catch(() => {})
  } finally { await cena.contexto.close() }
}

const botao = (onde, nome) => onde.getByRole('button', { name: nome, exact: true })
const campo = (d) => d.getByRole('textbox').first()
const respiro = (page) => page.waitForTimeout(350)
const focado = (alvo) => alvo.evaluate((el) => el === document.activeElement)
// Na janela, mas fora do campo: no celular o campo abriria o teclado por cima do aviso.
const focoNela = (d) => d.evaluate((el) => el.contains(document.activeElement) && !document.activeElement.matches('input'))
const limpo = async (alvo) => (await alvo.innerText()).replace(/\s+/g, ' ').trim()
const digitar = async (d, reais) => { await campo(d).fill(''); await campo(d).pressSequentially(reais) }
// No celular, o que não é a ação principal do topo mora no menu "Mais opções".
const abrirOMenuDoTopo = (page) => page.getByRole('button', { name: /^Mais (opções|ações)/ }).first().click()
async function janela(page, reais) {
  if (page.viewportSize().width < 700) {
    await abrirOMenuDoTopo(page)
    await page.getByText('Fechar o caixa', { exact: true }).click()
  } else await botao(page, 'Fechar o caixa').click()
  const d = page.getByRole('dialog')
  await campo(d).waitFor()
  if (reais) await campo(d).pressSequentially(reais)
  return d
}
async function abaComEsquecido(page, reais) {
  await botao(page, `Fechar o caixa de ${diaMes(ontem)}`).click()
  const d = page.getByRole('dialog')
  await campo(d).pressSequentially(reais)
  return d
}
async function lojaComEsquecido(page, reais) {
  await page.getByRole('switch').first().click()
  const d = page.getByRole('dialog')
  await campo(d).pressSequentially(reais)
  return d
}
const fechar = (d) => botao(d, 'Fechar o caixa').click()
const fecharOntem = (d) => botao(d, `Fechar o caixa de ${diaMes(ontem)}`).click()
const contarDeNovo = (d) => botao(d, 'Contar de novo')
async function semPost(page, posts, motivo = 'nada é gravado antes do sim') { await respiro(page); assert.equal(posts.length, 0, motivo) }
async function inteiroNaTela(page, alvo) {
  const r = await alvo.boundingBox(), v = page.viewportSize()
  assert.ok(r && r.x >= 0 && r.y >= 0 && r.x + r.width <= v.width && r.y + r.height <= v.height, `inteiro na tela: ${JSON.stringify(r)}`)
}

const perguntaGrande = async ({ page, posts }) => {
  const d = await janela(page, '150')
  await fechar(d)
  await contarDeNovo(d).waitFor()
  await semPost(page, posts)
  const texto = await limpo(d)
  assert.match(texto, /Fechar com sobra de R\$ 50,00\?/)
  assert.match(texto, /Você contou R\$ 150,00 e o esperado na gaveta é R\$ 100,00\. Depois de fechado, este caixa não reabre\./)
  assert.equal(await focado(contarDeNovo(d)), true, 'o foco está em Contar de novo')
  await inteiroNaTela(page, contarDeNovo(d))
  await inteiroNaTela(page, botao(d, 'Fechar mesmo assim'))
  await page.screenshot({ path: `${pasta}/caixa-pergunta-${page.viewportSize().width}.png` })
  await botao(d, 'Fechar mesmo assim').click()
  await d.waitFor({ state: 'detached' })
  assert.deepEqual(posts.map((p) => p.valorContado), [150], 'um POST com o contado')
}

const contaRecolhida = async ({ page }) => {
  const d = await janela(page)
  const conta = d.locator('summary', { hasText: 'Ver a conta' })
  await conta.waitFor()
  const esperado = d.getByText('Na gaveta (dinheiro)', { exact: true })
  const y = async (alvo) => (await alvo.boundingBox()).y
  assert.ok(await y(esperado) < await y(conta), 'o esperado vem antes de Ver a conta')
  assert.ok(await y(campo(d)) < await y(conta), 'o campo vem antes de Ver a conta')
  const parcelas = ['Saldo inicial', 'Vendas', 'Pix, cartão e outros (não passa pela gaveta)'].map((t) => d.getByText(t, { exact: true }))
  for (const p of parcelas) assert.equal(await p.isVisible(), false, 'Ver a conta nasce fechado')
  assert.equal(await d.getByText('Sem forma de pagamento (confira se é dinheiro)', { exact: true }).isVisible(), true, 'sem forma fica à vista')
  await conta.click()
  for (const p of parcelas) assert.equal(await p.isVisible(), true, 'aberto, mostra a parcela')
}

// A pergunta guarda os números que ela leu; o sim vale para eles, e a gaveta que mudou no meio segura o envio.
const mudouNoMeio = (abrirJanela, fecharNela, { depois, de, para }) => async ({ page, posts, reler }) => {
  const d = await abrirJanela(page, '150')
  await fecharNela(d)
  await contarDeNovo(d).waitFor()
  await reler(depois)
  const texto = await limpo(d)
  assert.match(texto, new RegExp(`${de[0]}\\? ?Você contou R\\$ 150,00 e o esperado na gaveta é ${de[1]}\\.`), 'a pergunta não troca de número sozinha')
  await botao(d, 'Fechar mesmo assim').click()
  await d.getByText('Entrou ou saiu dinheiro enquanto você contava.').waitFor()
  assert.equal(await focoNela(d), true, 'o sim não solta o foco da janela')
  await semPost(page, posts, 'o sim vale para o número da pergunta')
  await fecharNela(d)
  await contarDeNovo(d).waitFor()
  assert.match(await limpo(d), new RegExp(`${para[0]}\\? ?Você contou R\\$ 150,00 e o esperado na gaveta é ${para[1]}\\.`), 'a pergunta nova tem o número novo')
  await botao(d, 'Fechar mesmo assim').click()
  await respiro(page)
  assert.deepEqual(posts.map((p) => p.valorContado), [150])
}
const diasDoMeio = (abrirJanela, fecharNela) => async ({ page, posts }) => {
  const d = await abrirJanela(page, '175')
  const texto = await limpo(d)
  assert.match(texto, /Entrou depois, fica no caixa de hoje R\$ 30,00 ?Movimento dos dias do meio, fora dos dois caixas R\$ 45,00/)
  assert.match(texto, /Bate certo/, 'a gaveta inteira confere com a gaveta inteira')
  await fecharNela(d)
  await respiro(page)
  assert.deepEqual(posts.map((p) => p.valorContado), [175], 'sem pergunta: a conta bate')
}

// Cada grupo é uma fila; os quatro grupos correm juntos.
const dupla = async () => {
  await caso('K1 segue: diferença de R$ 5,00 grava direto', async ({ page, posts }) => {
    const d = await janela(page, '105')
    await fechar(d)
    await d.waitFor({ state: 'detached' })
    assert.deepEqual(posts.map((p) => p.valorContado), [105])
  })
  await caso('K1 diferença grande pergunta antes de gravar', perguntaGrande)
  await caso('K1 diferença grande pergunta antes de gravar', perguntaGrande, { largura: 390 })
  await caso('K1 duplo clique abre a pergunta e não grava', async ({ page, posts }) => {
    const d = await janela(page, '150')
    await botao(d, 'Fechar o caixa').dblclick()
    await contarDeNovo(d).waitFor()
    await botao(d, 'Fechar mesmo assim').dispatchEvent('click', { detail: 2 })
    await semPost(page, posts, 'o segundo clique do duplo clique não confirma')
  })
  await caso('K1 segue: Enter no campo não grava sem a pergunta', async ({ page, posts }) => {
    const d = await janela(page, '150')
    await campo(d).press('Enter')
    await semPost(page, posts)
  })
}
const volta = async () => {
  await caso('K1 Contar de novo devolve o campo com o valor; diferença pequena fecha direto', async ({ page, posts }) => {
    const d = await janela(page, '150')
    await fechar(d)
    await contarDeNovo(d).click()
    assert.equal((await campo(d).inputValue()).replace(/[^\d,]/g, ''), '150,00')
    assert.equal(await focado(campo(d)), true, 'o foco volta ao campo')
    await semPost(page, posts)
    await digitar(d, '102')
    await fechar(d)
    await d.waitFor({ state: 'detached' })
    assert.deepEqual(posts.map((p) => p.valorContado), [102])
  })
  await caso('K1 Esc e X com a pergunta voltam à contagem', async ({ page, posts }) => {
    const d = await janela(page, '150')
    for (const sair of [() => page.keyboard.press('Escape'), () => botao(d, 'Fechar janela').click()]) {
      await fechar(d)
      await contarDeNovo(d).waitFor()
      await sair()
      await contarDeNovo(d).waitFor({ state: 'detached' })
      assert.equal(await d.isVisible(), true, 'a janela não fecha')
      assert.equal(await d.getByText('Sair sem salvar?').count(), 0, 'sem a pergunta de descarte por cima')
      assert.equal((await campo(d).inputValue()).replace(/[^\d,]/g, ''), '150,00')
    }
    await semPost(page, posts)
  })
  await caso('K1 Abrir a loja com caixa esquecido faz a mesma pergunta', async ({ page, posts }) => {
    const d = await lojaComEsquecido(page, '150')
    assert.equal(await d.getByText('Movimento dos dias do meio').count(), 0, 'sem dia do meio, sem a linha dele')
    await fecharOntem(d)
    await contarDeNovo(d).waitFor()
    await semPost(page, posts)
    assert.match(await limpo(d), /Fechar com sobra de R\$ 20,00\? ?Você contou R\$ 150,00 e o esperado na gaveta é R\$ 130,00\./)
    assert.equal(await focado(contarDeNovo(d)), true, 'o foco está em Contar de novo')
    await contarDeNovo(d).click()
    assert.equal(await focado(campo(d)), true, 'o foco volta ao campo')
    await fecharOntem(d)
    await botao(d, 'Fechar mesmo assim').click()
    await respiro(page)
    assert.deepEqual(posts.map((p) => p.valorContado), [150])
  }, { dia: esquecido, hash: '#/m/atendimento' })
}
const naLoja = { dia: esquecido, hash: '#/m/atendimento' }
const gaveta = async () => {
  await caso('K1 a gaveta que muda com a pergunta aberta segura o envio', mudouNoMeio(janela, fechar, {
    depois: { ...aberto(), saldoEsperado: 130, totalVendas: 30, linhasExtras: [linha(30, 'dinheiro')] },
    de: ['Fechar com sobra de R\\$ 50,00', 'R\\$ 100,00'], para: ['Fechar com sobra de R\\$ 20,00', 'R\\$ 130,00'],
  }))
  await caso('K1 Abrir a loja: a gaveta que muda com a pergunta aberta segura o envio', mudouNoMeio(lojaComEsquecido, fecharOntem, {
    depois: { ...esquecido, saldoEsperado: 140, totalVendas: 40, dinheiroEntrouDepois: 40, linhasExtras: [linha(40, 'dinheiro')] },
    de: ['Fechar com sobra de R\\$ 20,00', 'R\\$ 130,00'], para: ['Fechar com sobra de R\\$ 10,00', 'R\\$ 140,00'],
  }), naLoja)
  await caso('K1 Abrir a loja: Esc, X e clique fora com a pergunta voltam à contagem', async ({ page, posts }) => {
    const d = await lojaComEsquecido(page, '150')
    for (const sair of [() => page.keyboard.press('Escape'), () => botao(d, 'Fechar janela').click(), () => page.mouse.click(5, 5)]) {
      await fecharOntem(d)
      await contarDeNovo(d).waitFor()
      await sair()
      await contarDeNovo(d).waitFor({ state: 'detached' })
      assert.equal(await d.isVisible(), true, 'a janela não fecha')
      assert.equal((await campo(d).inputValue()).replace(/[^\d,]/g, ''), '150,00')
      assert.equal(await focado(campo(d)), true, 'o foco volta ao campo')
    }
    await semPost(page, posts)
    await page.keyboard.press('Escape')
    await d.waitFor({ state: 'detached' })
  }, naLoja)
  await caso('K1 o dinheiro dos dias do meio aparece e entra na conta', diasDoMeio(abaComEsquecido, fechar), { dia: comMeio })
  await caso('K1 Abrir a loja: o dinheiro dos dias do meio aparece e entra na conta', diasDoMeio(lojaComEsquecido, fecharOntem), { ...naLoja, dia: comMeio })
}
const conta = async () => {
  for (const largura of [1440, 390]) await caso('K7 esperado e contado no alto, a conta recolhida', contaRecolhida, { largura, dia: aberto({ vendas: true }) })
  await caso('K7 em 390x640 o campo aparece sem rolar a janela', async ({ page }) => {
    const d = await janela(page)
    await respiro(page)
    await inteiroNaTela(page, campo(d))
    assert.deepEqual(await campo(d).evaluate((el) => {
      let rolado = 0
      for (let p = el.parentElement; p; p = p.parentElement) rolado += p.scrollTop
      const r = el.getBoundingClientRect()
      return [rolado, el === document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)]
    }), [0, true], 'sem rolagem e sem nada por cima')
  }, { largura: 390, altura: 640, dia: aberto({ vendas: true }) })
  // A altura se compara entre as portas pela medida impressa: onde começa o conteúdo abaixo do topo.
}
const ajuda = async () => {
  for (const largura of [1440, 390]) await caso('K9 o "?" do topo explica a gaveta', async ({ page }) => {
    const hojeNaTela = page.getByRole('heading', { name: /^Hoje/ }).or(page.getByText('Hoje', { exact: true })).first()
    await hojeNaTela.waitFor()
    await respiro(page)
    const y = (await hojeNaTela.boundingBox()).y
    console.log(`      medida ${largura}: "Hoje" começa em y=${y}`)
    if (largura < 700) await abrirOMenuDoTopo(page)
    else {
      const meio = async (alvo) => { const r = await alvo.boundingBox(); return r.y + r.height / 2 }
      assert.ok(Math.abs(await meio(botao(page, 'O que entra na gaveta')) - await meio(botao(page, 'Lançamento'))) <= 2, 'o "?" fica na linha dos botões do topo')
    }
    await botao(page, 'O que entra na gaveta').click()
    await page.getByText('Na gaveta é só dinheiro. Pix e cartão aparecem à parte. Suprimento é pôr troco; sangria é tirar dinheiro para guardar.').waitFor()
    assert.equal((await hojeNaTela.boundingBox()).y, y, 'o conteúdo não desce')
  }, { largura })
  // Com uma ação só além da principal, ela fica na barra do celular: o "?" não a empurra para dentro do menu.
  for (const largura of [1440, 390]) await caso('K9 caixa esquecido: "Atualizar" continua na barra, e o "?" aparece onde cabe', async ({ page }) => {
    await page.getByText('ainda aberto').first().waitFor()
    await botao(page, 'Atualizar').waitFor()
    assert.equal(await botao(page, 'Mais opções da tela').count(), 0)
    assert.equal(await botao(page, 'O que entra na gaveta').count(), largura < 700 ? 0 : 1)
  }, { largura, dia: esquecido })
  await caso('K9 quem não fecha o caixa mantém o "Atualizar" na barra do celular', async ({ page, soltar }) => {
    for (const quando of ['antes de o dia chegar', 'com o dia na tela']) {
      await botao(page, 'Atualizar').waitFor()
      assert.equal(await botao(page, 'Mais opções da tela').count(), 0, quando)
      soltar()
      await page.getByText('Ritmo do dia').first().waitFor()
    }
  }, { largura: 390, semGerencia: true, preso: true })
}
const horas = async () => {
  // A dica de cada hora anda com a coluna, dentro do gráfico: não sai da tela nem alarga a página, sejam poucas ou muitas horas.
  const porHora = (de, quantas) => Array.from({ length: quantas }, (_, i) => ({ ...linha(1234.56, 'pix'), hora: `${hoje}T${String(de + i).padStart(2, '0')}:10:00-03:00` }))
  for (const [largura, de, quantas] of [[1440, 8, 12], [390, 8, 12], [390, 13, 5], [360, 8, 10]]) await caso(`Ritmo do dia com ${quantas} horas: a dica de cada uma cabe na tela`, async ({ page }) => {
    const horas = page.getByRole('group', { name: /^Entradas por hora/ }).getByRole('button')
    await horas.first().waitFor()
    await page.getByText(/Média de \d+ dias anteriores/).waitFor()
    assert.equal(await horas.count(), quantas, 'uma barra por hora')
    const fora = []
    for (const hora of await horas.all()) {
      await hora.focus()
      await page.waitForTimeout(250)
      const r = await hora.locator('[class*="dica"]').boundingBox(), coluna = await hora.boundingBox(), meio = coluna.x + coluna.width / 2
      if (r.x < 0 || r.x + r.width > largura || r.x > meio || r.x + r.width < meio) fora.push(`${await hora.getAttribute('aria-label')}: de ${Math.round(r.x)} a ${Math.round(r.x + r.width)}`)
    }
    assert.deepEqual(fora, [], 'dentro da tela e por cima da própria coluna')
    assert.equal(await page.locator('main').evaluate((el) => el.scrollWidth - el.clientWidth), 0, 'a tela não corre para o lado')
  }, { largura, dia: { ...aberto({ vendas: true }), linhasExtras: porHora(de, quantas) }, comMedia: true })
}

// Cada parte roda num processo próprio, para caber no tempo do CI.
const PARTES = { pergunta: [dupla, volta, gaveta], tela: [conta, ajuda, horas] }
try {
  await Promise.all(PARTES[PARTE].map((grupo) => grupo()))
  assert.deepEqual(erros, [], 'sem erro de página')
} finally { await browser.close() }
console.log(falhas.length ? `${falhas.length} FALHA(S)` : `${feitos} casos ok`)
process.exitCode = falhas.length ? 1 : 0
