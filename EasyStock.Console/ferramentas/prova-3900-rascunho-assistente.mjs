/* eslint-disable no-console */
// Prova da #3900 (passo 3): o rascunho que a assistente deixa na conversa (modo sombra).
//   1. sem rascunho (texto nulo) ou com a leitura falhando, não há cartão;
//   2. com rascunho, o cartão mostra o texto, o título com a persona e há quanto tempo foi escrito;
//   3. Enviar usa o envio que a tela já tem, com o texto do rascunho, e o cartão some; se o envio falha, volta;
//   4. Editar põe o texto no campo e esconde o cartão; havendo texto antes, o aviso Desfazer o devolve;
//   5. Descartar some na hora; com Desfazer o DELETE não sai, sem Desfazer sai depois do prazo;
//   6. última mensagem do cliente sem rascunho: relê a cada volta do ciclo; rascunho chegou ou última da equipe: não relê;
//   7. o rascunho é da conversa: trocar de conversa não leva o cartão, e resposta atrasada não vaza.
//
//   node ferramentas/prova-3900-rascunho-assistente.mjs

import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const { tituloDoRascunho, rascunhoDaApi, quandoFoiEscrito, ultimaMensagemEDoCliente } = await import('../src/dominio/rascunhoDaAssistente.js')
const { criarRascunhoDaAssistente, rascunhoVisivel } = await import('../src/aplicacao/rascunhoDaAssistente.js')

let passou = 0
const falhas = []
const confere = async (descricao, fn) => {
  try { await fn(); passou += 1 } catch (erro) { falhas.push(`${descricao}: ${erro.message}`) }
}

const ISO = '2026-12-21T12:00:00.000Z'
const DADOS = { texto: 'Oi! Posso te ajudar com o cardápio?', em: ISO, persona: 'Baba' }

// Relógio que só anda quando a prova manda.
function relogioFalso() {
  const fila = []
  return {
    agendar: (fn, ms) => { const t = { fn, ms }; fila.push(t); return t },
    cancelar: (t) => { const i = fila.indexOf(t); if (i >= 0) fila.splice(i, 1) },
    agora: () => 0,
    passar: () => { for (const t of fila.splice(0)) t.fn() },
    pendentes: () => fila.length,
  }
}

function montar({ respostas = {}, falhaNaLeitura = false } = {}) {
  const relogio = relogioFalso()
  const chamadas = { ler: [], descartar: [], descartarEm: [] }
  const loja = criarRascunhoDaAssistente({
    ler: async (id) => {
      chamadas.ler.push(id)
      if (falhaNaLeitura) throw new Error('fora do ar')
      return typeof respostas[id] === 'function' ? respostas[id]() : (respostas[id] ?? { texto: null, em: null, persona: 'Baba' })
    },
    descartar: async (id, em) => { chamadas.descartar.push(id); chamadas.descartarEm.push(em) },
    prazoMs: 8000,
    relogio,
  })
  const ver = (id) => rascunhoVisivel(loja.ver(), id)
  return { loja, relogio, chamadas, ver }
}

function campoFalso(texto = '') {
  const campo = { texto, ler: () => campo.texto, escrever: (t) => { campo.texto = t } }
  return campo
}

await confere('dominio: título com e sem persona', () => {
  assert.equal(tituloDoRascunho('Baba'), 'Rascunho da Baba')
  assert.equal(tituloDoRascunho(''), 'Rascunho da assistente')
  assert.equal(tituloDoRascunho(null), 'Rascunho da assistente')
})

await confere('dominio: texto nulo ou em branco não é rascunho', () => {
  assert.equal(rascunhoDaApi({ texto: null, em: null, persona: 'Baba' }), null)
  assert.equal(rascunhoDaApi({ texto: '   ', em: ISO, persona: 'Baba' }), null)
  assert.equal(rascunhoDaApi(null), null)
  assert.deepEqual(rascunhoDaApi(DADOS), { texto: DADOS.texto, em: ISO, persona: 'Baba' })
})

await confere('dominio: há quanto tempo foi escrito', () => {
  const agora = new Date(ISO).getTime() + 5 * 60000
  assert.equal(quandoFoiEscrito(ISO, agora), 'há 5 min')
  assert.equal(quandoFoiEscrito(ISO, new Date(ISO).getTime() + 10000), 'agora')
  assert.equal(quandoFoiEscrito(null, agora), null)
})

await confere('sem rascunho não mostra cartão', async () => {
  const { loja, ver } = montar()
  await loja.carregar('c1')
  assert.equal(ver('c1'), null)
})

await confere('leitura que falha não quebra e não mostra cartão', async () => {
  const { loja, ver } = montar({ falhaNaLeitura: true })
  await loja.carregar('c1')
  assert.equal(ver('c1'), null)
})

await confere('com rascunho mostra o texto inteiro', async () => {
  const { loja, ver } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  assert.equal(ver('c1').texto, DADOS.texto)
  assert.equal(ver('c1').persona, 'Baba')
})

await confere('Enviar usa o envio da tela com o texto do rascunho e o cartão some', async () => {
  const { loja, ver } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  const enviados = []
  const ok = await loja.enviar('c1', async (texto) => { enviados.push(texto); assert.equal(ver('c1'), null, 'some na hora'); return true })
  assert.equal(ok, true)
  assert.deepEqual(enviados, [DADOS.texto])
  assert.equal(ver('c1'), null)
  await loja.carregar('c1') // a leitura seguinte devolve o mesmo rascunho: continua escondido
  assert.equal(ver('c1'), null)
})

await confere('Enviar duas vezes seguidas manda uma só', async () => {
  const { loja } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  let n = 0
  const envio = async () => { n += 1; return true }
  await Promise.all([loja.enviar('c1', envio), loja.enviar('c1', envio)])
  assert.equal(n, 1)
})

await confere('Enviar que falha devolve o cartão', async () => {
  const { loja, ver } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  assert.equal(await loja.enviar('c1', async () => false), false)
  assert.equal(ver('c1').texto, DADOS.texto)
  assert.equal(await loja.enviar('c1', async () => { throw new Error('x') }), false)
  assert.equal(ver('c1').texto, DADOS.texto)
})

await confere('Editar preenche o campo, esconde o cartão e, sem texto antes, não avisa', async () => {
  const { loja, ver } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  const campo = campoFalso('')
  const avisos = []
  loja.editar('c1', campo, (a) => avisos.push(a))
  assert.equal(campo.texto, DADOS.texto)
  assert.equal(ver('c1'), null)
  assert.equal(avisos.length, 0)
})

await confere('Editar sobre texto digitado avisa e o Desfazer devolve o texto e o cartão', async () => {
  const { loja, ver } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  const campo = campoFalso('Bom dia, tudo bem?')
  const avisos = []
  loja.editar('c1', campo, (a) => avisos.push(a))
  assert.equal(campo.texto, DADOS.texto)
  assert.equal(avisos.length, 1)
  assert.equal(avisos[0].acao.rotulo, 'Desfazer')
  avisos[0].acao.aoAgir()
  assert.equal(campo.texto, 'Bom dia, tudo bem?')
  assert.equal(ver('c1').texto, DADOS.texto)
})

await confere('Descartar some na hora; com Desfazer o DELETE não sai', async () => {
  const { loja, relogio, chamadas, ver } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  const avisos = []
  loja.descartar('c1', (a) => avisos.push(a))
  assert.equal(ver('c1'), null)
  assert.equal(avisos[0].acao.rotulo, 'Desfazer')
  avisos[0].acao.aoAgir()
  relogio.passar()
  assert.deepEqual(chamadas.descartar, [])
  assert.equal(ver('c1').texto, DADOS.texto)
})

await confere('Descartar sem Desfazer chama o DELETE ao fim do prazo', async () => {
  const { loja, relogio, chamadas, ver } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  loja.descartar('c1', () => {})
  assert.deepEqual(chamadas.descartar, [])
  relogio.passar()
  await new Promise((r) => setTimeout(r, 0))
  assert.deepEqual(chamadas.descartar, ['c1'])
  assert.equal(ver('c1'), null)
})

await confere('sair da tela com descarte pendente manda o DELETE na hora', async () => {
  const { loja, chamadas } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  loja.descartar('c1', () => {})
  loja.descarregar()
  await new Promise((r) => setTimeout(r, 0))
  assert.deepEqual(chamadas.descartar, ['c1'])
})

await confere('o DELETE leva o `em` do rascunho descartado, como veio do GET', async () => {
  const { loja, relogio, chamadas } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  loja.descartar('c1', () => {})
  relogio.passar()
  await new Promise((r) => setTimeout(r, 0))
  assert.deepEqual(chamadas.descartarEm, [ISO])
})

await confere('descartar D1 não apaga o D2 que chegou nos 8 s do Desfazer', async () => {
  const D2 = { texto: 'Outro rascunho', em: '2026-12-21T12:00:30.000Z', persona: 'Baba' }
  const respostas = { c1: DADOS }
  const { loja, relogio, chamadas, ver } = montar({ respostas })
  await loja.carregar('c1')
  loja.descartar('c1', () => {})
  respostas.c1 = D2
  await loja.carregar('c1')
  relogio.passar()
  await new Promise((r) => setTimeout(r, 0))
  assert.deepEqual(chamadas.descartarEm, [ISO])
  assert.equal(ver('c1').texto, D2.texto)
})

await confere('descartar D1 e depois D2 dentro do prazo: saem os dois DELETE, cada um com o seu `em`', async () => {
  const D2 = { texto: 'Outro rascunho', em: '2026-12-21T12:00:30.000Z', persona: 'Baba' }
  const respostas = { c1: DADOS }
  const { loja, relogio, chamadas, ver } = montar({ respostas })
  await loja.carregar('c1')
  loja.descartar('c1', () => {})
  respostas.c1 = D2
  await loja.carregar('c1')
  loja.descartar('c1', () => {})
  relogio.passar()
  await new Promise((r) => setTimeout(r, 0))
  assert.deepEqual(chamadas.descartarEm, [ISO, D2.em])
  assert.equal(ver('c1'), null)
  assert.equal(loja.ver().c1.rascunho, null)
})

await confere('Desfazer do aviso de D1 não traz de volta o D2 que também foi descartado', async () => {
  const D2 = { texto: 'Outro rascunho', em: '2026-12-21T12:00:30.000Z', persona: 'Baba' }
  const respostas = { c1: DADOS }
  const { loja, relogio, chamadas, ver } = montar({ respostas })
  const avisos = []
  await loja.carregar('c1')
  loja.descartar('c1', (aviso) => avisos.push(aviso))
  respostas.c1 = D2
  await loja.carregar('c1')
  loja.descartar('c1', (aviso) => avisos.push(aviso))
  avisos[0].acao.aoAgir()
  assert.equal(ver('c1'), null)
  relogio.passar()
  await new Promise((r) => setTimeout(r, 0))
  assert.deepEqual(chamadas.descartarEm, [D2.em])
})

await confere('última mensagem do cliente sem rascunho: relê a cada volta do ciclo', async () => {
  const resp = { c1: { texto: null, em: null, persona: 'Baba' } }
  const { loja, chamadas, ver } = montar({ respostas: resp })
  await loja.carregar('c1')
  assert.equal(chamadas.ler.length, 1)
  assert.equal(loja.voltaDoCiclo('c1', { ultimaDoCliente: true }), true)
  assert.equal(loja.voltaDoCiclo('c1', { ultimaDoCliente: true }), true)
  await new Promise((r) => setTimeout(r, 0))
  assert.equal(chamadas.ler.length, 3)
  resp.c1 = DADOS // a assistente gravou
  loja.voltaDoCiclo('c1', { ultimaDoCliente: true })
  await new Promise((r) => setTimeout(r, 0))
  assert.equal(ver('c1').texto, DADOS.texto)
})

await confere('rascunho chegou: para de reler (mesmo escondido)', async () => {
  const { loja, chamadas } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  assert.equal(loja.voltaDoCiclo('c1', { ultimaDoCliente: true }), false)
  await loja.enviar('c1', async () => true)
  assert.equal(loja.voltaDoCiclo('c1', { ultimaDoCliente: true }), false)
  assert.equal(chamadas.ler.length, 1)
})

await confere('última mensagem da equipe: não relê', async () => {
  const { loja, chamadas } = montar()
  await loja.carregar('c1')
  assert.equal(loja.voltaDoCiclo('c1', { ultimaDoCliente: false }), false)
  assert.equal(chamadas.ler.length, 1)
})

await confere('dominio: a última mensagem é do cliente?', () => {
  assert.equal(ultimaMensagemEDoCliente([{ dir: 'out' }, { dir: 'in' }]), true)
  assert.equal(ultimaMensagemEDoCliente([{ dir: 'in' }, { dir: 'out' }]), false)
  assert.equal(ultimaMensagemEDoCliente([]), false)
  assert.equal(ultimaMensagemEDoCliente(undefined), false)
})

await confere('o rascunho é da conversa: c2 não vê o de c1', async () => {
  const { loja, ver } = montar({ respostas: { c1: DADOS } })
  await loja.carregar('c1')
  assert.equal(ver('c2'), null)
  await loja.carregar('c2')
  assert.equal(ver('c2'), null)
  assert.equal(ver('c1').texto, DADOS.texto)
})

await confere('leitura atrasada de uma conversa não pisa na leitura mais nova dela', async () => {
  let soltar
  const lenta = new Promise((r) => { soltar = r })
  let chamada = 0
  const { loja, ver } = montar({
    respostas: { c1: () => (++chamada === 1 ? lenta : { ...DADOS, texto: 'novo', em: '2026-12-21T12:01:00.000Z' }) },
  })
  const primeira = loja.carregar('c1')
  await loja.carregar('c1')
  soltar(DADOS)
  await primeira
  assert.equal(ver('c1').texto, 'novo')
})

await confere('rascunho novo (outro carimbo) volta depois de enviar o anterior', async () => {
  const resp = { c1: DADOS }
  const { loja, ver } = montar({ respostas: resp })
  await loja.carregar('c1')
  await loja.enviar('c1', async () => true)
  resp.c1 = { ...DADOS, texto: 'Outra ideia', em: '2026-12-21T12:09:00.000Z' }
  await loja.carregar('c1')
  assert.equal(ver('c1').texto, 'Outra ideia')
})

if (falhas.length) {
  console.error(`prova-3900-rascunho-assistente: ${falhas.length} falha(s), ${passou} ok`)
  for (const f of falhas) console.error(' - ' + f)
  process.exit(1)
}
console.log(`prova-3900-rascunho-assistente: ${passou} verificações ok`)
