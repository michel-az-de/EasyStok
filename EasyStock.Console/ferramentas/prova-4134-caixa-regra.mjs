// #4134, fechar o caixa certo: a regra pura (qual caixa está aberto e o que aconteceu com a contagem).
//   node ferramentas/prova-4134-caixa-regra.mjs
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

const regra = await import('../src/dominio/aberturaDaLoja.js')
const { conferenciaDaGaveta } = await import('../src/dominio/caixa.js')
const falhas = []
const caso = (nome, fn) => {
  try { fn(); console.log(`ok    ${nome}`) } catch (e) { falhas.push(nome); console.log(`FALHA ${nome}\n      ${e.message.split('\n')[0]}`) }
}
const HOJE = '2026-12-29', ONTEM = '2026-12-27'
const fechamento = { valorContado: 100.1, fechadoPorNome: 'Ana Paula', fechadoEm: '2026-12-29T21:00:00Z' }

caso('K2 o caixa aberto é o do dia, o do esquecido é o dia em que abriu, e fechado não é nenhum', () => {
  const { dataDoCaixaAberto } = regra
  assert.equal(dataDoCaixaAberto(null), null)
  assert.equal(dataDoCaixaAberto({ data: HOJE, aberto: true }), HOJE)
  assert.equal(dataDoCaixaAberto({ data: HOJE, aberto: true, esquecidoAberto: true, abertoDesde: ONTEM }), ONTEM)
  assert.equal(dataDoCaixaAberto({ data: HOJE, aberto: false, fechado: true }), null)
  assert.equal(dataDoCaixaAberto({ data: HOJE, aberto: false, fechado: false }), null)
})
caso('K4 sem envio meu é de outro, mesmo com o mesmo valor', () => {
  assert.equal(regra.desfechoDoFechamento({ fechamento, contado: 100.1, enviou: false }), 'outro')
})
caso('K5 e K6 com envio, compara o contado em centavos; sem valor é dúvida', () => {
  const { desfechoDoFechamento: d } = regra
  assert.equal(d({ fechamento, contado: 100.10000001, enviou: true }), 'meu')
  assert.equal(d({ fechamento, contado: 100, enviou: true }), 'outro')
  assert.equal(d({ fechamento: null, contado: 100, enviou: true }), 'duvida')
  assert.equal(d({ fechamento: { valorContado: null }, contado: 0, enviou: true }), 'outro')
})
caso('K4 a K6 a frase de cada desfecho, com nome e hora só quando vierem', () => {
  const { fraseDoDesfecho: f } = regra
  assert.match(f('outro', { data: HOJE, hoje: HOJE, fechamento }), /^Este caixa já foi fechado às 18:00 por Ana Paula, com R\$\s100,10 na gaveta\. A sua contagem não foi gravada\.$/)
  assert.equal(f('outro', { data: HOJE, hoje: HOJE, fechamento: { ...fechamento, valorContado: null } }), 'Este caixa já foi fechado às 18:00 por Ana Paula. A sua contagem não foi gravada.')
  assert.equal(f('outro', { data: HOJE, hoje: HOJE, fechamento: null }), 'Este caixa já foi fechado. A sua contagem não foi gravada.')
  assert.equal(f('outro', { data: ONTEM, hoje: HOJE, fechamento: null }), 'O caixa de 27/12 já foi fechado. A sua contagem não foi gravada.')
  assert.equal(f('duvida', { data: HOJE, hoje: HOJE, fechamento: null }), 'Este caixa foi fechado. Confira o valor contado.')
  assert.equal(f('duvida', { data: ONTEM, hoje: HOJE, fechamento: null }), 'O caixa de 27/12 foi fechado. Confira o valor contado.')
  assert.match(f('meu', { data: HOJE, hoje: HOJE, fechamento }), /^Caixa fechado com R\$\s100,10 na gaveta\.$/)
  assert.match(f('meu', { data: ONTEM, hoje: HOJE, fechamento }), /^Caixa de 27\/12 fechado com R\$\s100,10 na gaveta\.$/)
})
caso('K10 a frase da diferença grande muda só na confirmação da abertura', () => {
  assert.equal(conferenciaDaGaveta(0, 100).gravidade, 'Diferença grande: conte de novo antes de fechar.')
  assert.equal(conferenciaDaGaveta(0, 100, regra.DIFERENCA_GRANDE_NA_ABERTURA).gravidade, 'Diferença grande: conte de novo antes de confirmar.')
})
if (falhas.length) { console.log(`${falhas.length} falha(s)`); process.exit(1) }
