// #3510: fila "Alérgenos a informar" do Cardápio e quatro falsos positivos da sugestão de alérgenos.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
import { test } from 'node:test'

// O `src/` importa sem extensão, como o Vite aceita.
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})
const { acrescentarAlergeno, montarSugestoes, sugerirPelosIngredientes } = await import('../src/dominio/alergenos.js')
const filtros = await import('../src/dominio/filtroDoCardapio.js')
const gestao = await import('../src/aplicacao/gestaoCardapio.js')

const prato = (sku, alergenos, extra = {}) => ({ sku, nome: `Prato ${sku}`, categoria: 'Massas', porcao: '', foto: 'x', hoje: true, noSite: true, arquivado: false, pendencias: [], alergenos, ...extra })
const ITENS = [
  prato('vazio', ''), prato('espacos', '  \n ', { categoria: 'Caldos', hoje: false }), prato('escrito', 'Contém trigo'),
  prato('qualquer', 'a confirmar'), prato('oculto', '', { noSite: false }), prato('arquivado', '', { arquivado: true }),
]
const skus = (itens) => itens.map((i) => i.sku)
const contador = (itens, recorte) => filtros.contagensDoCardapio(itens, recorte).filtros.alergenos

test('filtro próprio, no link da rota', () => {
  assert.ok(filtros.FILTROS_DO_CARDAPIO.some((f) => f.id === 'alergenos' && f.rotulo === 'Alérgenos a informar'))
  assert.equal(filtros.filtroDaHash('#/m/cardapio/itens/alergenos'), 'alergenos')
})

test('entra quem está no site, não arquivado e com o campo vazio ou só com espaços', () => {
  assert.deepEqual(skus(filtros.filtrarCardapio(ITENS, { filtro: 'alergenos' })), ['vazio', 'espacos'])
})

test('o contador não depende de busca, categoria nem de outro filtro', () => {
  for (const recorte of [undefined, { busca: 'zzz' }, { categoria: 'Caldos' }, { filtro: 'fora' }, { filtro: 'sem-foto', busca: 'escrito', categoria: 'Massas' }]) {
    assert.equal(contador(ITENS, recorte), 2, JSON.stringify(recorte))
  }
})

test('sem a leitura de um candidato não há número; oculto e arquivado não precisam dela', () => {
  assert.equal(contador([...ITENS, prato('novo', undefined)]), null)
  assert.equal(contador([...ITENS, prato('oculto-sem-leitura', undefined, { noSite: false })]), 2)
  assert.equal(contador([...ITENS, prato('arquivado-sem-leitura', undefined, { arquivado: true })]), 2)
})

test('as pendências do domínio não mudam', () => {
  assert.equal(filtros.contagensDoCardapio(ITENS).filtros.pendencia, 0)
})

test('lê o detalhe só de quem pode estar na fila, poucos por vez, e trata nulo como vazio', async () => {
  const lidos = []
  let juntas = 0, pico = 0
  const itens = Array.from({ length: 20 }, (_, i) => prato(`p${i}`, undefined))
  const alergenos = await gestao.lerAlergenos([...itens, prato('oculto', undefined, { noSite: false }), prato('arquivado', undefined, { arquivado: true })], {
    ler: async (sku) => {
      lidos.push(sku); pico = Math.max(pico, ++juntas)
      await new Promise((ok) => setTimeout(ok, 1)); juntas--
      return { alergenos: sku === 'p0' ? null : 'Contém leite' }
    },
  })
  assert.deepEqual(lidos.sort(), skus(itens).sort())
  assert.ok(pico <= 6, `pico ${pico}`)
  assert.equal(alergenos.p0, '')
  assert.equal(alergenos.p19, 'Contém leite')
})

test('uma leitura que falha derruba o conjunto e para a fila', async () => {
  let leituras = 0
  const itens = Array.from({ length: 30 }, (_, i) => prato(`p${i}`, undefined))
  await assert.rejects(gestao.lerAlergenos(itens, { ler: async () => { if (++leituras === 1) throw new Error('caiu'); return { alergenos: '' } } }), /caiu/)
  await new Promise((ok) => setTimeout(ok, 5))
  assert.ok(leituras < 30, `leituras ${leituras}`)
})

// Cada recarga da lista só lê o que pode ter mudado; "guardados" vale enquanto a tela está aberta.
function contando(falhas = {}) {
  const lidos = []
  const ler = async (sku) => { lidos.push(sku); if (falhas[sku]) throw new Error('caiu'); return { alergenos: '' } }
  return { ler, falhas, novas: () => lidos.splice(0).sort() }
}

test('hoje, ordem, arquivar e repor não releem prato já lido', async () => {
  const guardados = new Map(), { ler, novas } = contando()
  const lista = [prato('a'), prato('b'), prato('c', undefined, { arquivado: true })]
  const reler = (itens) => gestao.lerAlergenos(itens, { guardados, ler })
  await reler(lista)
  assert.deepEqual(novas(), ['a', 'b'])
  await reler([{ ...lista[1], hoje: false }, { ...lista[0], arquivado: true }, lista[2]])
  assert.deepEqual(novas(), [])
  assert.deepEqual(await reler(lista.map((i) => ({ ...i, arquivado: false }))), { a: '', b: '', c: '' })
  assert.deepEqual(novas(), ['c'], 'só quem nunca foi lido')
})

test('relê só o que falhou, o esquecido e o que é novo', async () => {
  const guardados = new Map(), { ler, falhas, novas } = contando({ b: true })
  const lista = [prato('a'), prato('b'), prato('c')]
  await assert.rejects(gestao.lerAlergenos(lista, { guardados, ler, juntas: 1 }), /caiu/)
  assert.deepEqual(novas(), ['a', 'b'])
  delete falhas.b
  await gestao.lerAlergenos(lista, { guardados, ler })
  assert.deepEqual(novas(), ['b', 'c'])
  guardados.delete('a')
  await gestao.lerAlergenos([...lista, prato('d')], { guardados, ler })
  assert.deepEqual(novas(), ['a', 'd'])
})

test('outra loja lê tudo, e voltar à primeira também', async () => {
  const guardados = new Map(), { ler, novas } = contando()
  for (const loja of [['a', 'b'], ['x'], ['a', 'b']]) {
    await gestao.lerAlergenos(loja.map((sku) => prato(sku)), { guardados, ler })
    assert.deepEqual(novas(), loja)
  }
})

test('leitura em andamento não se repete quando a lista chega de novo', async () => {
  const guardados = new Map()
  let leituras = 0, soltar
  const trava = new Promise((ok) => { soltar = ok })
  const ler = async () => { leituras++; await trava; return { alergenos: 'Contém leite' } }
  const lista = [prato('a'), prato('b')]
  const primeira = gestao.lerAlergenos(lista, { guardados, ler })
  const segunda = gestao.lerAlergenos([...lista], { guardados, ler })
  soltar()
  assert.deepEqual(await segunda, await primeira)
  assert.equal(leituras, 2)
})

test('completar "Pode conter:" não declara que contém', () => {
  const [selo] = montarSugestoes({ ingredientes: 'ovo', texto: acrescentarAlergeno('Pode conter:', 'ovos'), ficha: null })
  assert.equal(selo.noCampo, false)
})

const chaves = (texto) => sugerirPelosIngredientes(texto).sugestoes.map((s) => s.chave)

for (const texto of ['70% cacao', 'Chocolate meio amargo 70% cacao', '50 % de cacao', 'cacao em pó', 'Cacao em po', 'uva passa clara', 'uva-passa clara', 'uvas passas claras']) {
  test(`"${texto}" não sugere peixes nem ovos`, () => {
    assert.deepEqual(chaves(texto).filter((c) => c === 'peixes' || c === 'ovos'), [])
  })
}

for (const [texto, chave] of [
  ['cação', 'peixes'], ['Filé de cação', 'peixes'], ['filé de cacao', 'peixes'], ['100% cação', 'peixes'], ['cação em posta', 'peixes'], ['posta de cacao', 'peixes'],
  ['pintado', 'peixes'], ['Filé de pintado', 'peixes'], ['pimentão, pintado', 'peixes'],
  // De propósito: o falso negativo é pior que o falso positivo.
  ['pimentão pintado', 'peixes'], ['escabeche de pimentão pintado', 'peixes'],
  ['clara de ovo', 'ovos'], ['claras em neve', 'ovos'], ['uva passa e clara', 'ovos'],
]) {
  test(`"${texto}" continua sugerindo ${chave}`, () => {
    assert.ok(chaves(texto).includes(chave), JSON.stringify(chaves(texto)))
  })
}

for (const [atual, esperado] of [
  ['Sem glúten e', 'Sem glúten. Contém ovos'],
  ['Sem glúten e ', 'Sem glúten. Contém ovos'],
  ['Sem glúten,', 'Sem glúten. Contém ovos'],
  ['Contém leite. Sem glúten, e', 'Contém leite. Sem glúten. Contém ovos'],
  ['Sem glúten e sem leite', 'Sem glúten e sem leite. Contém ovos'],
  ['Pode conter:', 'Pode conter: ovos'],
  ['Contém leite. Pode conter: ', 'Contém leite. Pode conter: ovos'],
  ['Sem glúten. PODE CONTER', 'Sem glúten. PODE CONTER ovos'],
]) {
  test(`aplicar sugestão em "${atual}" não entorta a frase`, () => {
    assert.equal(acrescentarAlergeno(atual, 'ovos'), esperado)
  })
}
