// Prova da #4136: o segundo pagamento igual, registrado na conversa logo depois de uma resposta perdida, entra no caixa.
//
// A loja falsa faz o que a API faz com a Idempotency-Key: grava uma vez por chave e, na repetição, devolve a resposta
// guardada com `X-Idempotent-Replay`. A regra provada: cada pagamento leva a sua chave até dar certo; sem resposta, sai um
// reenvio com a mesma chave; se quem repetiu foi a pessoa e nada novo entrou, a tela diz. Nunca dois por um, nem um por dois calado.
//
// Roda com: node ferramentas/prova-4136-pagamento-repetido.mjs
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" }
    return proximo(url, contexto)
  },
})
const relogio = Date.now
let adiantado = 0
Date.now = () => relogio() + adiantado
globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now() + 60000, empresa: { id: 'empresa' } }) }
// A espera antes do reenvio não corre de verdade; as esperas e os prazos pedidos ficam anotados.
const esperas = [], prazos = []
const esperarDeVerdade = globalThis.setTimeout, prazoDeVerdade = AbortSignal.timeout.bind(AbortSignal)
globalThis.setTimeout = (fn, ms = 0, ...resto) => { if (ms >= 1000) esperas.push(ms); return esperarDeVerdade(fn, ms >= 1000 ? 0 : ms, ...resto) }
AbortSignal.timeout = (ms) => { prazos.push(ms); return prazoDeVerdade(ms) }

const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')
const { pedidoDaApi } = await import('../src/infra/api/comandaApi.js')

const NAO_CONFIRMOU = /^Não foi possível confirmar o registro do pagamento/
const JA_ESTAVA = 'O pagamento de R$ 50,00 (Pix) enviado antes já tinha sido registrado. Se este é outro, registre de novo.'
const JA_ESTAVA_NO_ANTERIOR = 'O pagamento de R$ 50,00 (Pix) enviado antes já tinha sido registrado no pedido anterior.'
const semEspacoFixo = (texto) => texto?.replace(/\u00a0/g, ' ') ?? null
const resposta = (data, { status = 200, repetida = false } = {}) => new Response(
  JSON.stringify(status < 300 ? { data } : { error: data }), { status, headers: repetida ? { 'X-Idempotent-Replay': 'true' } : {} })
const RECUSAS = {
  500: [500, { message: 'Falha' }], 401: [401, { message: 'Sessão vencida' }], 429: [429, { message: 'Muitas tentativas' }],
  'em-andamento': [409, { code: 'IDEMPOTENCY_IN_FLIGHT', message: 'em andamento' }],
}

// Falhas das próximas chamadas, na ordem. `pagar`: nao-chegou, sem-resposta (gravou), tarde (grava em `chegar`) ou uma de RECUSAS.
// `ler`: cai, outro e outro-quitado (a conversa passou a outro pedido), nulo. `desfazer`: nao-chegou, sem-resposta. `null` responde direito.
// Cada loja tem os seus pedidos: a dúvida é guardada por pedido e não pode passar de um caso para o outro.
let lojas = 0
function loja({ conversas = ['a'], total = 100, link = false } = {}) {
  const s = { pagar: [], ler: [], desfazer: [], chamadas: [], avisos: [], atrasados: [] }
  const n = lojas += 1
  const guardadas = new Map(), pedidos = new Map()
  let serie = 0
  const cobrancaPorLink = () => ({ cobrancaId: 'c', provedor: 'mercadopago', status: 'Pendente', valor: total, valorPago: 0, linkPagamento: 'https://example.test/pagar' })
  const novo = (id) => ({ pedidoId: id, status: link ? 'aguardando_pagamento' : 'pronto', total, frete: 0, itens: [], pagamentos: [], requerAprovacao: false,
    cobranca: link ? cobrancaPorLink() : null })
  const daConversa = new Map(conversas.map((c) => [c, `pedido-${c}-${n}`]))
  for (const id of daConversa.values()) pedidos.set(id, novo(id))
  const pago = (p) => p.pagamentos.reduce((soma, x) => soma + x.valor, 0)
  const lido = (p) => ({ ...p, pagamentos: [...p.pagamentos], totalPago: pago(p), aReceber: p.total - pago(p) })
  s.gravar = (p, { valor, metodo }, chave = null) => {
    if (chave && guardadas.has(chave)) return
    p.pagamentos.push({ id: `pg-${serie += 1}`, valor, metodo, pagoEm: new Date(Date.now()).toISOString() })
    if (chave) guardadas.set(chave, `${metodo} ${valor}`)
  }
  s.pedido = (c = 'a') => pedidos.get(daConversa.get(c))
  s.gravados = (qual = 'pedido-a') => pedidos.get(`${qual}-${n}`).pagamentos.map((x) => `${x.metodo} ${x.valor}`)
  s.chegar = () => { for (const f of s.atrasados.splice(0)) f() }
  s.criarLink = () => Object.assign(s.pedido(), { status: 'aguardando_pagamento', cobranca: cobrancaPorLink() })
  s.passarAOutroPedido = (c = 'a') => { const id = `novo-${c}-${n}`; daConversa.set(c, id); pedidos.set(id, novo(id)) }
  globalThis.fetch = async (url, o = {}) => {
    const metodo = o.method ?? 'GET', corpo = o.body ? JSON.parse(o.body) : null, chave = o.headers?.['Idempotency-Key'] ?? null
    if (metodo === 'GET') {
      s.chamadas.push({ tipo: 'leitura' })
      const falha = s.ler.shift()
      if (falha === 'cai') throw new TypeError('Failed to fetch')
      if (falha === 'nulo') return resposta(null)
      if (falha?.startsWith('outro')) s.passarAOutroPedido()
      if (falha === 'outro-quitado') s.gravar(s.pedido(), { valor: total, metodo: 'dinheiro' })
      return resposta(lido(s.pedido(conversas.find((c) => url.includes(`/conversas/${c}/`)))))
    }
    const p = [...pedidos.values()].find((x) => url.includes(`/${x.pedidoId}/`))
    if (url.includes('/cobranca/forma')) {
      s.chamadas.push({ tipo: 'forma' })
      Object.assign(p, { status: s.depoisDoLink ?? 'pronto', cobranca: { cobrancaId: 'c2', provedor: 'na_entrega', status: 'Pendente', valor: p.total, valorPago: 0 } })
      return resposta({})
    }
    if (url.includes('/pagamento-manual/desfazer')) {
      s.chamadas.push({ tipo: 'desfazer', id: corpo.pagamentoId })
      const falha = s.desfazer.shift()
      if (falha === 'nao-chegou') throw new TypeError('Failed to fetch')
      p.pagamentos = p.pagamentos.filter((x) => x.id !== (corpo.pagamentoId ?? p.pagamentos.at(-1)?.id))
      if (falha === 'sem-resposta') throw new TypeError('Failed to fetch')
      return resposta({})
    }
    s.chamadas.push({ tipo: 'pagamento', chave, pedidoId: p.pedidoId })
    const falha = s.pagar.shift()
    if (RECUSAS[falha]) return resposta(RECUSAS[falha][1], { status: RECUSAS[falha][0] })
    if (falha === 'nao-chegou') throw new TypeError('Failed to fetch')
    if (falha === 'tarde') { s.atrasados.push(() => s.gravar(p, corpo, chave)); throw new TypeError('Failed to fetch') }
    if (guardadas.has(chave)) {
      if (guardadas.get(chave) !== `${corpo.metodo} ${corpo.valor}`) return resposta({ code: 'IDEMPOTENCY_KEY_REUSED', message: 'Chave usada com outro corpo.' }, { status: 422 })
      if (falha === 'sem-resposta') throw new TypeError('Failed to fetch')
      return resposta({}, { repetida: true })
    }
    if (p.cobranca?.linkPagamento) return resposta({ message: 'O pedido aguarda o pagamento pelo link.' }, { status: 400 })
    if (corpo.valor > p.total - pago(p)) return resposta({ message: 'Valor do pagamento excede o pendente.' }, { status: 400 })
    s.gravar(p, corpo, chave)
    if (falha === 'sem-resposta') throw new TypeError('Failed to fetch')
    return resposta({})
  }
  const estadoRef = { current: { conversas: conversas.map((id) => ({ id, pedido: pedidoDaApi(lido(s.pedido(id))) })) } }
  const despachar = (a) => {
    if (a.tipo === 'aviso-api') s.avisos.push(a.mensagem)
    if (a.tipo === 'fechar-aviso-api') s.avisos.push(null)
    if (a.pedido) estadoRef.current.conversas.find((c) => c.id === a.id).pedido = a.pedido
  }
  let acoes
  s.montar = () => { acoes = criarAcoesComandaApi({}, { estadoRef, despachar }) }
  s.montar()
  s.receber = (valor = 50, metodo = 'pix', c = 'a') => acoes.confirmarPagamento(c, valor, metodo)
  s.desfazerUltimo = (c = 'a') => acoes.desfazerPagamento(c, 'Lançamento incorreto')
  s.sincronizar = (c = 'a') => { estadoRef.current.conversas.find((x) => x.id === c).pedido = pedidoDaApi(lido(s.pedido(c))) }
  s.naTela = (c = 'a') => estadoRef.current.conversas.find((x) => x.id === c).pedido
  s.mostraOPedido = (qual, c = 'a') => s.naTela(c).pedidoId === `${qual}-${n}`
  s.envios = () => s.chamadas.filter((x) => x.tipo === 'pagamento')
  s.chaves = () => s.envios().map((x) => x.chave)
  s.aviso = () => semEspacoFixo(s.avisos.at(-1))
  return s
}

// O pagamento entrou, a resposta se perdeu duas vezes (no envio e no reenvio) e a pessoa fica sem saber.
async function comDuvida(opcoes, falhas = ['sem-resposta', 'sem-resposta']) {
  const s = loja(opcoes)
  s.pagar = [...falhas]
  assert.match((await s.receber()).erro, NAO_CONFIRMOU)
  return s
}
const entrou = (resultado) => { assert.equal(resultado?.erro, undefined, 'o formulário fecha'); assert.equal(resultado?.aviso, undefined, 'sem aviso: entrou agora') }
// Repetiu o que já estava registrado: o formulário fecha (um Enter a mais cobraria de novo), nada entra e a janela recebe o aviso.
async function fechaDizendo(s, texto = JA_ESTAVA, quais = s.gravados()) {
  const repetido = await s.receber()
  assert.equal(repetido?.erro, undefined, 'o formulário fecha')
  assert.equal(semEspacoFixo(repetido?.aviso), texto, 'o aviso volta para a janela aberta')
  assert.equal(s.aviso(), texto, 'e sai na faixa')
  assert.deepEqual(s.gravados(), quais, 'nada novo entrou')
}

let passou = 0
const falhas = []
const confere = async (descricao, fn) => {
  adiantado = 0; esperas.length = 0; prazos.length = 0
  try { await fn(); passou += 1; console.log('ok    ' + descricao) } catch (erro) {
    falhas.push(descricao)
    console.log('FALHA ' + descricao + '\n      ' + String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' | '))
  }
}

await confere('resposta perdida e, em seguida, outro pagamento igual: os dois entram, sem aviso', async () => {
  const s = loja()
  s.pagar = ['sem-resposta']
  entrou(await s.receber())
  assert.equal(s.aviso(), null); assert.equal(s.naTela().totalPagoApi, 50, 'a tela mostra o que entrou')
  entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
  const [um, reenvio, dois] = s.chaves()
  assert.ok(um); assert.equal(reenvio, um, 'o reenvio leva a mesma chave'); assert.notEqual(dois, um, 'é outro recebimento: chave nova')
})

await confere('o reenvio espera 2 s, tem prazo de 10 s e sai uma vez só', async () => {
  const s = await comDuvida({}, ['nao-chegou', 'nao-chegou'])
  assert.equal(s.envios().length, 2); assert.deepEqual(esperas, [2000])
  assert.deepEqual(prazos.slice(0, 2), [30_000, 10_000])
})

await confere('nada é lido antes do envio', async () => {
  const s = loja()
  await s.receber()
  assert.deepEqual(s.chamadas.map((c) => c.tipo), ['pagamento', 'leitura'])
})

await confere('não chegou e o reenvio chega: um lançamento, e o próximo igual é outro', async () => {
  const s = loja()
  s.pagar = ['nao-chegou']
  entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['pix 50'])
  entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('não chegou nenhuma das duas: a repetição leva a mesma chave, grava uma vez e não inventa aviso', async () => {
  const s = await comDuvida({}, ['nao-chegou', 'nao-chegou'])
  assert.match(s.aviso(), NAO_CONFIRMOU, 'o aviso fica na tela'); assert.deepEqual(s.gravados(), [])
  entrou(await s.receber())
  assert.equal(s.aviso(), null); assert.deepEqual(s.gravados(), ['pix 50'])
  const [um, reenvio, repeticao] = s.chaves()
  assert.equal(reenvio, um); assert.equal(repeticao, um)
  entrou(await s.receber())
  assert.notEqual(s.chaves().at(-1), um, 'o próximo igual é outro recebimento')
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

// Nem o relógio nem a tela dizem se a pessoa viu o pagamento entrar: o formulário que ficou aberto não muda quando ele aparece no pedido.
for (const [quando, depois] of [['na mesma hora', 0], ['dois minutos depois', 121_000], ['dez minutos depois', 600_000], ['três horas depois', 10_800_000]]) {
  for (const mostra of [false, true]) {
    await confere(`entrou sem ninguém saber${mostra ? ', a tela já mostra' : ''}, e a pessoa repete ${quando}: não cobra em dobro, diz o que houve, e o outro igual entra`, async () => {
      const s = await comDuvida({}, ['tarde', 'nao-chegou'])
      s.chegar(); if (mostra) s.sincronizar()
      adiantado = depois
      await fechaDizendo(s)
      assert.equal(s.naTela().totalPagoApi, 50, 'a tela mostra o que entrou')
      entrou(await s.receber())
      assert.equal(s.aviso(), null, 'o aviso sai')
      assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
    })
  }
}

await confere('o que entrou quitou o pedido: repetir fecha sem aviso', async () => {
  const s = await comDuvida({ total: 50 })
  entrou(await s.receber())
  assert.equal(s.aviso(), null); assert.deepEqual(s.gravados(), ['pix 50'])
})

for (const [nome, falha] of [['cai', 'cai'], ['vem sem pedido', 'nulo']]) {
  await confere(`a leitura depois da repetição ${nome}: o aviso sai do mesmo jeito`, async () => {
    const s = await comDuvida({ total: 50 })
    s.ler = [falha]
    await fechaDizendo(s)
  })
}

for (const [qual, leitura] of [['', 'outro'], [' já quitado', 'outro-quitado']]) {
  await confere(`a conversa passou a outro pedido${qual} durante a repetição: o aviso é do anterior e não manda registrar neste`, async () => {
    const s = await comDuvida()
    s.ler = [leitura]
    await fechaDizendo(s, JA_ESTAVA_NO_ANTERIOR)
    assert.ok(s.mostraOPedido('novo-a'))
  })
}

await confere('a conversa passou a outro pedido depois da dúvida: o pagamento vai para o pedido da tela, com chave dele', async () => {
  const s = await comDuvida({}, ['nao-chegou', 'nao-chegou'])
  s.passarAOutroPedido(); s.sincronizar()
  entrou(await s.receber())
  assert.deepEqual([s.gravados(), s.gravados('novo-a')], [[], ['pix 50']])
  assert.notEqual(s.chaves().at(-1), s.chaves()[0])
})

await confere('o igual de outra pessoa não é o meu: o meu, que não chegou, entra na repetição', async () => {
  const s = await comDuvida({ total: 150 }, ['nao-chegou', 'nao-chegou'])
  s.gravar(s.pedido(), { valor: 50, metodo: 'pix' }); s.sincronizar()
  entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('três minutos sem internet com o formulário aberto: na volta a repetição não cobra em dobro', async () => {
  const s = await comDuvida({}, ['tarde', 'nao-chegou', 'nao-chegou', 'nao-chegou'])
  adiantado = 180_000
  assert.match((await s.receber()).erro, NAO_CONFIRMOU)
  s.chegar()
  await fechaDizendo(s)
  assert.equal(new Set(s.chaves()).size, 1, 'cinco envios, uma chave')
})

await confere('foi à Cozinha e voltou, com a conversa montada de novo: a dúvida continua', async () => {
  const s = await comDuvida()
  s.montar()
  await fechaDizendo(s)
})

for (const falha of ['500', 'em-andamento']) {
  await confere(`resposta ${falha}: não é recusa; reenvia com a mesma chave e a dúvida fica se falhar de novo`, async () => {
    const s = loja()
    s.pagar = [falha]
    entrou(await s.receber())
    assert.equal(new Set(s.chaves()).size, 1); assert.deepEqual(s.gravados(), ['pix 50'])
    const outra = await comDuvida({}, [falha, falha])
    entrou(await outra.receber())
    assert.equal(new Set(outra.chaves()).size, 1)
  })
}

for (const recusa of ['401', '429']) {
  await confere(`o reenvio volta ${recusa}: não vira "não registrado", porque o primeiro pode ter entrado`, async () => {
    const s = await comDuvida({}, ['sem-resposta', recusa])
    await fechaDizendo(s)
  })
}

await confere('a pessoa repete e volta 429: a dúvida continua, e a próxima repetição não cobra em dobro', async () => {
  const s = await comDuvida()
  s.pagar = ['429']
  assert.match((await s.receber()).erro, /^Pagamento não registrado:/)
  await fechaDizendo(s)
  assert.equal(new Set(s.chaves()).size, 1)
})

await confere('recusa da API não é reenviada nem vira dúvida: a frase é a dela e a próxima tentativa leva chave nova', async () => {
  const s = loja({ total: 40 })
  assert.equal((await s.receber()).erro, 'Pagamento não registrado: Valor do pagamento excede o pendente.')
  assert.equal(s.envios().length, 1); assert.deepEqual(esperas, [])
  s.pedido().total = 200
  s.pagar = ['sem-resposta']
  entrou(await s.receber())
  assert.notEqual(s.chaves()[1], s.chaves()[0]); assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('outro valor ou outra forma no meio não troca a chave do que está em dúvida, entrando ou sendo recusado', async () => {
  const s = await comDuvida({ total: 200 })
  entrou(await s.receber(30))
  entrou(await s.receber(50, 'debito'))
  assert.match((await s.receber(500)).erro, /^Pagamento não registrado:/)
  await fechaDizendo(s)
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 30', 'debito 50'])
})

await confere('dois diferentes em dúvida: cada um é reconhecido pela sua chave', async () => {
  const s = await comDuvida({ total: 200 })
  s.pagar = ['nao-chegou', 'nao-chegou']
  assert.match((await s.receber(30, 'debito')).erro, NAO_CONFIRMOU)
  entrou(await s.receber(30, 'debito'))
  await fechaDizendo(s)
  assert.deepEqual(s.gravados(), ['pix 50', 'debito 30'])
})

await confere('pagamento em outra conversa no meio não troca a chave do que ficou em dúvida', async () => {
  const s = await comDuvida({ conversas: ['a', 'b'] })
  entrou(await s.receber(50, 'pix', 'b'))
  await fechaDizendo(s)
  assert.deepEqual([s.gravados(), s.gravados('pedido-b')], [['pix 50'], ['pix 50']])
})

await confere('outro valor ou outra forma com o primeiro ainda no ar não herda a resposta dele; o segundo toque herda', async () => {
  const s = loja()
  const [um, outroValor, outraForma, toqueDuplo] = await Promise.all([s.receber(), s.receber(30), s.receber(50, 'debito'), s.receber()])
  entrou(um); entrou(toqueDuplo)
  for (const outro of [outroValor, outraForma]) assert.match(outro?.erro ?? '', /^Aguarde a ação anterior terminar/)
  assert.equal(s.envios().length, 1)
  entrou(await s.receber(30, 'debito'))
  assert.deepEqual(s.gravados(), ['pix 50', 'debito 30'])
})

for (const doDesfazer of [null, 'sem-resposta']) {
  await confere(`desfeito${doDesfazer ? ' sem resposta' : ''} o que entrou na dúvida, registrar de novo avisa uma vez e depois entra`, async () => {
    const s = await comDuvida()
    s.sincronizar()
    s.desfazer = [doDesfazer]
    await s.desfazerUltimo()
    assert.deepEqual(s.gravados(), [])
    await fechaDizendo(s)
    entrou(await s.receber())
    assert.deepEqual(s.gravados(), ['pix 50'])
  })
}

await confere('com link do Mercado Pago na tela: cancela o link, e a resposta perdida não deixa dúvida', async () => {
  const s = loja({ link: true })
  s.pagar = ['sem-resposta']
  entrou(await s.receber())
  assert.deepEqual(s.chamadas.map((c) => c.tipo), ['forma', 'pagamento', 'pagamento', 'leitura'])
  entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('link criado em outro aparelho, que a tela não mostra: a API recusa e o link segue valendo', async () => {
  const s = loja()
  s.criarLink()
  assert.equal((await s.receber()).erro, 'Pagamento não registrado: O pedido aguarda o pagamento pelo link.')
  assert.ok(!s.chamadas.some((c) => c.tipo === 'forma')); assert.ok(s.pedido().cobranca.linkPagamento); assert.deepEqual(s.gravados(), [])
})

await confere('com link cancelado e pedido que passou a esperar aprovação: o aviso diz o próximo passo', async () => {
  const s = loja({ link: true })
  s.depoisDoLink = 'aguardando_aprovacao_baba'; s.pagar = ['nao-chegou', 'nao-chegou']
  assert.match((await s.receber()).erro, /O link foi cancelado e o pedido agora espera aprovação/)
  assert.match(s.aviso(), /O link foi cancelado e o pedido agora espera aprovação/)
})

console.log(`\nprova-4136-pagamento-repetido: ${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
