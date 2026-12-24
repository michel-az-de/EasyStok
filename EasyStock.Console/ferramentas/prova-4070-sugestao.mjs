// #4070: a sugestão da Claude e as perguntas prontas, sem tela: quando pede, a guarda por fala, 204, 503 e a prioridade do rascunho.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

// O `src` importa sem extensão, como o Vite resolve.
registerHooks({ resolve(alvo, contexto, proximo) {
  return proximo(alvo.startsWith('.') && !/\.[a-z]+$/i.test(alvo) ? `${alvo}.js` : alvo, contexto)
} })
const { chaveDaSugestao, criarSugestoes, DESLIGADA_POR_MS } = await import('../src/dominio/sugestaoDeResposta.js')
const { PERGUNTAS_SUGERIDAS, perguntasQueFaltam } = await import('../src/dominio/perguntasSugeridas.js')

const fala = (id, dir = 'in') => ({ id, dir })
const base = { conversaId: 'c1', mensagens: [fala('m0', 'out'), fala('m1'), fala('s1', 'sistema')], pode: true, temRascunho: false, ativo: true }
assert.equal(chaveDaSugestao(base), 'c1:m1') // nota do sistema não conta como resposta
assert.equal(chaveDaSugestao({ ...base, mensagens: [fala('m1'), fala('m2', 'out')] }), null) // já respondida
assert.equal(chaveDaSugestao({ ...base, mensagens: [] }), null)
assert.equal(chaveDaSugestao({ ...base, pode: false }), null)
assert.equal(chaveDaSugestao({ ...base, ativo: false }), null)
assert.equal(chaveDaSugestao({ ...base, temRascunho: true }), null) // o rascunho da assistente (#3900) tem prioridade

function montar(resposta, agora) {
  const pedidos = [], fila = []
  const loja = criarSugestoes({
    agora,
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

let relogio = 1000
m = montar((n) => { if (n === 1) throw Object.assign(new Error('x'), { status: 503 }); return { texto: 'Voltou' } }, () => relogio)
m.loja.observar('a', 'c1'); await m.passar()
relogio += DESLIGADA_POR_MS - 1
m.loja.observar('b', 'c2'); await m.passar()
assert.equal(m.pedidos.length, 1, '503 desliga por 5 minutos')
assert.equal(m.loja.ligada(), false)
assert.equal(m.loja.ver('a'), null)
relogio += 1
assert.equal(DESLIGADA_POR_MS, 5 * 60 * 1000)
assert.equal(m.loja.ligada(), true, 'passados os 5 minutos, volta')
m.loja.observar('a', 'c1'); await m.passar()
assert.equal(m.pedidos.length, 1, 'a mesma fala não é pedida de novo')
m.loja.observar('b', 'c2'); await m.passar()
assert.equal(m.loja.ver('b').texto, 'Voltou')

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
// Os campos são os do pedido traduzido da API (`pedidoDaApi`).
const daApi = (extra) => ids({ pedido: { totalApi: 50, pagamentosApi: [], itens: [{}], cobranca: null, frete: 0, ...extra } })
const emDinheiro = daApi({ alocadoApi: 50, pagamentosApi: [{ valor: 50, coberto: 50, meio: 'dinheiro' }] })
assert.ok(!emDinheiro.includes('pagamento'), 'pago em dinheiro não pergunta a forma')
assert.ok(!emDinheiro.includes('confirmar'), 'pago não confirma total')
const metade = daApi({ alocadoApi: 20 })
assert.ok(metade.includes('pagamento') && metade.includes('confirmar'), 'falta pagar: as duas continuam')
assert.ok(!daApi({ frete: 8 }).includes('entrega-ou-retirada'), 'com frete já é entrega')
assert.ok(daApi({}).includes('entrega-ou-retirada'))
for (const p of PERGUNTAS_SUGERIDAS) assert.doesNotMatch(`${p.titulo} ${p.texto}`, /[—–]/)
console.log('ok prova-4070-sugestao')
