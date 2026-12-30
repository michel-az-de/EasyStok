// Prova da #4136: o segundo pagamento igual, registrado na conversa logo depois de uma resposta perdida, entra no caixa.
//
// A loja falsa guarda a resposta por Idempotency-Key e recusa acima do saldo, como a API. A regra provada: o pedido é
// lido antes de cada envio; sem resposta, só a releitura diz se o dinheiro entrou; o envio sem confirmação fica
// guardado por pedido e é resolvido antes do próximo, de qualquer valor ou forma.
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

const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')
const { pedidoDaApi } = await import('../src/infra/api/comandaApi.js')

const NAO_CONFIRMOU = /Não foi possível confirmar o registro do pagamento/
const JA_ESTA = /^O pagamento de R\$\s50,00 \(Pix\) enviado antes já está registrado\./
const OUTRO = / Se este é outro, registre de novo\.$/
const SEM_CONFERIR = 'Não deu para conferir o pedido. O pagamento não foi registrado.'
const SEM_CONFERIR_COM_DUVIDA = 'Não deu para conferir o pedido. Nada foi enviado agora; o anterior segue sem confirmação.'
const resposta = (data, status = 200) => new Response(JSON.stringify(status < 300 ? { data } : { error: data }), { status })

// `pagar` e `ler` são as falhas das próximas chamadas, na ordem: nao-chegou, sem-resposta (gravou), tarde, 500, em-andamento;
// cai, outro, nulo. O desfazer também aceita nao-chegou e sem-resposta. `null` responde direito.
function loja({ conversas = ['a'], total = 100, link = false } = {}) {
  const s = { pagar: [], ler: [], desfazer: [], chamadas: [], avisos: [], atrasados: [] }
  const guardadas = new Map(), pedidos = new Map()
  let serie = 0
  const cobrancaPorLink = () => ({ cobrancaId: 'c', provedor: 'mercadopago', status: 'Pendente', valor: total, valorPago: 0, linkPagamento: 'https://example.test/pagar' })
  const novo = (conversa) => ({ pedidoId: `pedido-${conversa}`, status: link ? 'aguardando_pagamento' : 'pronto', total, frete: 0, itens: [], pagamentos: [], requerAprovacao: false,
    cobranca: link ? cobrancaPorLink() : null })
  for (const c of conversas) pedidos.set(c, novo(c))
  const pago = (p) => p.pagamentos.reduce((soma, x) => soma + x.valor, 0)
  const lido = (p) => ({ ...p, pagamentos: [...p.pagamentos], totalPago: pago(p), aReceber: p.total - pago(p) })
  s.gravar = (p, { valor, metodo }, chave = null) => {
    if (chave && guardadas.has(chave)) return
    p.pagamentos.push({ id: `pg-${serie += 1}`, valor, metodo, pagoEm: new Date(Date.now()).toISOString() })
    if (chave) guardadas.set(chave, true)
  }
  s.pedido = (c = 'a') => pedidos.get(c)
  s.gravados = (c = 'a') => pedidos.get(c).pagamentos.map((x) => `${x.metodo} ${x.valor}`)
  s.chegar = () => { for (const f of s.atrasados.splice(0)) f() }
  s.criarLink = () => Object.assign(s.pedido(), { status: 'aguardando_pagamento', cobranca: cobrancaPorLink() })
  const conversaDoPedido = (url) => conversas.find((c) => url.includes(`/pedido-${c}/`))
  globalThis.fetch = async (url, o = {}) => {
    const metodo = o.method ?? 'GET', corpo = o.body ? JSON.parse(o.body) : null, chave = o.headers?.['Idempotency-Key'] ?? null
    if (metodo === 'GET') {
      if (s.envios().length) s.antesDaReleitura?.()
      s.antesDaReleitura = s.envios().length ? null : s.antesDaReleitura
      s.chamadas.push({ tipo: 'leitura' })
      const falha = s.ler.shift()
      if (falha === 'cai') throw new TypeError('Failed to fetch')
      if (falha === 'nulo') return resposta(null)
      const p = pedidos.get(conversas.find((c) => url.includes(`/conversas/${c}/`)))
      return resposta(falha === 'outro' ? { ...lido(p), pedidoId: 'pedido-novo' } : lido(p))
    }
    const p = pedidos.get(conversaDoPedido(url))
    if (url.includes('/cobranca/forma')) {
      s.chamadas.push({ tipo: 'forma' })
      Object.assign(p, { status: s.depoisDoLink ?? 'pronto', cobranca: { cobrancaId: 'c2', provedor: 'na_entrega', status: 'Pendente', valor: p.total, valorPago: 0 } })
      return resposta({})
    }
    if (url.includes('/pagamento-manual/desfazer')) {
      s.chamadas.push({ tipo: 'desfazer', id: corpo.pagamentoId })
      const falha = s.desfazer.shift()
      if (falha === 'nao-chegou') throw new TypeError('Failed to fetch')
      p.pagamentos = p.pagamentos.filter((x) => x.id !== corpo.pagamentoId)
      if (falha === 'sem-resposta') throw new TypeError('Failed to fetch')
      return resposta({})
    }
    s.chamadas.push({ tipo: 'pagamento', chave, valor: corpo.valor, metodo: corpo.metodo })
    const falha = s.pagar.shift()
    if (falha === '500') return resposta({ message: 'Falha' }, 500)
    if (falha === 'em-andamento') return resposta({ code: 'IDEMPOTENCY_IN_FLIGHT', message: 'em andamento' }, 409)
    if (falha === 'nao-chegou') throw new TypeError('Failed to fetch')
    if (falha === 'tarde') { s.atrasados.push(() => s.gravar(p, corpo, chave)); throw new TypeError('Failed to fetch') }
    if (!guardadas.has(chave) && corpo.valor > p.total - pago(p)) return resposta({ message: 'Valor do pagamento excede o pendente.' }, 400)
    s.gravar(p, corpo, chave)
    if (falha === 'sem-resposta') throw new TypeError('Failed to fetch')
    return resposta({})
  }
  const estadoRef = { current: { conversas: conversas.map((id) => ({ id, pedido: pedidoDaApi(lido(pedidos.get(id))) })) } }
  s.despachar = (a) => {
    if (a.tipo === 'aviso-api') s.avisos.push(a.mensagem)
    if (a.tipo === 'fechar-aviso-api') s.avisos.push(null)
    if (a.pedido) estadoRef.current.conversas.find((c) => c.id === a.id).pedido = a.pedido
  }
  const acoes = criarAcoesComandaApi({}, { estadoRef, despachar: s.despachar })
  s.receber = (valor = 50, metodo = 'pix', c = 'a') => acoes.confirmarPagamento(c, valor, metodo)
  s.desfazerUltimo = (c = 'a') => acoes.desfazerPagamento(c, 'Lançamento incorreto')
  s.sincronizar = (c = 'a') => { estadoRef.current.conversas.find((x) => x.id === c).pedido = pedidoDaApi(lido(pedidos.get(c))) }
  s.naTela = (c = 'a') => estadoRef.current.conversas.find((x) => x.id === c).pedido
  s.envios = () => s.chamadas.filter((x) => x.tipo === 'pagamento')
  s.aviso = () => s.avisos.at(-1) ?? null
  return s
}

// Repetiu o que já está registrado: nada é enviado, o formulário fecha (sem `erro`) e a faixa diz o que houve. Com o
// formulário aberto, um Enter a mais cobraria de novo.
async function fechaDizendoQueJaEsta(s) {
  const enviados = s.envios().length, gravados = s.gravados()
  const repetido = await s.receber()
  assert.equal(repetido?.erro, undefined, 'o formulário fecha')
  assert.match(s.aviso(), JA_ESTA); assert.match(s.aviso(), OUTRO)
  assert.equal(s.envios().length, enviados, 'nada novo foi enviado'); assert.deepEqual(s.gravados(), gravados)
}

let passou = 0
const falhas = []
const confere = async (descricao, fn) => {
  adiantado = 0
  try { await fn(); passou += 1; console.log('ok    ' + descricao) } catch (erro) {
    falhas.push(descricao)
    console.log('FALHA ' + descricao + '\n      ' + String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' | '))
  }
}

await confere('resposta perdida e depois outro pagamento igual: os dois entram', async () => {
  const s = loja()
  s.pagar = ['sem-resposta']
  const primeiro = await s.receber()
  assert.ok(!primeiro?.erro, 'a releitura mostrou o pagamento: o formulário fecha')
  assert.equal(s.aviso(), null, 'o aviso de conferência sai da tela')
  assert.equal(s.naTela().totalPagoApi, 50, 'a tela mostra o que entrou')
  const segundo = await s.receber()
  assert.ok(!segundo?.erro)
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
  const [um, dois] = s.envios()
  assert.ok(um.chave && dois.chave); assert.notEqual(um.chave, dois.chave, 'é outro recebimento: chave nova')
})

await confere('repetir o pagamento que não chegou usa a mesma chave e registra uma vez', async () => {
  const s = loja()
  s.pagar = ['nao-chegou']
  const primeiro = await s.receber()
  assert.match(primeiro.erro, NAO_CONFIRMOU)
  assert.match(s.aviso(), NAO_CONFIRMOU, 'o aviso fica na tela')
  assert.deepEqual(s.gravados(), [])
  const segundo = await s.receber()
  assert.ok(!segundo?.erro); assert.equal(s.aviso(), null)
  const [um, dois] = s.envios()
  assert.equal(dois.chave, um.chave); assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('não chegou, repetiu e entrou: o próximo igual é outro recebimento e também entra', async () => {
  const s = loja({ total: 150 })
  s.pagar = ['nao-chegou']
  await s.receber()
  for (let i = 0; i < 2; i += 1) assert.ok(!(await s.receber())?.erro)
  const [um, dois, tres] = s.envios()
  assert.equal(dois.chave, um.chave); assert.notEqual(tres.chave, um.chave)
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('o que entrou no meio com outro valor ou outra forma não é o meu', async () => {
  for (const alheio of [{ valor: 30, metodo: 'pix' }, { valor: 50, metodo: 'dinheiro' }]) {
    const s = loja({ total: 150 })
    s.pagar = ['tarde']
    s.antesDaReleitura = () => s.gravar(s.pedido(), alheio)
    assert.match((await s.receber()).erro, NAO_CONFIRMOU)
    s.atrasados = []
    assert.ok(!(await s.receber())?.erro)
    assert.deepEqual(s.gravados(), [`${alheio.metodo} ${alheio.valor}`, 'pix 50'])
  }
})

await confere('Pix que não chegou e troca para débito, que entra sem resposta: o débito fecha sem erro', async () => {
  const s = loja()
  s.pagar = ['nao-chegou', 'sem-resposta']
  await s.receber()
  assert.ok(!(await s.receber(20, 'debito'))?.erro)
  assert.deepEqual(s.gravados(), ['debito 20'])
})

for (const falha of ['500', 'em-andamento']) {
  await confere(`resposta ${falha}: não é recusa, a repetição segue com a mesma chave`, async () => {
    const s = loja()
    s.pagar = [falha]
    assert.match((await s.receber()).erro, NAO_CONFIRMOU)
    assert.ok(!(await s.receber())?.erro)
    const [um, dois] = s.envios()
    assert.equal(dois.chave, um.chave); assert.deepEqual(s.gravados(), ['pix 50'])
  })
}

await confere('o envio grava depois da releitura: a repetição não cobra em dobro e diz o que houve', async () => {
  const s = loja()
  s.pagar = ['tarde']
  assert.match((await s.receber()).erro, NAO_CONFIRMOU)
  s.chegar()
  await fechaDizendoQueJaEsta(s)
  assert.equal(s.naTela().totalPagoApi, 50, 'a tela mostra o que entrou')
  assert.ok(!(await s.receber())?.erro, 'era outro: registra de novo e entra')
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('o mesmo, dez minutos depois: a chave venceu, e mesmo assim não cobra em dobro', async () => {
  const s = loja()
  s.pagar = ['tarde']
  await s.receber()
  s.chegar(); adiantado = 10 * 60 * 1000
  await fechaDizendoQueJaEsta(s)
})

for (const [total, avisa] of [[50, false], [80, true]]) {
  await confere(`entrou sem resposta e sem releitura, e outro de 50 não cabe em ${total}: a repetição fecha ${avisa ? 'dizendo o que já está, sem oferecer outro' : 'calada, o pedido está pago'}`, async () => {
    const s = loja({ total })
    s.pagar = ['sem-resposta']; s.ler = [null, 'cai']
    assert.match((await s.receber()).erro, NAO_CONFIRMOU)
    const repetido = await s.receber()
    assert.ok(!repetido?.erro)
    if (avisa) { assert.match(s.aviso(), JA_ESTA); assert.doesNotMatch(s.aviso(), OUTRO) } else assert.equal(s.aviso(), null)
    assert.equal(s.envios().length, 1); assert.deepEqual(s.gravados(), ['pix 50'])
  })
}

// A chave vale dois minutos. Dentro deles, o mesmo pagamento de novo ainda pode ser um segundo toque; depois, quem já via o
// primeiro na tela está registrando outro.
const DENTRO_DA_CHAVE = 119 * 1000, FORA_DA_CHAVE = 121 * 1000

await confere('a tela já mostra o que entrou e a chave venceu: o segundo igual entra de primeira', async () => {
  const s = loja()
  s.pagar = ['sem-resposta']; s.ler = [null, 'cai']
  await s.receber()
  s.sincronizar(); adiantado = FORA_DA_CHAVE
  assert.ok(!(await s.receber())?.erro); assert.equal(s.aviso(), null)
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('a tela já mostra o que entrou, ainda dentro da chave: avisa e não envia', async () => {
  const s = loja()
  s.pagar = ['sem-resposta']; s.ler = [null, 'cai']
  await s.receber()
  s.sincronizar(); adiantado = DENTRO_DA_CHAVE
  await fechaDizendoQueJaEsta(s)
})

await confere('repetiu sem resposta: os dois minutos contam do último envio', async () => {
  const s = loja()
  s.pagar = ['nao-chegou', 'tarde']
  await s.receber()
  adiantado = DENTRO_DA_CHAVE
  await s.receber()
  s.chegar(); s.sincronizar(); adiantado = FORA_DA_CHAVE
  await fechaDizendoQueJaEsta(s)
})

await confere('o igual de outra pessoa, já na tela, não é tomado pelo meu que não chegou', async () => {
  const s = loja({ total: 150 })
  s.pagar = ['nao-chegou']
  await s.receber()
  s.gravar(s.pedido(), { valor: 50, metodo: 'pix' }); s.sincronizar(); adiantado = FORA_DA_CHAVE
  assert.ok(!(await s.receber())?.erro); assert.equal(s.aviso(), null)
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('desfeito o que entrou, o igual de outra pessoa na tela não segura o próximo pagamento', async () => {
  const s = loja({ total: 150 })
  s.pagar = ['tarde']
  await s.receber()
  s.chegar(); s.sincronizar()
  await s.desfazerUltimo()
  s.gravar(s.pedido(), { valor: 50, metodo: 'pix' }); s.sincronizar(); adiantado = FORA_DA_CHAVE
  assert.ok(!(await s.receber(30, 'debito'))?.erro)
  assert.deepEqual(s.gravados(), ['pix 50', 'debito 30'])
})

await confere('outro valor ou outra forma com o primeiro ainda no ar não herda a resposta dele; o segundo toque herda', async () => {
  const s = loja()
  const [um, outroValor, outraForma, toqueDuplo] = await Promise.all([s.receber(), s.receber(30), s.receber(50, 'debito'), s.receber()])
  assert.ok(!um?.erro); assert.ok(!toqueDuplo?.erro)
  for (const outro of [outroValor, outraForma]) assert.match(outro?.erro ?? '', /^Aguarde a ação anterior terminar/)
  assert.equal(s.envios().length, 1)
  assert.ok(!(await s.receber(30, 'debito'))?.erro)
  assert.deepEqual(s.gravados(), ['pix 50', 'debito 30'])
})

await confere('outro pagamento no meio, que entra, não esquece o que está sem confirmação', async () => {
  const s = loja({ total: 200 })
  s.pagar = ['tarde']
  await s.receber()
  assert.ok(!(await s.receber(30, 'debito'))?.erro)
  s.chegar(); s.ler = ['cai']
  assert.equal((await s.receber()).erro, SEM_CONFERIR_COM_DUVIDA)
  await fechaDizendoQueJaEsta(s)
  assert.deepEqual(s.gravados(), ['debito 30', 'pix 50'])
})

await confere('outro pagamento recusado no meio não troca a chave do que está sem confirmação', async () => {
  const s = loja()
  s.pagar = ['nao-chegou']
  await s.receber()
  assert.match((await s.receber(500)).erro, /^Pagamento não registrado:/)
  assert.ok(!(await s.receber())?.erro)
  const [um, recusado, tres] = s.envios()
  assert.equal(tres.chave, um.chave); assert.notEqual(recusado.chave, um.chave)
  assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('dois diferentes sem confirmação: cada um é reconhecido quando entra', async () => {
  const s = loja({ total: 200 })
  s.pagar = ['tarde', 'tarde']
  await s.receber(); await s.receber(30, 'debito')
  s.chegar()
  const debito = await s.receber(30, 'debito')
  assert.equal(debito?.erro, undefined); assert.match(s.aviso(), /^O pagamento de R\$\s30,00 \(Débito\) enviado antes já está registrado\./)
  await fechaDizendoQueJaEsta(s)
  assert.deepEqual(s.gravados(), ['pix 50', 'debito 30'])
})

await confere('com o anterior sem confirmação, a leitura que falha não deixa enviar e não esquece a dúvida', async () => {
  const s = loja()
  s.pagar = ['sem-resposta']; s.ler = [null, 'cai', 'cai']
  await s.receber()
  assert.equal((await s.receber()).erro, SEM_CONFERIR_COM_DUVIDA)
  assert.equal(s.envios().length, 1)
  await fechaDizendoQueJaEsta(s)
})

for (const [nome, falha] of [['cai', 'cai'], ['traz outro pedido', 'outro'], ['vem sem pedido', 'nulo']]) {
  await confere(`a leitura antes do envio ${nome}: nada é enviado`, async () => {
    const s = loja()
    s.ler = [falha]
    assert.equal((await s.receber()).erro, SEM_CONFERIR)
    assert.equal(s.aviso(), SEM_CONFERIR)
    assert.equal(s.envios().length, 0)
    s.sincronizar()
    assert.ok(!(await s.receber())?.erro, 'a tentativa seguinte entra')
    assert.deepEqual(s.gravados(), ['pix 50'])
  })
  await confere(`a releitura depois da queda ${nome}: o pagamento segue sem confirmação`, async () => {
    const s = loja()
    s.pagar = ['nao-chegou']; s.ler = [null, falha]
    assert.match((await s.receber()).erro, NAO_CONFIRMOU)
    s.sincronizar()
    assert.ok(!(await s.receber())?.erro)
    const [um, dois] = s.envios()
    assert.equal(dois.chave, um.chave); assert.deepEqual(s.gravados(), ['pix 50'])
  })
}

await confere('um igual registrado em outro aparelho não confirma o meu, que não chegou', async () => {
  const s = loja({ total: 150 })
  s.gravar(s.pedido(), { valor: 50, metodo: 'pix' })
  s.pagar = ['nao-chegou']
  assert.match((await s.receber()).erro, NAO_CONFIRMOU)
  assert.deepEqual(s.gravados(), ['pix 50'])
  assert.ok(!(await s.receber())?.erro)
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('o primeiro entrou e a tela não atualizou: o segundo, que não chegou, continua como não confirmado', async () => {
  const s = loja()
  s.ler = [null, 'cai']
  await s.receber()
  s.pagar = ['nao-chegou']
  assert.match((await s.receber()).erro, NAO_CONFIRMOU)
  assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('o igual de antes foi desfeito em outro aparelho: o meu, que entrou, é reconhecido', async () => {
  const s = loja()
  s.gravar(s.pedido(), { valor: 50, metodo: 'pix' }); s.sincronizar()
  s.pagar = ['tarde']
  await s.receber()
  s.chegar(); s.pedido().pagamentos.shift()
  await fechaDizendoQueJaEsta(s)
  assert.deepEqual(s.gravados(), ['pix 50'])
})

for (const respostaDoDesfazer of [null, 'sem-resposta']) {
  await confere(`desfazer${respostaDoDesfazer ? ' sem resposta' : ''} e registrar de novo em seguida: entra`, async () => {
    const s = loja()
    s.pagar = ['tarde']
    await s.receber()
    s.chegar(); s.sincronizar()
    s.desfazer = [respostaDoDesfazer]
    await s.desfazerUltimo()
    assert.deepEqual(s.gravados(), [])
    assert.ok(!(await s.receber())?.erro)
    assert.deepEqual(s.gravados(), ['pix 50'], 'a resposta guardada do desfeito não vale para este')
  })
}

await confere('desfazer outro pagamento não esquece o que está sem confirmação', async () => {
  const s = loja({ total: 150 })
  s.gravar(s.pedido(), { valor: 50, metodo: 'dinheiro' }); s.sincronizar()
  s.pagar = ['tarde', 'nao-chegou']
  await s.receber()
  await s.desfazerUltimo()
  await s.receber()
  const [um, dois] = s.envios()
  assert.equal(dois.chave, um.chave, 'o primeiro ainda pode chegar: a mesma chave')
  s.chegar()
  await fechaDizendoQueJaEsta(s)
  assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('desfazer com a tela ainda sem o pagamento não quebra nem esquece o envio', async () => {
  const s = loja()
  s.pagar = ['tarde']
  await s.receber()
  s.chegar()
  await s.desfazerUltimo()
  await fechaDizendoQueJaEsta(s)
})

await confere('o desfazer que não chegou deixa o pagamento lá: registrar de novo não cobra em dobro', async () => {
  const s = loja()
  s.pagar = ['tarde']
  await s.receber()
  s.chegar(); s.sincronizar()
  s.desfazer = ['nao-chegou']
  assert.ok((await s.desfazerUltimo()).erro)
  await fechaDizendoQueJaEsta(s)
  assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('Pix sem confirmação e troca para débito: avisa que o Pix entrou antes de aceitar outro', async () => {
  const s = loja()
  s.pagar = ['sem-resposta']; s.ler = [null, 'cai']
  await s.receber()
  const trocado = await s.receber(50, 'debito')
  assert.match(trocado.erro, JA_ESTA); assert.match(trocado.erro, OUTRO)
  assert.deepEqual(s.gravados(), ['pix 50'])
  assert.ok(!(await s.receber(50, 'debito'))?.erro)
  assert.deepEqual(s.gravados(), ['pix 50', 'debito 50'])
})

await confere('a troca para débito com o pedido já quitado pelo Pix também avisa, sem oferecer outro', async () => {
  const s = loja({ total: 50 })
  s.pagar = ['sem-resposta']; s.ler = [null, 'cai']
  await s.receber()
  const trocado = await s.receber(50, 'debito')
  assert.match(trocado.erro, JA_ESTA); assert.doesNotMatch(trocado.erro, OUTRO)
  assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('pagamento em outra conversa no meio não troca a chave do que ficou sem resposta', async () => {
  const s = loja({ conversas: ['a', 'b'] })
  s.pagar = ['nao-chegou']
  await s.receber()
  assert.ok(!(await s.receber(50, 'pix', 'b'))?.erro, 'o igual de outro pedido é outro pagamento')
  assert.ok(!(await s.receber())?.erro)
  const [um, , tres] = s.envios()
  assert.equal(tres.chave, um.chave)
  assert.deepEqual([s.gravados(), s.gravados('b')], [['pix 50'], ['pix 50']])
})

await confere('recusa da API não vira dúvida: a frase é a dela e a próxima tentativa sai', async () => {
  const s = loja({ total: 40 })
  assert.match((await s.receber()).erro, /^Pagamento não registrado: Valor do pagamento excede o pendente\.$/)
  assert.ok(!(await s.receber(40))?.erro)
  assert.deepEqual(s.gravados(), ['pix 40'])
})

await confere('com link do Mercado Pago: cancela o link, e o pagamento que entrou sem resposta fecha sem erro', async () => {
  const s = loja({ link: true })
  s.pagar = ['sem-resposta']
  assert.ok(!(await s.receber())?.erro)
  assert.deepEqual(s.chamadas.map((c) => c.tipo), ['leitura', 'forma', 'pagamento', 'leitura'])
  assert.ok(!(await s.receber())?.erro)
  assert.deepEqual(s.gravados(), ['pix 50', 'pix 50'])
})

await confere('link criado em outro aparelho, que a tela não mostrava: nada é enviado e o link fica até confirmar de novo', async () => {
  const s = loja()
  s.criarLink()
  const primeiro = await s.receber()
  assert.equal(primeiro?.erro, 'O pedido tem um link de pagamento em aberto. Nada foi registrado. Marque pago de novo para cancelar o link e registrar o pagamento.')
  assert.equal(s.aviso(), primeiro.erro)
  assert.deepEqual(s.chamadas.map((c) => c.tipo), ['leitura']); assert.deepEqual(s.gravados(), [])
  assert.ok(s.pedido().cobranca.linkPagamento, 'o link segue valendo')
  assert.ok(s.naTela().cobranca.link, 'a tela passa a mostrar o link, com o aviso do formulário')
  assert.ok(!(await s.receber())?.erro)
  assert.deepEqual(s.chamadas.map((c) => c.tipo), ['leitura', 'leitura', 'forma', 'pagamento', 'leitura'])
  assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('link que a tela ainda mostra e outro aparelho já cancelou: registra sem cancelar de novo', async () => {
  const s = loja({ link: true })
  Object.assign(s.pedido(), { status: 'pronto', cobranca: null })
  assert.ok(!(await s.receber())?.erro)
  assert.deepEqual(s.chamadas.map((c) => c.tipo), ['leitura', 'pagamento', 'leitura'])
  assert.deepEqual(s.gravados(), ['pix 50'])
})

await confere('com link cancelado e pedido que passou a esperar aprovação: o aviso diz o próximo passo', async () => {
  for (const falha of ['nao-chegou', '500']) {
    const s = loja({ link: true })
    s.depoisDoLink = 'aguardando_aprovacao_baba'; s.pagar = [falha]
    const r = await s.receber()
    assert.match(r.erro, /O link foi cancelado e o pedido agora espera aprovação/)
    assert.match(s.aviso(), /O link foi cancelado e o pedido agora espera aprovação/)
  }
})

console.log(`\nprova-4136-pagamento-repetido: ${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
