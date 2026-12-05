/* eslint-disable no-console */
// #3556: as contas da janela de receita (decisão, margem desejada, unidade por família, estoque, cópia de outro tamanho).
// Uso: node ferramentas/rodar-provas.mjs 3556
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(`${especificador}.js`, contexto) } catch { /* segue como veio */ }
    }
    return proximo(especificador, contexto)
  },
})
const d = await import('../src/dominio/decisaoDaReceita.js')

let passou = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); passou += 1; console.log('ok···', nome) } catch (e) { falhas.push(nome); console.log('FALHA', nome, '::', e.message.split('\n').slice(0, 6).join(' ')) }
}
const perto = (a, b) => assert.ok(Math.abs(a - b) < 1e-9, `${a} != ${b}`)
const prato = (sku, nome, porcao, preco = 20, porcoes = 0) => ({ sku, nome, porcao, preco, porcoes })
const base = { prato: prato('a', 'Nhoque 250 g', '250 g'), linhas: 2, porcoes: 0 }
const insumos = [
  { id: 'farinha', nome: 'Farinha', unidade: 'G', saldo: 1000, custo: 0.01 },
  { id: 'queijo', nome: 'Queijo', unidade: 'Kg', saldo: 2, custo: 40 },
  { id: 'caixa', nome: 'Caixa', unidade: 'Un', saldo: 10, custo: 1.5, embalagem: true },
  { id: 'leite', nome: 'Leite', unidade: 'L', saldo: null, custo: 5 },
]

caso('em porções: custo por porção, margem e CMV', () => {
  const r = d.decisaoDaReceita({ ...base, rendimento: 4, unidadeRendimento: 'Un', custoTotal: 20, custoPorRendimento: 5 })
  assert.deepEqual([r.custo, r.preco, r.margem, r.margemPct, r.cmvPct, r.motivo], [5, 20, 15, 75, 25, null])
})
caso('em peso: custo total pela fração do tamanho do prato', () => {
  const r = d.decisaoDaReceita({ ...base, rendimento: 2, unidadeRendimento: 'Kg', custoTotal: 40, custoPorRendimento: 20 })
  assert.deepEqual([r.custo, r.margem, r.cmvPct], [5, 15, 25])
})
caso('sem dado seguro: nulo com o motivo', () => {
  const motivo = (extra) => { const r = d.decisaoDaReceita({ ...base, rendimento: 2, unidadeRendimento: 'Kg', custoTotal: 40, ...extra }); assert.equal(r.margem, null); assert.equal(r.cmvPct, null); return r.motivo }
  assert.equal(motivo({ prato: prato('a', 'Caldo 500 ml', '500 ml') }), 'prato em ml, receita em peso')
  assert.equal(motivo({ prato: prato('a', 'Nhoque', 'família') }), 'tamanho do prato não lido')
  assert.equal(motivo({ porcoes: 3 }), 'vários tamanhos')
  assert.equal(motivo({ custoTotal: null }), 'custo incompleto')
  assert.equal(motivo({ rendimento: NaN }), 'confira o rendimento')
  assert.equal(motivo({ linhas: 0, custoTotal: null }), 'escolha os insumos')
  assert.equal(motivo({ prato: null }), 'sem os dados do cardápio')
  assert.equal(motivo({ prato: prato('a', 'Nhoque 250 g', '250 g', 0) }), 'sem preço')
})
caso('uma porção só: em porções tem custo e margem; em peso ou volume pede o rendimento em porções', () => {
  const emPorcoes = d.decisaoDaReceita({ ...base, porcoes: 1, rendimento: 4, unidadeRendimento: 'Un', custoTotal: 20, custoPorRendimento: 5 })
  assert.deepEqual([emPorcoes.variosTamanhos, emPorcoes.custo, emPorcoes.margem, emPorcoes.cmvPct, emPorcoes.motivo], [false, 5, 15, 25, null])
  for (const unidadeRendimento of ['Kg', 'L']) {
    const r1 = d.decisaoDaReceita({ ...base, porcoes: 1, rendimento: 2, unidadeRendimento, custoTotal: 40 })
    assert.deepEqual([r1.variosTamanhos, r1.custo, r1.margem, r1.cmvPct, r1.motivo], [false, null, null, null, 'informe o rendimento em porções'])
    assert.deepEqual(d.precoPelaMargem(r1.custo, '50'), { preco: null, erro: null })
  }
  const dois = d.decisaoDaReceita({ ...base, porcoes: 2, rendimento: 2, unidadeRendimento: 'Kg', custoTotal: 40 })
  assert.deepEqual([dois.variosTamanhos, dois.custo, dois.motivo], [true, null, 'vários tamanhos'])
  for (const n of [1, 2]) {
    const com = [prato('250', 'Lasanha 250 g', '250 g', 20, n), prato('500', 'Lasanha 500 g', '500 g', 30)]
    const lista = [{ sku: '250', nome: 'Lasanha 250 g', linhas: 0, porcoes: n }, { sku: '500', nome: 'Lasanha 500 g', linhas: 2, porcoes: 0, produtoId: 'p' }]
    assert.equal(d.irmaoParaCopiar('250', lista, com), null, `${n} porção: o tamanho do item não serve de razão`)
  }
})
caso('margem desejada: preço = custo / (1 - m)', () => {
  assert.deepEqual(d.precoPelaMargem(5, ''), { preco: null, erro: null })
  perto(d.precoPelaMargem(5, '75').preco, 20)
  perto(d.precoPelaMargem(5, '37,5%').preco, 8)
  assert.deepEqual(d.precoPelaMargem(null, '50'), { preco: null, erro: null })
  for (const fora of ['100', '-1', '99,5', 'abc']) assert.match(d.precoPelaMargem(5, fora).erro, /0 a 99/, fora)
})
caso('unidade pela família do insumo', () => {
  assert.equal(d.unidadeAoEscolher('Kg', 'G'), 'G')
  assert.equal(d.unidadeAoEscolher('L', 'G'), 'Ml')
  assert.equal(d.unidadeAoEscolher('Un', 'Kg'), 'Un')
  assert.equal(d.unidadeAoEscolher(undefined, 'Kg'), 'Kg')
  assert.deepEqual(d.unidadesDaFamilia('Kg', 'G'), ['G', 'Kg'])
  assert.deepEqual(d.unidadesDaFamilia('Ml', 'Ml'), ['Ml', 'L'])
  assert.deepEqual(d.unidadesDaFamilia('Un', 'G'), ['Un', 'G'], 'o que está gravado fora da família continua visível')
  assert.deepEqual(d.unidadesDaFamilia(undefined, ''), ['G', 'Kg', 'Ml', 'L', 'Un'])
})
caso('estoque: quantas receitas e qual insumo limita, convertendo a unidade', () => {
  const linhas = [{ insumoId: 'farinha', quantidade: 0.1, unidade: 'Kg' }, { insumoId: 'queijo', quantidade: 300, unidade: 'G' }]
  assert.deepEqual(d.receitasQueOEstoquePermite(linhas, insumos), { quantas: 6, limitante: 'Queijo' })
  assert.deepEqual(d.receitasQueOEstoquePermite([{ insumoId: 'farinha', quantidade: 100, unidade: 'G' }], insumos), { quantas: 10, limitante: 'Farinha' })
  assert.equal(d.receitasQueOEstoquePermite([...linhas, { insumoId: 'leite', quantidade: 1, unidade: 'L' }], insumos), null, 'saldo desconhecido não afirma')
  assert.equal(d.receitasQueOEstoquePermite([{ insumoId: 'farinha', quantidade: 1, unidade: 'Un' }], insumos), null)
  assert.equal(d.receitasQueOEstoquePermite([], insumos), null)
})

const r = (sku, nome, linhas = 0, porcoes = 0) => ({ sku, nome, linhas, porcoes, produtoId: linhas ? `p-${sku}` : null })
const pratos = [prato('250', 'Lasanha 250 g', '250 g'), prato('500', 'Lasanha 500 g', '500 g'), prato('1k', 'Lasanha 1 kg', '1 kg'), prato('ml', 'Lasanha 250 ml', '250 ml')]
const receitas = [r('250', 'Lasanha 250 g'), r('1k', 'Lasanha 1 kg', 3), r('500', 'Lasanha 500 g', 3), r('ml', 'Lasanha 250 ml', 2)]
caso('irmão: mesmo nome sem o tamanho, mesma grandeza, com receita, o mais próximo', () => {
  assert.deepEqual(d.irmaoParaCopiar('250', receitas, pratos), { sku: '500', produtoId: 'p-500', nome: 'Lasanha 500 g', tamanho: '500 g', razao: 0.5 })
  assert.equal(d.irmaoParaCopiar('ml', receitas, pratos), null, 'grandeza diferente não é irmão')
  assert.equal(d.irmaoParaCopiar('250', [r('250', 'Lasanha 250 g'), r('500', 'Lasanha 500 g')], pratos), null, 'sem receita não é irmão')
  assert.equal(d.irmaoParaCopiar('250', receitas, []), null)
})
caso('irmão: nome com tamanho repetido não tem oferta', () => {
  const dobro = [...pratos, prato('250b', 'Lasanha 250 g', '250 g')]
  assert.equal(d.irmaoParaCopiar('250', [...receitas, r('250b', 'Lasanha 250 g')], dobro), null)
  const origemDupla = [...pratos.slice(0, 2), prato('500b', 'Lasanha 500 g', '500 g')]
  assert.equal(d.irmaoParaCopiar('250', [receitas[0], receitas[2], r('500b', 'Lasanha 500 g', 1)], origemDupla), null)
})
const origem = { rendimento: 4, unidadeRendimento: 'Un', linhas: [{ insumoId: 'farinha', insumo: 'Farinha', quantidade: 200, unidade: 'G', custo: 2 }, { insumoId: 'caixa', insumo: 'Caixa', quantidade: 1, unidade: 'Un' }] }
caso('cópia em porções: quantidades pela razão, embalagem não escala', () => {
  const c = d.copiaDaReceita(origem, 0.5, insumos)
  assert.deepEqual([c.rendimento, c.unidadeRendimento, c.linhas.map((l) => l.quantidade), c.comEmbalagem], ['4', 'Un', ['100', '1'], true])
})
caso('cópia em peso: copia como está', () => {
  const c = d.copiaDaReceita({ ...origem, rendimento: 2, unidadeRendimento: 'Kg', linhas: origem.linhas.slice(0, 1) }, 0.5, insumos)
  assert.deepEqual([c.rendimento, c.unidadeRendimento, c.linhas[0].quantidade, c.comEmbalagem], ['2', 'Kg', '200', false])
})
caso('próxima sem receita: a seguinte, dando a volta, nunca a própria', () => {
  const l = [r('a', 'A'), r('b', 'B', 1), r('c', 'C'), r('d', 'D', 2)]
  assert.equal(d.proximoSemReceita(l, 'a'), 'c')
  assert.equal(d.proximoSemReceita(l, 'c'), 'a')
  assert.equal(d.proximoSemReceita([r('a', 'A'), r('b', 'B', 1)], 'a'), null)
})
caso('linha vazia: sem insumo, sem nome e sem quantidade', () => {
  assert.equal(d.linhaVazia({ insumoId: '', quantidade: ' ', unidade: 'G' }), true)
  assert.equal(d.linhaVazia({ insumoId: '', quantidade: '2' }), false)
  assert.equal(d.linhaVazia({ insumoId: '', insumo: 'Farinha', quantidade: '' }), false)
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
process.exit(falhas.length ? 1 : 0)
