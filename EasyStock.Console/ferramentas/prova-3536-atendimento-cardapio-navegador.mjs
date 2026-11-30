// #3536: regressão do cardápio do Atendimento antes e depois de extrair a EscolhaDoCardapio. No Console real, com HTTP
// controlado (nada chega à loja), a 1920 e 1440: categorias, foto, porções com preço, esgotado, fora do dia, busca, "+",
// arrasto e "−" na conversa aberta, envio da foto e "Gerir o dia". Cada estado grava a foto e o DOM
// do painel; com a base em .build/3536/antes, a fase seguinte compara pixel a pixel e atributo a atributo.
//
//   FASE_3536=antes CONSOLE_URL=<vite do código antigo> node ferramentas/prova-3536-atendimento-cardapio-navegador.mjs
//     (no código antigo: grava a base em .build/3536/antes)
//   CONSOLE_URL=<vite do código novo> node ferramentas/prova-3536-atendimento-cardapio-navegador.mjs
//     (compara com a base; sem base, FALHA. Opt-in no rodar-provas: não entra no `npm run provas`)
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { existsSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const fase = process.env.FASE_3536 === 'antes' ? 'antes' : 'depois'
const raiz = resolve(import.meta.dirname, '../.build/3536')
const pasta = join(raiz, fase)
rmSync(pasta, { recursive: true, force: true })
mkdirSync(pasta, { recursive: true })

// Hora fixa: "há 2 min", novidade e janela de 24 h iguais nas duas fases.
const AGORA = new Date('2026-11-30T14:00:00-03:00')
const antesDeAgora = (min) => new Date(AGORA.getTime() - min * 60000).toISOString()
const usuario = '22222222-2222-4222-8222-222222222222'
const foto = (nome) => `https://api.exemplo.test/files/cardapios/prova/${nome}.svg`
const prato = (id, nome, extra) => ({ id, nome, disponivel: true, estoqueAtual: 9, linha: 'paraServir', ...extra })
const CARDAPIO = {
  itens: [
    prato('lasanha-600', 'Lasanha Bolonhesa Clássica 600 g', { pesoExibicao: '600 g', precoCentavos: 3800, categoria: 'Lasanhas', linha: 'prepararEmCasa', imagemUrl: foto('lasanha') }),
    prato('lasanha-1200', 'Lasanha Bolonhesa Clássica 1,2 kg', { pesoExibicao: '1,2 kg', precoCentavos: 6900, categoria: 'Lasanhas', linha: 'prepararEmCasa', imagemUrl: foto('lasanha') }),
    prato('nhoque', 'Nhoque ao pesto', { pesoExibicao: '500 g', precoCentavos: 3800, categoria: 'Massas', imagemUrl: foto('nhoque'), descricao: 'Nhoque de batata.', novidadeAte: '2026-12-15' }),
    prato('caldo', 'Caldo de abóbora', { pesoExibicao: '450 ml', precoCentavos: 1900, categoria: 'Caldos', estoqueAtual: 0 }),
    prato('pudim', 'Pudim de leite', { pesoExibicao: '200 g', precoCentavos: 1400, categoria: 'Doces', disponivel: false, imagemUrl: foto('quebrada') }),
    prato('pao', 'Pão de queijo', { pesoExibicao: '10 un', precoCentavos: 2200, estoqueAtual: 2, linha: 'prepararEmCasa' }),
  ],
  porcoes: {
    nhoque: [
      { id: 'peq', rotulo: 'Pequena', preco: 24, peso: '300 g', disponivel: true, padrao: false },
      { id: 'gde', rotulo: 'Grande', preco: 38, peso: '500 g', disponivel: true, padrao: true },
      { id: 'fam', rotulo: 'Família', preco: 62, peso: '1 kg', disponivel: false, padrao: false },
    ],
  },
}
const CORES = { lasanha: '#8a3b12', nhoque: '#3d6b35' }
const conversa = { id: 'conv', contatoNome: 'Maria Souza', contatoIdExterno: '5511987650000', clienteId: 'cliente', vinculoRevisao: 1, canal: 'WhatsApp',
  situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', ultimaMensagemEm: antesDeAgora(2), ultimaMensagemEntradaEm: antesDeAgora(2), naoLidas: 0 }

const browser = await chromium.launch({ headless: true })
const erros = [], escritas = [], fotosEnviadas = []

async function abrir(largura, altura) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ usuario, expiraEm }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm,
    empresa: { id: 'empresa', nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { usuario, expiraEm: AGORA.getTime() + 3600000 })
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    const arquivo = path.match(/^\/api\/public\/cardapio\/fotos\/prova\/(\w+)\.svg$/)?.[1]
    if (arquivo) return CORES[arquivo]
      ? route.fulfill({ contentType: 'image/svg+xml', body: `<svg xmlns="http://www.w3.org/2000/svg" width="160" height="160"><rect width="160" height="160" fill="${CORES[arquivo]}"/></svg>` })
      : route.fulfill({ status: 404, body: '' })
    if (req.method() !== 'GET') {
      if (path.endsWith('/simulacao')) return route.fulfill({ status: 409, json: { error: { code: 'SEM_SIMULACAO', message: 'Simulação fora desta prova' } } })
      if (path.endsWith('/imagem-cardapio')) {
        fotosEnviadas.push(req.postDataJSON())
        return ok({ id: 'm-foto', direcao: 'Saida', status: 'Enviada', autor: 'Dona de teste', enviadaEm: AGORA.toISOString(), tipoConteudo: 'Imagem', texto: 'foto' })
      }
      if (!path.endsWith('/marcar-lida')) escritas.push(`${req.method()} ${path}`)
      return ok(null)
    }
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true, editarCardapio: true, atenderConversas: true, verPedidos: true } })
    if (path === '/api/atendimento/conversas') return ok([conversa])
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok(CARDAPIO)
    if (path === '/api/atendimento/comanda/cardapio/nhoque') return ok({ id: 'nhoque', nome: 'Nhoque ao pesto', ingredientes: 'batata, farinha, manjericão', alergenos: 'Contém trigo', tempoPreparoMinutos: 20 })
    if (path.endsWith('/mensagens')) return ok([{ id: 'm1', direcao: 'Entrada', status: 'Recebida', autor: 'Maria Souza', enviadaEm: antesDeAgora(2), tipoConteudo: 'Texto', texto: 'Oi, quero pedir' }])
    if (path.endsWith('/pedido')) return ok(null)
    if (path.endsWith('/estornos-manuais')) return ok({ pagamentos: [], estornos: [] })
    if (path.endsWith('/dossie')) return ok({ cliente: { id: 'cliente', nome: 'Maria Souza', telefone: '+5511987650000' }, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(15000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.clock.setFixedTime(AGORA)
  await page.goto(`${origem}/#/m/atendimento/balcao`)
  await page.getByRole('button', { name: /^Todas/ }).click({ timeout: 45000 })
  await page.getByRole('button', { name: /^Maria/ }).first().click()
  await page.getByRole('button', { name: 'Adicionar itens', exact: true }).first().click()
  const painel = page.getByRole('complementary', { name: 'Cardápio de hoje' })
  await painel.getByRole('heading', { name: 'Lasanha Bolonhesa Clássica' }).waitFor()
  return { contexto, page, painel }
}

// DOM do painel com os atributos em ordem alfabética: a ordem dos props no JSX não é diferença de tela.
const serializar = (raizDoDom) => {
  const ler = (no, nivel) => {
    if (no.nodeType === 3) return no.textContent.trim() ? `${'  '.repeat(nivel)}"${no.textContent}"\n` : ''
    if (no.nodeType !== 1) return ''
    const atributos = [...no.attributes].map((a) => `${a.name}="${a.value}"`).sort().join(' ')
    return `${'  '.repeat(nivel)}<${no.tagName.toLowerCase()} ${atributos}>\n${[...no.childNodes].map((f) => ler(f, nivel + 1)).join('')}`
  }
  return ler(raizDoDom, 0)
}

async function registrar(page, painel, nome) {
  await estabilizar(page, nome)
  await page.mouse.move(0, 0)
  await page.evaluate(async () => {
    await document.fonts.ready
    await Promise.all([...document.images].map((img) => img.decode().catch(() => {})))
  })
  await page.waitForTimeout(900)
  writeFileSync(join(pasta, `${nome}.dom.txt`), await painel.evaluate(serializar))
  await painel.screenshot({ animations: 'disabled', path: join(pasta, `${nome}.png`) })
  await page.screenshot({ animations: 'disabled', path: join(pasta, `${nome}-tela.png`) })
}

try {
  for (const [largura, altura] of [[1920, 1080], [1440, 900]]) {
    const { contexto, page, painel } = await abrir(largura, altura)
    const busca = painel.getByRole('searchbox', { name: 'Buscar no cardápio' })
    assert.equal(await busca.evaluate((el) => el === document.activeElement), true, 'o foco abre na busca')
    await registrar(page, painel, `${largura}-1-aberto`)
    await page.setViewportSize({ width: largura, height: 3200 })
    await registrar(page, painel, `${largura}-2-lista-inteira`)
    await page.setViewportSize({ width: largura, height: altura })

    const categorias = await painel.getByRole('heading', { level: 3 }).allInnerTexts()
    assert.deepEqual(categorias.map((t) => t.replace(/\s+/g, ' ').trim()), ['Lasanhas 2', 'Massas 1', 'Caldos 1', 'Doces 1', 'Outros 1'], 'categorias na ordem da API, Outros no fim')
    const linha = (nome) => painel.getByRole('button', { name: new RegExp(`^${nome}`) }).first()
    const porcoes = painel.getByRole('list', { name: 'Porções de Nhoque ao pesto' })
    assert.match(await porcoes.innerText(), /Pequena[\s\S]*24,00[\s\S]*Grande[\s\S]*padrão[\s\S]*38,00[\s\S]*Família[\s\S]*esgotada[\s\S]*62,00/)
    assert.equal(await porcoes.getByRole('button', { name: /^Família/ }).isDisabled(), true, 'porção esgotada não soma')
    assert.match(await linha('Caldo de abóbora').innerText(), /Esgotado hoje/)
    assert.equal(await linha('Caldo de abóbora').isDisabled(), false, 'esgotado continua vendendo')
    assert.equal(await linha('Pudim de leite').isDisabled(), true, 'fora do dia não soma')
    await painel.getByText(/(tirou do dia|Fora do dia)\..*[Oo]fereça: /).waitFor()
    await painel.getByText(/^Sem saldo, mas ainda vende\. No lugar dele: /).waitFor()
    assert.match(await linha('Pão de queijo').innerText(), /Novidade|2 porções/)
    assert.equal(await linha('Nhoque ao pesto').locator('img').first().getAttribute('src'), '/api/public/cardapio/fotos/prova/nhoque.svg')
    assert.match(await linha('Caldo de abóbora').locator('img').first().getAttribute('src'), /^data:image\/svg/)
    assert.equal(await linha('Pão de queijo').getAttribute('aria-roledescription'), 'draggable', 'no Atendimento o prato arrasta')
    assert.equal(await painel.locator('[aria-label="Somar Pão de queijo no pedido, ou arrastar até o pedido"]').count(), 1)

    await painel.getByRole('button', { name: 'Ingredientes e detalhes' }).first().waitFor()
    const cartaoNhoque = painel.locator('li').filter({ has: page.getByRole('list', { name: 'Porções de Nhoque ao pesto' }) }).last()
    await cartaoNhoque.getByRole('button', { name: 'Ingredientes e detalhes' }).click()
    await painel.getByText('batata, farinha, manjericão').waitFor()
    await painel.getByRole('button', { name: 'Editar prato e fotos' }).waitFor()
    await cartaoNhoque.scrollIntoViewIfNeeded()
    await registrar(page, painel, `${largura}-3-detalhes`)
    await cartaoNhoque.getByRole('button', { name: 'Ingredientes e detalhes' }).click()

    await busca.fill('lasanha 600')
    assert.equal(await painel.getByRole('button', { name: /^Lasanha Bolonhesa Clássica 600 g/ }).count(), 1, '"lasanha 600" acha só a de 600 g')
    assert.equal(await painel.getByRole('button', { name: /1,2 kg/ }).count(), 0)
    await registrar(page, painel, `${largura}-4-busca`)
    await busca.fill('xyz')
    await painel.getByText('Nada com “xyz” no cardápio de hoje.').waitFor()
    await busca.fill('')

    await linha('Pão de queijo').click()
    await porcoes.getByRole('button', { name: /^Grande/ }).click()
    await painel.getByRole('button', { name: 'Somar Lasanha Bolonhesa Clássica 600 g no pedido' }).click()
    await painel.getByRole('button', { name: 'Tirar uma unidade de Pão de queijo' }).waitFor()
    assert.equal(await painel.getByText('1 no pedido', { exact: true }).count(), 3, 'cada toque soma na conversa aberta')
    await registrar(page, painel, `${largura}-5-no-pedido`)

    const origemDoArrasto = linha('Caldo de abóbora')
    await origemDoArrasto.scrollIntoViewIfNeeded()
    const de = await origemDoArrasto.boundingBox()
    // Arrasto do prato (seção 9): solto sobre a coluna da direita, o "closestCenter" o leva ao pedido da conversa aberta.
    const ate = { x: largura - 360, y: 200, width: 300 }
    await page.mouse.move(de.x + 40, de.y + 20)
    await page.mouse.down()
    await page.mouse.move(de.x + 60, de.y + 30, { steps: 5 })
    await page.mouse.move(ate.x + ate.width / 2, Math.min(Math.max(ate.y + 60, 80), altura - 80), { steps: 12 })
    await page.waitForTimeout(500)
    await page.screenshot({ animations: 'disabled', path: join(pasta, `${largura}-6-arrastando-tela.png`) })
    await page.mouse.up()
    await painel.getByRole('button', { name: 'Tirar uma unidade de Caldo de abóbora' }).waitFor()

    await painel.getByRole('button', { name: 'Tirar uma unidade de Pão de queijo' }).click()
    await painel.getByRole('button', { name: 'Tirar uma unidade de Nhoque ao pesto Grande' }).click()
    assert.equal(await painel.getByText('1 no pedido', { exact: true }).count(), 2, 'o "−" tira da conversa aberta')
    await painel.getByRole('button', { name: /Ver itens do pedido/ }).click()
    await registrar(page, painel, `${largura}-7-rodape`)

    const antes = fotosEnviadas.length
    await painel.getByRole('button', { name: 'Enviar a foto de Lasanha Bolonhesa Clássica 600 g ao cliente' }).click()
    await painel.getByRole('button', { name: 'Foto de Lasanha Bolonhesa Clássica 600 g enviada' }).waitFor()
    assert.equal(fotosEnviadas.length, antes + 1)
    assert.match(JSON.stringify(fotosEnviadas.at(-1)), /lasanha-600/)

    await painel.getByRole('button', { name: 'Gerir o dia' }).click()
    await painel.getByRole('button', { name: 'Incluir item novo' }).waitFor()
    await page.waitForTimeout(1600)
    await registrar(page, painel, `${largura}-8-gerir`)
    await painel.getByRole('button', { name: 'Anotar no pedido' }).click()
    await contexto.close()

    console.log(`ok    Atendimento a ${largura}: estados conferidos`)
  }
  assert.deepEqual(erros, [], 'erros de página')
  // O Assistente pede sugestão sozinho ao abrir a conversa: não é escrita do cardápio.
  assert.deepEqual(escritas.filter((e) => !e.endsWith('/sugestao')), [], 'nenhuma escrita além de simulação, foto e marcar-lida')

  // Tolerância explícita e estreita, medida na referência antes: até 37 pixels por foto com variação máxima de
  // 3 de 255 (antisserrilhado). Fora disso, é diferença de tela.
  const TOLERANCIA = { pixelsPorFoto: 37, variacao: 3 }
  // Ids que o useId do React põe no DOM: mudam entre builds sem mudar a tela, então saem antes da comparação.
  const IDS_DO_REACT = /«[^»]*»|:r[0-9a-z]+:|_r_[0-9a-z]+_/g
  const base = join(raiz, 'antes')
  if (fase === 'antes') console.log(`prova-3536-atendimento: base gravada em ${pasta}`)
  else {
    // Sem base a comparação não existe: a prova não pode dar verde sem comparar nada.
    assert.ok(existsSync(base), 'sem base em .build/3536/antes: grave-a com FASE_3536=antes no código antigo antes de comparar')
    const arquivos = readdirSync(base).sort()
    assert.deepEqual(readdirSync(pasta).sort(), arquivos, 'os mesmos estados nas duas fases')
    const pagina = await browser.newPage()
    const diferencas = []
    for (const nome of arquivos) {
      const [a, b] = [readFileSync(join(base, nome)), readFileSync(join(pasta, nome))]
      if (a.equals(b)) continue
      if (!nome.endsWith('.png')) {
        const [textoAntes, textoDepois] = [a, b].map((buffer) => buffer.toString('utf8').replace(IDS_DO_REACT, 'ID'))
        if (textoAntes !== textoDepois) diferencas.push(`${nome}: DOM diferente depois de normalizar os ids do useId`)
        continue
      }
      const medida = await pagina.evaluate(async ({ urls, variacao }) => {
        const [x, y] = await Promise.all(urls.map(async (url) => {
          const img = new Image()
          img.src = url
          await img.decode()
          const tela = new OffscreenCanvas(img.width, img.height).getContext('2d')
          tela.drawImage(img, 0, 0)
          return tela.getImageData(0, 0, img.width, img.height)
        }))
        if (x.width !== y.width || x.height !== y.height) return null
        let qualquer = 0, acima = 0, maior = 0
        for (let i = 0; i < x.data.length; i += 4) {
          let delta = 0
          for (let c = 0; c < 4; c += 1) delta = Math.max(delta, Math.abs(x.data[i + c] - y.data[i + c]))
          if (delta > 0) qualquer += 1
          if (delta > variacao) acima += 1
          maior = Math.max(maior, delta)
        }
        return { qualquer, acima, maior }
      }, { urls: [a, b].map((buffer) => `data:image/png;base64,${buffer.toString('base64')}`), variacao: TOLERANCIA.variacao })
      if (medida === null) { diferencas.push(`${nome}: tamanho diferente`); continue }
      console.log(`  ${nome}: ${medida.qualquer} pixels com diferença (máx ${medida.maior} de 255), ${medida.acima} acima de ${TOLERANCIA.variacao}`)
      if (medida.acima > TOLERANCIA.pixelsPorFoto) diferencas.push(`${nome}: ${medida.acima} pixels acima da tolerância (limite ${TOLERANCIA.pixelsPorFoto})`)
    }
    assert.deepEqual(diferencas, [], 'o Atendimento ficou igual ao de antes, dentro da tolerância')
    console.log(`prova-3536-atendimento: ${arquivos.length} estados comparados com o de antes (fotos com tolerância, DOM do painel sem ids do useId)`)
  }
} finally {
  await browser.close()
}

// Captura determinística: o arrasto rola a lista por tempo (autoScroll do dnd-kit), e transição ou cursor
// em andamento mudam pixels entre duas rodadas do mesmo código.
async function estabilizar(pagina, nome) {
  await pagina.addStyleTag({ content: "*,*::before,*::after{transition:none!important;caret-color:transparent!important;scroll-behavior:auto!important}" })
  if (/-[78]-/.test(nome)) await pagina.evaluate(() => document.querySelectorAll("*").forEach((e) => { if (e.scrollTop) e.scrollTop = 0 }))
  await pagina.evaluate(() => Promise.all([...document.images].map((i) => i.decode().catch(() => {}))))
  await pagina.waitForTimeout(400)
}
