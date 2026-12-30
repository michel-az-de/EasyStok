// #4133, regra pura da pergunta antes de fechar o caixa com diferença grande e da conta do caixa esquecido.
//   node ferramentas/prova-4133-caixa-regra.mjs
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const { conferenciaDaGaveta, esperadoDoEsquecido, perguntaAntesDeFechar } = await import('../src/dominio/caixa.js')

const perguntar = (contado, gaveta) => {
  const p = perguntaAntesDeFechar(contado, conferenciaDaGaveta(contado, gaveta))
  return p && { titulo: p.titulo.replace(/\s/g, ' '), texto: p.texto.replace(/\s/g, ' ') }
}
const FIM = 'Depois de fechado, este caixa não reabre.'

assert.equal(perguntar(null, 100), null, 'K1 sem valor não pergunta')
assert.equal(perguntar(10500, 100), null, 'K1 sobra de R$ 5,00 não pergunta')
assert.equal(perguntar(9500, 100), null, 'K1 falta de R$ 5,00 não pergunta')
assert.deepEqual(perguntar(10501, 100), { titulo: 'Fechar com sobra de R$ 5,01?', texto: `Você contou R$ 105,01 e o esperado na gaveta é R$ 100,00. ${FIM}` })
assert.deepEqual(perguntar(5000, 100), { titulo: 'Fechar com falta de R$ 50,00?', texto: `Você contou R$ 50,00 e o esperado na gaveta é R$ 100,00. ${FIM}` })
console.log('ok    K1 regra da pergunta antes de fechar')

// O caixa esquecido: o que não é do dia da abertura nem de hoje é dos dias do meio, para mais ou para menos.
const venda = (valor) => ({ tipo: 'venda', valor, meio: 'dinheiro', origem: 'Venda' })
const dia = (...linhasExtras) => ({ esquecidoAberto: true, saldoInicial: 100.1, movimentos: [], linhasExtras, dinheiroEsperadoNoFechamento: 100.1, dinheiroEntrouDepois: 30.2 })
assert.deepEqual(esperadoDoEsquecido(dia(venda(30.2))), { esperado: 100.1, entrouDepois: 30.2, noMeio: 0 }, 'sem dia do meio, zero exato')
assert.equal(esperadoDoEsquecido(dia(venda(30.2), venda(45))).noMeio, 45)
assert.equal(esperadoDoEsquecido(dia(venda(30.2), venda(-20))).noMeio, -20)
assert.equal(esperadoDoEsquecido(dia(venda(30.2), { ...venda(45), meio: 'pix' })).noMeio, 0, 'Pix não passa pela gaveta')
assert.equal(esperadoDoEsquecido({ ...dia(venda(30.2)), esquecidoAberto: false }), null)
assert.equal(esperadoDoEsquecido({ ...dia(venda(30.2)), dinheiroEsperadoNoFechamento: null }), null, 'API antiga: a conferência é a de sempre')
console.log('ok    K1 dinheiro dos dias do meio')
