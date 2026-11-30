// #3508: sugestão de alérgenos no editor do prato. Regras puras: ingredientes, ficha técnica e o texto do campo.
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { ALERGENOS_RDC, acrescentarAlergeno, divergenciaDaFicha, lerFichaDeAlergenos, montarSugestoes, sugerirPelosIngredientes } from '../src/dominio/alergenos.js'

const chaves = (texto) => sugerirPelosIngredientes(texto).sugestoes.map((s) => s.chave).sort()
const provaveis = (texto) => sugerirPelosIngredientes(texto).sugestoes.filter((s) => s.provavel).map((s) => s.chave).sort()
const avisos = (texto) => sugerirPelosIngredientes(texto).avisos.join(' ')
const ficha = (alergenos, outros = '') => ({ alergenos, outros })

test('leite de coco não sugere leite', () => {
  assert.deepEqual(chaves('frango, leite de coco, cheiro-verde'), [])
  assert.deepEqual(chaves('creme de leite de coco e manteiga de cacau'), [])
  assert.deepEqual(chaves('leite de coco e creme de leite'), ['leite'])
  assert.deepEqual(chaves('leite de amêndoas'), ['amendoa'])
})

test('farinha de arroz não sugere trigo', () => {
  assert.deepEqual(chaves('farinha de arroz, macarrão de arroz, farinha de mandioca'), [])
  assert.deepEqual(chaves('noz-moscada, trigo sarraceno, massa de tomate, peças de frango'), [])
  assert.deepEqual(chaves('farinha de arroz e farinha de trigo'), ['trigo'])
  assert.deepEqual(chaves('farinha de amêndoas'), ['amendoa'])
})

// Só farinha e macarrão trocam de base: pão e biscoito "de" alguma coisa costumam levar trigo também.
for (const nome of ['pão de batata', 'pão de milho', 'pães de fubá', 'pão de mandioca', 'pão de coco', 'biscoito de queijo', 'bolacha de coco', 'macarrão de queijo']) {
  test(`${nome} sugere trigo como provável`, () => {
    assert.ok(provaveis(nome).includes('trigo'), `${nome}: ${JSON.stringify(provaveis(nome))}`)
  })
}

test('farinha e macarrão com base escrita continuam sem trigo', () => {
  for (const nome of ['farinha de arroz', 'farinha de mandioca', 'macarrão de arroz', 'massa de tomate']) assert.deepEqual(chaves(nome), [], nome)
})

test('pão de queijo mantém a regra própria: leite e ovos, sem trigo', () => {
  for (const nome of ['pão de queijo', 'pães de queijo']) {
    assert.deepEqual(chaves(nome), ['leite', 'ovos'], nome)
    assert.deepEqual(provaveis(nome), ['ovos'], nome)
  }
  assert.deepEqual(chaves('pão de queijo e pão francês'), ['leite', 'ovos', 'trigo'])
})

for (const [nome, esperado] of [
  ['pastel de carne', ['trigo']], ['pastéis', ['trigo']],
  ['coxinha de frango', ['leite', 'ovos', 'trigo']],
  ['quibe assado', ['trigo']], ['kibe frito', ['trigo']],
  ['bolo de cenoura', ['leite', 'ovos', 'trigo']],
  ['torta de frango', ['leite', 'ovos', 'trigo']],
  ['panqueca de carne', ['leite', 'ovos', 'trigo']],
  ['crepes', ['leite', 'ovos', 'trigo']],
]) {
  test(`preparo "${nome}" sugere o provável com aviso`, () => {
    assert.deepEqual(provaveis(nome), esperado)
    assert.match(avisos(nome), /costuma levar.*Confira no rótulo/)
  })
}

test('pesto sugere o provável e avisa sobre castanhas', () => {
  assert.deepEqual(provaveis('molho pesto da casa'), ['leite'])
  assert.match(avisos('molho pesto da casa'), /Pesto.*pinoli/)
})

test('empanado sugere trigo e ovos como prováveis, com aviso', () => {
  assert.deepEqual(provaveis('filé empanado'), ['ovos', 'trigo'])
  assert.match(avisos('filé empanado'), /Empanado/)
})

test('molho branco sugere leite e trigo como prováveis, com aviso', () => {
  assert.deepEqual(provaveis('molho branco'), ['leite', 'trigo'])
  assert.match(avisos('molho branco'), /Molho branco/)
})

test('vocabulário da RDC 727/2022: 18 itens, sem lactose, ligado à lista fechada da etiqueta', () => {
  assert.deepEqual([...new Set(ALERGENOS_RDC.map((a) => a.item))], Array.from({ length: 18 }, (_, i) => i + 1))
  assert.ok(!ALERGENOS_RDC.some((a) => /lactose/.test(a.termo)))
  const etiqueta = ['gluten', 'lactose', 'ovo', 'soja', 'amendoim', 'castanhas', 'peixe', 'crustaceos', 'outros']
  assert.ok(ALERGENOS_RDC.every((a) => etiqueta.includes(a.etiqueta)))
  assert.equal(ALERGENOS_RDC.find((a) => a.chave === 'leite')?.etiqueta, 'lactose')
  assert.equal(sugerirPelosIngredientes('camarão rosa').sugestoes[0]?.termo, 'crustáceos (camarão)')
})

test('ficha técnica: lê o AtributosJson do produto e ignora o ilegível', () => {
  assert.deepEqual(lerFichaDeAlergenos('{"alergenos":["lactose","outros"],"alergenos_outros":"gergelim"}'), ficha(['lactose', 'outros'], 'gergelim'))
  assert.equal(lerFichaDeAlergenos('{quebrado'), null)
  assert.equal(lerFichaDeAlergenos(null), null)
})

test('selos: a ficha vem primeiro; lactose da ficha vira leite; sem repetir', () => {
  const selos = montarSugestoes({ ingredientes: 'ovos, creme de leite, camarão', texto: '', ficha: ficha(['lactose', 'ovo']) })
  assert.deepEqual(selos.map((s) => [s.termo, s.origem]), [['leite', 'ficha'], ['ovos', 'ficha'], ['crustáceos (camarão)', 'ingredientes']])
  assert.match(selos[0].nota, /lactose não é alérgeno/i)
})

test('selos: marca o que já está no texto e o que não cabe nos 200 caracteres', () => {
  const selo = (texto) => montarSugestoes({ ingredientes: 'queijo', texto, ficha: null })[0]
  assert.equal(selo('Contém leite').noCampo, true)
  assert.equal(selo('Não contém leite').noCampo, false)
  assert.equal(selo('Leite de coco').noCampo, false)
  assert.equal(selo('x'.repeat(198)).cabe, false)
})

test('vocabulário comum de leite, peixe, trigo e frutos do mar', () => {
  const chaves = (ingredientes) => sugerirPelosIngredientes(ingredientes).sugestoes.map((s) => s.chave)
  const esperado = {
    leite: ['Lactose', 'Whey protein', 'caseína', 'Mozarela, tomate', 'Mozzarella', 'Cream cheese', 'Chantili', 'Ghee', 'Brie', 'Burrata'],
    peixes: ['Tambaqui assado', 'Pirarucu', 'badejo', 'linguado', 'Filé de dourado', 'Filé de pintado, manteiga', 'Corvina', 'Tainha'],
    trigo: ['Triguilho', 'Croissant', 'Brownie', 'Cookies'],
    crustaceos: ['Frutos do mar'],
  }
  for (const [chave, textos] of Object.entries(esperado)) {
    for (const texto of textos) assert.ok(chaves(texto).includes(chave), `${texto} → ${chave}`)
  }
})

test('vocabulário: não sugere pelo nome que só parece', () => {
  const chaves = (ingredientes) => sugerirPelosIngredientes(ingredientes).sugestoes.map((s) => s.chave)
  assert.deepEqual(chaves('Cerveja clara'), ['cevada'])
  assert.deepEqual(chaves('Nibs de cacao'), [])
  assert.deepEqual(chaves('Alho dourado, cebola dourada'), [])
  assert.deepEqual(chaves('Doce sem lactose'), [])
  assert.deepEqual(chaves('Leite zero lactose'), ['leite'])
  assert.deepEqual(chaves('Claras em neve'), ['ovos'])
  assert.deepEqual(chaves('Cação ensopado'), ['peixes'])
})

test('o selo completa a frase que terminou em "e" ou em "Contém"', () => {
  assert.equal(acrescentarAlergeno('Contém leite e', 'ovos'), 'Contém leite e ovos')
  assert.equal(acrescentarAlergeno('Contém', 'ovos'), 'Contém ovos')
})

test('selos: "pode conter" e "traços" não contam como já declarado', () => {
  const sugestoes = (texto) => montarSugestoes({ ingredientes: 'queijo', texto, ficha: ficha(['lactose']) })
  for (const texto of ['Pode conter leite', 'Contém traços de leite', 'ALÉRGICOS: PODE CONTER LEITE.']) {
    assert.equal(sugestoes(texto)[0].noCampo, false, texto)
    assert.deepEqual(divergenciaDaFicha(ficha(['lactose']), texto)?.faltamNoTexto, ['leite'], texto)
  }
  // A ressalva acaba onde a frase volta a afirmar.
  assert.equal(sugestoes('Pode conter nozes, contém leite')[0].noCampo, true)
  assert.equal(sugestoes('Contém leite. Pode conter nozes')[0].noCampo, true)
})

test('selos: termo específico no texto dispensa o genérico da ficha', () => {
  const termos = (texto, alergenos, ingredientes = '') => montarSugestoes({ ingredientes, texto, ficha: ficha(alergenos) }).map((s) => s.termo)
  assert.deepEqual(termos('Contém castanha de caju', ['castanhas']), [])
  assert.deepEqual(termos('Contém trigo', ['gluten']), [])
  assert.deepEqual(termos('Contém trigo', ['gluten', 'ovo']), ['ovos'])
})

test('selos: dispensar o genérico não esconde alérgeno que falta', () => {
  const faltam = (texto, alergenos, ingredientes = '') => montarSugestoes({ ingredientes, texto, ficha: ficha(alergenos) }).filter((s) => !s.noCampo).map((s) => s.termo)
  // Outro item da mesma família, vindo dos ingredientes.
  assert.deepEqual(faltam('Contém castanha de caju', ['castanhas'], 'castanha de caju, nozes'), ['nozes'])
  assert.deepEqual(faltam('Contém trigo', ['gluten'], 'farinha de centeio, farinha de trigo'), ['centeio'])
  // "Castanhas" sem qualificar nos ingredientes é o item 17 da RDC, não o caju.
  assert.deepEqual(faltam('Contém castanha de caju', ['castanhas'], 'mix de castanhas'), ['castanhas'])
  // Ressalva ou negação não detalham o que a ficha afirma.
  assert.deepEqual(faltam('Pode conter nozes', ['castanhas']), ['castanhas'])
  assert.deepEqual(faltam('Contém traços de nozes', ['castanhas']), ['castanhas'])
  assert.deepEqual(faltam('Sem trigo', ['gluten']), ['glúten'])
  assert.deepEqual(faltam('Contém trigo', ['castanhas']), ['castanhas'])
})

test('selos: uma chave por selo, mesmo com a ficha repetindo o alérgeno', () => {
  const selos = montarSugestoes({ ingredientes: 'creme de leite', texto: '', ficha: ficha(['lactose', 'leite', 'lactose']) })
  assert.deepEqual(selos.map((s) => s.chave), ['leite'])
})

test('divergência entre a ficha técnica e o texto do cardápio', () => {
  assert.deepEqual(divergenciaDaFicha(ficha(['lactose', 'ovo']), 'Contém ovos'), { faltamNoTexto: ['leite'], faltamNaFicha: [] })
  assert.deepEqual(divergenciaDaFicha(ficha(['ovo']), 'Contém ovos e trigo'), { faltamNoTexto: [], faltamNaFicha: ['trigo'] })
  assert.deepEqual(divergenciaDaFicha(ficha(['lactose']), 'Sem leite'), { faltamNoTexto: ['leite'], faltamNaFicha: [] })
  assert.deepEqual(divergenciaDaFicha(ficha(['gluten', 'castanhas', 'outros'], 'gergelim'), 'Trigo, nozes e gergelim'), null)
  assert.equal(divergenciaDaFicha(ficha(['ovo']), 'Ovos'), null)
  assert.equal(divergenciaDaFicha(null, 'Ovos'), null)
})

test('o selo só acrescenta: nunca sobrescreve e respeita 200 caracteres', () => {
  assert.equal(acrescentarAlergeno('', 'leite'), 'Leite')
  assert.equal(acrescentarAlergeno('Contém trigo', 'leite'), 'Contém trigo, leite')
  assert.equal(acrescentarAlergeno('Contém:', 'leite'), 'Contém: leite')
  assert.equal(acrescentarAlergeno('Contém trigo.', 'leite'), 'Contém trigo. Contém leite')
  // Emendar com vírgula inverteria o sentido da frase.
  assert.equal(acrescentarAlergeno('Não contém glúten', 'ovos'), 'Não contém glúten. Contém ovos')
  assert.equal(acrescentarAlergeno('Pode conter amendoim', 'leite'), 'Pode conter amendoim. Contém leite')
  assert.equal(acrescentarAlergeno('x'.repeat(193), 'leite')?.length, 200)
  assert.equal(acrescentarAlergeno('x'.repeat(194), 'leite'), null)
})
