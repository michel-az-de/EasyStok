// #4219: a alergia dita em outra conversa chega à faixa da conversa aberta, com o dia. Console real no modo API, HTTP simulado, nas
// três larguras: o que aparece na tela, o que é lido do EasyStok e o que acontece quando a leitura falha ou chega tarde.
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner (rodar-provas.mjs). SO=<trecho do nome> roda só os itens que casam.
import assert from 'node:assert/strict'
import { abrirFilaInteira } from './apoio-fila.mjs'
import { item, rodar, texto } from './apoio-telas-api.mjs'

const AGORA = Date.parse('2027-01-05T15:00:00-03:00')
const NATAL = Date.parse('2026-12-22T20:00:00-03:00')
const LONGE = { largura: 1280, altura: 800 }, LARGO = { largura: 1440, altura: 900 }, CELULAR = { largura: 390, altura: 844 }
const instante = (ms) => new Date(ms).toISOString()
// Uma fala por minuto, a última em `ate`; "> " é da loja.
const falas = (id, textos, ate) => textos.map((linha, i) => ({
  id: `${id}-${i}`, direcao: linha.startsWith('> ') ? 'Saida' : 'Entrada', texto: linha.replace(/^> /, ''), enviadaEm: instante(ate - (textos.length - 1 - i) * 60000),
  tipoConteudo: 'Texto', autor: linha.startsWith('> ') ? 'Pessoa de teste' : 'Cliente', status: linha.startsWith('> ') ? 'Entregue' : undefined, externoId: `${id}-${i}`,
}))
const conversa = (id, textos, { ate = AGORA - 120000, ...extra } = {}) => ({
  mensagens: falas(id, textos, ate),
  resumo: {
    id, canal: 'WhatsApp', contatoNome: 'Ana Exemplo', contatoIdExterno: '5511980000001', clienteId: null, temPedido: null, situacao: 'Assumida',
    assumidaPorUsuarioId: 'pessoa-exemplo', assumidaPorNome: 'Pessoa de teste', naoLidas: 0, dentroDaJanela: true, origem: null, aguardaResposta: true,
    ultimaMensagemEm: instante(ate), ultimaMensagemEntradaEm: instante(ate), iniciadaEm: instante(ate - textos.length * 60000), ultimaMensagemTexto: textos.at(-1), numeroComanda: 61, ...extra,
  },
})
const encerrada = (id, textos, extra = {}) => conversa(id, textos, { ate: NATAL, situacao: 'Encerrada', dentroDaJanela: false, aguardaResposta: false, ...extra })
const BIA = { contatoNome: 'Bia Exemplo', contatoIdExterno: '5511980000002' }
const HOJE = 'Oi, e aí?'
const DITA = 'Sem camarão (dito em 22/12): confira os ingredientes'

// `antes(id, chamada)` roda antes da resposta de cada leitura de mensagens; devolver { status } troca a resposta.
function api(conversas, antes = () => null) {
  const rotas = {
    'GET /api/atendimento/conversas': () => ({ json: { data: conversas.map((c) => c.resumo), meta: { total: conversas.length, totalCount: conversas.length, page: 1, limit: 100 } } }),
    'GET /api/atendimento/expediente': { horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' },
    'POST /api/atendimento/ia/resposta': () => ({ status: 204 }),
  }
  for (const { resumo: { id }, mensagens } of conversas) {
    const base = `GET /api/atendimento/conversas/${id}`
    rotas[`POST /api/atendimento/conversas/${id}/marcar-lida`] = {}
    rotas[`${base}/pedido`] = () => ({ json: { data: null } })
    rotas[`${base}/rascunho-assistente`] = () => ({ json: { data: null } })
    rotas[`${base}/dossie`] = { cliente: null, enderecos: [], totalPedidos: 0, notas: [], tags: [] }
    rotas[`${base}/mensagens`] = async (chamada) => {
      const troca = await antes(id, chamada)
      if (troca) return { status: troca.status, json: { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor' } } }
      const limite = Math.min(Number(chamada.busca.get('limite') ?? 50), 200), corte = Date.parse(chamada.busca.get('antesDe') ?? '') || Infinity
      return { json: { data: mensagens.filter((m) => Date.parse(m.enviadaEm) < corte).slice(-limite) } }
    }
  }
  return rotas
}
const leituras = (pedidos, id) => pedidos.filter((p) => p.caminho === `/api/atendimento/conversas/${id}/mensagens`)
const faixa = (pagina) => pagina.locator('[data-aviso-conversa]')
const linhas = async (pagina) => Promise.all((await faixa(pagina).all()).map(texto))
async function abrirConversa(pagina, id) {
  await abrirFilaInteira(pagina)
  await pagina.locator(`button[data-conversa-id="${id}"]`).click()
}
async function ate(condicao, oQue) {
  for (let i = 0; i < 100; i += 1) {
    if (await condicao()) return
    await new Promise((resolve) => { setTimeout(resolve, 100) })
  }
  assert.fail(oQue)
}
const mostra = (pagina, esperado) => ate(async () => JSON.stringify(await linhas(pagina)) === JSON.stringify(esperado), `faixa deveria ter ${JSON.stringify(esperado)}`)
  .catch(async (erro) => { throw new Error(`${erro.message}, tem ${JSON.stringify(await linhas(pagina))}`) })
const tela = (abrir, conversas, { tamanho = LONGE, antes } = {}) => abrir('#/m/atendimento/balcao', { rotas: api(conversas, antes), agora: AGORA, ...tamanho })

for (const tamanho of [LONGE, LARGO, CELULAR]) {
  item(`${tamanho.largura}: a alergia da conversa encerrada aparece com o dia, em vermelho, inteira e acima das mensagens`, async ({ abrir, foto }) => {
    const { pagina } = await tela(abrir, [conversa('hoje', [HOJE]), encerrada('natal', ['Tenho alergia a camarão', '> Anotado!'])], { tamanho })
    await abrirConversa(pagina, 'hoje')
    await mostra(pagina, [DITA])
    await foto(pagina)
    const medida = await faixa(pagina).evaluate((no) => {
      const caixa = no.getBoundingClientRect(), estilo = getComputedStyle(no), vermelho = document.createElement('i')
      vermelho.style.color = 'var(--erro)'
      no.append(vermelho)
      const cor = getComputedStyle(vermelho).color
      vermelho.remove()
      const icone = no.querySelector('svg').getBoundingClientRect(), frase = document.createRange()
      frase.selectNodeContents(no.lastChild)
      const letras = frase.getBoundingClientRect()
      return { icone: icone.right <= letras.left && Math.abs((icone.top + icone.bottom) - (letras.top + letras.bottom)) <= 4, cortado: no.scrollWidth > no.clientWidth || caixa.right > innerWidth || caixa.left < 0, base: caixa.bottom, vermelho: estilo.color === cor }
    })
    assert.deepEqual({ cortado: medida.cortado, vermelho: medida.vermelho, icone: medida.icone }, { cortado: false, vermelho: true, icone: true }, 'inteira, em vermelho e com o ícone na linha da frase')
    const fala = pagina.getByText(HOJE, { exact: true }).last()
    assert.ok(medida.base <= (await fala.boundingBox()).y, 'a faixa fica acima das mensagens')
    assert.equal(await pagina.getByText('> Anotado!').or(pagina.getByText('Anotado!', { exact: true })).filter({ visible: true }).count(), tamanho === CELULAR ? 0 : 1, 'a conversa antiga só está na lista')
  })

  item(`${tamanho.largura}: com reclamação aparecem as duas linhas, a alergia em cima`, async ({ abrir, foto }) => {
    const { pagina } = await tela(abrir, [conversa('hoje', ['Tenho alergia a camarão', '> Anotado!', 'ok', 'obrigada', 'até já', 'A comida veio estragada'])], { tamanho })
    await abrirConversa(pagina, 'hoje')
    await ate(async () => (await faixa(pagina).count()) === 2, 'duas linhas na faixa')
    const [primeira, segunda] = await linhas(pagina)
    await foto(pagina)
    assert.equal(primeira, 'Sem camarão: confira os ingredientes')
    assert.match(segunda, /reclamou do pedido/)
    const [cima, baixo] = await Promise.all([0, 1].map((i) => faixa(pagina).nth(i).boundingBox()))
    assert.ok(cima.y + cima.height <= baixo.y, 'uma embaixo da outra')
  })
}

item('a dica da linha traz a frase da cliente com a hora', async ({ abrir }) => {
  const { pagina } = await tela(abrir, [conversa('hoje', [HOJE]), encerrada('natal', ['Oi! Tenho alergia a camarão. Pode tirar?'])])
  await abrirConversa(pagina, 'hoje')
  await mostra(pagina, [DITA])
  await faixa(pagina).hover()
  await pagina.getByText('“Oi! Tenho alergia a camarão. Pode tirar?” (22/12/2026, 20:00)').first().waitFor()
})

item('lê cada conversa da pessoa uma vez, pelo contato ou pelo cadastro, e não lê a de outra pessoa', async ({ abrir }) => {
  const site = encerrada('site', ['Sou alérgica a ovo'], { canal: 'ChatSite', contatoIdExterno: 'visita-1', clienteId: 'cli-ana', ate: NATAL - 3 * 86400000 })
  const { pagina, pedidos } = await tela(abrir, [
    conversa('hoje', [HOJE], { clienteId: 'cli-ana' }), encerrada('natal', ['Tenho alergia a camarão']), site,
    encerrada('bia', ['Tenho alergia a amendoim'], BIA), encerrada('mesmo-numero-no-site', ['Tenho alergia a soja'], { canal: 'ChatSite' }),
  ])
  await abrirConversa(pagina, 'hoje')
  await mostra(pagina, [DITA, 'Sem ovo (dito em 19/12): confira os ingredientes'])
  const voltas = leituras(pedidos, 'hoje').length
  await ate(async () => { await pagina.clock.fastForward(5000); return leituras(pedidos, 'hoje').length >= voltas + 3 }, 'mais voltas da sincronização')
  assert.deepEqual(['natal', 'site', 'bia', 'mesmo-numero-no-site'].map((id) => leituras(pedidos, id).length), [1, 1, 0, 0])
  assert.equal(leituras(pedidos, 'natal')[0].busca.get('limite'), '200')
  await mostra(pagina, [DITA, 'Sem ovo (dito em 19/12): confira os ingredientes'])
  await abrirConversa(pagina, 'bia')
  await mostra(pagina, [])
  await abrirConversa(pagina, 'hoje')
  await mostra(pagina, [DITA, 'Sem ovo (dito em 19/12): confira os ingredientes'])
  assert.deepEqual(['natal', 'site'].map((id) => leituras(pedidos, id).length), [1, 1], 'ao voltar, nada é lido de novo')
  // Só a que mudou é lida de novo.
  site.mensagens.push(...falas('site-hoje', ['Também tenho alergia a soja'], AGORA - 60000))
  site.resumo.ultimaMensagemEm = instante(AGORA - 60000)
  await mostra(pagina, ['Sem soja (dito em 05/01): confira os ingredientes', DITA, 'Sem ovo (dito em 19/12): confira os ingredientes'])
  assert.deepEqual(['natal', 'site'].map((id) => leituras(pedidos, id).length), [1, 2])
})

item('número em revisão também traz a alergia da conversa anterior', async ({ abrir }) => {
  const { pagina } = await tela(abrir, [conversa('hoje', [HOJE], { vinculoEmRevisao: true }), encerrada('natal', ['Tenho alergia a camarão'], { clienteId: 'cli-antigo' })])
  await abrirConversa(pagina, 'hoje')
  await mostra(pagina, [DITA])
})

item('cadastro que chega depois traz as conversas dele sem reabrir a tela', async ({ abrir }) => {
  const hoje = conversa('hoje', [HOJE])
  const { pagina } = await tela(abrir, [hoje, encerrada('site', ['Tenho alergia a camarão'], { canal: 'ChatSite', contatoIdExterno: 'visita-1', clienteId: 'cli-ana' })])
  await abrirConversa(pagina, 'hoje')
  await pagina.getByText(HOJE, { exact: true }).last().waitFor()
  assert.deepEqual(await linhas(pagina), [])
  hoje.resumo.clienteId = 'cli-ana'
  await mostra(pagina, [DITA])
})

item('conversa longa: a alergia do começo é lida para trás, na encerrada e na de hoje', async ({ abrir }) => {
  const resto = Array.from({ length: 259 }, (_, i) => `mensagem ${i + 2}`)
  const { pagina, pedidos } = await tela(abrir, [conversa('hoje', ['Tenho alergia a ovo', ...resto]), encerrada('natal', ['Tenho alergia a camarão', ...resto], { ate: NATAL })])
  await abrirConversa(pagina, 'hoje')
  await mostra(pagina, ['Sem ovo: confira os ingredientes', DITA])
  assert.deepEqual(leituras(pedidos, 'natal').map((p) => Boolean(p.busca.get('antesDe'))), [false, true])
  assert.equal(await pagina.getByText('Tenho alergia a ovo', { exact: true }).count(), 0, 'o fio continua com as últimas 100')
})

const LONGA = (n, sobre = '') => Array.from({ length: n }, (_, i) => (i % 2 ? `> resposta da loja ${i}${sobre}` : `fala da cliente ${i}${sobre}`))
item('alergia dita com a conversa já longa continua depois de mais cem mensagens', async ({ abrir }) => {
  const hoje = conversa('hoje', LONGA(120), { ate: AGORA - 5 * 3600000 })
  const { pagina, pedidos } = await tela(abrir, [hoje])
  const inteiras = () => leituras(pedidos, 'hoje').filter((p) => p.busca.get('limite') === '200' && !p.busca.get('antesDe')).length
  const chega = (id, textos, em) => {
    hoje.mensagens.push(...falas(id, textos, em))
    Object.assign(hoje.resumo, { ultimaMensagemEm: instante(em), ultimaMensagemEntradaEm: instante(em) })
  }
  await abrirConversa(pagina, 'hoje')
  await ate(() => inteiras() === 1, 'leitura da própria conversa')
  chega('dita', ['Tenho alergia a camarão'], AGORA - 4 * 3600000)
  await mostra(pagina, ['Sem camarão: confira os ingredientes'])
  assert.equal(inteiras(), 1, 'a mensagem nova já está na tela, não pede leitura')
  chega('depois', LONGA(100, ' de depois'), AGORA - 3600000)
  await pagina.getByText('resposta da loja 99 de depois', { exact: true }).last().waitFor()
  await ate(() => inteiras() === 2, 'a conversa lida de novo')
  await pagina.waitForTimeout(700)
  assert.deepEqual(await linhas(pagina), ['Sem camarão: confira os ingredientes'])
  assert.equal(inteiras(), 2, 'lida de novo uma vez só')
})

item('duas alergias fora da lista, ditas em dias diferentes, aparecem as duas', async ({ abrir }) => {
  const { pagina } = await tela(abrir, [conversa('hoje', [HOJE]), encerrada('a', ['Framboesa me dá alergia']), encerrada('b', ['Amora me dá alergia'], { ate: NATAL - 10 * 86400000 })])
  await abrirConversa(pagina, 'hoje')
  await mostra(pagina, ['Dito em 22/12: “Framboesa me dá alergia”. Confira os ingredientes', 'Dito em 12/12: “Amora me dá alergia”. Confira os ingredientes'])
})

for (const tamanho of [LONGE, CELULAR]) {
  item(`${tamanho.largura}: a última mensagem continua à vista quando a faixa chega`, async ({ abrir }) => {
    let soltar
    const presa = new Promise((resolve) => { soltar = resolve })
    const { pagina } = await tela(abrir, [conversa('hoje', [...LONGA(40), HOJE]), encerrada('natal', ['Tenho alergia a camarão'])],
      { tamanho, antes: async (id) => { if (id === 'natal') await presa; return null } })
    const fora = () => pagina.getByText(HOJE, { exact: true }).last().evaluate((no) => {
      let area = no.parentElement
      while (!(/auto|scroll/.test(getComputedStyle(area).overflowY) && area.scrollHeight > area.clientHeight + 1)) area = area.parentElement
      return Math.round(area.scrollHeight - area.scrollTop - area.clientHeight)
    })
    await abrirConversa(pagina, 'hoje')
    await ate(async () => (await fora()) <= 2, 'a conversa abre no fim')
    soltar()
    await mostra(pagina, [DITA])
    await ate(async () => (await fora()) <= 2, 'a conversa segue no fim com a faixa')
  })
}

item('leitura sem resposta estoura o prazo e é repetida', async ({ abrir }) => {
  let primeira = true
  const { pagina, pedidos } = await tela(abrir, [conversa('hoje', [HOJE]), encerrada('natal', ['Tenho alergia a camarão'])],
    { antes: (id) => { if (id === 'natal' && primeira) { primeira = false; return new Promise(() => {}) } return null } })
  // O relógio da prova não move o prazo da chamada: os 20 s viram 2 até a leitura presa sair.
  await pagina.evaluate(() => { window.prazo = AbortSignal.timeout; AbortSignal.timeout = (ms) => window.prazo.call(AbortSignal, ms === 20000 ? 2000 : ms) })
  await abrirConversa(pagina, 'hoje')
  await ate(() => leituras(pedidos, 'natal').length === 1, 'primeira leitura')
  await pagina.evaluate(() => { AbortSignal.timeout = window.prazo })
  await ate(async () => { await pagina.waitForTimeout(900); await pagina.clock.fastForward(61000); return leituras(pedidos, 'natal').length === 2 }, 'a leitura presa é repetida')
  await mostra(pagina, [DITA])
})

item('leitura que falha tenta de novo em um minuto, sem aviso de erro na tela', async ({ abrir }) => {
  let falhas = 1
  const { pagina, pedidos } = await tela(abrir, [conversa('hoje', [HOJE]), encerrada('natal', ['Tenho alergia a camarão'])],
    { antes: (id) => (id === 'natal' && falhas-- > 0 ? { status: 500 } : null) })
  await abrirConversa(pagina, 'hoje')
  await ate(() => leituras(pedidos, 'natal').length === 1, 'primeira leitura')
  await pagina.waitForTimeout(500)
  assert.deepEqual(await linhas(pagina), [])
  assert.doesNotMatch(await pagina.locator('body').innerText(), /Erro interno|não carreg/i)
  await pagina.clock.fastForward(61000)
  await mostra(pagina, [DITA])
  assert.equal(leituras(pedidos, 'natal').length, 2)
})

item('resposta que chega depois da troca de conversa não aparece na de outra pessoa', async ({ abrir }) => {
  let soltar
  const presa = new Promise((resolve) => { soltar = resolve })
  let primeira = true
  const { pagina, pedidos } = await tela(abrir, [conversa('hoje', [HOJE]), conversa('bia', ['Boa tarde'], BIA), encerrada('natal', ['Tenho alergia a camarão'])],
    { antes: async (id) => { if (id === 'natal' && primeira) { primeira = false; await presa } return null } })
  await abrirConversa(pagina, 'hoje')
  await ate(() => leituras(pedidos, 'natal').length === 1, 'leitura presa')
  await pagina.locator('button[data-conversa-id="bia"]').click()
  await pagina.getByText('Boa tarde', { exact: true }).last().waitFor()
  soltar()
  await pagina.waitForTimeout(700)
  assert.deepEqual(await linhas(pagina), [])
  await pagina.locator('button[data-conversa-id="hoje"]').click()
  await mostra(pagina, [DITA])
  // Com a alergia da Ana já lida, a troca para a Bia não mostra nem por um instante.
  await pagina.evaluate(() => {
    window.vistas = []
    new MutationObserver(() => window.vistas.push([document.querySelector('[data-cabecalho-conversa]')?.innerText ?? '', document.querySelectorAll('[data-aviso-conversa]').length]))
      .observe(document.body, { childList: true, subtree: true, characterData: true })
  })
  await pagina.locator('button[data-conversa-id="bia"]').click()
  await pagina.getByText('Boa tarde', { exact: true }).last().waitFor()
  assert.deepEqual((await pagina.evaluate(() => window.vistas)).filter(([nome, n]) => nome.includes('Bia') && n > 0), [])
})

await rodar()
