// #4070: a sugestão da Claude e as perguntas prontas, sem tela: quando pede, a guarda por fala, 204, 503 e a prioridade do rascunho.
import assert from 'node:assert/strict'
import { chaveDaSugestao, criarSugestoes } from '../src/dominio/sugestaoDeResposta.js'
import { PERGUNTAS_SUGERIDAS, perguntasQueFaltam } from '../src/dominio/perguntasSugeridas.js'

const fala = (id, dir = 'in') => ({ id, dir })
const base = { conversaId: 'c1', mensagens: [fala('m0', 'out'), fala('m1'), fala('s1', 'sistema')], pode: true, temRascunho: false, ativo: true }
assert.equal(chaveDaSugestao(base), 'c1:m1') // nota do sistema não conta como resposta
assert.equal(chaveDaSugestao({ ...base, mensagens: [fala('m1'), fala('m2', 'out')] }), null) // já respondida
assert.equal(chaveDaSugestao({ ...base, mensagens: [] }), null)
assert.equal(chaveDaSugestao({ ...base, pode: false }), null)
assert.equal(chaveDaSugestao({ ...base, ativo: false }), null)
assert.equal(chaveDaSugestao({ ...base, temRascunho: true }), null) // o rascunho da assistente (#3900) tem prioridade

function montar(resposta) {
  const pedidos = [], fila = []
  const loja = criarSugestoes({
    pedir: async (id) => { pedidos.push(id); return resposta(pedidos.length) },
    agendar: (fn, ms) => { const t = { fn, ms }; fila.push(t); return t },
    cancelar: (t) => { fila.splice(fila.indexOf(t), 1) },
  })
  const passar = async () => { for (const t of fila.splice(0)) await t.fn() }
  return { loja, pedidos, fila, passar }
}

let m = montar((n) => ({ texto: ` Resposta ${n} ` }))
m.loja.observar('c1:m1', 'c1')()
await m.passar()
assert.equal(m.pedidos.length, 0, 'saiu antes dos 600 ms: não pede')
m.loja.observar('c1:m1', 'c1')
assert.equal(m.fila[0].ms, 600)
await m.passar()
assert.equal(m.loja.ver('c1:m1').texto, 'Resposta 1')
m.loja.observar('c1:m1', 'c1')
await m.passar()
assert.equal(m.pedidos.length, 1, 'voltar à conversa não pede de novo')
await m.loja.outra('c1:m1', 'c1')
assert.equal(m.loja.ver('c1:m1').texto, 'Resposta 2')
m.loja.dispensar('c1:m1')
assert.equal(m.loja.ver('c1:m1').texto, null)
m.loja.observar('c1:m1', 'c1')
await m.passar()
assert.equal(m.pedidos.length, 2, 'descartada não volta')

m = montar(() => null) // 204
m.loja.observar('a', 'c1'); await m.passar()
assert.deepEqual(m.loja.ver('a'), { pensando: false, texto: null })

m = montar(() => { throw Object.assign(new Error('x'), { status: 404 }) })
m.loja.observar('a', 'c1'); await m.passar()
assert.equal(m.loja.ver('a').texto, null)
m.loja.observar('b', 'c2'); await m.passar()
assert.equal(m.pedidos.length, 2, 'erro comum não desliga')

m = montar(() => { throw Object.assign(new Error('x'), { status: 503 }) })
m.loja.observar('a', 'c1'); await m.passar()
m.loja.observar('b', 'c2'); await m.passar()
assert.equal(m.pedidos.length, 1, '503 desliga até recarregar')
assert.equal(m.loja.ver('a'), null)

const ids = (c) => perguntasQueFaltam(c).map((p) => p.id)
assert.deepEqual(ids({}), PERGUNTAS_SUGERIDAS.map((p) => p.id))
assert.equal(PERGUNTAS_SUGERIDAS.length, 11)
assert.deepEqual(ids({}).slice(0, 4), ['endereco', 'casa-ou-predio', 'data-horario', 'pessoas'])
const cheia = ids({
  origem: { fonte: 'instagram' },
  cliente: { endereco: 'Rua A, 10, apto 3, Centro', observacoes: 'Alergia a camarão', tags: [] },
  pedido: { janela: 'j1', itens: ['1× Nhoque'], cobranca: { forma: 'pix' } },
})
for (const id of ['endereco', 'casa-ou-predio', 'data-horario', 'pessoas', 'alergia', 'pagamento', 'como-conheceu']) assert.ok(!cheia.includes(id), id)
assert.ok(cheia.includes('confirmar'))
assert.ok(ids({ cliente: { endereco: 'Rua A, 10, Centro' } }).includes('casa-ou-predio'))
assert.ok(ids({ origem: { fonte: 'direto' } }).includes('como-conheceu'))
for (const p of PERGUNTAS_SUGERIDAS) assert.doesNotMatch(`${p.titulo} ${p.texto}`, /[—–]/)
console.log('ok prova-4070-sugestao')
