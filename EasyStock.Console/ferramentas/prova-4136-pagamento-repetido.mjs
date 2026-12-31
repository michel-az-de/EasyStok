// Prova da #4136: o segundo pagamento igual, registrado na conversa logo depois de uma resposta perdida, entra no caixa.
//
// A loja falsa faz o que a API faz com a Idempotency-Key: grava uma vez por chave e, na repetição, devolve a resposta
// guardada com `X-Idempotent-Replay`. A regra provada: cada pagamento leva a sua chave até quem o enviou ver o resultado; sem
// resposta, sai um reenvio com a mesma chave. Nunca dois por um, nem um por dois calado.
//
// #4169: com o pagamento vai o que faltava receber quando o formulário abriu. Se mudou, a API não grava; a tela diz quem pagou, o
// cliente pelo link ou alguém da equipe, e o toque seguinte registra.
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
const JA_ESTAVA = 'Marina Duarte: o pagamento de R$ 50,00 (Pix) enviado antes já tinha sido registrado. Se este é outro, registre de novo.'
const JA_ESTAVA_NO_ANTERIOR = 'Marina Duarte: o pagamento de R$ 50,00 (Pix) enviado antes já tinha sido registrado no pedido anterior.'
const ENTROU_SEM_MOSTRAR = 'Marina Duarte: o pagamento de R$ 50,00 (Pix) foi registrado. Se o saldo não mudou na tela, espere atualizar antes de registrar outro.'
const FOI_REGISTRADO = 'Marina Duarte: o pagamento de R$ 50,00 (Pix) foi registrado. Se este é outro, registre de novo.'
const DE_QUEM = 'Marina Duarte, R$ 50,00 (Pix). '
const AINDA_NAO = 'Este ainda não foi registrado. '
const ENTROU_NO_ANTERIOR = 'Marina Duarte: o pagamento de R$ 50,00 (Pix) foi registrado no pedido anterior.'
const semEspacoFixo = (texto) => texto?.replace(/\u00a0/g, ' ') ?? null
// Bia é quem está na tela; Ana, uma colega.
const MUDOU = (oQue, falta) => `${oQue} Nada foi registrado agora. Falta receber R$ ${falta},00.`
const BIA_REGISTROU = (valor, forma, falta) => MUDOU(`Bia acabou de registrar R$ ${valor},00 (${forma}).`, falta)
const O_LINK_PAGOU = 'O cliente acabou de pagar R$ 59,00 pelo link.'
const resposta = (data, { status = 200, repetida = false } = {}) => new Response(
  JSON.stringify(status < 300 ? { data } : { error: data }), { status, headers: repetida ? { 'X-Idempotent-Replay': 'true' } : {} })
const RECUSAS = {
  500: [500, { message: 'Falha' }], 401: [401, { message: 'Sessão vencida' }], 429: [429, { message: 'Muitas tentativas' }],
  'em-andamento': [409, { code: 'IDEMPOTENCY_IN_FLIGHT', message: 'em andamento' }],
}

// Falhas das próximas chamadas, na ordem. `pagar`: nao-chegou, sem-resposta (gravou), tarde (grava em `chegar`), preso (só grava e
// responde em `soltar`) ou uma de RECUSAS. `ler`: cai, outro e outro-quitado (a conversa passou a outro pedido), nulo. `forma`: cai,
// pago (o provedor diz que o link já foi pago, e a API registra na hora).
// `desfazer`: nao-chegou, sem-resposta. `null` responde direito.
// Cada loja tem as suas conversas e os seus pedidos: a dúvida e o recado são guardados por eles e não passam de um caso para o outro.
let lojas = 0
function loja({ conversas = ['a'], total = 100, link = false, nome = 'Marina Duarte', apiAntiga = false } = {}) {
  const s = { pagar: [], ler: [], forma: [], desfazer: [], chamadas: [], avisos: [], atrasados: [], presos: [] }
  const n = lojas += 1
  const naLoja = (c) => `${c}-${n}`
  const guardadas = new Map(), emProcesso = new Set(), pedidos = new Map()
  let serie = 0
  const cobrancaPorLink = () => ({ cobrancaId: 'c', provedor: 'mercadopago', status: 'Pendente', valor: total, valorPago: 0, linkPagamento: 'https://example.test/pagar' })
  const novo = (id) => ({ pedidoId: id, status: link ? 'aguardando_pagamento' : 'pronto', total, frete: 0, itens: [], pagamentos: [], requerAprovacao: false,
    cobranca: link ? cobrancaPorLink() : null })
  const daConversa = new Map(conversas.map((c) => [c, `pedido-${c}-${n}`]))
  for (const id of daConversa.values()) pedidos.set(id, novo(id))
  const pago = (p) => p.pagamentos.reduce((soma, x) => soma + x.valor, 0)
  const falta = (p) => p.total - pago(p)
  const lido = (p) => ({ ...p, pagamentos: [...p.pagamentos], totalPago: pago(p), aReceber: apiAntiga ? undefined : falta(p) })
  const recusaDoSaldo = (p, { aReceberVisto }) => {
    const aReceber = falta(p)
    if (apiAntiga || aReceberVisto === undefined || aReceberVisto === aReceber) return null
    return aReceber ? { code: 'pendente_mudou', message: `O que falta receber mudou para R$ ${aReceber},00. Nada foi registrado agora.`, details: { aReceber } }
      : { code: 'pedido_ja_pago', message: 'O pedido já está pago. Nada foi registrado agora.', details: { aReceber } }
  }
  s.gravar = (p, corpo, chave = null, registradoPorNome = 'Bia') => {
    if (chave && guardadas.has(chave)) return
    p.pagamentos.push({ id: `pg-${serie += 1}`, valor: corpo.valor, metodo: corpo.metodo, registradoPorNome, pagoEm: new Date(Date.now()).toISOString() })
    if (chave) guardadas.set(chave, JSON.stringify(corpo))
  }
  s.pagarPeloLink = (valor, p = s.pedido()) => {
    s.gravar(p, { valor, metodo: 'pix' }, null, 'Mercado Pago')
    if (p.cobranca) Object.assign(p, { status: 'pronto', cobranca: { ...p.cobranca, status: 'Paga', valorPago: valor } })
  }
  s.pedido = (c = 'a') => pedidos.get(daConversa.get(c))
  s.gravados = (qual = 'pedido-a') => pedidos.get(`${qual}-${n}`).pagamentos.map((x) => `${x.registradoPorNome === 'Mercado Pago' ? 'link' : x.metodo} ${x.valor}`)
  s.chegar = () => { for (const f of s.atrasados.splice(0)) f() }
  s.soltar = () => { for (const f of s.presos.splice(0)) f() }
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
      return resposta(lido(s.pedido(conversas.find((c) => url.includes(`/conversas/${naLoja(c)}/`)))))
    }
    const p = [...pedidos.values()].find((x) => url.includes(`/${x.pedidoId}/`))
    if (url.includes('/cobranca/forma')) {
      s.chamadas.push({ tipo: 'forma' })
      const falha = s.forma.shift()
      if (falha === 'cai') throw new TypeError('Failed to fetch')
      if (falha === 'pago') {
        s.pagarPeloLink(59, p)
        return resposta({ code: 'pedido_ja_pago', message: 'Pagamento online conferido. Atualize o pedido antes de receber outro valor.' }, { status: 409 })
      }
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
    s.chamadas.push({ tipo: 'pagamento', chave, pedidoId: p.pedidoId, corpo })
    const falha = s.pagar.shift()
    if (RECUSAS[falha]) return resposta(RECUSAS[falha][1], { status: RECUSAS[falha][0] })
    if (falha === 'nao-chegou') throw new TypeError('Failed to fetch')
    if (falha === 'tarde') { s.atrasados.push(() => recusaDoSaldo(p, corpo) ?? s.gravar(p, corpo, chave)); throw new TypeError('Failed to fetch') }
    if (guardadas.has(chave)) {
      if (guardadas.get(chave) !== JSON.stringify(corpo)) return resposta({ code: 'IDEMPOTENCY_PAYLOAD_MISMATCH', message: 'Chave usada com outro corpo.' }, { status: 422 })
      if (falha === 'sem-resposta') throw new TypeError('Failed to fetch')
      return resposta({}, { repetida: true })
    }
    if (emProcesso.has(chave)) return resposta(RECUSAS['em-andamento'][1], { status: RECUSAS['em-andamento'][0] })
    if (p.cobranca?.linkPagamento && p.cobranca.status === 'Pendente') return resposta({ message: 'O pedido aguarda o pagamento pelo link.' }, { status: 400 })
    const mudou = recusaDoSaldo(p, corpo)
    if (mudou) return resposta(mudou, { status: 409 })
    if (corpo.valor > p.total - pago(p)) return resposta({ message: 'Valor do pagamento excede o pendente.' }, { status: 400 })
    if (falha === 'preso') { emProcesso.add(chave); await new Promise((solta) => s.presos.push(solta)); emProcesso.delete(chave) }
    s.gravar(p, corpo, chave)
    if (falha === 'sem-resposta') throw new TypeError('Failed to fetch')
    return resposta({})
  }
  const estadoRef = { current: { conversas: conversas.map((c) => ({ id: naLoja(c), nome, pedido: pedidoDaApi(lido(s.pedido(c))) })) } }
  const despachar = (a) => {
    if (a.tipo === 'aviso-api') s.avisos.push(a.mensagem)
    if (a.tipo === 'fechar-aviso-api') s.avisos.push(null)
    if (a.pedido) estadoRef.current.conversas.find((c) => c.id === a.id).pedido = a.pedido
  }
  // O formulário que registra, na janela Pagamento ou na barra da Ficha. `sair` fecha; `abrirLugar` reabre, ou abre um por cima do outro;
  // `montar` volta da Cozinha, com as ações novas. Cada um guarda o pedido que a tela mostrava quando abriu, até a pessoa ouvir que
  // mudou; o que registrou está fechado, e o pagamento seguinte sai de outro.
  let acoes, lugar
  s.naTela = (c = 'a') => estadoRef.current.conversas.find((x) => x.id === naLoja(c)).pedido
  s.sair = () => { lugar = null }
  s.abrirLugar = () => { lugar = { comoEstava: Object.fromEntries(conversas.map((c) => [c, s.naTela(c)])) } }
  s.montar = () => { s.abrirLugar(); acoes = criarAcoesComandaApi({}, { estadoRef, despachar }) }
  s.montar()
  s.receber = async (valor = 50, metodo = 'pix', c = 'a') => {
    if (lugar.fechado) s.abrirLugar()
    const este = lugar
    const resultado = await acoes.confirmarPagamento(naLoja(c), valor, metodo, () => lugar === este, este.comoEstava[c])
    if (resultado?.comoEstava) este.comoEstava[c] = resultado.comoEstava
    if (!resultado?.erro) este.fechado = true
    return resultado
  }
  // Quem desfaz abre o formulário depois.
  s.desfazerUltimo = async (c = 'a') => { await acoes.desfazerPagamento(naLoja(c), 'Lançamento incorreto'); s.abrirLugar() }
  s.sincronizar = (c = 'a') => { estadoRef.current.conversas.find((x) => x.id === naLoja(c)).pedido = pedidoDaApi(lido(s.pedido(c))) }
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
// O formulário fecha (um Enter a mais cobraria de novo) e a pessoa é avisada na janela e na faixa. Sem outra conta, nada novo entrou.
async function fechaDizendo(s, texto = JA_ESTAVA, quais = s.gravados()) {
  const resultado = await s.receber()
  assert.equal(resultado?.erro, undefined, 'o formulário fecha')
  assert.equal(semEspacoFixo(resultado?.aviso), texto, 'o aviso volta para a janela aberta')
  assert.equal(s.aviso(), texto, 'e sai na faixa')
  assert.deepEqual(s.gravados(), quais)
}
// O que falta receber mudou, e o formulário não sabia: o primeiro toque só diz, na janela e na faixa. O seguinte registra.
async function soDiz(s, texto, ...pagamento) {
  const aMao = () => s.gravados().filter((g) => !g.startsWith('link'))
  const antes = aMao()
  assert.equal(semEspacoFixo((await s.receber(...pagamento))?.erro ?? null), texto)
  assert.ok(s.aviso()?.endsWith('). ' + texto), 'e sai na faixa, com de quem é')
  assert.deepEqual(aMao(), antes, 'nada foi gravado à mão')
}
const esperaNaVez = (resultado) => assert.match(resultado?.erro ?? '', /^Aguarde a ação anterior terminar/)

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
  assert.ok(s.aviso().startsWith(DE_QUEM + 'Não foi possível confirmar'), 'o aviso fica na tela e diz de quem é'); assert.deepEqual(s.gravados(), [])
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
  await confere(`a leitura depois da repetição ${nome}: o aviso sai do mesmo jeito, e quem ouviu registra o outro`, async () => {
    const quitado = await comDuvida({ total: 50 })
    quitado.ler = [falha]
    await fechaDizendo(quitado)
    const s = await comDuvida()
    s.ler = [falha]
    await fechaDizendo(s)
    entrou(await s.receber())
    assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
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

await confere('o igual de outra pessoa não é o meu: a repetição diz quem registrou, e o meu, que não chegou, entra no toque seguinte', async () => {
  const s = await comDuvida({ total: 150 }, ['nao-chegou', 'nao-chegou'])
  s.gravar(s.pedido(), { valor: 50, metodo: 'pix' }, null, 'Ana'); s.sincronizar()
  await soDiz(s, MUDOU('Ana acabou de registrar R$ 50,00 (Pix).', 100))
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
  s.sair(); s.montar()
  await fechaDizendo(s)
})

for (const qual of ['igual', 'outro']) {
  await confere(`foi à Cozinha com o pagamento ainda no ar e voltou: o ${qual} espera a vez, e o que houve com o primeiro é dito`, async () => {
    const s = loja({ total: 200 })
    s.pagar = ['preso']
    const primeiro = s.receber()
    await new Promise((seguir) => setTimeout(seguir))
    s.sair(); s.montar()
    esperaNaVez(await (qual === 'igual' ? s.receber() : s.receber(30, 'dinheiro')))
    assert.equal(s.envios().length, 1)
    s.soltar(); await primeiro
    if (qual === 'igual') await fechaDizendo(s, JA_ESTAVA, ['pix 50']); else await contaAntesDeEnviar(s, FOI_REGISTRADO, { mudou: BIA_REGISTROU(50, 'Pix', 150) })
    entrou(await s.receber())
    assert.deepEqual(s.gravados(), qual === 'igual' ? ['pix 50', 'pix 50'] : ['pix 50', 'dinheiro 30', 'pix 50'])
  })
}

// O formulário não pode fechar calado com o saldo antigo na tela: a pessoa acharia que não entrou e registraria de novo.
for (const [nome, falha] of [['cai', 'cai'], ['vem sem pedido', 'nulo']]) {
  for (const [como, pagar] of [['', []], [' com a resposta perdida e o reenvio certo', ['sem-resposta']]]) {
    await confere(`entrou${como}, mas a leitura do pedido ${nome}: fecha dizendo que entrou, e repetir não cobra em dobro`, async () => {
      const s = loja()
      s.pagar = [...pagar]; s.ler = [falha]
      await fechaDizendo(s, ENTROU_SEM_MOSTRAR, ['pix 50'])
      await fechaDizendo(s)
      entrou(await s.receber())
      assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
    })
  }
}

await confere('contato sem nome: o aviso diz de quem é pelo telefone, como na lista', async () => {
  const s = await comDuvida({ nome: '5511990000001' })
  await fechaDizendo(s, JA_ESTAVA.replace('Marina Duarte', '+55 (11) 99000-0001'))
})

await confere('entrou no pedido que a conversa tinha, e ela passou a outro durante o envio: diz em qual entrou', async () => {
  const s = loja()
  s.ler = ['outro']
  assert.equal(semEspacoFixo((await s.receber()).aviso), ENTROU_NO_ANTERIOR)
  assert.equal(s.aviso(), ENTROU_NO_ANTERIOR)
  assert.deepEqual([s.gravados(), s.gravados('novo-a')], [['pix 50'], []])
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
  s.pedido().total = 200; s.sincronizar(); s.abrirLugar()
  s.pagar = ['sem-resposta']
  entrou(await s.receber())
  assert.notEqual(s.chaves()[1], s.chaves()[0]); assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('outro valor ou outra forma no meio não troca a chave do que está em dúvida, entrando ou sendo recusado', async () => {
  const s = await comDuvida({ total: 200 })
  await soDiz(s, BIA_REGISTROU(50, 'Pix', 150), 30) // o que estava em dúvida tinha entrado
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
  await soDiz(s, BIA_REGISTROU(50, 'Pix', 150), 30, 'debito')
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

await confere('outro valor, outra forma ou um igual com o primeiro ainda no ar não herda a resposta dele: espera no formulário e depois entra', async () => {
  const s = loja({ total: 150 })
  const [um, ...outros] = await Promise.all([s.receber(), s.receber(30), s.receber(50, 'debito'), s.receber()])
  entrou(um); outros.forEach(esperaNaVez)
  assert.equal(s.envios().length, 1)
  entrou(await s.receber(30)); entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 30', 'pix 50'], 'quem enviou viu que entrou: o próximo igual é outro pagamento')
})

// Janela fechada com o primeiro no ar: a resposta chega sem ninguém na frente. Quem registra o mesmo na janela reaberta pode querer
// o mesmo dinheiro ou outro: fechar como sucesso perderia o outro; cobrar calado cobraria o mesmo duas vezes.
await confere('um igual com o primeiro ainda no ar: espera no formulário, depois avisa que já entrou, e só então entra outro', async () => {
  const s = loja({ total: 150 })
  const primeiro = s.receber()
  s.abrirLugar()
  esperaNaVez(await s.receber()); entrou(await primeiro)
  assert.equal(s.envios().length, 1)
  await fechaDizendo(s, JA_ESTAVA, ['pix 50'])
  entrou(await s.receber()); entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50', 'pix 50'])
})

for (const [como, trocar] of [['fechada', 'sair'], ['fechada e reaberta', 'abrirLugar']]) {
  await confere(`janela ${como} com o primeiro no ar, e ele entra antes de novo toque: o igual avisa, e só então entra outro`, async () => {
    const s = loja({ total: 150 })
    s.pagar = ['preso']
    const primeiro = s.receber()
    await new Promise((seguir) => setTimeout(seguir))
    s[trocar](); s.soltar()
    entrou(await primeiro)
    assert.equal(s.aviso(), null, 'o saldo já mostra')
    s.abrirLugar()
    await fechaDizendo(s, JA_ESTAVA, ['pix 50'])
    entrou(await s.receber())
    assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
  })
}

// A falha que chega com a janela fechada só está na faixa, que a próxima ação apaga: o próximo registro da conversa a diz antes de enviar.
async function semNinguemVer(s, ...pagamento) {
  const envio = s.receber(...pagamento)
  s.sair()
  const resultado = await envio
  s.abrirLugar()
  return resultado
}
async function contaAntesDeEnviar(s, recado, { valor = 30, metodo = 'dinheiro', mudou = null } = {}) {
  const enviados = s.envios().length
  assert.equal(semEspacoFixo((await s.receber(valor, metodo)).erro), AINDA_NAO + recado)
  assert.equal(s.envios().length, enviados, 'nada saiu')
  if (mudou) await soDiz(s, mudou, valor, metodo)
  entrou(await s.receber(valor, metodo))
}
for (const [como, pagar, gravou] of [['sem resposta, sem ter entrado', ['nao-chegou', 'nao-chegou'], []], ['sem resposta, tendo entrado', ['sem-resposta', 'sem-resposta'], ['pix 50']],
  ['recusado', ['429'], []]]) {
  await confere(`janela fechada e o pagamento ${como}: o próximo registro conta antes de enviar, uma vez só`, async () => {
    const s = loja({ total: 200 })
    s.pagar = [...pagar]
    const { erro } = await semNinguemVer(s)
    assert.equal(s.aviso(), DE_QUEM + erro, 'a faixa diz de quem e quanto')
    await contaAntesDeEnviar(s, DE_QUEM + erro)
    assert.deepEqual(s.gravados(), [...gravou, 'dinheiro 30'])
    if (gravou.length) await fechaDizendo(s)
    else {
      // A chave em dúvida leva o que faltava no primeiro envio; a do recusado foi esquecida, e a nova leva o de agora.
      if (como !== 'recusado') await soDiz(s, BIA_REGISTROU(30, 'Dinheiro', 170))
      entrou(await s.receber())
    }
    assert.deepEqual(s.gravados().sort(), ['dinheiro 30', 'pix 50'])
  })
}

// Quem registra outro igual sem saber que o primeiro não entrou acharia que são dois.
await confere('janela fechada e o pagamento não entrou: o igual também conta antes, e entra com a mesma chave', async () => {
  const s = loja({ total: 200 })
  s.pagar = ['nao-chegou', 'nao-chegou']
  const { erro } = await semNinguemVer(s)
  await contaAntesDeEnviar(s, DE_QUEM + erro, { valor: 50, metodo: 'pix' })
  assert.deepEqual(s.gravados(), ['pix 50']); assert.equal(new Set(s.chaves()).size, 1)
})

for (const [qual, valor, metodo] of [['outro', 30, 'dinheiro'], ['igual', 50, 'pix']]) {
  await confere(`janela fechada na repetição do que já tinha entrado: o ${qual} conta, e depois disso o igual é outro pagamento`, async () => {
    const s = await comDuvida({ total: 200 })
    await semNinguemVer(s)
    await contaAntesDeEnviar(s, JA_ESTAVA, { valor, metodo })
    entrou(await s.receber())
    assert.deepEqual(s.gravados(), ['pix 50', `${metodo} ${valor}`, 'pix 50'])
  })
}

await confere('janela fechada, entrou e a leitura do pedido caiu: o próximo registro conta que entrou', async () => {
  const s = loja({ total: 200 })
  s.ler = ['cai']
  await semNinguemVer(s)
  await contaAntesDeEnviar(s, ENTROU_SEM_MOSTRAR, { mudou: BIA_REGISTROU(50, 'Pix', 150) })
  await fechaDizendo(s, JA_ESTAVA, ['pix 50', 'dinheiro 30'])
})

// Fechar com o envio no ar costuma ser para corrigir: o outro valor ou a outra forma pode ser o mesmo dinheiro.
for (const [qual, valor, metodo] of [['outra forma', 50, 'dinheiro'], ['outro valor', 30, 'pix']]) {
  await confere(`janela fechada, e o pagamento entra: ${qual} ouve antes que ele foi registrado, uma vez só`, async () => {
    const s = loja({ total: 200 })
    entrou(await semNinguemVer(s))
    assert.equal(s.aviso(), null, 'o saldo já mostra')
    await contaAntesDeEnviar(s, FOI_REGISTRADO, { valor, metodo })
    entrou(await s.receber())
    assert.deepEqual(s.gravados(), ['pix 50', `${metodo} ${valor}`, 'pix 50'])
  })
}

await confere('janela fechada, e o pagamento entra: quem soube dele ao repetir registra outro valor direto', async () => {
  const s = loja({ total: 200 })
  entrou(await semNinguemVer(s))
  await fechaDizendo(s, JA_ESTAVA, ['pix 50'])
  entrou(await s.receber(30, 'dinheiro'))
})

// O caminho de quem fechou para corrigir e viu que já tinha entrado.
await confere('janela fechada, o pagamento entra e é desfeito: o certo registra direto, e o igual também', async () => {
  const s = loja({ total: 200 })
  entrou(await semNinguemVer(s))
  await s.desfazerUltimo()
  assert.deepEqual(s.gravados(), [])
  entrou(await s.receber(50, 'dinheiro')); entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['dinheiro 50', 'pix 50'])
})

await confere('janela fechada, e o pagamento entra: desfazer recusado, ou o de outra conversa, não cala o que entrou', async () => {
  const s = loja({ conversas: ['a', 'b'], total: 200 })
  entrou(await semNinguemVer(s))
  entrou(await s.receber(20, 'debito', 'b')); await s.desfazerUltimo('b')
  s.desfazer = ['nao-chegou']; await s.desfazerUltimo()
  await contaAntesDeEnviar(s, FOI_REGISTRADO)
})

await confere('um pagamento no ar em uma conversa não segura o da outra', async () => {
  const s = loja({ conversas: ['a', 'b'] })
  s.pagar = ['preso']
  const primeiro = s.receber()
  await new Promise((seguir) => setTimeout(seguir))
  entrou(await s.receber(30, 'dinheiro', 'b'))
  s.soltar(); entrou(await primeiro)
})

await confere('janela fechada, e o pagamento quita o pedido: desfeito em outro aparelho, o certo registra direto', async () => {
  const s = loja({ total: 50 })
  entrou(await semNinguemVer(s))
  s.pedido().pagamentos = []; s.sincronizar(); s.abrirLugar()
  entrou(await s.receber(30, 'dinheiro'))
})

// A chave do que foi desfeito traria a resposta guardada: "já tinha sido registrado", sem nada no caixa.
for (const [onde, desfazer] of [
  ['aqui', (s) => s.desfazerUltimo()],
  ['em outro aparelho', (s) => { s.pedido().pagamentos = []; s.sincronizar(); s.abrirLugar() }],
]) {
  await confere(`janela fechada, e o pagamento quita o pedido: desfeito ${onde}, o igual registra direto`, async () => {
    const s = loja({ total: 50 })
    entrou(await semNinguemVer(s))
    await desfazer(s)
    assert.deepEqual(s.gravados(), [])
    entrou(await s.receber())
    assert.deepEqual(s.gravados(), ['pix 50'])
  })
}

await confere('janela fechada, o pagamento entra, e a conversa passa a outro pedido: nele, nada pede um toque a mais', async () => {
  const s = loja({ total: 200 })
  entrou(await semNinguemVer(s))
  s.passarAOutroPedido(); s.sincronizar()
  entrou(await s.receber(30, 'dinheiro'))
})

await confere('o recado é da conversa dele: a outra registra direto, e ir à Cozinha e voltar não o perde', async () => {
  const s = loja({ conversas: ['a', 'b'], total: 200 })
  s.pagar = ['429']
  const { erro } = await semNinguemVer(s)
  s.montar()
  entrou(await s.receber(30, 'dinheiro', 'b'))
  await contaAntesDeEnviar(s, DE_QUEM + erro)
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

await confere('o link não pôde ser cancelado: nada foi enviado, e a tentativa seguinte é a primeira, mesmo com a resposta perdida', async () => {
  const s = loja({ link: true })
  s.forma = ['cai']
  assert.match((await s.receber()).erro, NAO_CONFIRMOU)
  assert.equal(s.envios().length, 0)
  s.pagar = ['sem-resposta']
  entrou(await s.receber())
  assert.deepEqual(s.gravados(), ['pix 50'])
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

// #4169: o formulário abriu com um saldo, e o pedido recebeu dinheiro antes de a pessoa confirmar.
const sinalPago = (opcoes) => { const s = loja({ total: 118, ...opcoes }); s.pagarPeloLink(59); return s }

for (const link of [false, true]) {
  await confere(`o cliente pagou o sinal pelo link e a tela ${link ? 'ainda mostra o link pendente' : 'não mostra'}: marcar pago só diz, e o toque seguinte registra`, async () => {
    const s = sinalPago({ link })
    await soDiz(s, MUDOU(O_LINK_PAGOU, 59), 59)
    assert.equal(s.naTela().totalPagoApi, 59, 'a tela passa a mostrar o que o cliente pagou')
    entrou(await s.receber(59))
    assert.deepEqual(s.gravados(), ['link 59', 'pix 59'])
    const [um, dois] = s.envios()
    assert.deepEqual([um.corpo.aReceberVisto, dois.corpo.aReceberVisto], [118, 59]); assert.notEqual(um.chave, dois.chave)
  })
}

await confere('o provedor diz que o link já foi pago: quem pagou é dito, e o toque seguinte registra', async () => {
  const s = loja({ total: 118, link: true })
  s.forma = ['pago']
  await soDiz(s, MUDOU(O_LINK_PAGOU, 59), 59)
  entrou(await s.receber(59))
  assert.deepEqual(s.gravados(), ['link 59', 'pix 59'])
})

await confere('uma colega acabou de registrar o mesmo: a tela diz o nome dela, e o toque seguinte registra', async () => {
  const s = loja({ total: 118 })
  s.gravar(s.pedido(), { valor: 59, metodo: 'dinheiro' }, null, 'Ana')
  await soDiz(s, MUDOU('Ana acabou de registrar R$ 59,00 (Dinheiro).', 59), 59)
  entrou(await s.receber(59))
  assert.deepEqual(s.gravados(), ['dinheiro 59', 'pix 59'])
})

await confere('dois pagamentos no meio, um sem autor: uma frase para cada', async () => {
  const s = sinalPago()
  s.gravar(s.pedido(), { valor: 20, metodo: 'debito' }, null, undefined)
  s.pedido().pagamentos.at(-1).registradoPorNome = null
  await soDiz(s, MUDOU(`${O_LINK_PAGOU} Alguém da equipe acabou de registrar R$ 20,00 (Débito).`, 39), 59)
})

await confere('a tela atualizou sozinha com o formulário aberto: ele ainda não disse, então diz', async () => {
  const s = sinalPago()
  s.sincronizar()
  await soDiz(s, MUDOU(O_LINK_PAGOU, 59), 59)
  s.abrirLugar()
  entrou(await s.receber(59)) // quem abre agora já vê o pagamento na tela
})

const PAGO = 'O cliente acabou de pagar R$ 118,00 pelo link. Nada foi registrado agora. O pedido está pago.'
await confere('o cliente pagou tudo pelo link: o formulário fecha dizendo que o pedido está pago, sem a conta do pendente', async () => {
  const s = loja({ total: 118 })
  s.pagarPeloLink(118)
  const resultado = await s.receber(118)
  assert.equal(resultado.erro, undefined); assert.equal(semEspacoFixo(resultado.aviso), `Marina Duarte, R$ 118,00 (Pix). ${PAGO}`)
  assert.equal(s.aviso(), semEspacoFixo(resultado.aviso)); assert.deepEqual(s.gravados(), ['link 118'])
})

await confere('em dúvida, e o cliente quita pelo link: a chave é esquecida, e desfeito o do link o próximo sai com outra', async () => {
  const s = loja({ total: 59 })
  s.pagar = ['nao-chegou', 'nao-chegou']
  assert.match((await s.receber(59)).erro, NAO_CONFIRMOU)
  s.criarLink(); s.sincronizar(); s.forma = ['pago']; s.abrirLugar()
  assert.equal(semEspacoFixo((await s.receber(59)).aviso), `Marina Duarte, R$ 59,00 (Pix). ${O_LINK_PAGOU} Nada foi registrado agora. O pedido está pago.`)
  Object.assign(s.pedido(), { pagamentos: [], cobranca: null }); s.sincronizar(); s.abrirLugar()
  entrou(await s.receber(59))
  assert.deepEqual(s.gravados(), ['pix 59']); assert.notEqual(s.chaves().at(-1), s.chaves()[0])
})

await confere('pago pelo link com a janela fechada: a faixa diz, e nada fica para o pedido seguinte', async () => {
  const s = loja({ total: 118 })
  s.pagarPeloLink(118)
  await semNinguemVer(s, 118)
  assert.equal(s.aviso(), `Marina Duarte, R$ 118,00 (Pix). ${PAGO}`)
  s.passarAOutroPedido(); s.sincronizar(); s.abrirLugar()
  entrou(await s.receber(30, 'dinheiro'))
})

await confere('o sinal pago pelo link com a janela fechada: o próximo registro conta antes de enviar', async () => {
  const s = sinalPago()
  await semNinguemVer(s, 59)
  await contaAntesDeEnviar(s, `Marina Duarte, R$ 59,00 (Pix). ${MUDOU(O_LINK_PAGOU, 59)}`)
  assert.deepEqual(s.gravados(), ['link 59', 'dinheiro 30'])
})

for (const [como, mudar, texto] of [
  ['entrou um item', (p) => { p.total = 130 }, 'O que falta receber mudou de R$ 118,00 para R$ 130,00. Nada foi registrado agora.'],
  ['um desconto zerou o pedido', (p) => { p.total = 0 }, null],
]) {
  await confere(`${como}, sem pagamento novo: a tela diz só o que mudou`, async () => {
    const s = loja({ total: 118 })
    mudar(s.pedido())
    if (texto) { await soDiz(s, texto, 59); entrou(await s.receber(59)); return }
    assert.equal(semEspacoFixo((await s.receber(59)).aviso), 'Marina Duarte, R$ 59,00 (Pix). O pedido já está pago. Nada foi registrado agora.')
  })
}

await confere('um pagamento foi desfeito em outro aparelho com o formulário aberto: diz de quanto para quanto mudou', async () => {
  const s = loja({ total: 118 })
  s.gravar(s.pedido(), { valor: 59, metodo: 'pix' }, null, 'Ana'); s.sincronizar(); s.abrirLugar()
  s.pedido().pagamentos = []
  await soDiz(s, 'O que falta receber mudou de R$ 59,00 para R$ 118,00. Nada foi registrado agora.', 59)
  entrou(await s.receber(59))
})

await confere('o pagamento que o formulário já mostrava não é contado como novo', async () => {
  const s = loja({ total: 177 })
  s.gravar(s.pedido(), { valor: 59, metodo: 'pix' }, null, 'Ana'); s.sincronizar(); s.abrirLugar()
  s.pagarPeloLink(59)
  await soDiz(s, 'O cliente acabou de pagar R$ 59,00 pelo link. Nada foi registrado agora. Falta receber R$ 59,00.', 59)
})

await confere('o link foi cancelado para receber à mão, e o total mudou: a tela diz que o link não vale mais', async () => {
  const s = loja({ total: 118, link: true })
  s.pedido().total = 130
  await soDiz(s, 'O que falta receber mudou de R$ 118,00 para R$ 130,00. O link foi cancelado. Nada foi registrado agora.', 59)
})

for (const falha of ['cai', 'nulo']) {
  await confere(`o saldo mudou e a leitura do pedido ${falha === 'cai' ? 'cai' : 'vem vazia'}: fica a frase da API, e o toque seguinte registra`, async () => {
    const s = sinalPago()
    s.ler = [falha]
    await soDiz(s, 'O que falta receber mudou para R$ 59,00. Nada foi registrado agora.', 59)
    entrou(await s.receber(59))
    const pago = loja({ total: 118 })
    pago.pagarPeloLink(118); pago.ler = [falha]
    await soDiz(pago, 'O pedido já está pago. Nada foi registrado agora.', 59)
    assert.equal(semEspacoFixo((await pago.receber(59)).aviso), `Marina Duarte, R$ 59,00 (Pix). ${PAGO}`, 'com a leitura de volta, fecha')
  })
}

await confere('a conversa passou a outro pedido na leitura: a frase é a da API, e não compara os dois', async () => {
  const s = sinalPago()
  s.ler = ['outro']
  await soDiz(s, 'O que falta receber mudou para R$ 59,00. Nada foi registrado agora.', 59)
  entrou(await s.receber(59))
  assert.deepEqual(s.gravados('novo-a'), ['pix 59'])
})

for (const [como, quando] of [['no reenvio', []], ['na repetição da pessoa', ['nao-chegou']]]) {
  await confere(`a resposta se perdeu sem ter entrado, e o cliente paga pelo link: a recusa aparece ${como}, e o outro sai com chave nova`, async () => {
    const s = loja({ total: 118 })
    s.pagar = ['nao-chegou', ...quando]
    if (quando.length) { assert.match((await s.receber(59)).erro, NAO_CONFIRMOU); s.pagarPeloLink(59) } else s.pagarPeloLink(59)
    await soDiz(s, MUDOU(O_LINK_PAGOU, 59), 59)
    assert.equal(new Set(s.chaves()).size, 1)
    entrou(await s.receber(59))
    assert.equal(new Set(s.chaves()).size, 2); assert.deepEqual(s.gravados(), ['link 59', 'pix 59'])
  })
}

await confere('a resposta se perdeu tendo entrado, e o cliente paga pelo link: repetir não grava outro', async () => {
  const s = loja({ total: 177 })
  s.pagar = ['sem-resposta', 'sem-resposta']
  assert.match((await s.receber(59)).erro, NAO_CONFIRMOU)
  s.pagarPeloLink(59)
  assert.match(semEspacoFixo((await s.receber(59)).aviso), /R\$ 59,00 \(Pix\) enviado antes já tinha sido registrado/)
  assert.deepEqual(s.gravados(), ['pix 59', 'link 59'])
})

await confere('outra recusa no meio não conta como dita: o que mudou ainda é dito', async () => {
  const s = sinalPago()
  s.pagar = ['429']
  assert.match((await s.receber(59)).erro, /^Pagamento não registrado:/)
  await soDiz(s, MUDOU(O_LINK_PAGOU, 59), 59)
})

await confere('API sem o saldo do pedido: o corpo sai como antes, sem o que faltava receber', async () => {
  const s = loja({ total: 118, apiAntiga: true })
  entrou(await s.receber(59))
  assert.deepEqual(Object.keys(s.envios()[0].corpo), ['empresaId', 'pedidoId', 'valor', 'metodo'])
})

console.log(`\nprova-4136-pagamento-repetido: ${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
