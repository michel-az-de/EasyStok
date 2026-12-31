// #4174: uma chave por texto e por pessoa, até a véspera de o servidor esquecê-la, guardada com o rascunho. Sem navegador.
//   node ferramentas/prova-4174-nota-regra.mjs
import assert from 'node:assert/strict'
import { register } from 'node:module'
// Os módulos do Console importam sem extensão, como o Vite resolve.
register('data:text/javascript,export async function resolve(e,c,n){try{return await n(e,c)}catch(x){if(!e.startsWith("."))throw x;return n(e+".js",c)}}')
const { envioDaNota, envioQueSobra, exigirChaveNoPrazo, falhaDaNota, falhaSemConversa } = await import('../src/aplicacao/envioDaNota.js')
const { criarRascunhosDeNotas } = await import('../src/aplicacao/rascunhosDeNotas.js')
const erro = (status, codigo, message = '') => Object.assign(new Error(message), { status, codigo })

let n = 0
const gerar = () => `chave-${++n}`
const HORA = 3600000
const inicio = Date.parse('2026-12-31T12:00:00Z')
let agora = inicio
Date.now = () => agora
const primeiro = envioDaNota(null, 'Massa al dente.', null, gerar)
assert.deepEqual(primeiro, { texto: 'Massa al dente.', clienteId: null, chave: 'chave-1', em: inicio })
assert.match(envioDaNota(null, 'x', undefined).chave, /^[0-9a-f-]{36}$/)

// Passados os 2 min das outras chaves, é a mesma. A rota também: a conversa ganhou cadastro no meio.
agora = inicio + 23 * HORA - 1
assert.equal(envioDaNota(primeiro, 'Massa al dente.', 'cli-novo', gerar), primeiro)
exigirChaveNoPrazo(primeiro)
assert.deepEqual(envioDaNota(primeiro, 'Sem cebola.', 'cli-novo', gerar), { texto: 'Sem cebola.', clienteId: 'cli-novo', chave: 'chave-2', em: agora })

// Vencida, nada sai: o servidor já a esqueceu, e a mesma chave gravaria outra nota. A tela manda conferir, sem prometer.
agora = inicio + 23 * HORA
const vencida = (() => { try { exigirChaveNoPrazo(primeiro); return null } catch (e) { return e } })()
const CONFIRA = 'Não deu para saber se a nota foi salva. Confira na ficha antes de repetir.'
assert.deepEqual(falhaDaNota(vencida), { texto: CONFIRA, fora: CONFIRA, repetir: false })
assert.equal(envioQueSobra(primeiro, vencida), null, 'conferido, o próximo toque leva chave nova')
exigirChaveNoPrazo(null)

// De um cadastro para outro, a nota é da pessoa nova. A conversa que saiu da lista não trocou de pessoa.
const daAna = envioDaNota(null, 'Massa al dente.', 'cli-ana', gerar)
for (const mesma of ['cli-ana', undefined]) assert.equal(envioDaNota(daAna, 'Massa al dente.', mesma, gerar), daAna)
const daBia = envioDaNota(daAna, 'Massa al dente.', 'cli-bia', gerar)
assert.equal(daBia.clienteId, 'cli-bia'); assert.notEqual(daBia.chave, daAna.chave)

// O rascunho leva o envio para o sessionStorage antes do POST e o traz de volta depois do F5.
const dados = new Map()
const armazenamento = { getItem: (k) => dados.get(k) ?? null, setItem: (k, v) => dados.set(k, v), removeItem: (k) => dados.delete(k) }
const antes = criarRascunhosDeNotas('e:u', armazenamento)
const nota = antes.abrir('c1', 'Renata', 'Massa al dente.')
assert.equal(antes.iniciarGravacao(nota.chave), true)
antes.guardarEnvio(nota.chave, primeiro)
const depois = criarRascunhosDeNotas('e:u', armazenamento).ler().rascunhos[0]
assert.deepEqual(depois.envio, primeiro, 'o F5 no meio do envio não perde a chave')
assert.equal(depois.gravando, false)

// Rascunho de antes desta versão continua valendo; conteúdo estranho não derruba.
const chaveDaAba = [...dados.keys()][0]
dados.set(chaveDaAba, JSON.stringify({ sequencia: 1, rascunhos: [{ id: 'c1', nome: 'Renata', chave: 'e:u:c1:1', texto: 'velho' }] }))
const velho = criarRascunhosDeNotas('e:u', armazenamento).ler().rascunhos[0]
assert.equal(velho.texto, 'velho')
assert.equal(velho.envio, null)
const comEnvio = (envio) => JSON.stringify({ rascunhos: [{ id: 'c1', chave: 'k', texto: 't', envio }] })
for (const lixo of ['{', 'null', ...[null, 'x', 7, [], {}, { texto: 'a' }, { texto: 'a', chave: 3 }, { texto: 'a', chave: '', clienteId: null }, { texto: 'a', chave: 'k', clienteId: 9, em: 1 },
  { texto: 'a', chave: 'k', clienteId: null }, { texto: 'a', chave: 'k', clienteId: null, em: 'ontem' }].map(comEnvio)]) {
  dados.set(chaveDaAba, lixo)
  const lidos = criarRascunhosDeNotas('e:u', armazenamento).ler().rascunhos
  assert.ok(lidos.every((r) => r.envio === null), lixo)
}
// Na repetição a faixa fica na tela; no botão normal ela sai.
const m = criarRascunhosDeNotas('e:u2', armazenamento)
const outra = m.abrir('c1', 'Renata', 'x')
m.falharGravacao(outra.chave, 'frase', true)
m.iniciarGravacao(outra.chave, true)
assert.deepEqual([m.ler().rascunhos[0].erro, m.ler().rascunhos[0].repetir], ['frase', true])
m.falharGravacao(outra.chave, 'frase', true)
m.iniciarGravacao(outra.chave)
assert.equal(m.ler().rascunhos[0].erro, null)

// Quem saiu da conta não deixa nota no aparelho, nem quando a falha do envio chega depois.
const saiu = criarRascunhosDeNotas('e:u3', armazenamento)
const deixada = saiu.abrir('c1', 'Renata', 'x')
assert.ok([...dados.keys()].some((k) => k.endsWith('e:u3')))
saiu.iniciarGravacao(deixada.chave)
saiu.descartar()
saiu.guardarEnvio(deixada.chave, null)
saiu.falharGravacao(deixada.chave, 'frase', true)
saiu.guardar(deixada.chave, { texto: 'x', inicio: 1, fim: 1, rolagem: 0 })
assert.ok(![...dados.keys()].some((k) => k.endsWith('e:u3')))

const SEM_RESPOSTA = 'Não deu para saber se a nota foi salva. Pode tentar de novo: não vai duplicar.'
assert.deepEqual(falhaDaNota(erro(500, 'INTERNAL_ERROR')), { texto: SEM_RESPOSTA, fora: SEM_RESPOSTA, repetir: true })
assert.equal(falhaDaNota(erro(0, 'TEMPO_ESGOTADO')).repetir, true)
// Fora da nota, "aqui" seria outro lugar.
assert.deepEqual(falhaDaNota(erro(400, 'X', 'Use até 500 caracteres')), { texto: 'A nota não foi salva. Use até 500 caracteres. O que você digitou continua aqui.',
  fora: 'A nota não foi salva. Use até 500 caracteres. O que você digitou continua na nota.', repetir: false })
// A conversa saiu da lista e nada saiu agora: com um envio anterior sem resposta, a nota pode ter entrado.
assert.deepEqual(falhaSemConversa(false), { texto: 'A nota não foi salva. O que você digitou continua aqui.', fora: 'A nota não foi salva. O que você digitou continua na nota.', repetir: false })
assert.deepEqual(falhaSemConversa(true), { texto: CONFIRA, fora: CONFIRA, repetir: false })
assert.equal(falhaDaNota(erro(409, 'IDEMPOTENCY_IN_FLIGHT', 'Ainda gravando.')).repetir, true)
assert.equal(envioQueSobra(primeiro, erro(409, 'IDEMPOTENCY_IN_FLIGHT')), primeiro)
assert.equal(envioQueSobra(primeiro, erro(422, 'IDEMPOTENCY_PAYLOAD_MISMATCH')), null, 'sem beco: a próxima tentativa leva chave nova')
console.log('prova-4174-nota-regra ok')
