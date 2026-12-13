// #3435: Mesa do dia no Início. Radar da casa (pedidos abertos de dias anteriores, com a data de corte no dia da
// loja) e Assistente da casa (pergunta só no clique, com um retrato de contagens e nunca dado de cliente).
// Domínio em Node, primeira vista renderizada (HTML estático, como a prova-premium-hall) e console real com a API
// interceptada por context.route. PLAYWRIGHT_MODULE aponta o Playwright; CONSOLE_URL aponta o Vite em modo API.
//   node ferramentas/rodar-provas.mjs mesa-do-dia
import assert from 'node:assert/strict'
import { createRequire, registerHooks } from 'node:module'
import { mkdirSync, readdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { transformWithOxc } from 'vite'
const require = createRequire(import.meta.url)

// Os .jsx são compilados com o transformador do Vite; CSS vira proxy de nomes e a fonte de dados é a API.
const raiz = fileURLToPath(new URL('../src/', import.meta.url))
const jsx = new Map(await Promise.all(readdirSync(raiz, { recursive: true }).filter((n) => n.endsWith('.jsx')).map(async (nome) => {
  const arquivo = join(raiz, nome)
  const codigo = readFileSync(arquivo, 'utf8').replaceAll('import.meta.env', '({ DEV: false })')
  return [pathToFileURL(arquivo).href, (await transformWithOxc(codigo, arquivo, { jsx: { runtime: 'automatic' } })).code]
})))
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      for (const ext of ['.js', '.jsx']) { try { return proximo(spec + ext, contexto) } catch { /* próximo formato */ } }
    }
    return proximo(spec, contexto)
  },
  load(url, contexto, proximo) {
    if (jsx.has(url)) return { format: 'module', source: jsx.get(url), shortCircuit: true }
    if (url.endsWith('.css')) return { format: 'module', source: 'export default new Proxy({}, { get: (_, p) => String(p) })', shortCircuit: true }
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', source: 'export const FONTE_API=true;export const API_BASE="";', shortCircuit: true }
    // Só o JSON do console: o `require` do Playwright também passa por aqui e precisa do JSON cru.
    if (url.endsWith('.json') && !url.includes('/node_modules/')) return { format: 'module', source: 'export default ' + readFileSync(new URL(url), 'utf8'), shortCircuit: true }
    return proximo(url, contexto)
  },
})

const {
  STATUS_ABERTOS, SUGESTOES_DA_CASA, LIMITE_PERGUNTA_DA_CASA, LIMITE_PEDIDO_DA_CASA,
  consultaDePedidosParados, itensDoRadar, mensagemDaIa, ontemNaLoja, perguntaDaCasa, retratoDoDia,
} = await import('../src/dominio/radarDoHall.js')
const { indicadoresDoHall } = await import('../src/dominio/pulsoDoHall.js')

// --- Domínio ----------------------------------------------------------------------------------------------------
const NOME = 'Maria Souza'
const TELEFONE = '+5511987654321'
{
  // 22h de 28/11 em São Paulo já é 01h de 29/11 no UTC: "ontem" continua sendo 27/11, o dia anterior da loja.
  assert.equal(ontemNaLoja(Date.parse('2026-11-29T01:00:00Z')), '2026-11-27')
  assert.equal(ontemNaLoja(Date.parse('2026-11-28T12:00:00Z')), '2026-11-27')
  // Meia-noite de SP (03h UTC) vira o dia: ontem passa a ser 28/11.
  assert.equal(ontemNaLoja(Date.parse('2026-11-29T03:00:00Z')), '2026-11-28')
  assert.equal(ontemNaLoja(Date.parse('2026-03-01T02:30:00Z')), '2026-02-27')
  const consulta = consultaDePedidosParados(Date.parse('2026-11-29T01:00:00Z'))
  assert.deepEqual(consulta, {
    page: 1, pageSize: 1, status: STATUS_ABERTOS.join(','), entregaAte: '2026-11-27', sort: 'entrega', order: 'asc',
  })
  assert.ok(!('ate' in consulta), 'o corte é pela entrega (agendada ou criação), não pela criação')
  assert.deepEqual([...STATUS_ABERTOS], ['aguardando_pagamento', 'aguardando_aprovacao_baba', 'aguardando', 'aprovado_baba', 'preparando', 'pronto', 'saiu_para_entrega'])
  console.log('ok domínio: ontem é o dia anterior da loja (22h de SP) e a consulta usa entregaAte')
}
{
  assert.deepEqual(itensDoRadar({ parados: undefined }), { estado: 'carregando', itens: [] })
  assert.deepEqual(itensDoRadar({ parados: { estado: 'carregando' } }), { estado: 'carregando', itens: [] })
  assert.deepEqual(itensDoRadar({ parados: { estado: 'ok', dados: { total: 0, maisAntigoEm: null } } }), { estado: 'calmo', itens: [] })
  // Leitura que falhou não vira número, nem o da leitura anterior.
  assert.deepEqual(itensDoRadar({ parados: { estado: 'erro', dados: { total: 7 } } }), { estado: 'falhou', itens: [] })
  // A releitura depois de uma falha guarda o `dados` velho (usePulsoDoHall); o radar mostra o esqueleto, não o 7.
  assert.deepEqual(itensDoRadar({ parados: { estado: 'carregando', dados: { total: 7 }, erro: 'falhou' } }), { estado: 'carregando', itens: [] })
  const { estado, itens } = itensDoRadar({ parados: { estado: 'ok', dados: { total: 4, maisAntigoEm: '2026-11-25T13:00:00Z' } } })
  assert.equal(estado, 'pronto')
  assert.equal(itens.length, 1)
  assert.equal(itens[0].numero, 4)
  // #3457: o aviso leva à lista de Pedidos já filtrada no mesmo recorte.
  assert.equal(itens[0].href, '#/m/cadastros/pedidos/abertos-de-dias-anteriores')
  assert.equal(itens[0].acao, 'Ver na lista de Pedidos')
  assert.doesNotMatch(itens[0].apoio, /Confira em Pedidos/)
  assert.match(itens[0].frase, /^pedidos abertos de dias anteriores$/)
  assert.match(itens[0].apoio, /25\/11/)
  assert.match(itensDoRadar({ parados: { estado: 'ok', dados: { total: 1, maisAntigoEm: null } } }).itens[0].frase, /^pedido aberto/)
  console.log('ok domínio: radar com sinal, calmo, carregando e falha (sem chute)')
}
{
  // #3457: o link do radar abre Pedidos no mesmo recorte. A régua das situações é uma só e a data não vai na URL.
  const pedidosCadastro = await import('../src/dominio/pedidosCadastro.js')
  const { rotaDaHash } = await import('../src/dominio/rota.js')
  const { consultaDePedidos, consultaDoResumo, hashDoRecorteDePedidos, recorteDaHash, rotuloDoRecorte, rotuloDaSituacao, ENTREGAS_PEDIDO, SITUACOES_PEDIDO, SITUACAO_EM_ABERTO } = pedidosCadastro
  assert.equal(pedidosCadastro.STATUS_ABERTOS, STATUS_ABERTOS, 'o radar e a lista usam a mesma lista de situações abertas')
  const hash = hashDoRecorteDePedidos('abertos-de-dias-anteriores')
  assert.equal(hash, '#/m/cadastros/pedidos/abertos-de-dias-anteriores')
  assert.deepEqual(rotaDaHash(hash, { fonteApi: true }), { tipo: 'modulo', modulo: 'cadastros', tela: 'pedidos', aba: 'cadastros-pedidos' })
  const recorte = recorteDaHash(hash)
  assert.deepEqual(recorte, { busca: '', pagina: 1, situacao: STATUS_ABERTOS.join(','), periodo: 'tudo', entrega: 'ate-ontem', ordem: 'entrega', posicao: 0 })
  for (const outra of ['#/m/cadastros/pedidos', '#/m/cadastros/pedidos/', '#/m/cadastros/pedidos/qualquer', '#/m/cadastros/clientes/abertos-de-dias-anteriores', '', null]) {
    assert.equal(recorteDaHash(outra), null, `${outra} não é recorte`)
  }
  // Mesma contagem: as mesmas situações e o mesmo corte do radar, sem outro filtro, às 22h de SP (01h UTC).
  const agora = Date.parse('2026-11-29T01:00:00Z')
  const lista = consultaDePedidos(recorte, agora)
  const radar = consultaDePedidosParados(agora)
  assert.equal(lista.status, radar.status)
  assert.equal(lista.entregaAte, radar.entregaAte)
  assert.equal(lista.entregaAte, '2026-11-27')
  for (const campo of ['search', 'desde', 'ate', 'entregaDesde']) assert.ok(!(campo in lista), `${campo} não entra no recorte`)
  assert.equal(`${lista.sort}:${lista.order}`, 'entrega:asc')
  // A faixa mede o recorte sem a situação e diz qual é.
  const resumo = consultaDoResumo(recorte, agora)
  assert.equal(resumo.entregaAte, '2026-11-27')
  assert.ok(!('status' in resumo))
  assert.equal(rotuloDoRecorte(recorte), 'Em todo o período · entrega até ontem')
  assert.deepEqual(ENTREGAS_PEDIDO.find((e) => e.valor === 'ate-ontem'), { valor: 'ate-ontem', rotulo: 'Até ontem' })
  // "Em aberto" é opção do filtro, não rótulo de linha: cada pedido segue com a situação dele.
  assert.deepEqual(SITUACAO_EM_ABERTO, { valor: STATUS_ABERTOS.join(','), rotulo: 'Em aberto' })
  assert.equal(SITUACOES_PEDIDO.some((s) => s.valor === SITUACAO_EM_ABERTO.valor), false)
  for (const status of STATUS_ABERTOS) assert.notEqual(rotuloDaSituacao(status), 'Em aberto', status)
  console.log('ok domínio: o link do radar abre Pedidos no mesmo recorte (status e entregaAte iguais, sem outro filtro)')
}
{
  // #3457 (nit da #3443): o retrato diz o estado do caixa e não chama leitura parcial de número fechado.
  const caixa = (dados) => indicadoresDoHall({ financeiro: { estado: 'ok', dados: { saldoEsperado: 300, saldoInicial: 300, linhasExtras: [], ...dados } } }, ['financeiro'])
  assert.match(retratoDoDia(caixa({ aberto: true, fechado: false }), null, 0), /Dinheiro na gaveta: [^\n]*\. Dinheiro na gaveta agora\./)
  assert.match(retratoDoDia(caixa({ aberto: true, fechado: true }), null, 0), /Dinheiro na gaveta: [^\n]*\. Caixa fechado hoje\./)
  assert.match(retratoDoDia(caixa({ aberto: false, fechado: false }), null, 0), /Dinheiro na gaveta: [^\n]*\. Caixa do dia ainda não aberto\./)
  assert.match(retratoDoDia(caixa({ aberto: true, fechado: false, esquecidoAberto: true }), null, 0), /Dinheiro na gaveta: [^\n]*\. Caixa de outro dia ainda aberto\./)
  assert.match(retratoDoDia(indicadoresDoHall({ financeiro: { estado: 'erro', erro: 'x' } }, ['financeiro']), null, 0), /Dinheiro na gaveta: sem leitura agora\.$/m)
  const pedidos = (parcial, itens) => indicadoresDoHall({ pedidos: { estado: 'ok', dados: { parcial, itens } } }, ['entregas'])
  assert.match(retratoDoDia(pedidos(true, [{ id: 'p', status: 'pronto' }]), null, 0), /Pedidos prontos para sair: pelo menos 1 \(leitura parcial\)\./)
  assert.match(retratoDoDia(pedidos(true, []), null, 0), /Pedidos prontos para sair: sem leitura completa agora\./)
  assert.match(retratoDoDia(pedidos(false, []), null, 0), /Pedidos prontos para sair: 0\./)
  console.log('ok domínio: retrato com os 4 estados do caixa e leitura parcial marcada')
}
{
  // Fontes com nome e telefone de cliente: o retrato leva só contagens.
  const fontes = {
    atendimento: { estado: 'ok', dados: { parcial: false, itens: [
      { id: 'c1', situacao: 'Assumida', aguardaResposta: true, clienteNome: NOME, telefone: TELEFONE },
      { id: 'c2', situacao: 'Automatica', aguardaResposta: true, clienteNome: 'Outra Pessoa' },
    ] } },
    pedidos: { estado: 'ok', dados: { parcial: false, itens: [{ id: 'p1', status: 'aguardando', clienteNome: NOME, clienteTelefone: TELEFONE }, { id: 'p2', status: 'pronto' }] } },
    financeiro: { estado: 'erro', erro: 'falhou' },
  }
  const indicadores = indicadoresDoHall(fontes, ['atendimento', 'cozinha', 'entregas', 'financeiro'])
  const radar = itensDoRadar({ parados: { estado: 'ok', dados: { total: 4, maisAntigoEm: '2026-11-25T13:00:00Z', clienteNome: NOME, clienteTelefone: TELEFONE } } })
  const retrato = retratoDoDia(indicadores, radar, Date.parse('2026-11-29T01:00:00Z'))
  assert.doesNotMatch(retrato, /Maria|Souza|Outra Pessoa|98765|5511|c1|p1/)
  assert.match(retrato, /28\/11\/2026/)
  assert.match(retrato, /Pedidos abertos de dias anteriores: 4\./)
  assert.match(retrato, /Dinheiro na gaveta: sem leitura agora\./)
  assert.match(retrato, /Pedidos prontos para sair: 1\./)
  assert.doesNotMatch(retratoDoDia(indicadores, null, Date.now()), /dias anteriores/, 'sem acesso ao radar, o retrato não fala dele')
  assert.match(retratoDoDia([], { estado: 'falhou', itens: [] }, Date.now()), /dias anteriores: sem leitura agora/)

  const pergunta = perguntaDaCasa('  O que faço primeiro?  ', retrato)
  assert.ok(pergunta.startsWith('Retrato da loja agora (somente leitura):\n'))
  assert.ok(pergunta.endsWith('\n\nPedido da dona: O que faço primeiro?'))
  // Teto do backend (2000): o pedido da dona fica inteiro (até 400) e o retrato é que encurta.
  const longo = 'x'.repeat(LIMITE_PEDIDO_DA_CASA + 50)
  const cheia = perguntaDaCasa(longo, 'linha de retrato\n'.repeat(400))
  assert.ok(cheia.length <= LIMITE_PERGUNTA_DA_CASA, `${cheia.length} caracteres`)
  assert.equal(LIMITE_PERGUNTA_DA_CASA, 2000)
  assert.ok(cheia.endsWith(`Pedido da dona: ${'x'.repeat(LIMITE_PEDIDO_DA_CASA)}`))
  assert.equal(perguntaDaCasa('   ', retrato), null, 'pedido vazio não vira pergunta')
  console.log('ok domínio: retrato só com contagens e pergunta até 2000 caracteres')
}
{
  const indisponivel = mensagemDaIa({ status: 503, message: 'Assistente indisponível: configure Anthropic:Enabled=true e Anthropic:ApiKey no servidor.' })
  assert.doesNotMatch(indisponivel, /Anthropic|ApiKey|Enabled/)
  assert.match(indisponivel, /cota do mês/)
  assert.match(mensagemDaIa({ status: 429 }), /Espere um minuto/)
  assert.match(mensagemDaIa({ status: 0, code: 'SEM_CONEXAO' }, { demorou: true }), /demorou/)
  assert.equal(mensagemDaIa({ status: 400, message: 'A pergunta não pode passar de 2000 caracteres.' }), 'A pergunta não pode passar de 2000 caracteres.')
  assert.equal(mensagemDaIa({ status: 500, message: 'NullReferenceException at AssistenteDonaUseCase' }), 'A IA não respondeu. Tente de novo.')
  assert.equal(mensagemDaIa({ status: 404, message: 'Cannot POST /api/atendimento/assistente' }), 'A IA não respondeu. Tente de novo.')
  assert.equal(mensagemDaIa({ status: 0, code: 'SEM_CONEXAO', message: 'Sem conexão com o EasyStok.' }), 'Sem conexão com o EasyStok.')
  assert.equal(mensagemDaIa({ status: 401, code: 'CONTA_REVALIDADA', message: 'Sua conta foi reconectada. Tente essa ação novamente.' }), 'Sua conta foi reconectada. Tente essa ação novamente.')
  assert.equal(mensagemDaIa(new Error('O Assistente não respondeu. Tente de novo.')), 'A IA não respondeu. Tente de novo.', 'erro sem status vira a frase da casa')
  assert.equal(mensagemDaIa(new TypeError('x.texto is undefined')), 'A IA não respondeu. Tente de novo.')
  assert.deepEqual(SUGESTOES_DA_CASA.map((s) => s.rotulo), ['Resuma meu dia', 'O que faço primeiro?', 'Convite para quem sumiu'])
  for (const s of SUGESTOES_DA_CASA) assert.ok(s.pedido.length <= LIMITE_PEDIDO_DA_CASA)
  console.log('ok domínio: erros legíveis (503 sem chave ou cota, 429) e as 3 sugestões')
}

// --- Primeira vista renderizada -----------------------------------------------------------------------------------
{
  const { createElement: h } = await import('react')
  const { renderToStaticMarkup } = await import('react-dom/server')
  const { MesaDoDia } = await import('../src/features/hall/MesaDoDia.jsx')
  const { HallDeModulos } = await import('../src/features/hall/HallDeModulos.jsx')
  const { ContextoAcessoModulos } = await import('../src/aplicacao/acessoModulos.jsx')
  globalThis.document ??= { documentElement: { dataset: { theme: 'light' } } }
  const fontes = { parados: { estado: 'ok', dados: { total: 4, maisAntigoEm: '2026-11-25T13:00:00Z' } } }
  const mesa = renderToStaticMarkup(h(MesaDoDia, { fontes, idsDoPulso: [], verPedidos: true, assistente: true, movimentos: true, aoTentarDeNovo: () => {} }))
  const controles = (mesa.match(/<(a|button|input|summary|select|textarea)[\s>]/g) ?? []).length
  assert.ok(controles <= 3, `${controles} controles na primeira vista da Mesa (teto 3)`)
  assert.equal(controles, 1, 'só o link do radar (a Mesa não tem mais assistente)')
  assert.match(mesa, /<a [^>]*href="#\/m\/cadastros\/pedidos\/abertos-de-dias-anteriores"/)
  assert.match(mesa, /4<\/strong> pedidos abertos de dias anteriores/)
  assert.doesNotMatch(mesa, /Atualizado às|Peça algo à casa/)
  assert.equal(renderToStaticMarkup(h(MesaDoDia, { fontes, idsDoPulso: [], verPedidos: false, assistente: false })), '', 'sem sinal de pedidos, a Mesa some')
  const semRadar = renderToStaticMarkup(h(MesaDoDia, { fontes, idsDoPulso: [], verPedidos: false, assistente: true }))
  assert.doesNotMatch(semRadar, /merece atenção|cadastros\/pedidos/)
  const demonstracao = renderToStaticMarkup(h(ContextoAcessoModulos.Provider, { value: { permite: () => true, acoes: { verPedidos: true }, aoSair: () => {} } },
    h(HallDeModulos, { fonteApi: false, sessao: null, agora: Date.parse('2026-10-14T18:00:00Z') })))
  assert.doesNotMatch(demonstracao, /Mesa do dia|Assistente da casa/, 'no modo demonstração a Mesa não existe (nem leitura)')
  const fonteHall = readFileSync(new URL('../src/features/hall/HallDeModulos.jsx', import.meta.url), 'utf8')
  assert.match(fonteHall, /usePulsoDoHall\(\{\s*ativo: fonteApi,/, 'o leitor do radar mora no ciclo do Pulso, que só liga com a API')
  console.log('ok vista: Mesa soma 1 controle na primeira vista (link do radar) e some sem API')
}

// --- Navegador ----------------------------------------------------------------------------------------------------
if (!process.env.CONSOLE_URL) {
  console.log('--  prova de navegador pulada: defina CONSOLE_URL (o rodar-provas.mjs sobe o Vite) e PLAYWRIGHT_MODULE')
  process.exit(0)
}
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL
const evidencias = process.env.EVIDENCIAS_UX ?? 'builds/prova-mesa-do-dia'
mkdirSync(evidencias, { recursive: true })
const catalogo = ['cardapio', 'producao', 'atendimento', 'cozinha', 'financeiro', 'campanhas', 'configuracoes', 'entregas', 'cadastros']
const empresa = '11111111-1111-4111-8111-111111111111'
const usuario = '22222222-2222-4222-8222-222222222222'
const RESPOSTA = 'Comece pelos 4 pedidos abertos de dias anteriores: confira se já saíram e dê baixa.\nDepois responda as conversas que esperam.'
const browser = await chromium.launch({ headless: true })
const erros = []
let ultimaPagina

async function abrir({ largura = 1440, altura = 900, tema = 'light', acoes = { verPedidos: true } } = {}) {
  const context = await browser.newContext({ viewport: { width: largura, height: altura }, colorScheme: tema, reducedMotion: 'no-preference' })
  const estado = { pedidos: 'sinais', assistente: 'ok', soltar: null, chamadas: [], escritas: [] }
  await context.addInitScript(({ empresa, usuario }) => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000, empresa: { id: empresa }, usuario: { id: usuario, nome: 'Dona da casa' } }))
  }, { empresa, usuario })
  await context.route('**/api/**', async (route) => {
    const request = route.request()
    const url = new URL(request.url())
    if (!url.pathname.startsWith('/api/')) return route.continue()
    const metodo = request.method()
    estado.chamadas.push({ path: url.pathname, metodo, busca: Object.fromEntries(url.searchParams) })
    const ok = (data) => route.fulfill({ json: { data } })
    if (metodo !== 'GET') {
      estado.escritas.push({ path: url.pathname, corpo: request.postDataJSON() })
      assert.equal(url.pathname, '/api/atendimento/assistente', `escrita fora do Assistente: ${metodo} ${url.pathname}`)
      if (estado.assistente === 'lento') await new Promise((resolve) => { estado.soltar = resolve })
      if (estado.assistente === '429') return route.fulfill({ status: 429, json: { error: { code: 'RATE_LIMIT', message: 'Too Many Requests' } } }).catch(() => {})
      if (estado.assistente === '503') return route.fulfill({ status: 503, json: { error: { code: 'ASSISTENTE_INDISPONIVEL', message: 'Assistente indisponível: configure Anthropic:Enabled=true e Anthropic:ApiKey no servidor.' } } }).catch(() => {})
      return ok({ resposta: RESPOSTA, acoes: [] }).catch(() => {})
    }
    if (url.pathname === '/api/auth/me/modulos') return route.fulfill({ json: { data: { modulos: catalogo.map((id) => ({ id, liberado: true })), acoes } } })
    if (url.pathname === '/api/pedidos') {
      if (estado.pedidos === 'falha') return route.fulfill({ status: 503, json: { error: { message: 'Leitura indisponível na prova' } } })
      if (estado.pedidos === 'vazio') return route.fulfill({ json: { data: [], meta: { totalCount: 0 } } })
      // #3457: o total do radar (4) só volta para o recorte exato (situações abertas e entrega até ontem, sem outro
      // filtro). Qualquer outra consulta recebe 9: a lista com filtro errado não bate com o radar por acaso.
      const p = url.searchParams
      const recorte = p.get('status') === STATUS_ABERTOS.join(',') && p.get('entregaAte') === ontemNaLoja(Date.now())
        && !['search', 'desde', 'ate', 'entregaDesde'].some((campo) => p.has(campo))
      // Sem agenda, a data do mais antigo é a da criação (a régua `AgendadoParaEm ?? CriadoEm` da API).
      const velho = estado.pedidos === 'semAgenda'
        ? { id: 'p-velho', numeroDoDia: 7, criadoEm: '2026-11-20T13:00:00Z', status: 'aguardando', clienteNome: NOME, clienteTelefone: TELEFONE, total: 50 }
        : { id: 'p-velho', numeroDoDia: 7, criadoEm: '2026-11-10T13:00:00Z', agendadoParaEm: '2026-11-25T13:00:00Z', status: 'preparando', clienteNome: NOME, clienteTelefone: TELEFONE, total: 50 }
      return route.fulfill({ json: { data: [velho], meta: { totalCount: recorte ? 4 : 9 } } })
    }
    if (url.pathname === '/api/pedidos/resumo') return route.fulfill({ json: { data: { pedidos: 12, vendido: 600, aReceber: { valor: 0, pedidos: 0 }, cancelados: { valor: 0, pedidos: 0 }, aguardandoPagamento: 0, aguardandoAprovacao: 0 } } })
    if (url.pathname === '/api/atendimento/conversas') return ok([{ id: 'h1', situacao: 'Assumida', aguardaResposta: true, clienteNome: NOME }])
    if (url.pathname === '/api/kds/pedidos') return ok([{ id: 'a', status: 'aguardando' }, { id: 'b', status: 'pronto' }])
    if (url.pathname === '/api/caixa/dia') return ok({ saldoEsperado: 300, saldoInicial: 300, aberto: true, fechado: false, linhasExtras: [] })
    if (url.pathname === '/api/atendimento/configuracao') return ok({})
    return ok([])
  })
  const page = await context.newPage()
  ultimaPagina = page
  page.on('pageerror', (erro) => { erros.push(erro.message); console.error('Erro de página:', erro.message) })
  await page.goto(origem + '/#/')
  await page.getByRole('heading', { level: 1 }).waitFor()
  return { context, page, estado, mesa: page.getByRole('region', { name: 'Mesa do dia' }) }
}
const foto = async (page, nome, inteira = false) => {
  // A foto espera a revelação da resposta terminar: a evidência mostra o estado final, não o meio do movimento.
  await page.evaluate(async () => { await document.fonts.ready; await Promise.all(document.getAnimations().map((a) => a.finished.catch(() => {}))); await new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))) })
  await page.screenshot({ path: join(evidencias, nome + '.png'), fullPage: inteira })
}
const aviso = (mesa, numero = 4) => mesa.getByRole('listitem').filter({ hasText: new RegExp(`${numero} pedidos abertos de dias anteriores`) })
const controlesDa = (local) => local.locator('a, button, input, select, textarea, summary').count()
const semRolagemLateral = (page) => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)

try {
  {
    const { context, page, estado, mesa } = await abrir()
    const linha = aviso(mesa)
    await linha.waitFor()
    // Valor: o número do radar é o meta.totalCount da mesma consulta.
    const consulta = estado.chamadas.find((c) => c.path === '/api/pedidos')
    assert.equal(consulta.busca.entregaAte, ontemNaLoja(Date.now()))
    assert.equal(consulta.busca.ate, undefined)
    assert.equal(consulta.busca.status, STATUS_ABERTOS.join(','))
    assert.equal(consulta.busca.pageSize, '1')
    // A data do mais antigo é a da entrega (25/11), a mesma régua da contagem, não a da criação (10/11).
    assert.equal(`${consulta.busca.sort}:${consulta.busca.order}`, 'entrega:asc')
    assert.equal(consulta.busca.empresaId, empresa)
    assert.match(await linha.innerText(), /25\/11/)
    assert.equal(await controlesDa(mesa), 1, 'primeira vista: só o link do radar')
    // Teto de 20 da prova-premium-hall medido com o radar aceso: o Início inteiro (topo e conteúdo), sem o trilho
    // (igual em toda rota) e sem a faixa de atalhos do celular, só o que aparece.
    const nomesNoInicio = await page.evaluate(() => {
      const hall = document.querySelector('h1').closest('main').parentElement
      return [...hall.querySelectorAll('a, button, input, select, textarea, summary')]
        .filter((el) => !el.closest('nav[aria-label="Navegação"], nav[aria-label="Atalhos dos módulos"]') && el.getClientRects().length > 0)
        .map((el) => (el.getAttribute('aria-label') || el.textContent || el.tagName).trim().slice(0, 40))
    })
    const noInicio = nomesNoInicio.length
    assert.ok(noInicio <= 20, `${noInicio} controles no Início com o radar aceso (teto 20): ${nomesNoInicio.join(' | ')}`)
    // #3457: a vaga do link veio do botão Respostas automáticas do rodapé, que repetia o item do trilho.
    assert.equal(nomesNoInicio.filter((nome) => nome.startsWith('Respostas automáticas')).length, 0, 'o rodapé do Início não repete o trilho')
    assert.equal(await page.getByText(/Atualizado às/).count(), 0)
    assert.equal(estado.escritas.length, 0, 'a Mesa não escreve nada')
    assert.ok(await semRolagemLateral(page))
    await page.evaluate(() => { document.querySelector('main').parentElement.scrollTop = 0; window.scrollTo(0, 0) })
    await foto(page, 'mesa-1440-claro', true)

    await context.close()
    console.log(`ok navegador: radar = totalCount, 1 controle na Mesa e ${noInicio} no Início`)
  }
  {
    // #3457: o link do radar abre Pedidos no mesmo recorte e a lista conta o mesmo número que o radar.
    const { context, page, estado, mesa } = await abrir()
    const pedidos = page.getByRole('region', { name: 'Pedidos' })
    const rodape = pedidos.getByRole('status')
    // A lista lembra busca e filtros (#2478): o link não herda a busca que ficou da visita anterior.
    await page.evaluate(() => { location.hash = '#/m/cadastros/pedidos' })
    await pedidos.getByRole('searchbox', { name: 'Buscar pedido' }).fill('Maria')
    await rodape.filter({ hasText: /^9 pedidos$/ }).waitFor()
    await page.evaluate(() => { location.hash = '#/' })
    const link = aviso(mesa).getByRole('link')
    await link.waitFor()
    assert.equal(await link.getAttribute('href'), '#/m/cadastros/pedidos/abertos-de-dias-anteriores')
    assert.match(await link.innerText(), /Ver na lista de Pedidos/)
    const desde = estado.chamadas.length
    await link.click()
    await rodape.filter({ hasText: /^4 pedidos$/ }).waitFor()
    await page.waitForFunction(() => location.hash === '#/m/cadastros/pedidos')
    assert.equal(await pedidos.getByRole('searchbox', { name: 'Buscar pedido' }).inputValue(), '')
    assert.equal(await pedidos.getByRole('combobox', { name: 'Situação' }).inputValue(), 'Em aberto')
    assert.equal(await pedidos.getByRole('combobox', { name: 'Entrega' }).inputValue(), 'Até ontem')
    assert.equal(await pedidos.getByRole('combobox', { name: 'Feito em' }).inputValue(), 'Qualquer data')
    assert.equal(await pedidos.getByRole('combobox', { name: 'Ordem' }).inputValue(), 'Entrega (mais cedo)')
    await pedidos.getByText(/entrega até ontem/).first().waitFor()
    // Toda leitura da lista depois do clique já é o recorte: nenhuma sai com a busca ou o filtro que sobraram.
    const daLista = estado.chamadas.slice(desde).filter((c) => c.path === '/api/pedidos' && c.busca.sinais === 'true')
    assert.ok(daLista.length >= 1, 'a lista leu os pedidos')
    for (const { busca } of daLista) {
      assert.equal(busca.status, STATUS_ABERTOS.join(','))
      assert.equal(busca.entregaAte, ontemNaLoja(Date.now()))
      assert.equal(`${busca.sort}:${busca.order}`, 'entrega:asc')
      for (const campo of ['search', 'desde', 'ate', 'entregaDesde']) assert.equal(busca[campo], undefined, `${campo} fora do recorte`)
    }
    await foto(page, 'pedidos-pelo-radar')
    // O recorte fica guardado como um filtro escolhido à mão: o atalho Pedidos volta à mesma lista.
    await page.evaluate(() => { location.hash = '#/' })
    await aviso(mesa).waitFor()
    await page.evaluate(() => { location.hash = '#/m/cadastros/pedidos' })
    await rodape.filter({ hasText: /^4 pedidos$/ }).waitFor()
    assert.equal(await pedidos.getByRole('combobox', { name: 'Situação' }).inputValue(), 'Em aberto')
    // Com Pedidos já aberta (favorito ou URL colada), a hash do recorte troca o filtro da tela sem remontar a lista.
    const buscaDaLista = pedidos.getByRole('searchbox', { name: 'Buscar pedido' })
    await buscaDaLista.fill('Maria')
    await rodape.filter({ hasText: /^9 pedidos$/ }).waitFor()
    await buscaDaLista.evaluate((el) => { el.dataset.prova = 'mesma' })
    await page.evaluate(() => { location.hash = '#/m/cadastros/pedidos/abertos-de-dias-anteriores' })
    await rodape.filter({ hasText: /^4 pedidos$/ }).waitFor()
    await page.waitForFunction(() => location.hash === '#/m/cadastros/pedidos')
    assert.equal(await buscaDaLista.inputValue(), '', 'a hash do recorte limpa a busca')
    assert.equal(await buscaDaLista.getAttribute('data-prova'), 'mesma', 'a lista não remontou: quem aplicou foi o hashchange')
    await context.close()
    console.log(`ok navegador: o link do radar abre Pedidos com 4 pedidos, o mesmo número do radar (${daLista.length} leituras, todas no recorte)`)
  }
  {
    const { context, page, mesa } = await abrir({ tema: 'dark' })
    await aviso(mesa).waitFor()
    await foto(page, 'mesa-1440-escuro', true)
    await context.close()
  }
  {
    // Dobra em 1366x768: a Mesa começa visível na primeira tela.
    const { context, page, mesa } = await abrir({ largura: 1366, altura: 768 })
    await aviso(mesa).waitFor()
    const caixa = await mesa.boundingBox()
    assert.ok(caixa.y < 768, `a Mesa começa em ${Math.round(caixa.y)} px (dobra em 768)`)
    await foto(page, 'mesa-1366')
    await context.close()
    console.log(`ok navegador: 1366x768 com a Mesa em ${Math.round(caixa.y)} px`)
  }
  {
    const { context, page, mesa } = await abrir({ largura: 390, altura: 844 })
    await aviso(mesa).waitFor()
    assert.ok(await semRolagemLateral(page), 'sem rolagem lateral a 390 px')
    const doLink = await aviso(mesa).getByRole('link').boundingBox()
    assert.ok(doLink.height >= 44, `link do radar com ${doLink.height} px`)
    await foto(page, 'mesa-390', true)
    await context.close()
  }
  {
    const { context, page, estado, mesa } = await abrir()
    estado.pedidos = 'vazio'
    await page.reload()
    await mesa.getByText('Nada ficou de dias anteriores.').waitFor()
    assert.equal(await controlesDa(mesa), 0)
    await foto(page, 'mesa-radar-vazio', true)
    estado.pedidos = 'falha'
    await page.reload()
    await mesa.getByText('O radar não carregou.').waitFor()
    assert.equal(await mesa.getByRole('listitem').filter({ hasText: /pedidos abertos/ }).count(), 0, 'falha não vira número')
    await foto(page, 'mesa-radar-falha', true)
    // A releitura sozinha (volta à janela) é ignorada enquanto a anterior lê (trava do Pulso): repete até o estado chegar.
    const releituraAte = async (alvo) => {
      for (let tentativa = 0; tentativa < 40; tentativa++) {
        await page.evaluate(() => window.dispatchEvent(new Event('focus')))
        if (await alvo.waitFor({ timeout: 500 }).then(() => true, () => false)) return
      }
      throw new Error('a releitura não chegou ao estado esperado')
    }
    const falhou = mesa.getByText('O radar não carregou.')
    // Nada focado: a releitura troca a falha pelo número sem puxar o foco para o radar.
    estado.pedidos = 'sinais'
    await releituraAte(aviso(mesa))
    assert.equal(await page.evaluate(() => document.activeElement === document.body), true, 'sem foco antes, sem foco depois')
    // Foco em Tentar de novo e depois fora dele: a releitura não puxa o foco.
    estado.pedidos = 'falha'
    await releituraAte(falhou)
    await mesa.getByRole('button', { name: 'Tentar de novo' }).focus()
    await page.evaluate(() => document.activeElement?.blur())
    await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))))
    estado.pedidos = 'sinais'
    await releituraAte(aviso(mesa))
    assert.equal(await page.evaluate(() => document.activeElement === document.body), true, 'quem saiu do botão não é puxado para o radar')
    // Foco em Tentar de novo: a releitura sozinha tira o botão e o foco vai para o título do radar.
    estado.pedidos = 'falha'
    await releituraAte(falhou)
    await mesa.getByRole('button', { name: 'Tentar de novo' }).focus()
    estado.pedidos = 'sinais'
    await releituraAte(aviso(mesa))
    assert.equal(await page.evaluate(() => document.activeElement?.textContent), 'O que merece atenção', 'a releitura tira o botão e o foco vai para o título')
    // Clique em Tentar de novo: o foco vai para o título na hora.
    estado.pedidos = 'falha'
    await releituraAte(falhou)
    estado.pedidos = 'sinais'
    await mesa.getByRole('button', { name: 'Tentar de novo' }).click()
    assert.equal(await page.evaluate(() => document.activeElement?.textContent), 'O que merece atenção', 'o foco vai para o título do radar')
    await aviso(mesa).waitFor()
    // #3457: foco no link e depois fora dele: o radar fica calmo e o foco segue no body.
    await aviso(mesa).getByRole('link').focus()
    await page.evaluate(() => document.activeElement?.blur())
    await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))))
    estado.pedidos = 'vazio'
    await releituraAte(mesa.getByText('Nada ficou de dias anteriores.'))
    assert.equal(await page.evaluate(() => document.activeElement === document.body), true, 'quem saiu do link não é puxado para o radar')
    estado.pedidos = 'sinais'
    await releituraAte(aviso(mesa))
    // #3457: o link com foco some na releitura (o radar ficou calmo): o foco vai para o título, não cai no body.
    await aviso(mesa).getByRole('link').focus()
    estado.pedidos = 'vazio'
    await releituraAte(mesa.getByText('Nada ficou de dias anteriores.'))
    assert.equal(await page.evaluate(() => document.activeElement?.textContent), 'O que merece atenção', 'o link some e o foco vai para o título')
    // #3457 (nit da #3443): pedido sem agenda, a data do mais antigo é a da criação (20/11).
    estado.pedidos = 'semAgenda'
    await page.reload()
    await aviso(mesa).waitFor()
    assert.match(await aviso(mesa).innerText(), /O mais antigo é de 20\/11/)
    await context.close()
    console.log('ok navegador: radar vazio (calmo), falha sem número, Tentar de novo, foco do link e pedido sem agenda')
  }
  {
    // Sem o atalho Pedidos (sem verPedidos), nenhuma chamada a /api/pedidos e o radar não aparece.
    const { context, page, estado, mesa } = await abrir({ acoes: {} })
    await page.waitForTimeout(500)
    assert.equal(estado.chamadas.filter((c) => c.path === '/api/pedidos').length, 0, 'sem permissão, não chama')
    assert.equal(await mesa.count(), 0, 'sem o atalho Pedidos, a Mesa some')
    await context.close()
    console.log('ok navegador: sem o atalho Pedidos, o radar não lê nem aparece')
  }
  {
    // Modo demonstração no navegador: o Vite sem VITE_FONTE_DADOS=api. A Mesa não existe e nada novo vai à rede.
    delete process.env.VITE_FONTE_DADOS
    const { createServer } = await import('vite')
    const demo = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), logLevel: 'silent', server: { host: '127.0.0.1', port: 0, strictPort: false } })
    await demo.listen()
    try {
      const context = await browser.newContext({ viewport: { width: 1440, height: 900 } })
      const chamadas = []
      // Só caminhos /api/ (o glob **/api/** pegaria também os módulos do Vite em src/infra/api/).
      await context.route((url) => url.pathname.startsWith('/api/'), (route) => { chamadas.push(new URL(route.request().url()).pathname); return route.fulfill({ json: { data: [] } }) })
      const page = await context.newPage()
      ultimaPagina = page
      // O Vite frio otimiza dependências na primeira carga (#2437).
      await page.goto(demo.resolvedUrls.local[0].replace(/\/$/, '') + '/#/', { waitUntil: 'networkidle', timeout: 120_000 })
      await page.getByRole('heading', { level: 1 }).waitFor({ timeout: 60_000 })
      await page.waitForTimeout(1_500)
      assert.equal(await page.getByRole('region', { name: 'Mesa do dia' }).count(), 0, 'a Mesa não existe na demonstração')
      assert.deepEqual(chamadas.filter((c) => c === '/api/pedidos' || c === '/api/atendimento/assistente'), [], 'nenhuma leitura nem pergunta nova na demonstração')
      await context.close()
      console.log(`ok navegador: demonstração sem Mesa e sem chamada nova (${chamadas.length} chamadas /api no total)`)
    } finally { await demo.close() }
  }
  assert.deepEqual(erros, [], 'erros no console')
  console.log('prova-mesa-do-dia: ok')
} catch (erro) {
  if (erros.length > 0) console.log('erros da página:', erros)
  await ultimaPagina?.screenshot({ path: join(evidencias, 'falha.png') }).catch(() => {})
  throw erro
} finally {
  await browser.close()
}
