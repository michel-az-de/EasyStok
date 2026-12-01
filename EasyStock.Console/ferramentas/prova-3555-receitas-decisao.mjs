/* eslint-disable no-console */
// Prova da #3555: o que a lista de Receitas calcula para a decisão (regras puras).
//   - tamanho do prato lido do texto, em g ou ml;
//   - custo da unidade vendida (porções, peso e volume), margem só de insumos e preço por kg ou litro;
//   - resumo, filtros, busca sem acento e ordenação.
//
//   node ferramentas/prova-3555-receitas-decisao.mjs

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

const { tamanhoDoTexto, analisarReceitas, resumoDasReceitas, filtrarAnalises, ordenarAnalises } = await import('../src/dominio/analiseDeReceitas.js')
const { rotuloDoRendimento } = await import('../src/aplicacao/receitas.js')

let passou = 0
const falhas = []
const confere = (descricao, fn) => {
  try {
    fn()
    passou += 1
    console.log('ok    ' + descricao)
  } catch (erro) {
    falhas.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' ')}`)
  }
}
const perto = (a, b) => assert.ok(a != null && Math.abs(a - b) < 1e-9, `${a} não é ${b}`)

const receita = (extra = {}) => ({ sku: 'i-1', nome: 'Lasanha 500 g', linhas: 2, rendimento: 1, unidadeRendimento: 'Un', custoTotal: 7, custoPorRendimento: 7, porcoes: 0, ...extra })
const prato = (extra = {}) => ({ sku: 'i-1', preco: 30, porcao: '500 g', porcoes: 0, ...extra })
const uma = (r = {}, p = {}) => analisarReceitas([receita(r)], [prato(p)])[0]

confere('tamanho: g, kg, ml e litro viram número na base', () => {
  const casos = [['500 g', 500, 'massa'], ['1 kg', 1000, 'massa'], ['1,2 kg', 1200, 'massa'], ['1.200 g', 1200, 'massa'], ['250 ml', 250, 'volume'], ['1 L', 1000, 'volume'], ['1,5 litro', 1500, 'volume'], ['1.500 ml', 1500, 'volume']]
  for (const [texto, valor, grandeza] of casos) assert.deepEqual(tamanhoDoTexto(texto), { valor, grandeza }, texto)
})
confere('tamanho: texto ambíguo ou sem medida não é lido', () => {
  for (const texto of ['2x300 g', '350 a 400 g', '2 x 250 ml', '1/2 L', '1 500 ml', 'Individual', '6 unidades', '', null, '0 ml']) assert.equal(tamanhoDoTexto(texto), null, String(texto))
})

confere('Un: o custo é o custo por porção do EasyStok e a margem é só de insumos', () => {
  const a = uma()
  assert.equal(a.situacao, 'comCusto')
  assert.equal(a.custo, 7)
  perto(a.margem, 23)
  perto(a.margemPct, 23 / 30 * 100)
  assert.deepEqual(a.precoPorBase, { valor: 60, unidade: 'kg' })
  assert.equal(a.peloPeso, false)
  assert.equal(a.motivo, null)
})
confere('G: custo total / gramas da receita x gramas do prato, pelo peso', () => {
  const a = uma({ rendimento: 2000, unidadeRendimento: 'G', custoTotal: 40, custoPorRendimento: 0.02 })
  perto(a.custo, 10)
  perto(a.margem, 20)
  assert.equal(a.peloPeso, true)
})
confere('Kg: usa o custo total, e não o custo por kg arredondado', () => {
  const a = uma({ rendimento: 3, unidadeRendimento: 'Kg', custoTotal: 20, custoPorRendimento: 6.67 }, { porcao: '600 g' })
  perto(a.custo, 4)
})
confere('Ml: custo pelo volume e preço por litro', () => {
  const a = uma({ rendimento: 1000, unidadeRendimento: 'Ml', custoTotal: 8 }, { porcao: '250 ml', preco: 12 })
  perto(a.custo, 2)
  assert.deepEqual(a.precoPorBase, { valor: 48, unidade: 'L' })
  assert.equal(a.peloPeso, true)
  assert.equal(a.grandeza, 'volume', 'a lista escreve pelo volume')
  assert.deepEqual(['Ml', 'Un'].map(rotuloDoRendimento), ['ml', 'porções'])
})
confere('L: litro vale 1000 ml', () => {
  perto(uma({ rendimento: 2, unidadeRendimento: 'L', custoTotal: 30 }, { porcao: '500 ml' }).custo, 7.5)
})
confere('uma porção só: em porções a margem vale e não é vários tamanhos', () => {
  const a = uma({ porcoes: 1 }, { porcoes: 1 })
  assert.deepEqual([a.custo, a.margem, a.precoPorBase, a.variosTamanhos, a.motivo, a.situacao], [7, 23, null, false, null, 'comCusto'])
})
confere('uma porção só: em peso não há custo, porque o tamanho do item pode não ser o da porção', () => {
  const a = uma({ rendimento: 2, unidadeRendimento: 'Kg', custoTotal: 40, porcoes: 1 }, { porcao: '500 g', porcoes: 1 })
  assert.deepEqual([a.custo, a.margem, a.precoPorBase, a.variosTamanhos, a.peloPeso], [null, null, null, false, false])
  assert.equal(a.motivo, 'informe o rendimento em porções')
})
confere('porções: em peso não há custo, margem nem preço por kg', () => {
  const a = uma({ rendimento: 2, unidadeRendimento: 'Kg', custoTotal: 40 }, { porcoes: 3 })
  assert.deepEqual([a.custo, a.margem, a.margemPct, a.precoPorBase, a.peloPeso], [null, null, null, null, false])
  assert.equal(a.motivo, 'vários tamanhos')
  assert.equal(a.situacao, 'incompleta')
})
confere('porções: em porções o custo vale, mas o menor preço não vira margem', () => {
  const a = uma({ porcoes: 3 })
  assert.deepEqual([a.custo, a.margem, a.precoPorBase, a.tamanhos], [7, null, null, 3])
  assert.equal(a.motivo, 'vários tamanhos')
})
confere('grandeza diferente: receita em kg e prato em ml fica sem custo', () => {
  const a = uma({ rendimento: 2, unidadeRendimento: 'Kg', custoTotal: 40 }, { porcao: '250 ml' })
  assert.deepEqual([a.custo, a.margem, a.motivo], [null, null, 'prato em ml, receita em peso'])
})
confere('tamanho ilegível: receita em peso fica sem custo', () => {
  const a = uma({ rendimento: 2, unidadeRendimento: 'Kg', custoTotal: 40 }, { porcao: '350 a 400 g' })
  assert.deepEqual([a.custo, a.precoPorBase, a.motivo], [null, null, 'tamanho do prato não lido'])
})
confere('sem preço: o custo fica, a margem não', () => {
  for (const preco of [null, 0, undefined]) {
    const a = uma({}, { preco })
    assert.deepEqual([a.preco, a.custo, a.margem, a.precoPorBase, a.motivo], [null, 7, null, null, 'sem preço'])
  }
})
confere('sem custo: custo incompleto em porções e em peso', () => {
  for (const r of [{ custoPorRendimento: null, custoTotal: null }, { unidadeRendimento: 'Kg', custoTotal: null, custoPorRendimento: null }]) {
    const a = uma(r)
    assert.deepEqual([a.situacao, a.custo, a.margem, a.custoIncompleto], ['incompleta', null, null, true])
  }
})
confere('sem receita: sem custo, mas com preço e preço por kg', () => {
  const a = uma({ linhas: 0, custoTotal: null, custoPorRendimento: null })
  assert.deepEqual([a.situacao, a.temReceita, a.custo, a.margem, a.preco, a.custoIncompleto], ['semReceita', false, null, null, 30, false])
})
confere('sem o cardápio: a receita em porções mantém o custo; a de peso explica', () => {
  const [un, kg] = analisarReceitas([receita(), receita({ sku: 'i-2', unidadeRendimento: 'Kg', custoTotal: 40 })], [])
  assert.deepEqual([un.preco, un.custo, un.margem], [null, 7, null])
  assert.deepEqual([kg.custo, kg.motivo], [null, 'sem os dados do cardápio'])
})

const receitas = [
  receita({ sku: 'a', nome: 'Ravioli de Abóbora 500 g' }),
  receita({ sku: 'b', nome: 'Ravioli de Abóbora 250 g', custoPorRendimento: 15 }),
  receita({ sku: 'c', nome: 'Molho Pomodoro 250 ml', linhas: 0, custoPorRendimento: null }),
  receita({ sku: 'd', nome: 'Nhoque 1,2 kg', custoPorRendimento: null }),
]
const pratos = [prato({ sku: 'a', preco: 40 }), prato({ sku: 'b', preco: 20 }), prato({ sku: 'c', preco: 18 }), prato({ sku: 'd', preco: null })]
const analises = analisarReceitas(receitas, pratos)

confere('resumo: contagens, margem média, menor margem com nome e receitas-base', () => {
  const r = resumoDasReceitas(analises)
  assert.deepEqual([r.total, r.comReceita, r.custoFechado, r.incompletos, r.receitasBase], [4, 3, 2, 1, 3])
  perto(r.margemMedia, (33 / 40 * 100 + 5 / 20 * 100) / 2)
  assert.equal(r.menorMargem.nome, 'Ravioli de Abóbora 250 g')
  perto(r.menorMargem.pct, 25)
})
confere('resumo vazio: sem margem para mostrar', () => {
  const r = resumoDasReceitas([])
  assert.deepEqual([r.total, r.margemMedia, r.menorMargem, r.receitasBase], [0, null, null, 0])
})
confere('filtros e busca sem acento', () => {
  const skus = (opcoes) => filtrarAnalises(analises, opcoes).map((a) => a.sku)
  assert.deepEqual(skus({ filtro: 'todas' }), ['a', 'b', 'c', 'd'])
  assert.deepEqual(skus({ filtro: 'semReceita' }), ['c'])
  assert.deepEqual(skus({ filtro: 'incompleta' }), ['d'])
  assert.deepEqual(skus({ filtro: 'comCusto' }), ['a', 'b'])
  assert.deepEqual(skus({ filtro: 'todas', busca: '  ABOBORA ' }), ['a', 'b'])
  assert.deepEqual(skus({ filtro: 'semReceita', busca: 'abóbora' }), [])
})
confere('ordenação: cardápio, menor margem e maior preço, sem valor no fim', () => {
  const skus = (ordem) => ordenarAnalises(analises, ordem).map((a) => a.sku)
  assert.deepEqual(skus('cardapio'), ['a', 'b', 'c', 'd'])
  assert.deepEqual(skus('menorMargem'), ['b', 'a', 'c', 'd'])
  assert.deepEqual(skus('maiorPreco'), ['a', 'b', 'c', 'd'])
  assert.deepEqual(ordenarAnalises([...analises].reverse(), 'maiorPreco').map((a) => a.sku), ['a', 'b', 'c', 'd'])
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
